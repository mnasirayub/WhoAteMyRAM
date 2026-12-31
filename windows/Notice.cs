// The notification: a small card near the clock that shows its evidence. It never takes the keyboard away from what you are doing.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace WhoAteMyRAM
{
    public enum Tone { Info, Warning, Critical }
    /// What one notification says. At most one of Share, Line, Bars and Rows is set: the picture that proves it.
    public sealed class Notice
    {
        public string Icon, Title, Text, Button, Left, Right; public Tone Tone; public int Page = -1; // Page: where the button leads
        public double[] Share; public double[] Line; public double[] Bars; public int Split; public List<string[]> Rows;

        public static Notice Staying() { return new Notice { Icon = "Overview", Title = "WhoAteMyRAM is still watching", Text = "Click its icon near the clock to see your memory. You can turn this off in Settings.", Button = "Settings", Page = 6 }; }
        /// RAM is nearly full, or Windows has nearly promised all memory it has.
        public static Notice Low(Finding f, View v)
        {
            bool ram = f.Kind == "pressure"; Group g = Answer.Eater(v.Groups, v.Now.Total); double all = ram ? v.Now.Total : v.Now.CommitLimit, left = ram ? v.Now.Available : v.Now.CommitLimit - v.Now.CommitUsed, own = g == null ? 0 : Math.Min(all - left, ram ? g.PrivWs : g.Private);
            return new Notice { Icon = "Kernel", Tone = Tone.Critical, Title = "Your computer is running out of memory", Text = f.Title + ".", Button = "See programs", Page = 1,
                Share = new double[] { own / all, (all - left - own) / all, left / all }, Left = g == null ? "Many programs share it" : g.Label + " holds " + Fmt.Size(own), Right = Fmt.Size(left) + " left" };
        }
        public static Notice Leak(Finding f)
        {
            Notice n = new Notice { Icon = "Findings", Tone = f.Severity == 0 ? Tone.Critical : Tone.Warning, Title = Regex.Replace(f.Title, @" \([^()]*, PID \d+\)", ""), Text = f.Evidence[0] + ".", Button = "See details", Page = 2 };
            string who = f.Proc == null ? null : f.Proc.Label; if (who != null && who.Length > 30) n.Title = n.Title.Replace(who, who.Substring(0, 29).TrimEnd() + "\u2026"); // so that the end of the sentence still fits
            if (f.Proc == null || f.Kind != "memory-leak" && f.Kind != "handle-leak") return n;
            bool mem = f.Kind == "memory-leak"; Series s = mem ? f.Proc.Track.Memory() : f.Proc.Track.Handles(); if (s.N < 2) return n; Func<long, string> say = b => mem ? Fmt.Size(b) : Fmt.Num(b);
            n.Line = s.V.Take(s.N).Select(b => (double)b).ToArray(); n.Left = say(s.V[0]) + ", " + Fmt.Span(s.T[s.N - 1] - s.T[0]) + " ago"; n.Right = say(s.V[s.N - 1]) + " now"; return n;
        }
        public static Notice Update(Finding f, IEnumerable<Upgrade> all)
        {
            Notice n = new Notice { Icon = "Updates", Tone = Tone.Warning, Title = f.Title, Text = f.Evidence[0] + ".", Button = "Compare", Page = 9 }; Upgrade c = all == null ? null : all.FirstOrDefault(i => "update:" + i.Key + ":" + i.To == f.Id); if (c == null) return n;
            n.Title = c.Label + " got " + c.Percent + "% heavier"; n.Text = "Version " + c.To + " typically holds " + Fmt.Size(c.After) + ". Before the update it was " + Fmt.Size(c.Before) + "."; if (c.Bars != null && c.Split > 0 && c.Split < c.Bars.Length) { n.Bars = c.Bars; n.Split = c.Split; n.Left = "Before"; n.Right = "Since the update"; } return n;
        }
        public static Notice Unused(List<Tip> safe)
        {
            long ram = safe.Where(t => t.Start == null).Sum(t => t.Ram); int show = safe.Count > 4 ? 3 : safe.Count; List<string[]> rows = safe.OrderByDescending(t => t.Ram).Take(show).Select(t => new string[] { t.Title, t.Ram > 0 ? Fmt.Size(t.Ram) : "" }).ToList(); if (safe.Count > show) rows.Add(new string[] { "and " + (safe.Count - show) + " more", "" });
            return new Notice { Icon = "Optimize", Title = Fmt.Plural(safe.Count, "thing") + " can be stopped safely", Text = (ram > 0 ? "Frees about " + Fmt.Size(ram) + " of RAM. " : "") + "Nothing stops until you agree.", Button = "Review", Page = 8, Rows = rows };
        }

        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        [DllImport("ntdll.dll")] static extern int NtQueryWnfStateData(ref ulong name, IntPtr type, IntPtr scope, out int stamp, out int data, ref int size);
        /// True while a notification would disturb: a full-screen program, a presentation, a locked screen, or "Do not disturb".
        public static bool Quiet
        {
            get
            {
                int state; if (SHQueryUserNotificationState(out state) == 0 && state != 5 && state != 7) return true;
                try { ulong name = 0x0D83063EA3BF1C75; int stamp, focus, size = 4; return NtQueryWnfStateData(ref name, IntPtr.Zero, IntPtr.Zero, out stamp, out focus, ref size) == 0 && size == 4 && focus > 0; } catch (EntryPointNotFoundException) { return false; } // not documented, so a failure means "not quiet"
            }
        }
    }

    /// The window of one notification. It slides in, waits while the mouse is on it, and goes by itself.
    public sealed class Card : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
        [DllImport("user32.dll")] static extern bool SystemParametersInfo(int what, int n, ref int v, int how);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern bool PlaySound(string name, IntPtr module, int how);
        const int In = 220, Out = 140; readonly Canvas canvas; readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 10 }; readonly Stopwatch clock = Stopwatch.StartNew(); readonly Point home; readonly bool still; readonly int stay; long left; int stage; // 0 comes, 1 stays, 2 goes
        public Card(App app, Notice n, Action act)
        {
            Text = n.Title; AccessibleName = n.Title; AccessibleDescription = n.Text; AccessibleRole = AccessibleRole.Alert; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            canvas = new Canvas(app) { Dock = DockStyle.Fill, Mini = true, Note = n, NoteAct = () => { Close(); act(); }, NoteClose = Close }; Controls.Add(canvas); float dpi; using (Graphics g = Graphics.FromHwnd(Handle)) dpi = g.DpiX;
            canvas.SetScale(dpi / 96f); canvas.SetTheme(Theme.SystemDark()); BackColor = canvas.Look.Page; int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);
            Rectangle room = Screen.PrimaryScreen.WorkingArea; int w = canvas.S(380), h = Math.Min(canvas.MiniHeight(w), room.Height), m = canvas.S(12); home = new Point(room.Right - w - m, room.Bottom - h - m);
            int moves = 1, secs = 5; SystemParametersInfo(0x1042, 0, ref moves, 0); SystemParametersInfo(0x2016, 0, ref secs, 0); still = moves == 0; stay = Math.Max(10, secs) * 1000; // what Windows is set to: animations, and how long notifications stay
            Bounds = new Rectangle(home, new Size(w, h)); if (!still) { Opacity = 0; Left += canvas.S(36); } timer.Tick += (o, e) => Step();
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams { get { CreateParams c = base.CreateParams; c.ClassStyle |= 0x20000; c.ExStyle |= 0x08000088; return c; } } // a shadow; on top, not in Alt+Tab, never active
        protected override void WndProc(ref Message m) { if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } base.WndProc(ref m); } // a click does not activate it
        protected override void OnShown(EventArgs e) { base.OnShown(e); AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1); PlaySound("Notification.Default", IntPtr.Zero, 0x10003); clock.Restart(); timer.Start(); }
        protected override void OnFormClosed(FormClosedEventArgs e) { timer.Stop(); base.OnFormClosed(e); }
        void Step()
        {
            long t = clock.ElapsedMilliseconds;
            if (stage == 0)
            {
                double p = still ? 1 : Math.Min(1, t / (double)In), slow = 1 - Math.Pow(1 - p, 3); Location = new Point(home.X + (int)Math.Round(canvas.S(36) * (1 - slow)), home.Y); Opacity = slow;
                if (p >= 1) { stage = 1; timer.Interval = 100; left = stay; clock.Restart(); }
            }
            else if (stage == 1) { clock.Restart(); if (Bounds.Contains(Cursor.Position)) left = Math.Max(left, 3000); else left -= t; if (left <= 0) { if (still) { Close(); return; } stage = 2; timer.Interval = 10; } }
            else { double p = t / (double)Out; if (p >= 1) Close(); else Opacity = 1 - p; }
        }
        protected override void Dispose(bool d) { if (d) timer.Dispose(); base.Dispose(d); }
    }

    public sealed partial class Canvas
    {
        public Notice Note; public Action NoteAct = delegate { }, NoteClose = delegate { };

        /// Text of at most two lines.
        int Two(string s, Font f, Color c, int x, int y, int w)
        {
            int line = TextRenderer.MeasureText(g, "Ag", f, new Size(9999, 99), Plain).Height, h = Math.Min(line * 2, TextRenderer.MeasureText(g, s, f, new Size(w, 9999), Wrapped).Height);
            TextRenderer.DrawText(g, s, f, new Rectangle(x, y, w, h), c, Wrapped | TextFormatFlags.EndEllipsis); return y + h;
        }
        int NoteCard(int W)
        {
            Notice n = Note; int x = S(20), w = W - S(40), y = S(14); Color c = n.Tone == Tone.Critical ? Look.Critical : n.Tone == Tone.Warning ? Look.Warning : Look.Blue; Add(new Rectangle(0, 0, W, clip.Height), () => NoteAct());
            Mark(x, y + S(2), S(20)); Text("WhoAteMyRAM", small, Look.Ink2, x + S(29), y, S(200), S(24));
            Rectangle q = new Rectangle(W - S(42), y - S(2), S(28), S(28)); if (Over(q)) Round(Look.Hover, q, 6); Icons.Draw(g, "Close", q, S(14), Over(q) ? Look.Ink : Look.Ink2); y += S(38);

            Rectangle tile = new Rectangle(x, y, S(44), S(44)); Round(Theme.Mix(Look.Page, c, Look.Dark ? .18 : .12), tile, 10); Icons.Draw(g, n.Icon, tile, S(24), c);
            int tx = x + S(58), tw = w - S(58), top = y; y = Two(n.Title, head, Look.Ink, tx, y - S(2), tw) + S(3); y = Math.Max(Two(n.Text, body, Look.Ink2, tx, y, tw), top + S(44)) + S(16);

            y = Proof(n, c, x, y, w); int b = (w - S(8)) / 2; Button("Dismiss", x, y, () => NoteClose(), false, false, false, b); Button(n.Button, x + w - b, y, () => NoteAct(), true, false, false, b); Add(q, () => NoteClose()); return y + S(34) + S(18);
        }
        /// The picture under the text. Returns where the next part begins.
        int Proof(Notice n, Color c, int x, int y, int w)
        {
            Color quiet = Theme.Mix(Look.Page, Look.Ink2, .55), empty = Theme.Mix(Look.Page, Look.Ink, .12);
            if (n.Share != null)
            {
                int at = x, gap = S(2); Color[] colors = { c, quiet, empty };
                for (int i = 0; i < 3; i++) { int end = i == 2 ? x + w : x + (int)Math.Round(w * n.Share.Take(i + 1).Sum()); if (end - at > gap) { Round(colors[i], new Rectangle(at, y, end - at - (i < 2 ? gap : 0), S(10)), 3); at = end; } }
                y += S(16);
            }
            else if (n.Line != null)
            {
                int h = S(48), k = Math.Min(n.Line.Length, 60), dot = S(8); double lo = n.Line.Min(), hi = n.Line.Max(); PointF[] p = new PointF[k];
                for (int i = 0; i < k; i++) p[i] = new PointF(x + (float)(w - dot) * i / (k - 1), y + h - dot / 2f - (float)((n.Line[i * (n.Line.Length - 1) / (k - 1)] - lo) / Math.Max(1, hi - lo) * (h - dot)));
                Box(empty, x, y + h, w, 1); g.SmoothingMode = SmoothingMode.AntiAlias; using (Pen q = new Pen(c, 2 * scale) { LineJoin = LineJoin.Round, StartCap = LineCap.Round }) g.DrawLines(q, p); PointF e = p[k - 1]; g.FillEllipse(B(c), e.X - dot / 2f, e.Y - dot / 2f, dot, dot); g.SmoothingMode = SmoothingMode.None; y += h + S(7);
            }
            else if (n.Bars != null)
            {
                int h = S(48), k = n.Bars.Length, mid = S(10); double max = Math.Max(1, n.Bars.Max()), step = (w - mid) / (double)k; int since = x + (int)(n.Split * step) + mid;
                for (int i = 0; i < k; i++) { int bx = x + (int)(i * step) + (i >= n.Split ? mid : 0), bh = Math.Max(S(3), (int)(n.Bars[i] / max * h)); Round(i < n.Split ? quiet : c, new Rectangle(bx, y + h - bh, Math.Max(2, (int)step - S(3)), bh), 2); }
                y += h + S(6); Text(n.Left, small, Look.Ink2, x, y, since - x, S(18)); Text(n.Right, small, Look.Ink, since, y, x + w - since, S(18)); return y + S(34);
            }
            else if (n.Rows != null)
            {
                Box(Look.Line, x, y, w, 1); y += S(8); foreach (string[] r in n.Rows) { int rw = Wide(r[1], body); Text(r[0], body, r[1] == "" ? Look.Ink2 : Look.Ink, x, y, w - rw - S(14), S(26)); Text(r[1], body, Look.Ink2, x, y, w, S(26), true); y += S(26); } return y + S(12);
            }
            if (n.Left != null) { int rw = Wide(n.Right, small); Text(n.Left, small, Look.Ink2, x, y, w - rw - S(14), S(18)); Text(n.Right, small, Look.Ink, x, y, w, S(18), true); y += S(34); }
            return y;
        }
    }
}
