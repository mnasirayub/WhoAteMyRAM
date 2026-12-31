// The parts that only calculate: histories, leak verdicts, ownership and the layers of the overview.
// Everything in this folder runs inside Windows PowerShell 5.1 and so keeps to C# 5.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace WhoAteMyRAM
{
    public static class Fmt
    {
        public const long KB = 1024, MB = 1L << 20, GB = 1L << 30;
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        public static string Size(double b)
        {
            return b >= GB ? (b / GB).ToString("0.0", C) + " GB" : b >= 10 * MB ? (b / MB).ToString("0", C) + " MB" : b >= MB / 10 ? (b / MB).ToString("0.0", C) + " MB" : (b / 1024).ToString("0", C) + " KB";
        }
        public static string Pct(double v) { return v.ToString(v >= 9.95 || v < 0.05 ? "0" : "0.0", C) + "%"; }
        public static string Num(double n) { return n.ToString("#,0", C); }
        public static string Span(double s)
        {
            return s >= 172800 ? Math.Round(s / 86400) + " days" : s >= 5400 ? (s / 3600).ToString("0.0", C) + " hours" : s >= 90 ? Math.Round(s / 60) + " minutes" : Math.Round(s) == 1 ? "1 second" : Math.Round(s) + " seconds";
        }
        public static string Plural(int n, string one) { return Num(n) + " " + one + (n == 1 ? "" : "s"); }
    }

    public enum Verdict { Learning, Stable, Watching, Suspected, Likely }
    public sealed class Trend
    {
        public Verdict Verdict; public double Growth, PerHour; public int Span, Rises; public string Reason = "Collecting evidence";
        public bool Leaking { get { return Verdict >= Verdict.Suspected; } }

        const int Windows = 8, MinPoints = 24, MinSpan = 110;
        /// Compares the floor (minimum) of 8 consecutive windows. Garbage collection makes a total rise
        /// and fall, but only a leak keeps raising the floor.
        public static Trend Of(int[] t, Func<int, long> val, int from, int to, double minGrowth, double minRel)
        {
            int n = to - from; Trend r = new Trend();
            r.Span = n > 0 ? t[to - 1] - t[from] : 0;
            if (n < MinPoints || r.Span < MinSpan) return r;
            double[] x = new double[Windows], v = new double[Windows];
            for (int w = 0; w < Windows; w++)
            {
                int m = from + w * n / Windows;
                for (int i = m; i < from + (w + 1) * n / Windows; i++) if (val(i) < val(m)) m = i;
                x[w] = t[m]; v[w] = val(m);
            }
            const int end = Windows - 1;
            r.Verdict = Verdict.Stable; r.Growth = v[end] - v[0]; r.PerHour = Slope(x, v) * 3600;
            if (r.Growth < Math.Max(minGrowth, minRel * v[0])) { r.Reason = "No meaningful growth"; return r; }
            double biggest = 0;
            for (int w = 1; w < Windows; w++) { double step = v[w] - v[w - 1]; if (step > r.Growth * 0.01) r.Rises++; biggest = Math.Max(biggest, step); }
            double recent = v[end] - v[end - 3]; // 3 of 7 steps: about 43% of a steady climb
            if (biggest > r.Growth * 0.6) r.Reason = "Grew in one jump, not steadily";
            else if (recent < r.Growth * 0.2) r.Reason = "Grew at first, then levelled off";
            else if (r.Rises < end - 1) r.Reason = "Goes up and down";
            else
            {
                r.Reason = "Its lowest point rose in " + r.Rises + " of " + end + " periods";
                r.Verdict = r.Span >= 1800 ? Verdict.Likely : r.Span >= 300 ? Verdict.Suspected : Verdict.Watching;
            }
            return r;
        }
        /// Theil-Sen: the median of all pairwise slopes, so outliers do not matter.
        static double Slope(double[] x, double[] v)
        {
            List<double> s = new List<double>();
            for (int i = 0; i < x.Length; i++) for (int j = i + 1; j < x.Length; j++) if (x[j] > x[i]) s.Add((v[j] - v[i]) / (x[j] - x[i]));
            s.Sort();
            return s.Count > 0 ? s[s.Count / 2] : 0;
        }
    }

    /// Keeps the whole lifetime of a measurement in bounded memory: when full, it drops every second
    /// point and doubles its step.
    public sealed class Series
    {
        public int[] T = new int[16]; public long[] V = new long[16]; public int N, Step; readonly int cap;
        public Series(int cap, int step) { this.cap = cap; Step = step; }
        public void Add(int t, long v)
        {
            if (N > 0 && t - T[N - 1] < Step) return;
            if (N >= cap)
            {
                int k = 0; for (int i = 0; i < N; i += 2) { T[k] = T[i]; V[k++] = V[i]; }
                N = k; Step *= 2;
                if (t - T[N - 1] < Step) return;
            }
            if (N == T.Length) { int s = Math.Min(cap, N * 2); Array.Resize(ref T, s); Array.Resize(ref V, s); }
            T[N] = t; V[N++] = v;
        }
        public Series Copy() { Series s = new Series(cap, Step); s.N = N; s.T = (int[])T.Clone(); s.V = (long[])V.Clone(); return s; }
        public Trend Analyse(double g, double rel) { return Trend.Of(T, delegate(int i) { return V[i]; }, 0, N, g, rel); }
        public void Save(BinaryWriter w) { w.Write(Step); w.Write(N); for (int i = 0; i < N; i++) { w.Write(T[i]); w.Write(V[i]); } }
        public static Series Load(BinaryReader r, int cap)
        {
            Series s = new Series(cap, r.ReadInt32()); int n = r.ReadInt32();
            if (n < 0 || n > cap || s.Step < 1) throw new InvalidDataException();
            s.T = new int[Math.Max(16, n)]; s.V = new long[s.T.Length];
            for (; s.N < n; s.N++) { s.T[s.N] = r.ReadInt32(); s.V[s.N] = r.ReadInt64(); }
            return s;
        }
    }

    /// The history of one process. All measurements share one time line, which keeps it small.
    public sealed class Track
    {
        public const int Cap = 240, Warmup = 60;
        public static readonly string[] Names = { "memory", "handles", "threads", "graphics objects", "window objects" };
        static readonly double[] MinGrowth = { 20 * Fmt.MB, 200, 20, 100, 100 }, MinRel = { .05, .1, .2, .1, .1 };
        public int[] T = new int[8]; public long[] Cpu = new long[8], Priv = new long[8]; public int[][] Small = { new int[8], new int[8], new int[8], new int[8] };
        public int N, Step = 5; public Trend[] Trends = { new Trend(), new Trend(), new Trend(), new Trend(), new Trend() };

        public void Add(int t, Proc p)
        {
            if (N > 0 && t - T[N - 1] < Step) return;
            if (N >= Cap)
            {
                int k = 0; for (int i = 0; i < N; i += 2, k++) { T[k] = T[i]; Cpu[k] = Cpu[i]; Priv[k] = Priv[i]; foreach (int[] a in Small) a[k] = a[i]; }
                N = k; Step *= 2;
                if (t - T[N - 1] < Step) return;
            }
            if (N == T.Length) Grow(Math.Min(Cap, N * 2));
            T[N] = t; Cpu[N] = p.CpuTime; Priv[N] = p.Private; Small[0][N] = p.Handles; Small[1][N] = p.Threads; Small[2][N] = p.Gdi; Small[3][N] = p.User; N++;
            Analyse(p.Start);
        }
        void Grow(int s) { Array.Resize(ref T, s); Array.Resize(ref Cpu, s); Array.Resize(ref Priv, s); for (int i = 0; i < 4; i++) Array.Resize(ref Small[i], s); }
        void Analyse(long start)
        {
            int from = 0; while (from < N && T[from] < start / 1000 + Warmup) from++; // start-up growth is not evidence
            for (int m = 0; m < 5; m++) { int k = m; Trends[m] = Trend.Of(T, delegate(int i) { return k == 0 ? Priv[i] : Small[k - 1][i]; }, from, N, MinGrowth[m], MinRel[m]); }
        }
        /// Average load in percent of one core over at least `secs`, or -1 if not watched that long.
        public double Load(int secs)
        {
            for (int i = N - 1; i >= 0; i--) if (T[N - 1] - T[i] >= secs) return (Cpu[N - 1] - Cpu[i]) / 1e7 / (T[N - 1] - T[i]) * 100;
            return -1;
        }
        public Series Memory() { Series s = new Series(Cap, Step); s.N = N; s.T = (int[])T.Clone(); s.V = (long[])Priv.Clone(); return s; }
        public Series Handles() { Series s = new Series(Cap, Step); s.N = N; s.T = (int[])T.Clone(); s.V = Array.ConvertAll(Small[0], delegate(int v) { return (long)v; }); return s; }
        public void Save(BinaryWriter w)
        {
            w.Write(Step); w.Write(N);
            for (int i = 0; i < N; i++) { w.Write(T[i]); w.Write(Cpu[i]); w.Write(Priv[i]); foreach (int[] a in Small) w.Write(a[i]); }
        }
        public static Track Load(BinaryReader r)
        {
            Track k = new Track(); k.Step = r.ReadInt32(); int n = r.ReadInt32();
            if (n < 0 || n > Cap || k.Step < 1) throw new InvalidDataException();
            k.Grow(Math.Max(8, n));
            for (; k.N < n; k.N++) { int i = k.N; k.T[i] = r.ReadInt32(); k.Cpu[i] = r.ReadInt64(); k.Priv[i] = r.ReadInt64(); foreach (int[] a in k.Small) a[i] = r.ReadInt32(); }
            return k;
        }
    }

    public sealed class Proc
    {
        public uint Pid, Ppid; public long Start; public string Name = "", Path = "", Cmd = "", Cwd = "", Desc = ""; public string[] Services;
        public long Private, PrivWs, Ws, CpuTime, Read, Write, Gpu; public int Handles, Threads, Gdi, User;
        public bool System, Squeezed; public double Cpu, Io; public Track Track = new Track(); public int Round;
        long lastCpu = -1, lastIo;
        public string Key, Label, Dir, Task, Runtime; // who is behind it, see Owner

        public void Rates(double dt, int cores)
        {
            long io = Read + Write;
            if (lastCpu >= 0 && dt > 0) { Cpu = Math.Min(100, Math.Max(0, CpuTime - lastCpu) / 1e7 / dt / cores * 100); Io = Math.Max(0, io - lastIo) / dt; }
            lastCpu = CpuTime; lastIo = io;
        }
        /// Search: name, PID, task, folder or anything in the command.
        public bool Matches(string q) { foreach (string s in new string[] { Name, Task, Cwd, Cmd, Pid.ToString() }) if (s != null && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true; return false; }
        public Verdict Verdict { get { Verdict v = Track.Trends[0].Verdict; foreach (Trend t in Track.Trends) if (t.Leaking && t.Verdict > v) v = t.Verdict; return v; } }
    }

    /// Works out who is really behind a process.
    public static class Owner
    {
        const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        static readonly Regex Runtimes = new Regex(@"^(node|python|pythonw|java|javaw|deno|bun|ruby|php|esbuild|dotnet|perl)[\d.]*$", I),
            SystemDir = new Regex(@"^([a-z]:\\windows(\\|$)|[a-z]:\\program files)", I), Framework = new Regex(@"^(electron|nw\.?js|chromium|application|setup)$", I),
            Args = new Regex("\"([^\"]*)\"|(\\S+)"), Host = new Regex("--webview-exe-name=(\"?)([^\"]+?)\\1(\\s|$)", I), Exe = new Regex(@"\.exe$", I),
            Package = new Regex(@".*node_modules/(?:\.bin/+\.\./)?((?:@[^/]+/)?[^/]+)"),
            // Ending one of these takes Windows down with it, or ends the session.
            Core = new Regex(@"^(system|registry|secure system|memory compression|memcompression|smss|csrss|wininit|winlogon|services|lsass|lsaiso|svchost|dwm|fontdrvhost|msmpeng|vmmem.*)(\.exe)?$", I);
        public static readonly uint Self = (uint)global::System.Diagnostics.Process.GetCurrentProcess().Id;

        public static string Base(string p) { p = (p ?? "").TrimEnd('\\', '/'); return p.Substring(p.LastIndexOfAny(new char[] { '\\', '/' }) + 1); }
        public static string Stem(string n) { return Exe.Replace(n ?? "", ""); }
        public static bool Critical(uint pid, string name) { return pid <= 4 || Core.IsMatch(name); }
        static string RuntimeOf(string name) { Match m = Runtimes.Match(Stem(name)); return m.Success ? m.Groups[1].Value.ToLowerInvariant() : ""; }
        static List<string> Split(string cmd) { List<string> r = new List<string>(); foreach (Match m in Args.Matches(cmd ?? "")) r.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value); return r; }

        /// The project folder a runtime works for: its working folder, or else the folder of its script.
        public static string Project(Proc p)
        {
            string cwd = p.Cwd.TrimEnd('\\', '/');
            if (cwd != "" && !Regex.IsMatch(cwd, "^[a-z]:$", I) && !SystemDir.IsMatch(cwd)) return cwd;
            foreach (string a in Split(p.Cmd))
            {
                if (!Regex.IsMatch(a, @"^[a-z]:\\", I) || SystemDir.IsMatch(a)) continue;
                int nm = a.IndexOf(@"\node_modules\", StringComparison.OrdinalIgnoreCase), cut = nm > 0 ? nm : a.LastIndexOf('\\');
                if (cut > 2) return a.Substring(0, cut);
            }
            return "";
        }
        public static void Resolve(Proc p)
        {
            p.Runtime = RuntimeOf(p.Name); p.Task = TaskOf(p); p.Dir = "";
            if (p.Pid == Self) { p.Key = "app:self"; p.Label = "WhoAteMyRAM"; return; }
            if (p.Services != null && p.Services.Length > 0)
            {
                p.Label = "Service: " + p.Services[0] + (p.Services.Length > 1 ? ", " + p.Services[1] : "") + (p.Services.Length > 2 ? " +" + (p.Services.Length - 2) : "");
                p.Key = "svc:" + string.Join(",", p.Services); return;
            }
            Match h = Host.Match(p.Cmd); string name = Stem(p.Name);
            if (h.Success) { p.Label = Stem(h.Groups[2].Value); p.Key = "app:" + p.Label.ToLowerInvariant(); return; }
            if (p.Runtime != "")
            {
                p.Dir = Project(p);
                p.Label = p.Dir == "" ? p.Runtime : p.Runtime + ": " + Base(p.Dir); p.Key = p.Runtime + ":" + p.Dir.ToLowerInvariant(); return;
            }
            p.Key = "app:" + name.ToLowerInvariant(); p.Label = p.Desc != "" && !Framework.IsMatch(p.Desc) ? p.Desc : name;
        }
        /// A short name for what a process was asked to do, from its command line.
        static string TaskOf(Proc p)
        {
            List<string> a = Split(p.Cmd); string script = null, next = null;
            for (int i = 1; i < a.Count; i++)
            {
                if (a[i].StartsWith("--type=")) return a[i].Substring(7);
                if (a[i].StartsWith("-")) continue;
                if (script == null) script = a[i].Replace('\\', '/'); else if (next == null) next = a[i];
            }
            if (script == null) return "";
            if (script.EndsWith("/npx-cli.js")) return "npx " + next;
            Match m = Package.Match(script);
            if (m.Success) return m.Groups[1].Value + (next != null && Regex.IsMatch(next, @"^[\w:-]+$") ? " " + next : "");
            return p.Runtime != "" ? Base(script) : "";
        }
    }

    public static class Kinds
    {
        public const int Kernel = 0, Shared = 1, Compressed = 2, Apps = 3, Modified = 4, Cached = 5, Free = 6;
        public static readonly string[] Label = { "Kernel and drivers", "Shared and mapped", "Compressed", "Programs", "Waiting to be written", "File cache", "Empty" };
        public static readonly string[] Explain = {
            "Memory held by the operating system core and by drivers. No program list shows it.",
            "System libraries, mapped files, active file cache, page tables and memory lent to the graphics chip. Several programs use it at once, so it belongs to no single one.",
            "Rarely used memory that was squeezed instead of being written to disk.",
            "Memory that belongs to one running program and to nothing else.",
            "Changed data that must be saved to disk before the RAM can be reused.",
            "Copies of recently used files. It is handed over the moment a program needs RAM, so it counts as available.",
            "Holds nothing right now." };

        /// Makes the parts add up to exactly `total`. Whatever was not measured is "shared". The parts are read
        /// at slightly different moments, so a small overshoot is possible; it comes off the largest ones.
        public static long[] Fill(long total, long[] k)
        {
            long sum = 0; k[Shared] = 0; foreach (long v in k) sum += v;
            if (sum <= total) k[Shared] = total - sum;
            for (long over = sum - total; over > 0;)
            {
                int m = 0; for (int i = 1; i < k.Length; i++) if (k[i] > k[m]) m = i;
                long cut = Math.Min(over, k[m]); k[m] -= cut; over -= cut;
            }
            return k;
        }
    }

    /// What filled RAM at one moment.
    public sealed class Moment { public int T; public long[] Kinds; public string[] Keys; public long[] Bytes; public long Of(string key) { int i = Array.IndexOf(Keys, key); return i < 0 ? 0 : Bytes[i]; } }
    public sealed class Layer
    {
        public string Key; public int Kind; public double[] Lo, Hi;
        public double Size(int i) { return Hi[i] - Lo[i]; }

        /// Layers, deepest first. At each moment they add up to what the kinds add up to.
        public static List<Layer> Build(Moment[] pts, long total, int max)
        {
            Dictionary<string, long> peak = new Dictionary<string, long>();
            foreach (Moment m in pts) for (int i = 0; i < m.Keys.Length; i++) { long o; peak.TryGetValue(m.Keys[i], out o); peak[m.Keys[i]] = Math.Max(o, m.Bytes[i]); }
            List<string> shown = new List<string>(); foreach (KeyValuePair<string, long> k in peak) if (k.Value >= total * 0.006) shown.Add(k.Key);
            shown.Sort(delegate(string a, string b) { int c = peak[b].CompareTo(peak[a]); return c != 0 ? c : string.CompareOrdinal(a, b); });
            if (shown.Count > max) shown.RemoveRange(max, shown.Count - max);
            List<Layer> all = new List<Layer>(); int n = pts.Length;
            for (int k = 0; k < 7; k++)
            {
                if (k == WhoAteMyRAM.Kinds.Apps) foreach (string s in shown) all.Add(New(s, k, n));
                all.Add(New(k == WhoAteMyRAM.Kinds.Apps ? "rest" : "kind:" + k, k, n));
            }
            for (int i = 0; i < n; i++)
            {
                double sum = 0, at = 0, room = pts[i].Kinds[WhoAteMyRAM.Kinds.Apps]; foreach (string s in shown) sum += pts[i].Of(s);
                double fit = sum > room ? room / sum : 1;
                foreach (Layer l in all)
                {
                    l.Lo[i] = at;
                    at += l.Kind != WhoAteMyRAM.Kinds.Apps ? pts[i].Kinds[l.Kind] : l.Key == "rest" ? Math.Max(0, room - sum) : pts[i].Of(l.Key) * fit;
                    l.Hi[i] = at;
                }
            }
            all.RemoveAll(delegate(Layer l) { for (int i = 0; i < n; i++) if (l.Size(i) > 0) return false; return true; });
            return all;
        }
        static Layer New(string key, int kind, int n) { return new Layer { Key = key, Kind = kind, Lo = new double[n], Hi = new double[n] }; }

        /// Moves label centres apart so that they are at least `gap` from each other. Keeps the order.
        public static double[] Spread(double[] y, double gap, double from, double to)
        {
            for (int i = 0; i < y.Length; i++) y[i] = Math.Max(y[i], i > 0 ? y[i - 1] + gap : from + gap / 2);
            for (int i = y.Length - 1; i >= 0; i--) y[i] = Math.Min(y[i], i < y.Length - 1 ? y[i + 1] - gap : to - gap / 2);
            return y;
        }
    }
}
