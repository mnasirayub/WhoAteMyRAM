// The window. One control draws everything; it repaints when there is new data or the user does something, never in between.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WhoAteMyRAM
{
    public sealed class Theme
    {
        public Color Page, Panel, Side, Ink, Ink2, Line, Hover, Blue, Critical, Warning, Cached, Free; public Color[] Kind; public bool Dark;
        static Color C(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }
        public Theme(bool dark)
        {
            Dark = dark;
            Page = C(dark ? 0x18202C : 0xF4F6F9); Panel = C(dark ? 0x1F2937 : 0xFFFFFF); Side = C(dark ? 0x121923 : 0xE6EBF1); Ink = C(dark ? 0xE7ECF3 : 0x17212E); Ink2 = C(dark ? 0xA0ADBD : 0x53606F);
            Line = C(dark ? 0x303C4D : 0xD5DCE5); Hover = C(dark ? 0x263244 : 0xE8EDF4); Blue = C(dark ? 0x4A94DE : 0x2B7FD1); Critical = C(dark ? 0xF0696B : 0xC93033); Warning = C(dark ? 0xF2B23A : 0xA86400);
            Kind = new Color[] { C(dark ? 0x9A5FB3 : 0x8A4FA3), C(0xC47A12), C(0x0F9A7A), C(0x2B7FD1), C(0xD6457F), C(dark ? 0x4D5B6E : 0xAAB5C2), C(dark ? 0x263142 : 0xDFE5EC), C(0x226BB4) }; // the last one is the second blue
        }
        public static bool SystemDark() { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) return k != null && Equals(k.GetValue("AppsUseLightTheme"), 0); }
        public static Color Mix(Color a, Color b, double t) { return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }
    }

    public sealed class Window : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
        public readonly Canvas Canvas; readonly App app;
        public Window(App app, Icon icon)
        {
            this.app = app; Text = "WhoAteMyRAM"; Icon = icon; AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.CenterScreen;
            Canvas = new Canvas(app) { Dock = DockStyle.Fill }; Controls.Add(Canvas); ActiveControl = Canvas;
            Canvas.SetScale(DeviceDpi() / 96f); Rectangle a = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(a.Width, Canvas.S(1320)), Math.Min(a.Height, Canvas.S(880))); MinimumSize = new Size(Canvas.S(620), Canvas.S(570)); Dress();
        }
        float DeviceDpi() { using (Graphics g = Graphics.FromHwnd(Handle)) return g.DpiX; }
        void Dress() { bool dark = Theme.SystemDark(); Canvas.SetTheme(dark); BackColor = Canvas.Look.Page; int v = dark ? 1 : 0; DwmSetWindowAttribute(Handle, 20, ref v, 4); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (app != null) { bool w = WindowState != FormWindowState.Minimized; if (w && !app.Watched) { app.Watched = true; app.Wake(); } app.Watched = w; } }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x1A && Canvas != null && Canvas.Look.Dark != Theme.SystemDark()) Dress(); // a system setting changed
            if (m.Msg == 0x2E0) { Canvas.SetScale((m.WParam.ToInt64() & 0xFFFF) / 96f); int[] r = new int[4]; Marshal.Copy(m.LParam, r, 0, 4); Bounds = Rectangle.FromLTRB(r[0], r[1], r[2], r[3]); } // moved to a screen with another scale
        }
    }

    public sealed partial class Canvas : Control
    {
        public static readonly string[] Tabs = { "Overview", "Programs", "Findings", "Kernel", "Startup", "Storage", "Settings", "Services", "Optimize" }; static readonly int[] Order = { 0, 8, 1, 7, 2, 3, 4, 5, 6 }; // from top to bottom
        static readonly string[] Icons = { "\uE81E", "\uE71D", "\uE7BA", "\uE950", "\uE7E8", "\uEDA2", "\uE713", "\uE9F5", "\uE945" };
        sealed class Hit { public Rectangle R; public Action Click; public string Tip, Key; public bool Row; }
        sealed class Plot { public Rectangle R; public Func<Point, string> Tip; public Func<int, int> Snap; public Func<Point, string> Key; }

        readonly App app; readonly TextBox search; View v; public Theme Look; float scale = 1; int tab; string toast; DateTime toastEnd;
        readonly BufferedGraphicsContext buffers = new BufferedGraphicsContext(); BufferedGraphics back; Size backSize; bool dirty = true; Graphics g; readonly List<Hit> hits = new List<Hit>(); readonly List<Plot> plots = new List<Plot>(); Rectangle clip;
        Point mouse = new Point(-1, -1); Hit under; string hot; int focus = -1; bool keys; int pressedAt = -1; Hit pressed;
        readonly double[] at = new double[2], to = new double[2]; readonly int[] height = new int[2], room = new int[2]; int drag = -1, dragFrom; double dragAt; // [0] page, [1] details
        readonly System.Windows.Forms.Timer glide = new System.Windows.Forms.Timer { Interval = 10 }, sweep = new System.Windows.Forms.Timer { Interval = 40 }; Stopwatch sweepClock = new Stopwatch(); Rectangle ground;
        int sort = 1; readonly HashSet<string> open = new HashSet<string>(); string reveal; bool typeHere;
        Proc shown; Inside inside; Action confirm; string confirmTitle, confirmText, confirmButton; string confirmKeep, confirmMore; Action more; string busy; bool busyStop; List<Change> diary; View diaryOf;

        public Canvas(App app)
        {
            this.app = app; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true); TabStop = true;
            search = new TextBox { BorderStyle = BorderStyle.None, Visible = false, AccessibleName = "Search" }; Controls.Add(search);
            search.TextChanged += (o, e) => { to[0] = at[0] = 0; Redraw(); }; search.KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape) { search.Text = ""; typeHere = false; Focus(); e.SuppressKeyPress = true; Redraw(); } };
            glide.Tick += (o, e) => { bool more = false; for (int i = 0; i < 2; i++) { double d = to[i] - at[i]; if (Math.Abs(d) < .6) at[i] = to[i]; else { at[i] += d * .3; more = true; } } if (!more) glide.Stop(); Redraw(); Update(); };
            sweep.Tick += (o, e) => { if (!app.Scanning) { sweep.Stop(); Redraw(); } else if (tab == 0) Invalidate(ground); };
            Look = new Theme(false); v = app.View;
        }
        protected override void Dispose(bool d) { if (d) { glide.Dispose(); sweep.Dispose(); if (back != null) back.Dispose(); buffers.Dispose(); DropTools(); } base.Dispose(d); }

        // ---- tools: created once per theme and scale
        Font body, small, bold, title, head, glyph, num, tiny; readonly Dictionary<int, SolidBrush> brushes = new Dictionary<int, SolidBrush>(); TextureBrush[] textures; Rectangle searchAt; bool searchOn;
        static string Family(params string[] names) { foreach (string n in names) using (Font f = new Font(n, 12)) if (f.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) return n; return "Segoe UI"; }
        public int S(double x) { return (int)Math.Round(x * scale); }
        public void SetScale(float s) { scale = s; DropTools(); search.Font = new Font(Family("Segoe UI Variable Text"), 14 * s, GraphicsUnit.Pixel); Redraw(); }
        public void SetTheme(bool dark) { Look = new Theme(dark); search.BackColor = Look.Panel; search.ForeColor = Look.Ink; DropTools(); Redraw(); }
        void DropTools()
        {
            foreach (Font f in new Font[] { body, small, bold, title, head, glyph, num, tiny }) if (f != null) f.Dispose();
            body = null; foreach (SolidBrush b in brushes.Values) b.Dispose(); brushes.Clear(); if (textures != null) foreach (TextureBrush t in textures) if (t != null) t.Dispose(); textures = null;
        }
        void Tools()
        {
            if (body != null) return;
            string text = Family("Segoe UI Variable Text"), strong = Family("Segoe UI Variable Text Semibold", "Segoe UI Semibold"), big = Family("Segoe UI Variable Display Semibold", "Segoe UI Variable Display Semib", "Segoe UI Semibold");
            Func<string, double, Font> f = (n, px) => new Font(n, (float)(px * scale), GraphicsUnit.Pixel);
            body = f(text, 14); small = f(text, 12.5); bold = f(strong, 14); title = f(big, 28); num = f(strong, 12); tiny = f(strong, 10); head = f(big, 18); glyph = f(Family("Segoe Fluent Icons", "Segoe MDL2 Assets"), 16);
            textures = new TextureBrush[7]; string[] marks = { "3,1,3,5 1,3,5,3 10,8,10,12 8,10,12,10", "3,3,3,3 9,9,9,9 10,2,10,2 4,10,4,10", "1,3,7,3 8,9,13,9", null, "1,5,4,2 4,2,7,5 7,11,10,8 10,8,13,11", "3,4,3,4 10,11,10,11", null };
            for (int i = 0; i < 7; i++) if (marks[i] != null)
                using (Bitmap b = new Bitmap(S(14), S(14))) using (Graphics q = Graphics.FromImage(b)) using (Pen p = new Pen(Color.FromArgb(Look.Dark ? 80 : 105, 255, 255, 255), 1.3f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    q.SmoothingMode = SmoothingMode.AntiAlias;
                    foreach (string m in marks[i].Split(' ')) { float[] a = m.Split(',').Select(x => float.Parse(x) * scale).ToArray(); q.DrawLine(p, a[0], a[1], a[2] + (a[0] == a[2] && a[1] == a[3] ? .1f : 0), a[3]); }
                    textures[i] = new TextureBrush(b);
                }
        }
        SolidBrush B(Color c) { SolidBrush b; if (!brushes.TryGetValue(c.ToArgb(), out b)) brushes[c.ToArgb()] = b = new SolidBrush(c); return b; }
        void Box(Color c, int x, int y, int w, int h) { if (w > 0 && h > 0) g.FillRectangle(B(c), x, y, w, h); }
        void Round(Color c, Rectangle r, double radius, Color? border = null)
        {
            int d = S(radius * 2); if (r.Width < 2 || r.Height < 2) return; d = Math.Min(d, Math.Min(r.Width, r.Height));
            using (GraphicsPath p = new GraphicsPath())
            {
                r.Width--; r.Height--; p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure();
                g.SmoothingMode = SmoothingMode.AntiAlias; g.FillPath(B(c), p); if (border != null) using (Pen e = new Pen(border.Value)) g.DrawPath(e, p); g.SmoothingMode = SmoothingMode.None;
            }
        }
        const TextFormatFlags Plain = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix, Wrapped = Plain | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;
        bool InView(int y, int h) { return y + h > clip.Top && y < clip.Bottom; }
        void Text(string s, Font f, Color c, int x, int y, int w, int h, bool right = false)
        { if (!string.IsNullOrEmpty(s) && w > 0 && InView(y, h)) TextRenderer.DrawText(g, s, f, new Rectangle(x, y, w, h), c, Plain | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | (right ? TextFormatFlags.Right : TextFormatFlags.Left)); }
        int Wide(string s, Font f) { return string.IsNullOrEmpty(s) ? 0 : TextRenderer.MeasureText(g, s, f, new Size(9999, 99), Plain | TextFormatFlags.SingleLine).Width; }
        int Para(string s, Font f, Color c, int x, int y, int w, double after = 0)
        {
            if (string.IsNullOrEmpty(s)) return y; int h = TextRenderer.MeasureText(g, s, f, new Size(w, 9999), Wrapped).Height;
            if (InView(y, h)) TextRenderer.DrawText(g, s, f, new Rectangle(x, y, w, h), c, Wrapped); return y + h + S(after);
        }
        Hit Add(Rectangle r, Action click, string tip = null, string key = null, bool row = false) { r.Intersect(clip); Hit h = new Hit { R = r, Click = click, Tip = tip, Key = key, Row = row }; if (r.Width > 0 && r.Height > 0) hits.Add(h); return h; }
        bool Over(Rectangle r) { r.Intersect(clip); return drag < 0 && r.Contains(mouse); }
        int Button(string s, int x, int y, Action click, bool main = false, bool danger = false, bool off = false, int w = 0, string tip = null)
        {
            if (w == 0) w = Wide(s, bold) + S(28); Rectangle r = new Rectangle(x, y, w, S(34)); bool o = !off && Over(r);
            if (InView(y, r.Height)) { Round(main ? (o ? Theme.Mix(Look.Ink, Look.Page, .15) : Look.Ink) : o ? Look.Hover : Look.Panel, r, 6, main ? (Color?)null : danger && !off ? Look.Critical : Look.Line);
                TextRenderer.DrawText(g, s, bold, r, off ? Theme.Mix(Look.Ink2, Look.Page, .4) : main ? Look.Page : danger ? Look.Critical : Look.Ink, Plain | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine); }
            Add(r, off ? null : click, tip); return x + w + S(8);
        }

        // ---- what makes it repaint
        public void Fresh() { v = app.View; if (toast != null && DateTime.Now > toastEnd) toast = null; if (pressed == null) Redraw(); }
        void Redraw() { dirty = true; Invalidate(); }
        void Say(string s) { toast = s; toastEnd = DateTime.Now.AddSeconds(5); Redraw(); }
        void Ui(Action a) { try { BeginInvoke(a); } catch (InvalidOperationException) { } }
        public void Go(int t) { tab = t; if (t == 8) app.Look(() => Ui(Redraw)); if (t != 1 && t != 7) typeHere = false; app.WantServices = t == 7; if (t == 7) app.Wake(); at[0] = to[0] = 0; hot = null; focus = -1; Redraw(); }
        public void Scan() { if (app.Scanning) return; app.Scan(e => Ui(() => { sweep.Stop(); Say(e ?? "Scan finished in " + Fmt.Span(app.Result.Seconds) + "."); })); sweepClock = Stopwatch.StartNew(); sweep.Start(); Redraw(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 1 || Height < 1) return;
            if (back == null || backSize != Size) // a screen buffer: text is about 5 times faster on it than on a bitmap
            {
                if (back != null) back.Dispose(); buffers.MaximumBuffer = new Size(Width + 1, Height + 1);
                using (Graphics q = CreateGraphics()) back = buffers.Allocate(q, new Rectangle(Point.Empty, Size)); backSize = Size; dirty = true;
            }
            for (int i = 0; dirty && i < 3; i++) { dirty = false; Render(back.Graphics, Width, Height); Aim(); if (glide.Enabled) { dirty = false; break; } } // again if the layout moved something under the mouse, but once per frame while scrolling
            if (search.Visible != searchOn || searchOn && search.Bounds != searchAt) Ui(() => { if (searchOn) search.Bounds = searchAt; else if (search.Focused) Focus(); search.Visible = searchOn; }); // not while painting
            back.Render(e.Graphics);
            g = e.Graphics; clip = ClientRectangle; Overlay(); g = null;
        }
        /// Draws one complete picture. Later parts cover earlier ones, so nothing needs clipping.
        public void Render(Graphics q, int W, int H)
        {
            g = q; Tools(); hits.Clear(); plots.Clear(); q.PixelOffsetMode = PixelOffsetMode.None; Rectangle all = new Rectangle(0, 0, W, H); clip = all; Box(Look.Page, 0, 0, W, H);
            if (Mini) { searchOn = false; Panel(W); Ring(); AccessibleName = "WhoAteMyRAM"; return; }
            int side = W < S(860) ? S(60) : S(216), pad = S(36), x = side + pad, w = Math.Min(S(1400), W - side - pad * 2);
            searchOn = false;
            if (v == null) Text(app.Error ?? "Reading memory\u2026", body, Look.Ink2, x, S(32), w, S(24));
            else
            {
                int top = Header(x, w, false);
                clip = new Rectangle(side, top, W - side, H - top); room[0] = clip.Height; int y0 = top - (int)at[0];
                int end = tab == 0 ? Overview(x, y0, w) : tab == 1 ? Programs(x, y0, w) : tab == 2 ? Findings(x, y0, w) : tab == 3 ? Kernel(x, y0, w) : tab == 4 ? Startup(x, y0, w) : tab == 5 ? Storage(x, y0, w) : tab == 7 ? ServiceList(x, y0, w) : tab == 8 ? Optimize(x, y0, w) : Settings(x, y0, w);
                height[0] = end - y0 + S(36); Limit(0); Bar(0, W, top, H);
                clip = all; Box(Look.Page, side, 0, W - side, top); Header(x, w, true); if (at[0] > 0) Box(Look.Line, side, top, W - side, 1);
                reveal = null;
            }
            Side(side, H);
            if (shown != null) Details(W, H);
            if (confirm != null) Ask(W, H);
            if (toast != null) { int tw = Math.Min(W - S(40), Wide(toast, body) + S(36)); Rectangle r = new Rectangle((W - tw) / 2, H - S(66), tw, S(42)); Round(Look.Ink, r, 6); Text(toast, body, Look.Page, r.X + S(18), r.Y, tw - S(36), r.Height); }
            Ring(); if (v != null) AccessibleName = Tabs[tab] + ". " + Head() + ". " + Lead();
        }
        /// Shows which button the keyboard is on.
        void Ring() { if (!keys || focus < 0) return; List<Hit> can = hits.Where(h => h.Click != null).ToList(); if (can.Count == 0) return; focus %= can.Count; Rectangle r = can[focus].R; r.Inflate(-1, -1); using (Pen p = new Pen(Look.Blue, 2 * scale)) g.DrawRectangle(p, r); }
        void Limit(int i) { double max = Math.Max(0, height[i] - room[i]); if (to[i] > max) to[i] = max; if (at[i] > max) { at[i] = max; dirty = true; } }
        /// The scroll bar of the page (0) or the details (1).
        void Bar(int i, int right, int top, int bottom)
        {
            if (height[i] <= room[i]) return; int h = Math.Max(S(36), room[i] * room[i] / height[i]), y = top + (int)((room[i] - h) * at[i] / (height[i] - room[i])); Rectangle z = new Rectangle(right - S(14), top, S(14), bottom - top);
            Round(drag == i || z.Contains(mouse) ? Look.Ink2 : Theme.Mix(Look.Line, Look.Ink2, .35), new Rectangle(right - S(10), y, S(6), h), 3); hits.Add(new Hit { R = z, Key = "#bar" + i });
        }

        void Side(int w, int H)
        {
            clip = new Rectangle(0, 0, w, H); Box(Look.Side, 0, 0, w, H); hits.Add(new Hit { R = clip }); bool wide = w > S(100); int m = S(wide ? 20 : 16);
            Mark(m, S(22), S(28)); if (wide) Text("WhoAteMyRAM", head, Look.Ink, m + S(39), S(22), w, S(28));
            int y = S(74);
            for (int n0 = 0; n0 < Order.Length; n0++, y += S(39))
            {
                int i = Order[n0];
                Rectangle r = new Rectangle(S(12), y, w - S(24), S(36)); bool on = i == tab; int t = i;
                if (on || Over(r)) Round(on ? Look.Page : Theme.Mix(Look.Side, Look.Ink, .06), r, 6);
                TextRenderer.DrawText(g, Icons[i], glyph, new Rectangle(r.X, r.Y, S(36), r.Height), on ? Look.Blue : Look.Ink2, Plain | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                if (wide) Text(Tabs[i], on ? bold : body, on ? Look.Ink : Look.Ink2, r.X + S(40), y, S(110), r.Height);
                int count = i == 2 && v != null ? v.Serious : i == 8 ? SafeCount : 0; if (count > 0) Badge(g, count > 99 || !wide ? tiny : num, Count(count), wide ? r.Right - S(8) : r.Right + S(2), wide ? y + r.Height / 2f : y + S(8), S(wide ? 20 : 16), i == 8 ? Look.Kind[3] : Look.Warning, i == 2 && Look.Dark ? Look.Side : Color.White);
                Add(r, () => { if (t != tab) search.Text = ""; Go(t); }, wide ? null : Tabs[i]);
            }
            if (!wide) { Rectangle r = new Rectangle(S(12), H - S(56), S(36), S(36)); Round(Look.Ink, r, 6); TextRenderer.DrawText(g, "\uE721", glyph, r, app.Scanning ? Look.Ink2 : Look.Page, Plain | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); Add(r, Scan, app.Scanning ? "Scanning\u2026" : "Deep scan"); return; }
            y = H - S(178); if (v != null && y > S(74 + 39 * 9)) { y = Meter("RAM", (1 - (double)v.Now.Available / v.Now.Total) * 100, m, y, w - m * 2); y = Meter("CPU", v.Cpu, m, y, w - m * 2); }
            y = H - S(82); Button(app.Scanning ? "Scanning\u2026" : "Deep scan", m, y, Scan, true, false, false, w - m * 2); ScanResult s = app.Result;
            Text(app.Scanning ? "Takes up to 20 seconds" : s != null ? "Last scan " + s.At.ToString("t") : "Drivers, startup and disk", small, Look.Ink2, m, y + S(40), w - m * 2, S(20));
        }
        int Meter(string n, double p, int x, int y, int w)
        { Text(n, body, Look.Ink2, x, y, w, S(20)); Text(Fmt.Pct(p), bold, Look.Ink, x, y, w, S(20), true); Round(Theme.Mix(Look.Side, Look.Ink, .14), new Rectangle(x, y + S(25), w, S(6)), 3); if (p > 1) Round(p > 90 ? Look.Critical : Look.Blue, new Rectangle(x, y + S(25), Math.Max(S(4), (int)(w * p / 100)), S(6)), 3); return y + S(46); }
        /// The logo: a memory chip with a bite taken out of it, as in the icon.
        void Mark(int x, int y, int d)
        {
            float u = d / 64f; Func<double, double, double, double, RectangleF> at = (a, b, c, e) => new RectangleF(x + (float)a * u, y + (float)b * u, (float)c * u, (float)e * u); Color blue = Look.Kind[3];
            Round(blue, new Rectangle(x, y, d, d), 14 * u / scale); g.SmoothingMode = SmoothingMode.AntiAlias; g.FillRectangle(B(Color.White), at(16, 16, 32, 32));
            for (int p = 22; p <= 38; p += 8) { g.FillRectangle(B(Color.White), at(p, 9, 4, 5)); g.FillRectangle(B(Color.White), at(p, 50, 4, 5)); g.FillRectangle(B(Color.White), at(9, p, 5, 4)); g.FillRectangle(B(Color.White), at(50, p, 5, 4)); }
            g.FillEllipse(B(blue), at(38, 5, 20, 20)); g.FillEllipse(B(blue), at(32, 5.5, 12, 12)); g.FillEllipse(B(blue), at(46, 20, 12, 12)); g.SmoothingMode = SmoothingMode.None;
        }

        // ---- tooltip, cross-hair and scan line: drawn over the finished picture, so moving the mouse stays cheap
        void Overlay()
        {
            string tip = null; Plot p = confirm == null ? plots.LastOrDefault(q => q.R.Contains(mouse)) : null;
            if (p != null && drag < 0 && (shown == null || mouse.X < Width - DetailsWidth(Width) || p.R.X > Width - DetailsWidth(Width)))
            {
                tip = p.Tip(mouse); if (tip != null && p.Snap != null) { int x = p.Snap(mouse.X); if (x >= 0) using (Pen q = new Pen(Look.Ink)) g.DrawLine(q, x, p.R.Top, x, p.R.Bottom); }
            }
            else if (under != null) tip = under.Tip;
            if (app.Scanning && tab == 0 && ground.Height > 0)
            {
                Rectangle z = Rectangle.Intersect(ground, new Rectangle(0, S(100), Width, Height)); int y = ground.Top + (int)(sweepClock.ElapsedMilliseconds % 2400 / 2400.0 * ground.Height), h = S(44);
                Rectangle band = new Rectangle(ground.X, y - h, ground.Width, h); if (y > z.Top) using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(band.X, band.Y - 1, band.Width, band.Height + 2), Color.Transparent, Color.FromArgb(60, Look.Ink), 90f)) g.FillRectangle(b, Rectangle.Intersect(band, z));
                if (y > z.Top) Box(Look.Ink, ground.X, y, ground.Width, S(2));
            }
            if (tip == null) return;
            int max = S(320); Size s = TextRenderer.MeasureText(g, tip, small, new Size(max, 9999), Wrapped); int tw = s.Width + S(22), th = s.Height + S(14), tx = Math.Min(mouse.X + S(14), Width - tw - S(8)), ty = mouse.Y + S(18) + th > Height ? mouse.Y - th - S(8) : mouse.Y + S(18);
            Round(Look.Ink, new Rectangle(tx, ty, tw, th), 5); TextRenderer.DrawText(g, tip, small, new Rectangle(tx + S(11), ty + S(7), s.Width + 2, s.Height), Look.Page, Wrapped);
        }

        // ---- mouse and keyboard
        /// Finds what is under the mouse and repaints if something has to light up.
        void Aim()
        {
            Hit h = hits.LastOrDefault(q => q.R.Contains(mouse)); Plot p = confirm == null ? plots.LastOrDefault(q => q.R.Contains(mouse) && q.Key != null) : null; if (shown != null && mouse.X >= Width - DetailsWidth(Width)) p = null;
            string key = p != null ? p.Key(mouse) : h != null && h.Key != null && !h.Key.StartsWith("#") ? h.Key : null;
            if (key != hot || (h == null ? Rectangle.Empty : h.R) != (under == null ? Rectangle.Empty : under.R)) { hot = key; dirty = true; }
            under = h; Cursor c = h != null && h.Click != null ? Cursors.Hand : Cursors.Default; if (Cursor != c) Cursor = c;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Location == mouse) return; mouse = e.Location; if (keys) { keys = false; dirty = true; }
            if (drag >= 0) { int h = Math.Max(S(36), room[drag] * room[drag] / height[drag]); to[drag] = at[drag] = Math.Max(0, Math.Min(height[drag] - room[drag], dragAt + (double)(e.Y - dragFrom) * (height[drag] - room[drag]) / Math.Max(1, room[drag] - h))); Redraw(); return; }
            bool tip = under != null && under.Tip != null || plots.Any(q => q.R.Contains(mouse)) || lastTip; Aim(); lastTip = under != null && under.Tip != null || plots.Any(q => q.R.Contains(mouse)); if (dirty || tip) Invalidate();
        }
        bool lastTip;
        protected override void OnMouseLeave(EventArgs e) { mouse = new Point(-1, -1); Aim(); lastTip = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus(); mouse = e.Location; if (dirty) return; Aim(); if (e.Button != MouseButtons.Left) return;
            if (under != null && under.Key != null && under.Key.StartsWith("#bar")) { drag = under.Key[4] - '0'; dragFrom = e.Y; dragAt = at[drag]; Redraw(); } else pressed = under;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (drag >= 0) { drag = -1; Redraw(); return; }
            Hit p = pressed; pressed = null; if (p != null && p.Click != null && p.R.Contains(e.Location)) p.Click(); else Redraw();
        }
        protected override void OnMouseWheel(MouseEventArgs e) { Scroll(shown != null && e.X >= Width - DetailsWidth(Width) ? 1 : 0, -e.Delta / 120.0 * S(110)); }
        void Scroll(int i, double by) { if (confirm != null) return; to[i] = Math.Max(0, Math.Min(Math.Max(0, height[i] - room[i]), to[i] + by)); if (to[i] != at[i]) glide.Start(); }
        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            int page = shown != null ? 1 : 0; bool typing = search.Focused; if (Mini && k != Keys.Tab && k != (Keys.Shift | Keys.Tab) && k != Keys.Enter && k != Keys.Space) { if (k == Keys.Escape) FindForm().Close(); return true; }
            if (k >= (Keys.Control | Keys.D1) && k <= (Keys.Control | Keys.D9)) Go(Order[(int)(k & Keys.KeyCode) - (int)Keys.D1]);
            else if (k == Keys.F5) Scan();
            else if (k == (Keys.Control | Keys.F)) { typeHere = true; Go(tab == 7 ? 7 : 1); Refresh(); Ui(() => { search.Visible = true; search.Focus(); }); }
            else if (k == Keys.Escape && !typing) { if (confirm != null) confirm = null; else Close(); Redraw(); }
            else if (k == Keys.Tab || k == (Keys.Shift | Keys.Tab)) { if (typing) Focus(); int n = Math.Max(1, hits.Count(h => h.Click != null)); keys = true; focus = ((focus < 0 && k != Keys.Tab ? 0 : focus) + (k == Keys.Tab ? 1 : -1) + n) % n; Redraw(); }
            else if (typing) return base.ProcessCmdKey(ref m, k);
            else if ((k == Keys.Enter || k == Keys.Space) && keys && focus >= 0) { List<Hit> can = hits.Where(h => h.Click != null).ToList(); if (focus < can.Count) can[focus].Click(); }
            else if (k == Keys.Down) Scroll(page, S(60)); else if (k == Keys.Up) Scroll(page, -S(60)); else if (k == Keys.PageDown) Scroll(page, room[page] * .9); else if (k == Keys.PageUp) Scroll(page, -room[page] * .9); else if (k == Keys.Home) Scroll(page, -1e9); else if (k == Keys.End) Scroll(page, 1e9);
            else return base.ProcessCmdKey(ref m, k);
            return true;
        }
        void Close() { shown = null; inside = null; at[1] = to[1] = 0; }
    }
}
