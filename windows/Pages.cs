// What each page shows. Every method draws from `y` downwards and returns where it ended.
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

namespace WhoAteMyRAM
{
    public sealed partial class Canvas
    {
        const string InRam = "Physical memory that only this program is using right now. This is what fills your RAM.";
        const string Reserved = "Everything the program has asked Windows for, wherever it is: in RAM, compressed, in the page file, or not used yet. It is usually more than what is in RAM.";
        static readonly string[] Severity = { "Critical", "Warning", "Note" };
        static string VerdictText(Verdict x) { return x == Verdict.Likely ? "Leaking" : x == Verdict.Suspected ? "Possible leak" : x == Verdict.Watching ? "Growing, watching it" : x == Verdict.Stable ? "Steady" : "Collecting evidence"; }

        string Head()
        {
            ScanResult r = app.Result; Sample s = v.Now;
            switch (tab)
            {
                case 0: { Group e = Answer.Eater(v.Groups, s.Total); return e == null ? (s.Available < s.Total * .15 ? "Many programs share your RAM" : "Nobody is eating your RAM") : e.Label + " ate " + Fmt.Size(e.PrivWs) + " of your RAM"; }
                case 1: return Fmt.Plural(s.Procs.Count, "process").Replace("processs", "processes") + ", grouped by who they belong to";
                case 2: return v.Findings.Count == 0 ? "Nothing suspicious so far" : v.Findings.Count == 1 ? "One finding" : v.Findings.Count + " findings, most serious first";
                case 3: return "The kernel and drivers hold " + Fmt.Size(s.Nonpaged + s.Paged);
                case 4: return r == null ? "What starts with your computer" : Fmt.Plural(r.Startup.Count(i => i.Is.Enabled), "program") + " start with your computer";
                case 5: return r == null ? "Where disk space piles up" : "The usual places hold " + Fmt.Size(r.Places.Sum(p => p.Bytes));
                case 7: { List<Svc> l = app.Services; return l == null ? "Reading services\u2026" : l.Count(i => i.Running) + " of " + l.Count + " services are running"; }
                case 8: { Advice a = app.Advice; int n = SafeCount; return a == null ? "Looking for unused things\u2026" : n > 0 ? Fmt.Plural(n, "thing") + " can be stopped safely" : a.Tips.Count > 0 ? "Nothing useless is running" : "Nothing to stop"; }
                case 9: { List<Upgrade> l = v.Changes.Where(c => c.Heavier).ToList(), sure = l.Where(c => c.Sure).ToList(); return sure.Count == 1 ? sure[0].Label + " got heavier with an update" : sure.Count > 1 ? sure.Count + " programs got heavier with an update" : l.Count == 1 ? l[0].Label + " may have got heavier with an update" : l.Count > 1 ? l.Count + " programs may have got heavier with an update" : v.Changes.Any(c => c.Effect != Effect.Learning) ? "No update made a program heavier" : "Watching for updates"; }
                default: return "Settings";
            }
        }
        string Lead()
        {
            const string need = "Press Deep scan. It takes up to 20 seconds, only reads, and changes nothing."; ScanResult r = app.Result;
            switch (tab)
            {
                case 0: return Fmt.Size(v.Now.Total - v.Now.Available) + " of " + Fmt.Size(v.Now.Total) + " is taken, " + Fmt.Size(v.Now.Available) + " is ready for use.";
                case 2: return "WhoAteMyRAM calls something a leak only when its lowest point keeps rising for at least 5 minutes.";
                case 3: return "No program list shows this memory.";
                case 4: return r == null ? need : "They hold " + Fmt.Size(r.Startup.Where(i => i.Is.Enabled).Sum(i => i.PrivWs)) + " of RAM now. Turning one off neither closes nor removes it.";
                case 5: return r == null ? need : "WhoAteMyRAM only measures and never deletes. \u201CAt least\u201D means some folders could not be read, or time ran out.";
                case 7: return "Point at a service to see what it does. Windows asks for your permission before each change.";
                case 8: return "You decide what is turned off. Nothing is deleted, and you can undo it here.";
                case 9: return "Update Watch compares what each program holds before and after an update. The record stays on this computer.";
                default: return "";
            }
        }
        int Header(int x, int w, bool draw)
        {
            int y = 0; string lead = Lead();
            if (app.Error != null) { if (draw) { Box(Color.FromArgb(184, 40, 43), x - S(36), 0, 9999, S(36)); Text(app.Error, body, Color.White, x, 0, w, S(36)); } y = S(36); }
            y += S(24); bool share = tab == 0 && w > S(640), tidy = tab == 8; if (draw) { Text(Head(), title, Look.Ink, x - S(1), y, share || tidy ? Math.Min(w, tidy ? S(980) : w) - S(150) : w, S(40)); if (tidy) { int n = Chosen().Count, bw = S(126); Button(optimizing ? "Working\u2026" : n > 0 ? "Optimize (" + n + ")" : "Optimize", x + Math.Min(w, S(980)) - bw, y + S(4), AskOptimize, true, false, optimizing || n == 0, bw, n == 0 ? "Tick something first." : "Shows what will be stopped and asks you first."); } if (share) Button("Share picture", x + w - S(126), y + S(4), Share, false, false, false, S(126), "Copies a picture of the answer. Project and folder names are left out."); } y += S(42);
            if (lead != "") { if (draw) Text(lead, body, Look.Ink2, x, y, w, S(22)); y += S(24); }
            if (tab == 1 || tab == 7)
            {
                y += S(12); Rectangle r = new Rectangle(x, y, Math.Min(w, S(380)), S(38));
                if (draw)
                {
                    Round(Look.Panel, r, 6, search.Focused ? Look.Blue : Look.Line); Icons.Draw(g, "Search", new Rectangle(r.X + S(10), y, S(20), S(38)), S(18), Look.Ink2); searchAt = new Rectangle(r.X + S(38), y + (S(38) - search.PreferredHeight) / 2, r.Width - S(50), search.PreferredHeight);
                    searchOn = (typeHere || search.Text != "") && confirm == null && (shown == null || r.Right < g.VisibleClipBounds.Width - DetailsWidth((int)g.VisibleClipBounds.Width)); if (!searchOn) Text(search.Text != "" ? search.Text : tab == 7 ? "Find a service, company or PID" : "Find a program, folder, command or PID", body, Look.Ink2, r.X + S(38), y, r.Width - S(50), S(38));
                    Add(r, () => { typeHere = true; Redraw(); Update(); Ui(() => search.Focus()); });
                }
                y += S(48);
                if (tab == 7) { if (draw) { int[] c = SvcColumns(x, w); Text("Service", body, Look.Ink2, x + S(8), y, S(200), S(30)); if (c[0] > 0) Text("Made by", body, Look.Ink2, c[0], y, S(200), S(30)); if (c[1] > 0) Text("Starts", body, Look.Ink2, c[1], y, S(110), S(30)); Text("In RAM", body, Look.Ink2, c[2], y, S(80), S(30), true); Box(Look.Line, x, y + S(31), w, 1); } }
                else if (draw) { foreach (Col c in Columns(x, w)) { int id = c.Id; Rectangle h = new Rectangle(c.X, y, c.W, S(30)); bool on = sort == id; Text((c.Right && on ? "\u2193 " : "") + c.Title, on ? bold : body, on || id < 8 && Over(h) ? Look.Ink : Look.Ink2, c.X, y, c.W, S(30), c.Right); Add(h, id < 8 ? () => { sort = id; Redraw(); } : (Action)null, c.Tip); } Box(Look.Line, x, y + S(31), w, 1); }
                y += S(32);
            }
            else y += S(18);
            return y;
        }

        // ---- overview
        int Overview(int x, int y, int w)
        {
            y = Ground(x, y, w) + S(8); Sample s = v.Now; long hidden = s.Installed - s.Total;
            y = Para("Everything below the Taken line is in use. The file cache and empty RAM above it are ready for any program." + (hidden > 50 * Fmt.MB ? " Another " + Fmt.Size(hidden) + " is reserved by hardware." : "") + (s.GpuShared > 200 * Fmt.MB ? " Programs have lent " + Fmt.Size(s.GpuShared) + " to the graphics chip." : ""), small, Look.Ink2, x, y, Math.Min(w, S(820)), 30);
            bool two = w > S(860); int lw = two ? (w - S(48)) * 3 / 5 : w, rx = two ? x + lw + S(48) : x, rw = two ? w - lw - S(48) : w;
            int left = Largest(x, y, lw), ry = two ? y : left + S(32); return Math.Max(left, Aside(rx, ry, rw));
        }
        int Largest(int x, int y, int w)
        {
            Text("Largest programs", head, Look.Ink, x, y, w, S(26)); y += S(34); int a = x + w - S(230), b = x + w - S(150), c = x + w - S(60);
            Text("In RAM", body, Look.Ink2, a - S(10), y, S(80), S(24), true); Add(new Rectangle(a, y, S(74), S(24)), null, InRam); Text("Reserved", body, Look.Ink2, b, y, S(85), S(24), true); Add(new Rectangle(b, y, S(85), S(24)), null, Reserved); Text("CPU", body, Look.Ink2, c, y, S(56), S(24), true); y += S(28); Box(Look.Line, x, y, w, 1);
            double max = Math.Max(1, v.Groups[0].PrivWs);
            foreach (Group q in v.Groups.Take(12))
            {
                Group i = q; Rectangle r = new Rectangle(x, y + 1, w, S(46)); if (Over(r) || hot == i.Key) Box(Look.Hover, r.X, r.Y, r.Width, r.Height - 1);
                int lw = Math.Min(Wide(i.Label, bold), w - S(330)); Text(i.Label, bold, Look.Ink, x + S(8), y + S(6), lw + 2, S(22)); if (i.Procs.Count > 1) Text(i.Procs.Count + " processes", body, Look.Ink2, x + S(16) + lw, y + S(6), S(100), S(22));
                Round(Look.Blue, new Rectangle(x + S(8), y + S(33), Math.Max(S(3), (int)((w - S(260)) * (i.PrivWs / max))), S(5)), 2);
                Text(Fmt.Size(i.PrivWs), body, Look.Ink, a - S(10), y + S(6), S(80), S(22), true); Text(Fmt.Size(i.Private), body, Look.Ink2, b, y + S(6), S(85), S(22), true); Text(Fmt.Pct(i.Cpu), body, Look.Ink, c, y + S(6), S(56), S(22), true);
                Add(r, () => Reveal(i.Key), null, i.Key); y += S(46); Box(Look.Line, x, y, w, 1);
            }
            return y;
        }
        int Aside(int x, int y, int w)
        {
            Text(v.Serious > 0 ? "Needs your attention" : "Findings", head, Look.Ink, x, y, w, S(26)); y += S(36);
            if (v.Findings.Count == 0) y = Para("Nothing suspicious so far. Leaks need at least 5 minutes of watching.", body, Look.Ink2, x, y, w, 12);
            foreach (Finding f in v.Findings.Take(4)) { int y0 = y; Level(f.Severity, x, y); y = Para(f.Title, body, Look.Ink, x, y + S(23), w); y = Para(f.Evidence[0], small, Look.Ink2, x, y, w, 14); Add(new Rectangle(x, y0, w, y - y0 - S(8)), () => Go(2)); }
            if (v.Findings.Count > 4) { Button("Show all " + v.Findings.Count + " findings", x, y, () => Go(2)); y += S(44); }
            if (diaryOf != v) { diaryOf = v; diary = Change.Find(v.Ground, v.Now.Total); }
            y += S(12); Text("What changed", head, Look.Ink, x, y, w, S(26)); y += S(34);
            if (diary.Count == 0) y = Para("No program took or gave back a lot of memory since " + (v.Ground.Length > 0 ? When(v.Ground[0].T) : "the start") + ".", body, Look.Ink2, x, y, w, 12);
            foreach (Change it in diary.Take(5))
            {
                Change c = it; string n; if (!v.Labels.TryGetValue(c.Key, out n)) n = c.Key; Rectangle r = new Rectangle(x - S(8), y, w + S(16), S(44)); if (Over(r)) Box(Look.Hover, r.X, r.Y, r.Width, r.Height); Color k = c.Bytes > 0 ? Look.Warning : Look.Ink2;
                Text((c.Bytes > 0 ? "+" : "\u2212") + Fmt.Size(Math.Abs(c.Bytes)), bold, k, x, y + S(3), S(82), S(20)); Text(n, body, Look.Ink, x + S(88), y + S(3), w - S(88), S(20)); string a = When(c.From), b = When(c.To); Text((c.Bytes > 0 ? "Took it" : "Gave it back") + (a == b ? " at " + a : " from " + a + " to " + b), small, Look.Ink2, x + S(88), y + S(22), w - S(88), S(18));
                Add(r, v.Group(c.Key) == null ? (Action)null : () => Reveal(c.Key)); y += S(46);
            }
            y += S(16); y = Line("CPU", Fmt.Pct(v.Cpu), v.CpuLine, 10000, n => Fmt.Pct(n / 100), x, y, w) + S(12); int n0 = v.Cores.Length;
            for (int i = 0; i < n0; i++) { int cx = x + w * i / n0, cw = w * (i + 1) / n0 - w * i / n0 - S(3), h = S(38), on = (int)(h * v.Cores[i] / 100); Box(Look.Line, cx, y, cw, h); Box(Look.Blue, cx, y + h - on, cw, on); Add(new Rectangle(cx, y, cw + S(3), h), null, "Core " + (i + 1) + ": " + Fmt.Pct(v.Cores[i])); }
            y += S(66); y = Line("Memory promised to programs", Fmt.Size(v.Now.CommitUsed) + " of " + Fmt.Size(v.Now.CommitLimit), v.CommitLine, v.Now.CommitLimit, n => Fmt.Size(n), x, y, w);
            return Para("RAM plus page file. When this is full, programs crash.", small, Look.Ink2, x, y + S(6), w);
        }
        void Level(int sev, int x, int y)
        {
            Color c = sev == 0 ? Look.Critical : sev == 1 ? Look.Warning : Look.Ink2; int d = S(10), cy = y + S(6); g.SmoothingMode = SmoothingMode.AntiAlias;
            if (InView(y, S(22))) { if (sev == 0) g.FillRectangle(B(c), x, cy, d, d); else if (sev == 1) g.FillPolygon(B(c), new Point[] { new Point(x + d / 2, cy - 1), new Point(x + d + 1, cy + d), new Point(x - 1, cy + d) }); else g.FillEllipse(B(c), x + 1, cy + 1, d - 2, d - 2); }
            g.SmoothingMode = SmoothingMode.None; Text(Severity[sev], bold, Look.Ink, x + S(18), y, S(90), S(22));
        }
        static string Ago(int s) { return Fmt.Span(s) + " ago"; }
        /// A line chart with its own cross-hair. Returns where it ends.
        int Line(string name, string now, Series s, double max, Func<double, string> fmt, int x, int y, int w)
        {
            Text(name, bold, Look.Ink, x, y, w, S(26)); Text(now, head, Look.Ink, x, y, w, S(26), true); y += S(34); int h = S(92);
            if (s == null || s.N < 2) { Text("The line appears after a few seconds.", small, Look.Ink2, x, y, w, S(22)); return y + S(30); }
            if (max <= 0) { max = 1; for (int i = 0; i < s.N; i++) max = Math.Max(max, s.V[i] * 1.1); }
            int t0 = s.T[0], t1 = s.T[s.N - 1]; Func<int, float> X = i => x + (float)(s.T[i] - t0) / Math.Max(1, t1 - t0) * w;
            if (InView(y, h))
            {
                PointF[] p = new PointF[s.N + 2]; for (int i = 0; i < s.N; i++) p[i] = new PointF(X(i), y + h - (float)(Math.Min(1, s.V[i] / max) * h)); p[s.N] = new PointF(x + w, y + h); p[s.N + 1] = new PointF(x, y + h);
                g.SmoothingMode = SmoothingMode.AntiAlias; g.FillPolygon(B(Color.FromArgb(34, Look.Blue)), p); Array.Resize(ref p, s.N); using (Pen q = new Pen(Look.Blue, 2 * scale) { LineJoin = LineJoin.Round }) g.DrawLines(q, p); g.SmoothingMode = SmoothingMode.None;
                Func<int, int> near = mx => { int m = 0; for (int i = 1; i < s.N; i++) if (Math.Abs(X(i) - mx) < Math.Abs(X(m) - mx)) m = i; return m; };
                Rectangle r = new Rectangle(x, y, w, h); r.Intersect(clip); plots.Add(new Plot { R = r, Snap = mx => (int)X(near(mx)), Tip = m => { int i = near(m.X); return fmt(s.V[i]) + " at " + Clock(s.T[i]); } });
            }
            y += h; Box(Look.Line, x, y, w, 1); Text(Ago(t1 - t0), small, Look.Ink2, x, y + S(3), w, S(18)); Text("Now", small, Look.Ink2, x, y + S(3), w, S(18), true); return y + S(24);
        }
        static string When(int t) { DateTime d = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime(); return d.Date == DateTime.Today ? d.ToString("t") : d.ToString("MMM d, t"); }
        static string Clock(int t) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime().ToString("T"); }
        void Reveal(string key) { if (v.Group(key) == null) return; open.Add(key); search.Text = ""; Go(1); reveal = key; }

        /// The section through memory: layers over time on the left, the present as a core sample on the right.
        int Ground(int x, int y, int w)
        {
            Moment[] pts = v.Ground; if (pts.Length == 0) return y; if (pts.Length == 1) pts = new Moment[] { new Moment { T = pts[0].T - 2, Kinds = pts[0].Kinds, Keys = pts[0].Keys, Bytes = pts[0].Bytes }, pts[0] };
            long total = v.Now.Total; int H = Math.Max(S(380), Math.Min(S(540), room[0] - S(110))), n = pts.Length, last = n - 1, names = S(w > S(760) ? 256 : 190), lead = S(34), core = S(w > S(760) ? 96 : 50);
            int left = x + S(46), nx = x + w - names, right = nx - lead, cx = right - core, end = cx - S(14), t0 = pts[0].T, t1 = pts[last].T;
            List<Layer> ls = Layer.Build(pts, total, 7); Func<int, float> X = i => left + (float)(pts[i].T - t0) / Math.Max(1, t1 - t0) * (end - left); Func<double, float> Y = b => y + H - (float)(b / total * H);
            Func<Layer, string> label = l => { string s; return l.Key == "rest" ? "Smaller programs" : l.Kind != Kinds.Apps ? Kinds.Label[l.Kind] : v.Labels.TryGetValue(l.Key, out s) ? s : l.Key; };
            ground = Rectangle.Intersect(new Rectangle(left, y, right - left, H), new Rectangle(0, 0, 99999, 99999)); bool pick = ls.Any(l => l.Key == hot); int shade = 0;
            long step = total > 48 * Fmt.GB ? 16 : total > 24 * Fmt.GB ? 8 : total > 6 * Fmt.GB ? 4 : 1; for (long b = 0; b * Fmt.GB <= total; b += step) Text(b == 0 ? "0" : b + " GB", small, Look.Ink2, x, Math.Max(y, (int)Y(b * Fmt.GB) - (b == 0 ? S(16) : S(9))), S(39), S(18), true);
            if (InView(y, H))
            {
                using (Pen edge = new Pen(Look.Page, 1.5f * scale) { LineJoin = LineJoin.Bevel }) // only the line on top of each layer is smoothed: smooth areas take 5 times as long and look the same
                    foreach (Layer l in ls)
                    {
                        Color c = l.Kind == Kinds.Apps && shade++ % 2 == 1 ? Look.Kind[7] : Look.Kind[l.Kind]; if (pick && l.Key != hot) c = Theme.Mix(c, Look.Page, .76);
                        PointF[] p = new PointF[n * 2]; for (int i = 0; i < n; i++) { p[i] = new PointF(X(i), Y(l.Hi[i])); p[n * 2 - 1 - i] = new PointF(X(i), Y(l.Lo[i])); }
                        g.FillPolygon(B(c), p); if (textures[l.Kind] != null) g.FillPolygon(textures[l.Kind], p); Array.Resize(ref p, n); g.SmoothingMode = SmoothingMode.AntiAlias; g.DrawLines(edge, p); g.SmoothingMode = SmoothingMode.None;
                        float a = Y(l.Hi[last]), h = Y(l.Lo[last]) - a; if (h <= 0) continue; g.FillRectangle(B(c), cx, a, core, h); if (textures[l.Kind] != null) g.FillRectangle(textures[l.Kind], cx, a, core, h); g.DrawLine(edge, cx, a, cx + core, a);
                    }
                using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(cx - 1, y, core + 2, H), Color.Black, Color.Black, 0f)) { ColorBlend m = new ColorBlend(); Color k = Color.FromArgb(11, 18, 32); m.Positions = new float[] { 0, .3f, .62f, 1 }; m.Colors = new Color[] { Color.FromArgb(77, k), Color.FromArgb(0, k), Color.FromArgb(0, k), Color.FromArgb(87, k) }; b.InterpolationColors = m; g.FillRectangle(b, cx, y, core, H); }
                g.SmoothingMode = SmoothingMode.AntiAlias; Layer top = ls.LastOrDefault(l => l.Kind < Kinds.Cached);
                if (top != null) { PointF[] p = Enumerable.Range(0, n).Select(i => new PointF(X(i), Y(top.Hi[i]))).ToArray(); using (Pen q = new Pen(Look.Ink, 2 * scale) { LineJoin = LineJoin.Round }) g.DrawLines(q, p); int ty = Math.Max(y + S(2), (int)p[0].Y - S(25)); Round(Look.Ink, new Rectangle(left, ty, Wide("Taken", bold) + S(18), S(25)), 4); Text("Taken", bold, Look.Page, left + S(9), ty, S(90), S(25)); }
                g.SmoothingMode = SmoothingMode.None;
            }
            Func<Point, int> near = m => { if (m.X >= end) return last; int k = 0; for (int i = 1; i < n; i++) if (Math.Abs(X(i) - m.X) < Math.Abs(X(k) - m.X)) k = i; return k; };
            Func<Point, Layer> find = m => { if (m.X > end && m.X < cx) return null; int i = near(m); double b = (double)(y + H - m.Y) / H * total; return ls.FirstOrDefault(l => b >= l.Lo[i] && b < l.Hi[i]); };
            Rectangle area = new Rectangle(left, y, right - left, H); area.Intersect(clip);
            plots.Add(new Plot { R = area, Snap = mx => mx < end ? (int)X(near(new Point(mx, 0))) : -1, Key = m => { Layer l = find(m); return l == null ? null : l.Key; }, Tip = m => { Layer l = find(m); if (l == null) return null; int i = near(m); return label(l) + ": " + Fmt.Size(l.Size(i)) + (i == last ? "" : " at " + Clock(pts[i].T)) + (l.Kind == Kinds.Apps ? "" : "\n" + Kinds.Explain[l.Kind]); } });
            Action<string> visit = key => { if (key == "rest") Go(1); else if (key == "kind:0") Go(3); else if (key != null) Reveal(key); }; hits.Add(new Hit { R = area, Click = () => visit(hot) });
            Text(Ago(t1 - t0), small, Look.Ink2, left, y + H + S(4), S(200), S(18)); int nw = Wide("Now", small); Text("Now", small, Look.Ink2, cx + (core - nw) / 2, y + H + S(4), nw + 2, S(18));

            List<Layer> list = ls.Where(l => l.Size(last) > 0).Reverse().ToList(); double[] mid = list.Select(l => (double)Y((l.Lo[last] + l.Hi[last]) / 2)).ToArray(), at = Layer.Spread((double[])mid.Clone(), S(25), y, y + H);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < list.Count; i++)
            {
                Layer l = list[i]; int ry = (int)at[i] - S(12); Rectangle r = new Rectangle(nx, ry, names, S(24)); bool on = hot == l.Key; if (!InView(ry, S(24))) continue; string size = Fmt.Size(l.Size(last)); int sw = Wide(size, bold); Group q = v.Group(l.Key);
                using (Pen p = new Pen(Theme.Mix(Look.Page, Look.Ink2, .6))) g.DrawLines(p, new PointF[] { new PointF(right + S(3), (float)mid[i]), new PointF(right + S(9), (float)mid[i]), new PointF(nx - S(9), (float)at[i]), new PointF(nx - S(4), (float)at[i]) });
                if (on) Round(Look.Hover, r, 4); Color ink = pick && !on ? Theme.Mix(Look.Ink, Look.Page, .45) : Look.Ink; bool bad = q != null && q.Verdict >= Verdict.Suspected;
                Text((bad ? "\u25B2 " : "") + label(l), body, bad ? Look.Warning : ink, nx + S(5), ry, names - sw - S(20), S(24)); Text(size, bold, ink, nx, ry, names - S(5), S(24), true); string key = l.Key; Add(r, () => visit(key), l.Kind == Kinds.Apps ? null : Kinds.Explain[l.Kind], l.Key);
            }
            g.SmoothingMode = SmoothingMode.None; return y + H + S(26);
        }

        // ---- programs
        sealed class Col { public int Id, X, W; public string Title, Tip; public bool Right; }
        List<Col> Columns(int x, int w)
        {
            List<Col> all = new List<Col>(); int[] width = { 0, 84, 92, 66, 86, 82, 78, 104, 100, 146 }, drop = { 7, 6, 4, 5, 8 }; string[] names = { "Program", "In RAM", "Reserved", "CPU", "Disk", "Handles", "Threads", "Graphics RAM", "Trend", "Verdict" };
            string[] tips = { null, InRam, Reserved, "Share of the whole processor, all cores together.", "Read and written per second, including network and pipes.", "Open files, keys, events and other objects. A number that only grows is a leak.", "Threads the program has started.", "RAM lent to the graphics chip.", "Reserved memory of the largest process, as long as WhoAteMyRAM has watched it.", "Whether its memory, handles or threads keep growing." };
            HashSet<int> off = new HashSet<int>(); int sum = width.Sum(); foreach (int d in drop) if (S(sum) + S(210) > w) { off.Add(d); sum -= width[d]; }
            int cx = x + w - S(sum); all.Add(new Col { Id = 0, X = x + S(8), W = w - S(sum) - S(16), Title = names[0] });
            for (int i = 1; i < 10; i++) if (!off.Contains(i)) { bool r = i < 8; all.Add(new Col { Id = i, X = r ? cx : cx + S(18), W = S(width[i]) - (r ? S(8) : S(18)), Title = names[i], Tip = tips[i], Right = r }); cx += S(width[i]); }
            return all;
        }
        void Cells(List<Col> cols, int y, int h, Color ink, long ws, long priv, double cpu, double io, int handles, int threads, long gpu, Proc trend, Verdict verdict)
        {
            foreach (Col c in cols)
            {
                if (c.Id == 0) continue; int cy = y + S(4), ch = S(32); if (c.Id == 8) { if (trend != null) Spark(trend.Track, c.X, cy + S(6), S(74), S(20)); continue; }
                if (c.Id == 9) { if (verdict >= Verdict.Watching) Text((verdict >= Verdict.Suspected ? "\u25B2 " : "") + VerdictText(verdict), verdict >= Verdict.Suspected ? bold : body, verdict == Verdict.Likely ? Look.Critical : verdict == Verdict.Suspected ? Look.Warning : Look.Ink2, c.X, cy, c.W, ch); continue; }
                string t = c.Id == 1 ? Fmt.Size(ws) : c.Id == 2 ? Fmt.Size(priv) : c.Id == 3 ? Fmt.Pct(cpu) : c.Id == 4 ? (io > 1024 ? Fmt.Size(io) + "/s" : "") : c.Id == 5 ? Fmt.Num(handles) : c.Id == 6 ? Fmt.Num(threads) : gpu > Fmt.MB ? Fmt.Size(gpu) : "";
                Text(t, body, c.Id == sort ? Look.Ink : ink, c.X, cy, c.W, ch, true);
            }
        }
        void Spark(Track t, int x, int y, int w, int h)
        {
            int n = t.N; if (n < 2 || !InView(y, h)) return; long lo = long.MaxValue, hi = 0; for (int i = 0; i < n; i++) { lo = Math.Min(lo, t.Priv[i]); hi = Math.Max(hi, t.Priv[i]); }
            bool flat = hi - lo < lo * .02; int m = Math.Min(n, 24); PointF[] p = new PointF[m]; for (int i = 0; i < m; i++) { int k = i * (n - 1) / (m - 1); p[i] = new PointF(x + (float)w * i / (m - 1), flat ? y + h / 2 : y + h - 1 - (float)(t.Priv[k] - lo) / Math.Max(1, hi - lo) * (h - 2)); }
            g.SmoothingMode = SmoothingMode.AntiAlias; using (Pen q = new Pen(Look.Ink2, 1.5f * scale)) g.DrawLines(q, p); g.SmoothingMode = SmoothingMode.None;
        }
        int Programs(int x, int y, int w)
        {
            int y0 = y; List<Col> cols = Columns(x, w); string q = search.Text.Trim(); Func<string, bool> has = s => s != null && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0; Func<Proc, bool> hit = p => p.Matches(q);
            IEnumerable<Group> list = v.Groups; if (q != "") list = list.Where(i => has(i.Label) || has(i.Dir) || i.Procs.Any(hit));
            if (sort == 0) list = list.OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase); else if (sort != 1) list = list.OrderByDescending(i => sort == 2 ? i.Private : sort == 3 ? i.Cpu : sort == 4 ? i.Io : sort == 5 ? i.Handles : sort == 6 ? i.Threads : (double)i.Gpu);
            foreach (Group it in list)
            {
                Group i = it; bool many = i.Procs.Count > 1, isOpen = many && (open.Contains(i.Key) || q != "" && !has(i.Label) && i.Procs.Any(hit)); int h = S(string.IsNullOrEmpty(i.Dir) ? 40 : 54);
                if (i.Key == reveal) { at[0] = to[0] = Math.Max(0, y - y0 - S(90)); dirty = true; }
                if (InView(y, h))
                {
                    Rectangle r = new Rectangle(x, y, w, h); if (Over(r)) Box(Look.Hover, x, y, w, h); int c0 = cols[0].X, cw = cols[0].W, lw = Math.Min(Wide(i.Label, bold), cw - S(70));
                    if (many) Icons.Draw(g, isOpen ? "Down" : "Right", new Rectangle(c0, y + S(4), S(18), S(32)), S(16), Look.Ink2); Text(i.Label, bold, Look.Ink, c0 + S(24), y + S(4), lw + 2, S(32)); if (many) Text(i.Procs.Count.ToString(), body, Look.Ink2, c0 + S(32) + lw, y + S(4), S(40), S(32));
                    if (!string.IsNullOrEmpty(i.Dir)) Text(i.Dir, small, Look.Ink2, c0 + S(24), y + S(29), cw - S(24), S(18));
                    Cells(cols, y, h, Look.Ink2, i.PrivWs, i.Private, i.Cpu, i.Io, i.Handles, i.Threads, i.Gpu, i.Procs[0], i.Verdict); Add(r, () => { if (!many) Inspect(i.Procs[0]); else { if (!open.Remove(i.Key)) open.Add(i.Key); Redraw(); } }); Box(Look.Line, x, y + h - 1, w, 1);
                }
                y += h; if (!isOpen) continue;
                foreach (Proc pr in i.Procs)
                {
                    Proc p = pr; h = S(34); if (InView(y, h)) { Rectangle r = new Rectangle(x, y, w, h); if (Over(r) || shown == p) Box(Look.Hover, x, y, w, h); int c0 = cols[0].X + S(24), nw = Wide(p.Name + " " + p.Pid, body); Text(p.Name + " " + p.Pid, body, Look.Ink, c0, y + S(1), cols[0].W - S(24), S(32)); if (p.Task != "") Text(p.Task, small, Look.Ink2, c0 + nw + S(10), y + S(1), cols[0].W - S(34) - nw, S(32)); Cells(cols, y - S(3), h, Look.Ink2, p.PrivWs, p.Private, p.Cpu, p.Io, p.Handles, p.Threads, p.Gpu, null, p.Verdict); Add(r, () => Inspect(p)); }
                    y += h;
                }
                Box(Look.Line, x, y, w, 1);
            }
            if (y == y0) Text("No program matches \u201C" + q + "\u201D.", body, Look.Ink2, x, y + S(16), w, S(24)); return y;
        }

        // ---- services
        int[] SvcColumns(int x, int w) { int end = x + w - S(104) - S(80); return new int[] { w > S(860) ? end - S(350) : 0, w > S(560) ? end - S(120) : 0, end }; } // made by, starts, in RAM
        int ServiceList(int x, int y, int w)
        {
            List<Svc> all = app.Services; if (all == null) return y; string q = search.Text.Trim(); int y0 = y;
            Dictionary<uint, long> ram = new Dictionary<uint, long>(); foreach (Proc p in v.Now.Procs) ram[p.Pid] = p.PrivWs; Dictionary<uint, int> share = all.Where(i => i.Pid != 0).GroupBy(i => i.Pid).ToDictionary(i => i.Key, i => i.Count());
            Func<Svc, long> size = i => { long n; return i.Pid != 0 && ram.TryGetValue(i.Pid, out n) ? n : 0; }; List<Svc> some = all.Where(i => q == "" || i.Matches(q)).ToList();
            foreach (Svc i in some.Where(i => !i.Stopped).OrderByDescending(size).ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase)) y = ServiceRow(i, size(i), i.Pid == 0 ? 0 : share[i.Pid] - 1, x, y, w);
            List<Svc> off = some.Where(i => i.Stopped).OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (off.Count > 0) { y += S(26); Text("Not running", head, Look.Ink, x, y, w, S(26)); y += S(34); Box(Look.Line, x, y, w, 1); foreach (Svc i in off) y = ServiceRow(i, 0, 0, x, y, w); }
            if (y == y0) Text("No service matches \u201C" + q + "\u201D.", body, Look.Ink2, x, y + S(16), w, S(24)); return y;
        }
        int ServiceRow(Svc it, long bytes, int sharing, int x, int y, int w)
        {
            int h = S(52); if (!InView(y, h)) return y + h; Svc s = it; int[] c = SvcColumns(x, w); int right = c[0] > 0 ? c[0] : c[1] > 0 ? c[1] : c[2]; Rectangle r = new Rectangle(x, y, w, h); if (Over(r)) Box(Look.Hover, x, y, w, h);
            Add(r, null, s.About == "" ? null : s.About.Length > 400 ? s.About.Substring(0, 400) + "\u2026" : s.About); Text(s.Title, bold, Look.Ink, x + S(8), y + S(5), right - x - S(20), S(22)); Text(s.Name + (s.Pid != 0 ? ", PID " + s.Pid : ""), small, Look.Ink2, x + S(8), y + S(27), right - x - S(20), S(18));
            if (c[0] > 0) Text(s.Maker == "" ? "Unknown" : s.Maker, body, Look.Ink2, c[0], y, S(216), h); if (c[1] > 0) Text(s.Starts, body, Look.Ink2, c[1], y, S(112), h); if (s.Pid != 0) { Text(Fmt.Size(bytes), body, Look.Ink, c[2], y, S(80), h, true); if (sharing > 0) Add(new Rectangle(c[2], y, S(80), h), null, "Shared with " + sharing + " other " + (sharing == 1 ? "service" : "services") + " in the same process."); }
            bool mine = busy == s.Name, off = s.Stopped && s.Start == 4, can = busy == null && (s.CanStop || s.CanStart || off); string why = busy != null ? null : s.Running && !s.CanStop ? "Windows does not allow this service to be stopped." : null;
            Button(mine ? (busyStop ? "Stopping\u2026" : "Starting\u2026") : off ? "Turn on" : s.Stopped ? "Start" : "Stop", x + w - S(92), y + S(9), () => { if (s.Running) AskStop(s, sharing); else if (off) Confirm("Turn on " + s.Title + "?", "You or Windows turned this service off. Turn it on only if you need it.", "Turn on", () => Switch(s, false, Services.Before(app.ServiceFile, s.Name)), "Cancel"); else Switch(s, false); }, false, false, !can, S(88), why); Box(Look.Line, x, y + h - 1, w, 1); return y + h;
        }
        void AskStop(Svc s, int sharing) { List<string> need = Services.Dependents(s.Name); bool keep = Services.CanKeepOff(s); Confirm("Stop " + s.Title + "?", Services.Warning(s, need, sharing) + (keep ? "\nStop and keep off prevents that until you turn it on again here." : ""), "Stop service", () => Switch(s, true)); if (keep) { confirmMore = "Stop and keep off"; more = () => Switch(s, true, "disabled"); } }
        void Switch(Svc s, bool stop, string mode = null)
        {
            if (busy != null) return; busy = s.Name; busyStop = stop; Redraw();
            ThreadPool.QueueUserWorkItem(o => { string say = (stop ? "Stopped " : "Started ") + s.Title + "."; string was = Services.Mode(s); try { Services.Change(s.Name, stop, mode); if (mode == "disabled") Services.Remember(app.ServiceFile, s.Name, was); } catch (Exception e) { say = e.Message; } try { app.Services = Services.List(); } catch (Exception) { } app.Wake(); Ui(() => { busy = null; Say(say); }); });
        }

        // ---- findings
        int Findings(int x, int y, int w)
        {
            foreach (Finding it in v.Findings)
            {
                Finding f = it; Box(Look.Line, x, y, w, 1); y += S(18); Level(f.Severity, x, y); int tx = x + S(112), tw = Math.Min(S(760), w - S(112) - S(140)); if (f.Proc != null) { Proc p = f.Proc; int bw = Wide("Look inside", bold) + S(28); Button("Look inside", x + w - bw, y - S(4), () => Inspect(p)); }
                y = Para(f.Title, bold, Look.Ink, tx, y, tw, 5); foreach (string e in f.Evidence) y = Para(e, body, Look.Ink2, tx, y, tw, 2); y = Para("What to do: " + f.Advice, body, Look.Ink, tx, y + S(6), tw, 18);
            }
            y += S(12); Button("Save report", x, y, Save); return y + S(36);
        }
        // ---- update watch
        int UpdateWatch(int x, int y, int w)
        {
            List<Upgrade> known = v.Changes.Where(c => c.Effect != Effect.Learning).ToList(), young = v.Changes.Where(c => c.Effect == Effect.Learning).ToList(); bool chart = w > S(860);
            if (known.Count > 0)
            {
                Func<Upgrade, string> why = c => c.Effect == Effect.Same ? "Too small or too mixed" : c.Sure ? "A clear step" : c.OtherWork != null ? "Can be different work" : c.DaysBefore < Updates.Certain || c.DaysAfter < Updates.Certain ? "More days will tell" : "Some days differ";
                y = Grid(chart ? new string[] { "Program", "One bar for each day", "#Before", "#Since", "Result" } : new string[] { "Program", "#Before", "#Since", "Result" }, chart ? new int[] { 0, 250, 110, 110, 190 } : new int[] { 0, 95, 95, 170 },
                    known.Select(c => { List<string> r = new List<string> { c.Label + "\n" + c.From + " to " + c.To + ", " + c.Date, null, Fmt.Size(c.Before) + "\n" + c.DaysBefore + " days", Fmt.Size(c.After) + "\n" + c.DaysAfter + " days", c.Verdict + "\n" + why(c) }; if (!chart) r.RemoveAt(1); return r.ToArray(); }), x, y, w, (row, col, z) => Days(known[row], z)) + S(30);
            }
            if (young.Count > 0)
            {
                Text("Still learning", head, Look.Ink, x, y, w, S(26)); y += S(32);
                y = Grid(new string[] { "Program", "#Days before", "#Days since", "What is missing" }, new int[] { 0, 120, 120, 250 }, young.Select(c => new string[] { c.Label + "\n" + c.From + " to " + c.To + ", " + c.Date, c.DaysBefore.ToString(), c.DaysAfter.ToString(), c.DaysBefore < Updates.Maybe ? "Too few days before this update" : Fmt.Plural(Updates.Maybe - c.DaysAfter, "more day") + " of use" }), x, y, w) + S(30);
            }
            if (v.Changes.Count == 0) y = Para(v.Programs == 0 ? "The first programs are noted once they have been open for ten minutes." : "Watching " + Fmt.Plural(v.Programs, "program") + " since " + DateTime.ParseExact(v.Since, Updates.Form, null).ToString("d MMMM", System.Globalization.CultureInfo.InvariantCulture) + ". When one of them is updated, it appears here.", body, Look.Ink, x, y, Math.Min(w, S(760)), 24);
            Text("How sure is it?", head, Look.Ink, x, y, w, S(26)); y += S(32); int tw = Math.Min(w, S(760));
            y = Para("A first answer needs 4 days of use before the update and 4 after it, and says \u201Cmaybe\u201D. A firm answer needs 7 and 7, nearly every day on the same side, and about as many processes as before.", body, Look.Ink2, x, y, tw, 8);
            return Para("Only days on which WhoAteMyRAM is running are noted, and a day counts after half an hour of use. Steps under 50 MB or 15% are left out, and so is growth that began before the update. Memory means everything the program has reserved, so other programs do not change the result.", body, Look.Ink2, x, y, tw, 8);
        }
        /// One bar for each day: grey before the update, blue since.
        void Days(Upgrade c, Rectangle z)
        {
            int n = c.Bars.Length, step = Math.Min(S(9), z.Width / Math.Max(1, n)), h = z.Height - S(16); double max = c.Bars.Max();
            for (int i = 0; i < n; i++) { int b = Math.Max(S(2), (int)(h * c.Bars[i] / max)), bx = z.X + i * step + (i >= c.Split ? S(6) : 0); Box(i < c.Split ? Theme.Mix(Look.Page, Look.Ink2, .55) : Look.Blue, bx, z.Y + S(8) + h - b, step - S(2), b); Add(new Rectangle(bx, z.Y, step, z.Height), null, (i < c.Split ? "Before the update: " : "Since the update: ") + Fmt.Size(c.Bars[i])); }
        }
        static string Downloads(string name) { string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"); if (!Directory.Exists(f)) f = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); return Path.Combine(f, name); }
        void Share()
        {
            string f = Downloads("who-ate-my-ram-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss") + ".png");
            try { using (Bitmap b = Card()) { b.Save(f); try { Clipboard.SetImage(b); Say("Picture copied. Paste it anywhere. Also saved in " + Path.GetDirectoryName(f) + "."); } catch (ExternalException) { Say("Picture saved as " + f); } } } catch (Exception e) { Say("The picture could not be saved: " + e.Message); }
        }
        /// The picture to share, 1200 x 630 as social networks like it. It shows program names and sizes, nothing else about you.
        public Bitmap Card()
        {
            Graphics g0 = g; float s0 = scale; Rectangle c0 = clip; Bitmap b = new Bitmap(1200, 630); g = Graphics.FromImage(b); scale = 2; DropTools();
            try
            {
                Tools(); g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit; clip = new Rectangle(0, 0, 1200, 630); Box(Look.Page, 0, 0, 1200, 630); Group e = Answer.Eater(v.Groups, v.Now.Total); double total = v.Now.Total;
                Mark(64, 52, 56); Text("WhoAteMyRAM", head, Look.Ink, 138, 52, 700, 56);
                Text(e == null ? (v.Now.Available < total * .15 ? "Many programs share my RAM" : "Nobody is eating my RAM") : Answer.Public(e), title, Look.Ink, 62, 140, 1076, 76); Text(e == null ? Fmt.Size(v.Now.Available) + " of " + Fmt.Size(total) + " is ready for use" : "ate " + Fmt.Size(e.PrivWs) + " of my " + Fmt.Size(total) + " RAM", title, e == null ? Look.Ink2 : Look.Blue, 62, 212, 1076, 76);
                List<KeyValuePair<string, long>> top = v.Groups.Where(i => i.Key != "app:self").GroupBy(i => Answer.Public(i)).Select(i => new KeyValuePair<string, long>(i.Key, i.Sum(k => k.PrivWs))).OrderByDescending(i => i.Value).Take(4).ToList(); double max = Math.Max(1, top.Count == 0 ? 1 : top[0].Value); int y = 326;
                foreach (KeyValuePair<string, long> i in top) { Text(i.Key, body, Look.Ink, 64, y, 380, 44); Round(Look.Blue, new Rectangle(460, y + 12, Math.Max(8, (int)(500 * i.Value / max)), 20), 5); Text(Fmt.Size(i.Value), bold, Look.Ink, 976, y, 160, 44, true); y += 52; }
                Text(Fmt.Pct((total - v.Now.Available) / total * 100) + " of RAM taken", small, Look.Ink2, 64, 556, 1072, 40); return b;
            }
            finally { g.Dispose(); g = g0; scale = s0; clip = c0; DropTools(); Redraw(); }
        }
        void Save()
        {
            string f = Downloads("whoatemyram-report-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss") + ".md"); try { File.WriteAllText(f, Engine.Report(v)); Say("Report saved as " + f); } catch (Exception e) { Say("The report could not be saved: " + e.Message); }
        }

        // ---- deep scan pages
        /// A plain table. Widths are fixed, except 0, which shares what is left. '#' before a title means numbers. A cell "a\nb" has a second, smaller line.
        int Grid(string[] heads, int[] widths, IEnumerable<string[]> rows, int x, int y, int w, Action<int, int, Rectangle> custom = null)
        {
            int free = heads.Length == 0 ? 0 : (w - widths.Sum(i => S(i))) / Math.Max(1, widths.Count(i => i == 0)); int[] cw = widths.Select(i => i == 0 ? free : S(i)).ToArray(); int cx = x;
            for (int c = 0; c < heads.Length; c++) { bool num = heads[c].StartsWith("#"); Text(heads[c].TrimStart('#'), body, Look.Ink2, cx + S(8), y, cw[c] - S(16), S(28), num); cx += cw[c]; }
            y += S(30); Box(Look.Line, x, y, w, 1); int row = 0;
            foreach (string[] r in rows)
            {
                int h = S(r.Any(s => s != null && s.Contains("\n")) ? 52 : 36); cx = x;
                if (InView(y, h)) for (int c = 0; c < r.Length; c++)
                {
                    Rectangle z = new Rectangle(cx + S(8), y, cw[c] - S(16), h); cx += cw[c]; if (r[c] == null) { if (custom != null) custom(row, c, z); continue; } string[] l = r[c].Split('\n'); bool num = heads[c].StartsWith("#");
                    Text(l[0], body, Look.Ink, z.X, y + (l.Length > 1 || h > S(40) ? S(6) : 0), z.Width, l.Length > 1 || h > S(40) ? S(22) : h, num); if (l.Length > 1) Text(l[1], small, Look.Ink2, z.X, y + S(27), z.Width, S(18), num); if (!num && (Wide(l[0], body) > z.Width || l.Length > 1 && Wide(l[1], small) > z.Width)) Add(z, null, r[c]);
                }
                y += h; Box(Look.Line, x, y - 1, w, 1); row++;
            }
            return y;
        }
        int Kernel(int x, int y, int w)
        {
            y = Line("Can never leave RAM", Fmt.Size(v.Now.Nonpaged), v.KernelLine, 0, n => Fmt.Size(n), x, y, w) + S(24); Text("Who asked for it", head, Look.Ink, x, y, w, S(26)); y += S(30);
            y = Para(app.Result != null ? "Drivers are matched by finding the tag inside their files, so several can match one tag." : "Every kernel allocation carries a four-letter tag. Run Deep scan to match tags to drivers.", body, Look.Ink2, x, y, w, 8);
            y = Grid(new string[] { "Tag", "#Locked in RAM", "#Can be paged out", "#Open allocations", "What it is", "Found in" }, new int[] { 74, 122, 136, 138, 190, 0 }, v.Tags.Take(40).Select(t => new string[] { t.Name, t.Nonpaged > 0 ? Fmt.Size(t.Nonpaged) : "", t.Paged > 0 ? Fmt.Size(t.Paged) : "", Fmt.Num(t.Live), t.Owner ?? "", string.Join(", ", t.Drivers.Take(3).ToArray()) + (t.Drivers.Length > 3 ? " and " + (t.Drivers.Length - 3) + " more" : "") }), x, y, w) + S(32);
            Text("Exited, but not released", head, Look.Ink, x, y, w, S(26)); y = Para("These processes have finished. Another program still holds a handle to them, so the kernel must keep part of them.", body, Look.Ink2, x, y + S(30), w, 8);
            if (v.Zombies.Count == 0) return Para("None.", body, Look.Ink, x, y, w);
            return Grid(new string[] { "Process", "#Copies", "Started by" }, new int[] { 0, 90, 0 }, v.Zombies.GroupBy(z => z.Name + "|" + z.Parent).OrderByDescending(z => z.Count()).Select(z => new string[] { z.First().Name, z.Count().ToString(), z.First().Parent ?? "a program that has closed" }), x, y, w);
        }
        int Startup(int x, int y, int w)
        {
            if (app.Result == null) return y;
            return Grid(new string[] { "Program", "State", "#RAM now", "#CPU time used", "Set in", "" }, new int[] { 0, 130, 90, 120, 150, 112 }, app.Result.Startup.Select(i => new string[] { i.Is.Name + "\n" + i.Exe, !i.Is.Enabled ? "Turned off" : i.Running ? "On, running" : "On, not running", i.Running ? Fmt.Size(i.PrivWs) : "", i.Running ? Fmt.Span(i.CpuSeconds) : "", i.Is.Source, null }), x, y, w, (row, c, z) =>
            {
                Starter i = app.Result.Startup[row].Is; Button(i.Enabled ? "Turn off" : "Turn on", z.X, z.Y + S(9), () => { try { Probe.SetStartup(i, !i.Enabled); Say(i.Name + (i.Enabled ? " starts with Windows again." : " no longer starts with Windows.")); } catch (Exception e) { Say(e.Message); } }, false, false, !i.Mine, z.Width, i.Mine ? null : "Set for all users. Turn it off in Task Manager, Startup apps.");
            });
        }
        int Storage(int x, int y, int w)
        {
            ScanResult r = app.Result; if (r == null) return y; Text("Drives", head, Look.Ink, x, y, w, S(26)); y += S(32);
            y = Grid(new string[] { "Drive", "Used", "#Free", "#Size" }, new int[] { 80, 0, 120, 120 }, r.Drives.Select(d => new string[] { d.Name, null, Fmt.Size(d.AvailableFreeSpace), Fmt.Size(d.TotalSize) }), x, y, w, (row, c, z) => { DriveInfo d = r.Drives[row]; double u = 1 - (double)d.AvailableFreeSpace / d.TotalSize; Rectangle b = new Rectangle(z.X, z.Y + z.Height / 2 - S(3), z.Width, S(7)); Round(Look.Line, b, 3); b.Width = Math.Max(S(4), (int)(b.Width * u)); Round(u > .9 ? Look.Critical : Look.Blue, b, 3); Add(z, null, Fmt.Pct(u * 100) + " used"); }) + S(32);
            Text("Where it piles up", head, Look.Ink, x, y, w, S(26)); y += S(32);
            return Grid(new string[] { "What", "#Size", "#Files", "How to clear it" }, new int[] { 0, 150, 90, 0 }, r.Places.Select(p => new string[] { p.Label + "\n" + p.Path, (p.Partial ? "at least " : "") + Fmt.Size(p.Bytes), Fmt.Num(p.Files), p.How }), x, y, w);
        }

        // ---- settings
        int Settings(int x, int y, int w)
        {
            w = Math.Min(w, S(760)); Action<Action> safe = a => { try { a(); } catch (Exception e) { Say(e.Message); } Redraw(); };
            y = Switch("Keep watching after the window is closed", "Stays as an icon near the clock and takes one sample every 10 seconds. It tells you about leaks, low memory and useless services. Turn this off and closing the window ends the app.", app.Background, () => safe(() => app.SetBackground(!app.Background)), x, y, w);
            if (app.Installed) y = Switch("Start watching when you log in", "Adds WhoAteMyRAM to your startup programs, without a window. Works together with the setting above.", app.Autostart, () => safe(() => { bool on = !app.Autostart; app.SetAutostart(on); if (on) app.SetBackground(true); }), x, y, w);
            y += S(28); Text("What WhoAteMyRAM itself uses", head, Look.Ink, x, y, w, S(26)); y += S(32); Group me = v.Group("app:self");
            if (me != null) y = Para(Fmt.Size(me.PrivWs) + " in RAM, " + Fmt.Size(me.Private) + " reserved, " + (me.Cpu * v.Cores.Length).ToString("0.0") + "% of one processor core. That is everything: window, scanner and leak detector are one process.", body, Look.Ink, x, y, w, 10);
            y = Para("Nothing leaves this computer. History is stored in " + app.Dir + ".", body, Look.Ink2, x, y, w, 24);
            Text("Keyboard", head, Look.Ink, x, y, w, S(26)); y += S(32); return Para("Ctrl+1 to Ctrl+9 switch pages. Ctrl+F searches. F5 starts a deep scan. Tab and Enter reach every button. Esc closes the details.", body, Look.Ink2, x, y, w);
        }
        int Switch(string t, string d, bool on, Action flip, int x, int y, int w)
        {
            int y0 = y, k = S(44); y = Para(t, bold, Look.Ink, x, y + S(12), w - S(90), 2); y = Para(d, small, Look.Ink2, x, y, w - S(90), 14); Rectangle r = new Rectangle(x + w - k, y0 + (y - y0 - S(24)) / 2, k, S(24)); Round(on ? Look.Blue : Look.Dark ? Color.FromArgb(91, 106, 126) : Color.FromArgb(134, 147, 163), r, 12); Round(Color.White, new Rectangle(on ? r.Right - S(21) : r.X + S(3), r.Y + S(3), S(18), S(18)), 9); Add(new Rectangle(x, y0, w, y - y0), flip); Box(Look.Line, x, y, w, 1); return y;
        }

        // ---- one process
        int DetailsWidth(int W) { return Math.Min(S(560), W); }
        void Inspect(Proc p)
        {
            shown = p; inside = null; at[1] = to[1] = 0; Redraw();
            ThreadPool.QueueUserWorkItem(o => { Inside i; try { i = Probe.Inspect(p.Pid); } catch (Exception e) { i = new Inside { Note = e.Message }; } Ui(() => { if (shown == p) { inside = i; Redraw(); } }); });
        }
        void Details(int W, int H)
        {
            Proc p = shown; bool alive = v.Now.Procs.Contains(p); int dw = DetailsWidth(W), x0 = W - dw, x = x0 + S(28), w = dw - S(56); clip = new Rectangle(x0, 0, dw, H); hits.Add(new Hit { R = clip, Key = "#block" }); Box(Look.Panel, x0, 0, dw, H);
            int top = S(82), y = top - (int)at[1], y1 = y; clip = new Rectangle(x0, top, dw, H - top); room[1] = clip.Height;
            y += S(4); bool svc = p.Services != null && p.Services.Length > 0; int bx = Button("End process", x, y, () => Confirm("End " + p.Name + "?", p.Label + ", PID " + p.Pid + ". It closes immediately and unsaved work in it is lost.", "End process", () => End(p)), false, true, p.System || svc || !alive, 0, svc ? "This is a service. Press Show service to stop it properly." : p.System ? "Part of the operating system" : null);
            if (p.Path != "") bx = Button("Show file", bx, y, () => { try { Process.Start("explorer.exe", "/select,\"" + p.Path + "\""); } catch (Exception e) { Say(e.Message); } }); if (svc && alive) Button(p.Services.Length == 1 ? "Show service" : "Show services", bx, y, () => { Close(); search.Text = p.Pid.ToString(); Go(7); }); y += S(50);
            if (!alive) y = Para("This process has ended. These are its last numbers.", bold, Look.Ink, x, y, w, 10); Proc by = app.Engine.Parent(p); DateTime born = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(p.Start).ToLocalTime();
            string[] facts = { "In RAM", Fmt.Size(p.PrivWs) + " own, " + Fmt.Size(Math.Max(0, p.Ws - p.PrivWs)) + " shared", "Reserved", Fmt.Size(p.Private), "Graphics RAM", p.Gpu > 0 ? Fmt.Size(p.Gpu) : "", "CPU now", Fmt.Pct(p.Cpu) + " of the processor", "CPU time used", Fmt.Span(p.CpuTime / 1e7), "Started", born.ToString("g") + (by != null ? " by " + by.Name + " (" + by.Pid + ")" : ", by a program that has closed"), "Folder", p.Cwd, "File", p.Path, "Command", p.Cmd.Length > 400 ? p.Cmd.Substring(0, 400) + "\u2026" : p.Cmd };
            for (int i = 0; i < facts.Length; i += 2) if (facts[i + 1] != "") { Text(facts[i], body, Look.Ink2, x, y, S(120), S(20)); y = Para(facts[i + 1], body, Look.Ink, x + S(124), y, w - S(124), 5); }
            Series mem, han; Trend tm, th; lock (app.Engine.Sync) { mem = p.Track.Memory(); han = p.Track.Handles(); tm = p.Track.Trends[0]; th = p.Track.Trends[1]; }
            y = Line("Reserved memory over time", Fmt.Size(p.Private), mem, 0, n => Fmt.Size(n), x, y + S(18), w); y = Para((tm.Verdict == Verdict.Learning ? "" : VerdictText(tm.Verdict) + ". ") + tm.Reason + (tm.Growth >= Fmt.MB ? ", " + Fmt.Size(tm.Growth) + " more in " + Fmt.Span(tm.Span) + "." : "."), body, Look.Ink, x, y + S(4), w, 18);
            if (han.N > 2) { y = Line("Open handles over time", Fmt.Num(p.Handles), han, 0, n => Fmt.Num(n), x, y, w); y = Para(th.Reason + ".", body, Look.Ink, x, y + S(4), w, 18); }
            if (inside == null) y = Para("Looking inside\u2026", body, Look.Ink2, x, y, w, 10);
            else
            {
                Inside n = inside; if (n.Note != "") y = Para(n.Note, body, Look.Ink2, x, y, w, 14);
                y = Items("What its memory is made of", "Address space in use. Not all of it is in RAM.", n.Kinds == null ? null : n.Kinds.OrderBy(i => i.Label.StartsWith("Reserved")), i => Fmt.Size(i.Bytes), x, y, w); y = Items("Busiest threads", "Measured for 0.6 seconds, in percent of one core.", n.Threads == null ? null : n.Threads.Where(i => i.Cpu > .05), i => Fmt.Pct(i.Cpu), x, y, w);
                y = Items("Open handles by type", "", n.Handles, i => Fmt.Num(i.Count), x, y, w); y = Items("Largest blocks", "", n.Largest, i => Fmt.Size(i.Bytes), x, y, w); y = Items("Largest files in memory", "", n.Files, i => Fmt.Size(i.Bytes), x, y, w);
            }
            height[1] = y - y1 + S(20); Limit(1); Bar(1, W, top, H);
            clip = new Rectangle(x0, 0, dw, H); Box(Look.Panel, x0, 0, dw, top); Text(p.Label, head, Look.Ink, x, S(20), w - S(44), S(28)); Text(p.Name + ", PID " + p.Pid + (p.Task != "" ? ", " + p.Task : ""), body, Look.Ink2, x, S(48), w, S(22));
            Rectangle c = new Rectangle(W - S(60), S(18), S(34), S(34)); if (Over(c)) Round(Look.Hover, c, 6); Icons.Draw(g, "Close", c, S(20), Look.Ink); Add(c, () => { Close(); Redraw(); }, "Close"); Box(Look.Line, x0, 0, 1, H); if (at[1] > 0) Box(Look.Line, x0, top, dw, 1);
        }
        int Items(string t, string note, IEnumerable<Item> src, Func<Item, string> val, int x, int y, int w)
        {
            List<Item> l = src == null ? new List<Item>() : src.ToList(); if (l.Count == 0) return y; Text(t, bold, Look.Ink, x, y, w, S(24)); y += S(26); if (note != "") y = Para(note, small, Look.Ink2, x, y, w, 4);
            foreach (Item i in l) { Text(i.Label, body, Look.Ink, x, y, w - S(90), S(28)); if (Wide(i.Label, body) > w - S(90)) Add(new Rectangle(x, y, w - S(90), S(28)), null, i.Label); Text(val(i), body, Look.Ink, x, y, w, S(28), true); y += S(28); Box(Look.Line, x, y, w, 1); }
            return y + S(22);
        }
        void End(Proc p) { ThreadPool.QueueUserWorkItem(o => { string say = "Ended " + p.Name + ", which had reserved " + Fmt.Size(p.Private) + "."; bool ok = true; try { app.Kill(p); } catch (Exception e) { say = e.Message; ok = false; } Ui(() => { if (ok) Close(); Say(say); }); }); }
        void Confirm(string t, string text, string button, Action a, string keep = "Keep it running") { confirmKeep = keep; confirmMore = null; more = null; confirmTitle = t; confirmText = text; confirmButton = button; confirm = a; focus = -1; Redraw(); }
        void Ask(int W, int H)
        {
            clip = new Rectangle(0, 0, W, H); hits.Clear(); plots.Clear(); hits.Add(new Hit { R = clip, Key = "#block" }); Box(Color.FromArgb(150, 11, 18, 32), 0, 0, W, H); int w = Math.Min(S(460), W - S(40)), x = (W - w) / 2, th = TextRenderer.MeasureText(g, confirmText, body, new Size(w - S(52), 9999), Wrapped).Height, h = Math.Max(S(196), th + S(146)), y = (H - h) / 2; Round(Look.Panel, new Rectangle(x, y, w, h), 10, Look.Line);
            Text(confirmTitle, head, Look.Ink, x + S(26), y + S(24), w - S(52), S(28)); Para(confirmText, body, Look.Ink, x + S(26), y + S(60), w - S(52)); int a = Wide(confirmKeep, bold) + S(28), b = Wide(confirmButton, bold) + S(28); Action go = confirm;
            int m = more == null ? 0 : Wide(confirmMore, bold) + S(36); Action also = more; if (m > 0) Button(confirmMore, x + w - S(18) - m, y + h - S(58), () => { confirm = null; Redraw(); also(); }, false, true);
            Button(confirmKeep, x + w - S(34) - a - b - m, y + h - S(58), () => { confirm = null; Redraw(); }); Button(confirmButton, x + w - S(26) - b - m, y + h - S(58), () => { confirm = null; Redraw(); go(); }, false, true);
        }
    }
}
