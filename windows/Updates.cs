// Update Watch: compares how much memory a program holds before and after an update.
// Keeps one short line for each program and day, only on this computer.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace WhoAteMyRAM
{
    /// What one version of a program held on one day. A past day keeps only its middle value.
    public sealed class Seen { public string Day, Key, Version, Label; public int Count; public List<int> Mb = new List<int>(), Procs = new List<int>(); }
    public enum Effect { Learning, Same, MaybeLighter, Lighter, MaybeHeavier, Heavier }
    /// An update and what it did. Agree: how often a day after it was heavier than a day before it, from 0 to 1.
    public sealed class Upgrade
    {
        public string Key, Label, From, To, Now, Day; public Effect Effect; public double Before, After, Agree; public int DaysBefore, DaysAfter, ProcsBefore, ProcsAfter, Split; public double[] Bars;
        public bool Heavier { get { return Effect == Effect.Heavier || Effect == Effect.MaybeHeavier; } }
        public bool Lighter { get { return Effect == Effect.Lighter || Effect == Effect.MaybeLighter; } }
        public bool Sure { get { return Effect == Effect.Heavier || Effect == Effect.Lighter; } }
        public int Percent { get { return Before > 0 ? (int)Math.Round(Math.Abs(After - Before) / Before * 100) : 0; } }
        public string Date { get { return DateTime.ParseExact(Day, Updates.Form, CultureInfo.InvariantCulture).ToString("d MMMM", CultureInfo.InvariantCulture); } }
        public string Verdict { get { return Effect == Effect.Learning ? "Still learning" : Effect == Effect.Same ? "No clear change" : (Sure ? "" : "Maybe ") + Percent + "% " + (Heavier ? "heavier" : "lighter"); } }
        public string OtherWork { get { return Updates.Unlike(ProcsBefore, ProcsAfter) ? "It ran " + Fmt.Plural(ProcsBefore, "process").Replace("processs", "processes") + " before and " + ProcsAfter + " since, so part of this can be different work" : null; } }
    }

    public sealed class Updates
    {
        public const string Form = "yyyy-MM-dd"; public const int Maybe = 4, Certain = 7;
        const int Window = 14, Enough = 6, News = 30, Keep = 60, Smallest = 30, Settled = 600; // days, readings of 5 minutes, days, days, MB, seconds
        const double Step = 50, Share = .15;
        public readonly List<Seen> List = new List<Seen>(); readonly string file;

        public Updates(string dir)
        {
            file = Path.Combine(dir, "updates.txt");
            try { foreach (string l in File.ReadAllLines(file)) { Seen s = Read(l); if (s != null) List.Add(s); } } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        static Seen Read(string line)
        {
            string[] f = line.Split('|'); DateTime d; int n; if (f.Length != 7 || !DateTime.TryParseExact(f[0], Form, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) || !int.TryParse(f[4], out n) || n < 1) return null;
            List<int> mb = Numbers(f[5]), procs = Numbers(f[6]); return mb == null || procs == null ? null : new Seen { Day = f[0], Key = f[1], Version = f[2], Label = f[3], Count = n, Mb = mb, Procs = procs };
        }
        static List<int> Numbers(string s) { List<int> l = new List<int>(); int n; foreach (string i in s.Split(',')) if (int.TryParse(i, out n) && n >= 0) l.Add(n); else return null; return l; }
        static string Clean(string s) { return s.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ').Trim(); }

        /// Adds one reading of every program that has settled. `version` answers "" if it cannot tell.
        public void Note(List<Group> groups, DateTime now, Func<Proc, string> version)
        {
            string today = now.ToString(Form, CultureInfo.InvariantCulture), oldest = now.AddDays(-Keep).ToString(Form, CultureInfo.InvariantCulture); double ms = (now.ToUniversalTime() - new DateTime(1970, 1, 1)).TotalMilliseconds;
            List.RemoveAll(i => string.CompareOrdinal(i.Day, oldest) < 0);
            foreach (Seen i in List) if (i.Day != today && i.Mb.Count > 1) { i.Mb = new List<int> { Middle(i.Mb) }; i.Procs = new List<int> { Middle(i.Procs) }; }
            foreach (Group g in groups)
            {
                if (!g.Key.StartsWith("app:") || g.Key == "app:self" || g.Private < Smallest * Fmt.MB) continue;
                List<Proc> own = g.Procs.Where(p => !p.System && "app:" + Owner.Stem(p.Name).ToLowerInvariant() == g.Key).ToList(); // a web view inside the program has a version of its own
                if (own.Count == 0 || ms - own.Min(p => p.Start) < Settled * 1000) continue;
                string[] v = own.GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).Select(p => Clean(version(p.OrderBy(i => i.Start).First()) ?? "")).Distinct().ToArray(); if (v.Length != 1 || v[0] == "") continue;
                Seen s = List.FirstOrDefault(i => i.Day == today && i.Key == g.Key && i.Version == v[0]); if (s == null) List.Add(s = new Seen { Day = today, Key = g.Key, Version = v[0] });
                s.Label = Clean(g.Label); s.Count++; s.Mb.Add((int)(g.Private / Fmt.MB)); s.Procs.Add(g.Procs.Count);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)); string tmp = file + ".tmp";
            File.WriteAllLines(tmp, List.Select(i => string.Join("|", new string[] { i.Day, i.Key, i.Version, i.Label, i.Count.ToString(CultureInfo.InvariantCulture), string.Join(",", i.Mb), string.Join(",", i.Procs) })));
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }

        public int Programs { get { return List.Select(i => i.Key).Distinct().Count(); } }
        public string Since { get { return List.Count == 0 ? null : List.Min(i => i.Day); } }
        /// The updates of the last 30 days: heavier programs first, then lighter ones, then the rest.
        public List<Upgrade> Changes(DateTime now)
        {
            return List.GroupBy(i => i.Key).Select(i => Compare(i.ToList(), now)).Where(c => c != null).OrderByDescending(c => c.Heavier ? 4 : c.Lighter ? 3 : (int)c.Effect).ThenByDescending(c => c.Sure).ThenByDescending(c => Math.Abs(c.After - c.Before)).ToList();
        }

        /// Judges the updates of one program, oldest day first, and returns the one that made the clearest step,
        /// or else the latest one. Null if there was none.
        public static Upgrade Compare(List<Seen> all, DateTime now)
        {
            string news = now.AddDays(-News).ToString(Form, CultureInfo.InvariantCulture); Upgrade best = null, latest = null;
            for (int i = 1; i < all.Count; i++)
            {
                if (all[i].Version == all[i - 1].Version || string.CompareOrdinal(all[i].Day, news) < 0) continue;
                HashSet<string> old = new HashSet<string>(all.Take(i).Select(d => d.Version)); if (all.Skip(i).Any(d => old.Contains(d.Version))) continue; // used side by side
                List<Seen> a = all.Take(i).Where(d => d.Count >= Enough).ToList(), b = all.Skip(i).Where(d => d.Count >= Enough).ToList(); a = a.Skip(a.Count - Window).ToList(); b = b.Skip(b.Count - Window).ToList();
                Upgrade c = Judge(a, b); c.Key = all[i].Key; c.Label = all[all.Count - 1].Label; c.From = all[i - 1].Version; c.To = all[i].Version; c.Now = all[all.Count - 1].Version; c.Day = all[i].Day; latest = c;
                if (c.Effect > Effect.Same && (best == null || Rank(c) > Rank(best))) best = c;
            }
            return best ?? latest;
        }
        static double Rank(Upgrade c) { return (c.Sure ? 10 : 0) + Math.Abs(c.Agree - .5) * 10 + Math.Min(.9, Math.Abs(c.After - c.Before) / Math.Max(1, c.After + c.Before)); }
        static Upgrade Judge(List<Seen> a, List<Seen> b)
        {
            List<int> x = a.Select(d => Middle(d.Mb)).ToList(), y = b.Select(d => Middle(d.Mb)).ToList();
            Upgrade c = new Upgrade { DaysBefore = a.Count, DaysAfter = b.Count, Split = a.Count, Bars = x.Concat(y).Select(m => (double)m * Fmt.MB).ToArray(), Agree = .5 };
            if (a.Count > 0) { c.Before = (double)Middle(x) * Fmt.MB; c.ProcsBefore = Middle(a.Select(d => Middle(d.Procs)).ToList()); } if (b.Count > 0) { c.After = (double)Middle(y) * Fmt.MB; c.ProcsAfter = Middle(b.Select(d => Middle(d.Procs)).ToList()); }
            if (a.Count < Maybe || b.Count < Maybe) return c; c.Effect = Effect.Same;
            double wins = 0; foreach (int p in x) foreach (int q in y) wins += q > p ? 1 : q == p ? .5 : 0; c.Agree = wins / (x.Count * y.Count);
            int before = Middle(x), after = Middle(y), step = after - before; double agree = Math.Max(c.Agree, 1 - c.Agree);
            if (Math.Abs(step) < Math.Max(Step, before * Share) || agree < .9 || (c.Agree > .5) != (step > 0)) return c;
            int sharp = Middle(y.Take(3).ToList()) - Middle(x.Skip(x.Count - 3).ToList()); if ((double)sharp / step < .5) return c; // it was changing anyway
            bool sure = a.Count >= Certain && b.Count >= Certain && agree >= .95 && !Unlike(c.ProcsBefore, c.ProcsAfter);
            c.Effect = step > 0 ? sure ? Effect.Heavier : Effect.MaybeHeavier : sure ? Effect.Lighter : Effect.MaybeLighter; return c;
        }
        /// True if the number of processes changed so much that the program may be doing different work.
        public static bool Unlike(int a, int b) { return Math.Abs(a - b) >= 2 && Math.Max(a, b) > 1.25 * Math.Min(a, b); }
        static int Middle(List<int> l) { List<int> s = new List<int>(l); s.Sort(); return s[s.Count / 2]; }
    }
}
