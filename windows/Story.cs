// The plain answers: who ate the RAM, and who took or gave back memory lately.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WhoAteMyRAM
{
    public static class Answer
    {
        /// The program to blame: the largest one, if it holds at least a tenth of all RAM. Null if nobody stands out.
        public static Group Eater(IEnumerable<Group> all, long total)
        {
            Group best = null;
            foreach (Group g in all) if (g.Key != "app:self" && !(g.Procs.Count > 0 && g.Procs.All(p => p.System)) && (best == null || g.PrivWs > best.PrivWs)) best = g;
            return best != null && best.PrivWs >= total / 10 ? best : null;
        }
        /// A name that is fit to share: "node: client-project" would tell others what you work on.
        public static string Public(Group g) { Match m = Regex.Match(g.Label ?? "", @"^([\w.+-]+): "); return m.Success && m.Groups[1].Value != "Service" ? m.Groups[1].Value : g.Label; }
    }

    /// One program that took or gave back a lot of memory.
    public sealed class Change
    {
        public string Key; public long Bytes; public int From, To;
        /// Finds swings in both directions and ignores wobble smaller than the limit. Newest first.
        public static List<Change> Find(Moment[] m, long total)
        {
            long limit = Math.Max(500 * Fmt.MB, total * 3 / 100); List<Change> r = new List<Change>();
            foreach (string key in m.SelectMany(i => i.Keys).Distinct())
            {
                if (key == "app:self") continue; long[] v = m.Select(i => i.Of(key)).ToArray(); int lo = 0, hi = 0, way = 0;
                for (int i = 1; i < v.Length; i++)
                {
                    if (way <= 0 && v[i] <= v[lo]) lo = i; if (way >= 0 && v[i] >= v[hi]) hi = i;
                    if (way <= 0 && v[i] - v[lo] >= limit) { if (way < 0) Add(r, key, m, v, hi, lo); way = 1; hi = i; }
                    else if (way >= 0 && v[hi] - v[i] >= limit) { if (way > 0) Add(r, key, m, v, lo, hi); way = -1; lo = i; }
                }
                if (way > 0) Add(r, key, m, v, lo, hi); else if (way < 0) Add(r, key, m, v, hi, lo);
            }
            return r.OrderByDescending(c => c.To).ToList();
        }
        static void Add(List<Change> r, string key, Moment[] m, long[] v, int a, int b)
        {
            long all = v[b] - v[a], near = Math.Abs(all) / 20; int from = a, to = b; // cut off the flat parts before and after
            for (int i = a; i < b; i++) if (Math.Abs(v[i] - v[a]) <= near) from = i;
            for (int i = b; i > from; i--) if (Math.Abs(v[i] - v[b]) <= near) to = i;
            r.Add(new Change { Key = key, Bytes = all, From = m[from].T, To = m[to].T });
        }
    }
}
