// Turns readings into programs, trends and findings, and remembers them across restarts.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WhoAteMyRAM
{
    public sealed class Group { public string Key, Label, Dir; public long Private, PrivWs, Gpu; public double Cpu, Io; public int Handles, Threads; public Verdict Verdict = Verdict.Stable; public List<Proc> Procs = new List<Proc>(); }
    public sealed class Finding { public string Kind, Id, Title, Advice; public int Severity; public string[] Evidence; public double Bytes; public Proc Proc; }
    /// Everything the window shows, taken at one moment.
    public sealed class View
    {
        public Sample Now; public List<Group> Groups; public List<Finding> Findings; public Moment[] Ground; public Dictionary<string, string> Labels;
        public double Cpu; public double[] Cores; public Series CpuLine, CommitLine, KernelLine; public List<Tag> Tags; public List<Zombie> Zombies; public List<Upgrade> Changes; public int Programs; public string Since; // the last three belong to Update Watch
        public Group Group(string key) { foreach (Group g in Groups) if (g.Key == key) return g; return null; }
        public int Serious { get { int n = 0; foreach (Finding f in Findings) if (f.Severity < 2) n++; return n; } }
    }

    public sealed class Engine
    {
        public const int Critical = 0, Warning = 1, Note = 2;
        const long MB = Fmt.MB, GB = Fmt.GB;
        public volatile List<Upgrade> Changes = new List<Upgrade>(); // what updates did, see Updates
        public readonly object Sync = new object(); // held while histories change
        readonly string file;
        Sample last; double cpu, interrupt; double[] cores = new double[0];
        readonly Series cpuLine = new Series(300, 2), commitLine = new Series(300, 2), kernelLine = new Series(300, 2); // CPU in hundredths of a percent
        readonly List<Moment> ground = new List<Moment>(); int groundStep = 2;
        readonly Dictionary<string, string> labels = new Dictionary<string, string>();
        Dictionary<uint, Series> tagLines = new Dictionary<uint, Series>(), savedTags; long savedBoot;
        Dictionary<string, Track> savedTracks = new Dictionary<string, Track>();
        List<Tag> tags = new List<Tag>(); List<Zombie> zombies = new List<Zombie>();

        public Engine(string dir) { file = dir == null ? null : Path.Combine(dir, "history.bin"); Load(); }

        public void Ingest(Sample s)
        {
            lock (Sync)
            {
                int t = (int)Math.Round(s.Time / 1000.0); double dt = last == null ? 0 : (s.Time - last.Time) / 1000.0;
                foreach (Proc p in s.Procs)
                {
                    Track old;
                    if (p.Track.N == 0 && savedTracks != null && savedTracks.TryGetValue(p.Pid + ":" + p.Start, out old)) p.Track = old;
                    p.Rates(dt, Math.Max(1, s.Idle.Length)); p.Track.Add(t, p);
                }
                savedTracks = null; // anything not running now has ended
                if (savedTags != null) { if (Math.Abs(savedBoot - s.BootMs) < 5000) tagLines = savedTags; savedTags = null; } // kernel memory starts from zero at boot
                if (last != null && dt > 0) { CpuUse(last, s); cpuLine.Add(t, (long)(cpu * 100)); }
                commitLine.Add(t, s.CommitUsed); kernelLine.Add(t, s.Nonpaged);
                last = s;
            }
        }
        void CpuUse(Sample a, Sample b)
        {
            double busy = 0, all = 0; cores = new double[b.Idle.Length];
            for (int i = 0; i < cores.Length && i < a.Idle.Length; i++)
            {
                double w = Math.Max(0, b.Busy[i] - a.Busy[i]), id = Math.Max(0, b.Idle[i] - a.Idle[i]);
                busy += w; all += w + id; cores[i] = w + id > 0 ? w / (w + id) * 100 : 0;
            }
            if (all > 0) { cpu = busy / all * 100; interrupt = Math.Max(0, b.Interrupt - a.Interrupt) / all * 100; }
        }
        void Layer(List<Group> byRam)
        {
            int t = (int)(last.Time / 1000), n = ground.Count;
            if (n > 0 && t - ground[n - 1].T < groundStep) return;
            if (n >= 180) { for (int i = n - 1; i > 0; i--) if (i % 2 == 1) ground.RemoveAt(i); groundStep *= 2; if (t - ground[ground.Count - 1].T < groundStep) return; }
            List<Group> top = byRam.Where(delegate(Group g) { return !g.Procs[0].Squeezed; }).Take(16).ToList(); // compressed memory has its own layer
            ground.Add(new Moment { T = t, Kinds = last.Kinds, Keys = top.Select(delegate(Group g) { return g.Key; }).ToArray(), Bytes = top.Select(delegate(Group g) { return g.PrivWs; }).ToArray() });
            foreach (Group g in top) labels[g.Key] = g.Label;
            if (labels.Count > 60) { HashSet<string> used = new HashSet<string>(ground.SelectMany(delegate(Moment m) { return m.Keys; })); foreach (string k in labels.Keys.ToList()) if (!used.Contains(k)) labels.Remove(k); }
        }

        public void SetKernel(int t, List<Tag> now, List<Zombie> z, Dictionary<uint, string[]> drivers)
        {
            lock (Sync)
            {
                for (int i = 0; i < now.Count; i++)
                {
                    Tag g = now[i]; Series s; string[] d;
                    if (!tagLines.TryGetValue(g.Raw, out s) && i < 60) tagLines[g.Raw] = s = new Series(240, 5);
                    if (s != null) { s.Add(t, g.Bytes); g.Trend = s.Analyse(30 * MB, .05); }
                    if (drivers != null && drivers.TryGetValue(g.Raw, out d)) g.Drivers = d;
                    Known.TryGetValue(g.Name, out g.Owner);
                }
                tags = now; if (z != null) zombies = z;
            }
        }
        // Tags whose meaning is documented by Microsoft (pooltag.txt).
        static readonly Dictionary<string, string> Known = new Dictionary<string, string> { { "MmSt", "maps of open files" }, { "HalD", "buffers for hardware transfers" }, { "EtwB", "event tracing buffers" }, { "Ntff", "NTFS file records" }, { "FMfn", "file names kept by filter drivers" }, { "CM25", "the registry" }, { "Toke", "security tokens" }, { "Thre", "threads" }, { "Proc", "processes" }, { "File", "open files" }, { "Even", "events" }, { "NVRM", "NVIDIA graphics driver" } };

        public View View()
        {
            lock (Sync)
            {
                if (last == null) return null;
                Dictionary<string, Group> by = new Dictionary<string, Group>();
                foreach (Proc p in last.Procs)
                {
                    Group g; if (!by.TryGetValue(p.Key, out g)) by[p.Key] = g = new Group { Key = p.Key, Label = p.Label, Dir = p.Dir };
                    g.Private += p.Private; g.PrivWs += p.PrivWs; g.Gpu += p.Gpu; g.Cpu += p.Cpu; g.Io += p.Io; g.Handles += p.Handles; g.Threads += p.Threads; g.Procs.Add(p);
                    Verdict v = p.Verdict; if (v >= Verdict.Suspected && v > g.Verdict) g.Verdict = v;
                }
                List<Group> all = by.Values.ToList(); all.Sort(delegate(Group a, Group b) { return b.PrivWs.CompareTo(a.PrivWs); });
                foreach (Group g in all) if (g.Procs.Count > 1) g.Procs.Sort(delegate(Proc a, Proc b) { return b.PrivWs.CompareTo(a.PrivWs); });
                Layer(all);
                return new View { Now = last, Groups = all, Findings = Findings(), Ground = ground.ToArray(), Labels = new Dictionary<string, string>(labels), Cpu = cpu, Cores = cores,
                    CpuLine = cpuLine.Copy(), CommitLine = commitLine.Copy(), KernelLine = kernelLine.Copy(), Tags = tags, Zombies = zombies, Changes = Changes };
            }
        }

        /// A process younger than its child only reuses the PID; it is not the parent.
        public Proc Parent(Proc p) { foreach (Proc q in last.Procs) if (q.Pid == p.Ppid) return q.Start <= p.Start ? q : null; return null; }

        public List<Finding> Findings()
        {
            List<Finding> all = new List<Finding>(); Sample s = last; double now = s.Time / 1000.0;
            Func<Proc, string> called = delegate(Proc p) { return p.Label + " (" + Owner.Stem(p.Name) + ", PID " + p.Pid + ")"; };
            Action<string, int, string, string[], string, double, Proc> add = delegate(string kind, int sev, string title, string[] ev, string advice, double bytes, Proc p)
            { all.Add(new Finding { Kind = kind, Severity = sev, Title = title, Evidence = ev.Where(delegate(string e) { return e != null; }).ToArray(), Advice = advice, Bytes = bytes, Proc = p, Id = kind + ":" + (p == null ? title : p.Pid + ":" + p.Start) }); };

            foreach (Proc p in s.Procs)
            {
                Trend m = p.Track.Trends[0]; bool own = p.Key == "app:self";
                if (m.Leaking)
                {
                    double hours = m.PerHour > 0 ? (s.CommitLimit - s.CommitUsed) / m.PerHour : 1e9;
                    add("memory-leak", m.Verdict == Verdict.Likely && (m.Growth > GB || hours < 24) ? Critical : Warning, called(p) + (m.Verdict == Verdict.Likely ? " is leaking memory" : " may be leaking memory"),
                        new string[] { "Grew by " + Fmt.Size(m.Growth) + " in " + Fmt.Span(m.Span) + ", about " + Fmt.Size(m.PerHour) + " per hour", m.Reason, "Now holds " + Fmt.Size(p.Private), hours < 72 ? "At this rate the whole system runs out of memory in about " + Fmt.Span(hours * 3600) : null },
                        "Restart it to get the memory back now. If it grows again, update it or report the leak to its developer.", m.Growth, p);
                }
                int[] count = { 0, p.Handles, p.Threads, p.Gdi, p.User };
                for (int k = 1; k < 5; k++)
                {
                    Trend r = p.Track.Trends[k];
                    if (r.Leaking) add(k == 1 ? "handle-leak" : Track.Names[k] + "-leak", Warning, called(p) + " keeps opening " + Track.Names[k] + " without closing them",
                        new string[] { "Up by " + Fmt.Num(r.Growth) + " in " + Fmt.Span(r.Span) + ", now " + Fmt.Num(count[k]), r.Reason }, "Restart it. Each open object also holds kernel memory that is not counted against the program.", 0, p);
                }
                Trend hs = p.Track.Trends[1];
                if (p.Pid > 4 && p.Handles > 10000 && !hs.Leaking)
                    add("handle-count", Warning, called(p) + " holds " + Fmt.Num(p.Handles) + " handles", new string[] { "Most programs stay under 2,000", hs.Verdict == Verdict.Learning ? "Not watched long enough to say whether it is still growing" : "Not growing at the moment" }, "If it has been running for days, a restart releases them.", 0, p);
                if (p.Gdi > 7000 || p.User > 7000)
                    add("gdi-count", Critical, called(p) + " is close to the 10,000 graphics object limit", new string[] { p.Gdi + " GDI and " + p.User + " window objects" }, "Save your work in it and restart it. At the limit it stops drawing or crashes.", 0, p);
                double busy = p.Track.Load(180);
                if (busy > 80 && p.Pid > 4)
                    add("cpu", busy > 300 ? Critical : Warning, called(p) + " has kept the CPU busy for minutes", new string[] { "Average of " + (busy / 100).ToString("0.0") + " cores over the last 3 minutes" }, "Normal while it builds, scans or renders. If it should be doing nothing, restart it.", 0, p);

                bool plain = !own && !p.System && (p.Services == null || p.Services.Length == 0), orphan = false; double age = now - p.Start / 1000.0;
                if (plain && p.Runtime != "" && age > 600 && Parent(p) == null)
                {
                    orphan = true;
                    add("orphan", Warning, called(p) + " was left behind", new string[] { "The program that started it (PID " + p.Ppid + ") has closed", "Running for " + Fmt.Span(age) + ", holding " + Fmt.Size(p.Private), p.Cmd == "" ? null : "Command: " + Short(p.Cmd) },
                        "Usually a dev server or build tool that outlived its terminal or editor. End it if you are not using it.", p.Private, p);
                }
                double idle = p.Track.Load(600);
                if (plain && !orphan && idle >= 0 && idle < 0.5 && p.Private > 200 * MB)
                    add("idle", Note, called(p) + " is doing nothing but holds " + Fmt.Size(p.Private), new string[] { "Used " + idle.ToString("0.00") + "% of one core over the last 10 minutes or more", Fmt.Size(p.PrivWs) + " of it is in RAM right now" }, "Close it if you do not need it.", p.Private, p);
            }

            foreach (IGrouping<string, Proc> same in s.Procs.Where(delegate(Proc p) { return p.Runtime != "" && p.Cmd != "" && p.Key != "app:self"; }).GroupBy(delegate(Proc p) { return p.Cmd + "|" + p.Cwd; }))
            {
                List<Proc> ps = same.ToList(); if (ps.Count < 2) continue;
                HashSet<uint> pids = new HashSet<uint>(ps.Select(delegate(Proc p) { return p.Pid; })), parents = new HashSet<uint>();
                List<Proc> roots = ps.Where(delegate(Proc p) { return !pids.Contains(p.Ppid) && parents.Add(p.Ppid); }).ToList(); // workers of one parent are not duplicates
                if (roots.Count > 1) add("duplicate", Warning, ps[0].Label + " is running " + roots.Count + " times", new string[] { "Same command: " + Short(ps[0].Cmd), "Folder: " + (Owner.Project(ps[0]) == "" ? "unknown" : Owner.Project(ps[0])), "PIDs " + string.Join(", ", roots.Select(delegate(Proc p) { return p.Pid.ToString(); }).ToArray()) },
                    "Keep one and end the others.", roots.Skip(1).Sum(delegate(Proc p) { return p.Private; }), roots[roots.Count - 1]);
            }

            foreach (Upgrade i in Changes)
            {
                Upgrade c = i; if (!c.Heavier) continue; Proc p = s.Procs.Where(delegate(Proc x) { return x.Key == c.Key; }).OrderByDescending(delegate(Proc x) { return x.Private; }).FirstOrDefault();
                add("update", c.Sure ? Warning : Note, c.Label + (c.Sure ? " is " : " may be ") + c.Percent + "% heavier since version " + c.To, new string[] {
                    "Typically held " + Fmt.Size(c.Before) + " over " + c.DaysBefore + " days before, and " + Fmt.Size(c.After) + " over " + c.DaysAfter + " days since", "Version " + c.To + " was first seen on " + c.Date + ", after " + c.From + (c.Now != c.To ? ". It is now at " + c.Now : ""),
                    c.Agree == 1 ? "Even its lightest day since was above its heaviest day before" : "Nearly every day since was above the days before", c.OtherWork },
                    c.Sure ? "A restart does not help if the update is the cause. Look for a newer version, or send these numbers to its developer." : "Use it as usual. More days of use will show whether the update is the cause.", c.After - c.Before, p); all[all.Count - 1].Id = "update:" + c.Key + ":" + c.To;
            }
            long pool = s.Nonpaged + s.Paged; double share = (double)pool / s.Total;
            Func<Tag, string> line = delegate(Tag g) { return Fmt.Size(g.Bytes) + " under tag \"" + g.Name.Trim() + "\"" + (g.Owner != null ? ": " + g.Owner : "") + (g.Drivers.Length > 0 ? " (" + string.Join(", ", g.Drivers.Take(3).ToArray()) + ")" : ""); };
            if (share > .07) add("kernel-pool", share > .15 ? Critical : share > .1 ? Warning : Note, "The kernel and drivers hold " + Fmt.Size(pool),
                new string[] { Fmt.Size(s.Nonpaged) + " can never leave RAM, " + Fmt.Size(s.Paged) + " can be paged out" }.Concat(tags.Take(4).Select(line)).ToArray(), "This is invisible in program lists. If one driver dominates, update that driver. A restart frees it.", pool, null);
            foreach (Tag g in tags) if (g.Trend != null && g.Trend.Leaking)
                add("driver-leak", g.Trend.Growth > 300 * MB ? Critical : Warning, "Kernel memory tagged \"" + g.Name.Trim() + "\" keeps growing", new string[] { line(g), "Up " + Fmt.Size(g.Trend.Growth) + " in " + Fmt.Span(g.Trend.Span), g.Trend.Reason }, "Update the driver named here. Only a restart returns the memory.", g.Trend.Growth, null);
            foreach (IGrouping<string, Zombie> z in zombies.GroupBy(delegate(Zombie x) { return x.Name; }))
            {
                int n = z.Count(); if (n < 10) continue;
                string[] from = z.Select(delegate(Zombie x) { return x.Parent; }).Where(delegate(string x) { return !string.IsNullOrEmpty(x); }).Distinct().Take(3).ToArray();
                add("zombie", n >= 100 ? Warning : Note, n + " finished copies of " + Owner.Stem(z.Key) + " were never released", new string[] { "They have exited, but another program still holds a handle to them", from.Length > 0 ? "Started by " + string.Join(", ", from) : "The program that started them has closed" }, "Restarting the program that started them usually releases them. Each one costs kernel memory.", 0, null);
            }
            double commit = (double)s.CommitUsed / s.CommitLimit, avail = (double)s.Available / s.Total;
            if (commit > .85) add("commit", commit > .95 ? Critical : Warning, "Programs have reserved " + Math.Round(commit * 100) + "% of all memory Windows can promise", new string[] { Fmt.Size(s.CommitUsed) + " of " + Fmt.Size(s.CommitLimit) + " (RAM plus page file)" }, "At 100% programs crash, even if RAM looks free. Close the largest program or enlarge the page file.", 0, null);
            if (avail < .1) add("pressure", avail < .05 ? Critical : Warning, "Only " + Fmt.Size(s.Available) + " of RAM is available", new string[] { "The system is moving memory to disk, which makes everything slower" }, "Close the largest program in the list.", 0, null);
            if (interrupt > 5) add("interrupts", Warning, "Drivers are using " + interrupt.ToString("0.0") + "% of the CPU", new string[] { "Time spent in hardware interrupts, which no program list shows" }, "Often a network, audio, USB or storage driver. Update drivers and unplug devices one at a time.", 0, null);
            return all.OrderBy(delegate(Finding f) { return f.Severity; }).ThenByDescending(delegate(Finding f) { return f.Bytes; }).ToList();
        }
        static string Short(string s) { return s.Length > 160 ? s.Substring(0, 160) : s; }

        public static string Report(View v)
        {
            string[] sev = { "critical", "warning", "note" }; StringBuilder b = new StringBuilder(); Sample s = v.Now;
            b.AppendLine("# WhoAteMyRAM report, " + DateTime.Now.ToString("g")).AppendLine().AppendLine("RAM " + Fmt.Size(s.Total) + ", available " + Fmt.Size(s.Available) + ". Reserved by programs " + Fmt.Size(s.CommitUsed) + " of " + Fmt.Size(s.CommitLimit) + ". CPU " + Fmt.Pct(v.Cpu) + ".").AppendLine().AppendLine("## Where the RAM is").AppendLine();
            for (int k = 0; k < 7; k++) b.AppendLine("- " + Kinds.Label[k] + ": " + Fmt.Size(s.Kinds[k]));
            b.AppendLine().AppendLine("## Findings").AppendLine();
            foreach (Finding f in v.Findings) { b.AppendLine("### " + f.Title + " (" + sev[f.Severity] + ")").AppendLine(); foreach (string e in f.Evidence) b.AppendLine("- " + e); b.AppendLine().AppendLine(f.Advice).AppendLine(); }
            b.AppendLine("## Largest programs").AppendLine().AppendLine("| Program | In RAM | Reserved | CPU | Processes |").AppendLine("|---|---|---|---|---|");
            foreach (Group g in v.Groups.Take(25)) b.AppendLine("| " + g.Label.Replace('|', '/') + " | " + Fmt.Size(g.PrivWs) + " | " + Fmt.Size(g.Private) + " | " + Fmt.Pct(g.Cpu) + " | " + g.Procs.Count + " |");
            b.AppendLine().AppendLine("## Kernel memory by tag").AppendLine();
            foreach (Tag g in v.Tags.Take(15)) b.AppendLine("- " + g.Name.Trim() + ": " + Fmt.Size(g.Bytes) + " " + g.Owner + " " + string.Join(", ", g.Drivers.Take(2).ToArray()));
            return b.ToString();
        }

        const int Format = 1;
        public void Save()
        {
            if (file == null || last == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            lock (Sync)
                using (BinaryWriter w = new BinaryWriter(File.Create(file + ".tmp")))
                {
                    List<Proc> ps = last.Procs.Where(delegate(Proc p) { return p.Private > 10 * MB || p.Handles > 1000; }).ToList();
                    w.Write(Format); w.Write(last.BootMs); w.Write(ps.Count);
                    foreach (Proc p in ps) { w.Write(p.Pid + ":" + p.Start); p.Track.Save(w); }
                    w.Write(tagLines.Count); foreach (KeyValuePair<uint, Series> k in tagLines) { w.Write(k.Key); k.Value.Save(w); }
                }
            if (File.Exists(file)) File.Replace(file + ".tmp", file, null); else File.Move(file + ".tmp", file);
        }
        void Load()
        {
            if (file == null || !File.Exists(file)) return;
            try
            {
                using (BinaryReader r = new BinaryReader(File.OpenRead(file)))
                {
                    if (r.ReadInt32() != Format) return;
                    savedBoot = r.ReadInt64();
                    Dictionary<string, Track> t = new Dictionary<string, Track>(); Dictionary<uint, Series> g = new Dictionary<uint, Series>();
                    for (int n = r.ReadInt32(); n > 0; n--) t[r.ReadString()] = Track.Load(r);
                    for (int n = r.ReadInt32(); n > 0; n--) { uint k = r.ReadUInt32(); g[k] = Series.Load(r, 240); }
                    savedTracks = t; savedTags = g;
                }
            }
            catch (IOException) { } catch (InvalidDataException) { } catch (UnauthorizedAccessException) { } // damaged or unreadable: start fresh
        }
    }
}
