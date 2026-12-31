// The icon near the clock, its panel, and the page that turns unused things off.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace WhoAteMyRAM
{
    /// The panel that opens from the tray icon. It closes as soon as you click somewhere else.
    public sealed class Popup : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
        public readonly Canvas Canvas; readonly Rectangle room; readonly Point near;
        public Popup(App app, Point cursor)
        {
            Text = "WhoAteMyRAM"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            room = Screen.FromPoint(cursor).WorkingArea; near = cursor; Canvas = new Canvas(app) { Dock = DockStyle.Fill, Mini = true }; Controls.Add(Canvas); ActiveControl = Canvas; float dpi; using (Graphics g = Graphics.FromHwnd(Handle)) dpi = g.DpiX;
            Canvas.SetScale(dpi / 96f); Canvas.SetTheme(Theme.SystemDark()); BackColor = Canvas.Look.Page; int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); Fit();
        }
        protected override CreateParams CreateParams { get { CreateParams c = base.CreateParams; c.ClassStyle |= 0x20000; c.ExStyle |= 0x80; return c; } } // a shadow, and not in Alt+Tab
        /// As high as its contents, in the corner next to the icon.
        void Fit()
        {
            int w = Canvas.S(360), h = Math.Min(Canvas.MiniHeight(w), room.Height), m = Canvas.S(12); if (Size == new Size(w, h)) return;
            Bounds = new Rectangle(near.X > room.Left + room.Width / 2 ? room.Right - w - m : room.Left + m, near.Y > room.Top + room.Height / 2 ? room.Bottom - h - m : room.Top + m, w, h);
        }
        public void Fresh() { Canvas.Fresh(); Fit(); }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(Close)); }
    }

    public sealed partial class Canvas
    {
        public bool Mini; public Action<int, bool> OpenMain = delegate { }; public Action Quit = delegate { };
        readonly HashSet<string> flipped = new HashSet<string>(); bool optimizing;

        /// A number in a pill. The digits are placed by their real outline, because fonts leave uneven room above, below and beside them.
        public static void Badge(Graphics g, Font f, string n, float right, float middle, float h, Color back, Color ink)
        {
            GraphicsState old = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.Half;
            using (GraphicsPath t = new GraphicsPath()) using (GraphicsPath p = new GraphicsPath()) using (SolidBrush b = new SolidBrush(back)) using (SolidBrush i = new SolidBrush(ink)) using (Matrix m = new Matrix())
            {
                t.AddString(n, f.FontFamily, (int)f.Style, f.Size, PointF.Empty, StringFormat.GenericTypographic); RectangleF r = t.GetBounds(); float w = Math.Max(h, (float)Math.Ceiling(r.Width + h * .7f)), x = right - w, y = middle - h / 2;
                p.AddArc(x, y, h, h, 90, 180); p.AddArc(right - h, y, h, h, 270, 180); p.CloseFigure(); g.FillPath(b, p); m.Translate(x + w / 2 - r.X - r.Width / 2, middle - r.Y - r.Height / 2); t.Transform(m); g.FillPath(i, t);
            }
            g.Restore(old);
        }
        static string Count(int n) { return n > 99 ? "99+" : n.ToString(); }
        int SafeCount { get { Advice a = app.Advice; return a == null ? 0 : a.Tips.Count(t => t.Safe); } }

        // ---- the panel at the tray icon
        public int MiniHeight(int w) { using (Graphics q = CreateGraphics()) { Graphics old = g; g = q; Tools(); hits.Clear(); clip = new Rectangle(0, 0, w, 5000); int h = Panel(w); g = old; dirty = true; return h; } }
        int Panel(int W)
        {
            int x = S(20), w = W - S(40), y = S(18); Box(Look.Page, 0, 0, W, clip.Height); Mark(x, y, S(24)); Text("WhoAteMyRAM", bold, Look.Ink, x + S(34), y, S(180), S(24));
            Rectangle s = new Rectangle(W - S(48), y - S(4), S(32), S(32)); if (Over(s)) Round(Look.Hover, s, 6); TextRenderer.DrawText(g, "\uE713", glyph, s, Look.Ink2, Plain | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); Add(s, () => OpenMain(6, false), "Settings"); y += S(38);
            if (v == null) { Text(app.Error ?? "Reading memory\u2026", body, Look.Ink2, x, y, w, S(24)); return y + S(44); }
            Group e = Answer.Eater(v.Groups, v.Now.Total); y = Para(e == null ? (v.Now.Available < v.Now.Total * .15 ? "Many programs share your RAM" : "Nobody is eating your RAM") : e.Label + " ate " + Fmt.Size(e.PrivWs) + " of your RAM", head, Look.Ink, x, y, w, 2);
            y = Para(Fmt.Size(v.Now.Available) + " of " + Fmt.Size(v.Now.Total) + " is ready for use.", small, Look.Ink2, x, y, w, 14); y = Meter("RAM", (1 - (double)v.Now.Available / v.Now.Total) * 100, x, y, w); y = Meter("CPU", v.Cpu, x, y, w) - S(2);
            foreach (Group i in v.Groups.Where(i => i.Key != "app:self").Take(3))
            {
                Group p = i; Rectangle r = new Rectangle(x - S(8), y, w + S(16), S(30)); if (Over(r)) Round(Look.Hover, r, 6); string n = Fmt.Size(p.PrivWs); Text(p.Label, body, Look.Ink, x, y, w - Wide(n, body) - S(14), S(30)); Text(n, body, Look.Ink2, x, y, w, S(30), true); Add(r, () => OpenMain(1, false), "Show it under Programs"); y += S(30);
            }
            y += S(10); Box(Look.Line, 0, y, W, 1); y += S(14); Advice a = app.Advice; int safe = SafeCount, more = a == null ? 0 : a.Tips.Count - safe + a.Unused.Count;
            if (v.Serious > 0) y = Row("\uE7BA", Look.Warning, Fmt.Plural(v.Serious, "finding") + (v.Serious == 1 ? " needs" : " need") + " your attention", "See what is wrong and what to do.", x, y, w, () => OpenMain(2, false));
            y = Row("\uE945", Look.Blue, a == null ? "Looking for unused things\u2026" : safe > 0 ? Fmt.Plural(safe, "thing") + " can be stopped safely" : "Nothing useless is running", a == null ? "This takes a few seconds." : more > 0 ? Fmt.Plural(more, "more suggestion") + " to look at." : "No other suggestions.", x, y, w, () => OpenMain(8, false));
            y += S(8); int b = (w - S(8)) / 2; Button("Open", x, y, () => OpenMain(-1, false), safe == 0, false, false, b); Button("Optimize", x + w - b, y, () => OpenMain(8, true), safe > 0, false, a == null, b, "Shows what will be stopped and asks you first."); y += S(42);
            Rectangle q = new Rectangle(x, y, w, S(28)); TextRenderer.DrawText(g, "Quit WhoAteMyRAM", small, q, Over(q) ? Look.Ink : Look.Ink2, Plain | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); Add(q, () => Quit()); return y + S(38);
        }
        int Row(string icon, Color c, string t, string d, int x, int y, int w, Action go)
        {
            Rectangle r = new Rectangle(x - S(8), y - S(4), w + S(16), S(46)); if (Over(r)) Round(Look.Hover, r, 6); TextRenderer.DrawText(g, icon, glyph, new Rectangle(x, y, S(22), S(38)), c, Plain | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            Text(t, bold, Look.Ink, x + S(34), y, w - S(34), S(20)); Text(d, small, Look.Ink2, x + S(34), y + S(20), w - S(34), S(18)); Add(r, go); return y + S(50);
        }

        // ---- optimize
        bool Picked(Tip t) { return t.Safe != flipped.Contains(t.Id); }
        List<Tip> Chosen() { Advice a = app.Advice; return a == null ? new List<Tip>() : a.Tips.Where(Picked).ToList(); }
        int Optimize(int x, int y, int w)
        {
            Advice a = app.Advice; if (a == null) return y; w = Math.Min(w, S(980)); List<Tip> safe = a.Tips.Where(t => t.Safe).ToList(), own = a.Tips.Where(t => !t.Safe).ToList();
            if (safe.Count > 0) { Text("Safe to stop", head, Look.Ink, x, y, w, S(26)); y += S(34); foreach (Tip t in safe) y = Choice(t, x, y, w); y += S(30); }
            if (own.Count > 0) { Text("Your choice", head, Look.Ink, x, y, w, S(26)); y = Para("You may need these. Tick only what you do not use.", body, Look.Ink2, x, y + S(28), w, 8); foreach (Tip t in own) y = Choice(t, x, y, w); y += S(30); }
            if (a.Unused.Count > 0)
            {
                Text("Not opened for a long time", head, Look.Ink, x, y, w, S(26)); y = Para("These programs only take disk space. WhoAteMyRAM never removes a program; the button opens Settings, where you can.", body, Look.Ink2, x, y + S(28), w - S(150), 8); Button("Open Settings", x + w - S(128), y - S(44), () => { try { System.Diagnostics.Process.Start("ms-settings:appsfeatures"); } catch (Exception e) { Say(e.Message); } }, false, false, false, S(128));
                y = Grid(new string[] { "Program", "Last opened", "#Size" }, new int[] { 0, 230, 110 }, a.Unused.Select(u => new string[] { u.Name + "\n" + u.Dir, u.Last == null ? "No record of it" : u.Last.Value.ToString("d MMMM yyyy") + "\n" + Fmt.Span((DateTime.Now - u.Last.Value).TotalSeconds) + " ago", u.Size > 0 ? Fmt.Size(u.Size) : "" }), x, y, w); y = Para("No record means that Windows did not note it being opened. It can still have been used by another program.", small, Look.Ink2, x, y + S(8), w, 30);
            }
            if (a.KeptOff.Count > 0)
            {
                Text("Kept off by you", head, Look.Ink, x, y, w, S(26)); if (a.KeptOff.Count > 1) Button("Turn all on", x + w - S(108), y - S(6), () => Restore(a.KeptOff), false, false, optimizing, S(108)); y += S(38); Box(Look.Line, x, y, w, 1);
                foreach (Svc i in a.KeptOff) { Svc s = i; Text(s.Title, bold, Look.Ink, x + S(8), y, w - S(130), S(50)); Button("Turn on", x + w - S(96), y + S(8), () => Restore(new List<Svc> { s }), false, false, optimizing, S(88)); y += S(50); Box(Look.Line, x, y, w, 1); }
                y += S(30);
            }
            if (a.Tips.Count + a.Unused.Count + a.KeptOff.Count == 0) y = Para("Everything that runs here seems to be in use. WhoAteMyRAM keeps looking every ten minutes.", body, Look.Ink2, x, y, w); return y;
        }
        int Choice(Tip t, int x, int y, int w)
        {
            int y0 = y, tx = x + S(44), tw = w - S(44) - S(110); Box(Look.Line, x, y, w, 1); bool on = Picked(t); int h = S(38) + TextRenderer.MeasureText(g, t.Why + " " + t.Loses, body, new Size(tw, 9999), Wrapped).Height + S(12); Rectangle r = new Rectangle(x, y, w, h); if (Over(r)) Box(Look.Hover, r.X, r.Y + 1, r.Width, r.Height - 1);
            Rectangle c = new Rectangle(x + S(12), y + S(13), S(18), S(18)); if (InView(y, h)) { Round(on ? Look.Blue : Look.Page, c, 4, on ? Look.Blue : Look.Ink2); if (on) { g.SmoothingMode = SmoothingMode.AntiAlias; using (Pen p = new Pen(Color.White, 2 * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawLines(p, new Point[] { new Point(c.X + S(4), c.Y + S(9)), new Point(c.X + S(8), c.Y + S(13)), new Point(c.X + S(14), c.Y + S(5)) }); g.SmoothingMode = SmoothingMode.None; } }
            Text(t.Title, bold, Look.Ink, tx, y + S(11), tw, S(22)); if (t.Ram > 0) Text(Fmt.Size(t.Ram), body, Look.Ink, x, y + S(11), w - S(8), S(22), true); Para(t.Why + " " + t.Loses, body, Look.Ink2, tx, y + S(36), tw);
            Add(r, () => { if (!flipped.Remove(t.Id)) flipped.Add(t.Id); Redraw(); }); return y0 + h;
        }
        /// Shows what will happen and asks once. Nothing is stopped before the user agrees.
        public void AskOptimize()
        {
            List<Tip> l = Chosen(); if (l.Count == 0 || optimizing) { Say(optimizing ? "Still working on it." : "Nothing is ticked, so there is nothing to stop."); return; }
            int svc = l.Count(t => t.Svc != null); string names = string.Join(", ", l.Take(8).Select(t => t.Title).ToArray()) + (l.Count > 8 ? " and " + (l.Count - 8) + " more" : "") + "."; long ram = l.Where(t => t.Start == null).Sum(t => t.Ram);
            Confirm("Turn off " + Fmt.Plural(l.Count, "thing") + "?", names + (ram > 0 ? "\nThey hold " + Fmt.Size(ram) + " of RAM now." : "") + (svc > 0 ? "\nServices stay off until you turn them on again on this page. Windows asks for permission once." : "") + (l.Any(t => t.Proc != null) ? "\nSave your work in the programs first." : "") + "\nNothing is deleted.", "Turn off", () => Work(() => app.Optimize(l)), "Cancel");
        }
        void Restore(List<Svc> l) { Work(() => { int n = Services.ChangeAll(l, false, app.ServiceFile).Count; return n == l.Count ? "Turned on again." : n + " of " + l.Count + " could be turned on again."; }); }
        void Work(Func<string> f)
        {
            if (optimizing) return; optimizing = true; Redraw();
            Thread t = new Thread(() => { string say; try { say = f(); } catch (Exception e) { say = e.Message; } app.Wake(); app.Look(() => Ui(Redraw)); Ui(() => { optimizing = false; Say(say); }); }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start();
        }
    }
}
