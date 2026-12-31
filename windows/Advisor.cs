// Finds what runs or sits on this computer without being used. It only suggests: nothing is stopped before the user agrees.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WhoAteMyRAM
{
    /// One suggestion. Safe ones are ticked from the start; the others are the user's choice.
    public sealed class Tip { public string Id, Title, Why, Loses; public bool Safe; public long Ram; public Svc Svc; public Proc Proc; public Starter Start; }
    public sealed class Unused { public string Name, Dir; public long Size; public DateTime? Last; }
    public sealed class Advice { public List<Tip> Tips = new List<Tip>(); public List<Unused> Unused = new List<Unused>(); public List<Svc> KeptOff = new List<Svc>(); }

    /// What the suggestions are based on.
    public sealed class Facts
    {
        public List<Svc> Services = new List<Svc>(); public List<Proc> Procs = new List<Proc>(); public List<Finding> Findings = new List<Finding>(); public List<Starter> Starters = new List<Starter>();
        public HashSet<uint> Connected = new HashSet<uint>(); public bool Printer; // programs with an open network connection
        public Func<uint, long> Ram; public Func<Proc, bool> HasWindow; public Func<string, bool> Needed; public Func<string, DateTime?> LastUsed;
    }

    public static class Advisor
    {
        sealed class Rule { public Regex Name; public string Why, Loses; public bool Safe, Server; }
        static Rule R(string name, bool safe, string why, string loses, bool server = false) { return new Rule { Name = new Regex("^(" + name + ")$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), Safe = safe, Why = why, Loses = loses, Server = server }; }
        // Only services named here are ever suggested. Updaters, security, drivers, search and SysMain are left out on purpose: stopping those does harm or makes the computer slower.
        static readonly Rule[] Rules = {
            R("diagtrack", true, "Sends usage data to Microsoft.", "Nothing you use depends on it."),
            R("hptouchpointanalyticsservice|nvtelemetrycontainer", true, "Collects usage data for the maker of your computer or graphics card.", "Nothing you use depends on it."),
            R("retaildemo", true, "Runs the demo mode for computers in shops.", "Nothing you use depends on it."),
            R("mapsbroker", true, "Updates offline maps.", "Offline maps are no longer updated."),
            R("fax", false, "Sends and receives faxes.", "Faxing stops working."),
            R("wmpnetworksvc", false, "Shares the Windows Media Player library on your network.", "Other devices no longer see that library."),
            R("xblauthmanager|xblgamesave|xboxnetapisvc", false, "Belongs to Xbox games.", "Xbox sign-in, saved games or multiplayer stop working."),
            R("hpprintscandoctorservice|hpdiagscap", false, "Waits for an HP repair or test tool to be opened.", "HP's printer repair or hardware tests may not work."),
            R("ultraviewservice|teamviewer|anydesk|rustdesk", false, "Lets other people connect to this computer.", "Nobody can reach this computer from outside, and a session that is open now ends."),
            R("postgresql.*|mysql.*|mariadb.*|mongodb.*|mssql\\$.*|mssqlserver|redis.*", false, "A database server. No program is connected to it now.", "Projects that use this database cannot connect until you turn it on again.", true) };

        public static bool RealPrinter(string name) { return !Regex.IsMatch(name ?? "", @"\b(pdf|xps|onenote|fax|generic / text only)\b", RegexOptions.IgnoreCase); }

        public static List<Tip> Find(Facts f)
        {
            List<Tip> all = new List<Tip>();
            foreach (Svc s in f.Services)
            {
                if (!s.CanStop || s.Start == 4) continue; Rule r = Rules.FirstOrDefault(i => i.Name.IsMatch(s.Name));
                if (r == null && s.Name.Equals("Spooler", StringComparison.OrdinalIgnoreCase) && !f.Printer) r = new Rule { Why = "Prints documents, but no printer is set up.", Loses = "Printing stops working, also \u201CPrint to PDF\u201D." };
                if (r == null || r.Server && f.Connected.Contains(s.Pid) || f.Needed(s.Name)) continue;
                all.Add(new Tip { Id = "service:" + s.Name, Title = s.Title, Why = r.Why, Loses = r.Loses, Safe = r.Safe, Ram = f.Ram(s.Pid), Svc = s });
            }
            Dictionary<uint, Proc> by = new Dictionary<uint, Proc>(); foreach (Proc p in f.Procs) by[p.Pid] = p;
            foreach (Finding i in f.Findings)
            {
                Proc p = i.Proc, up; if (p == null || i.Kind != "idle" && i.Kind != "orphan") continue; bool left = i.Kind == "orphan";
                if (!left)
                {
                    if (by.TryGetValue(p.Ppid, out up) && up.Name == p.Name || !f.HasWindow(p)) continue; // a tab or helper of a program in use, or something nobody can judge from outside
                    DateTime? used = f.LastUsed(p.Path); if (used != null && DateTime.Now - used.Value < TimeSpan.FromHours(1)) continue;
                }
                all.Add(new Tip { Id = "program:" + p.Pid + ":" + p.Start, Title = p.Label, Proc = p, Ram = p.PrivWs, Why = left ? "Was left behind by a program that has closed." : "Open, but has done nothing for at least 10 minutes.", Loses = left ? "It ends at once. Unsaved work in it is lost." : "It is asked to close, so it can still offer to save your work." });
            }
            foreach (Starter s in f.Starters)
            {
                if (!s.Mine || !s.Enabled || s.Name.StartsWith("WhoAteMyRAM", StringComparison.OrdinalIgnoreCase)) continue; string exe = Owner.Base(App.ExeOf(s.Command));
                all.Add(new Tip { Id = "start:" + s.Source + ":" + s.Id, Title = s.Name + " at sign-in", Start = s, Ram = f.Procs.Where(p => p.Name.Equals(exe, StringComparison.OrdinalIgnoreCase)).Sum(p => p.PrivWs), Why = "Starts every time you sign in.", Loses = "You open it yourself when you need it. It keeps running for now." });
            }
            return all.OrderByDescending(t => t.Safe).ThenByDescending(t => t.Ram).ToList();
        }

        public static Facts Gather(List<Proc> procs, List<Finding> findings, Func<string, DateTime?> lastUsed)
        {
            Dictionary<uint, long> ram = new Dictionary<uint, long>(); foreach (Proc p in procs) ram[p.Pid] = p.PrivWs; HashSet<uint> on = Probe.Connected(); Dictionary<uint, string> name = new Dictionary<uint, string>(); foreach (Proc p in procs) name[p.Pid] = p.Name;
            foreach (Proc p in procs) { string up; if (on.Contains(p.Pid) && name.TryGetValue(p.Ppid, out up) && up == p.Name) on.Add(p.Ppid); } // database servers hand each connection to a child
            bool printer = true; try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Devices")) printer = k == null || k.GetValueNames().Any(RealPrinter); } catch (Exception) { }
            return new Facts { Services = WhoAteMyRAM.Services.List(), Procs = procs, Findings = findings, Starters = Probe.Startup(), Connected = on, Printer = printer, LastUsed = lastUsed, HasWindow = p => Probe.Window(p) != IntPtr.Zero,
                Ram = p => { long b; return ram.TryGetValue(p, out b) ? b : 0; }, Needed = n => { List<string> d = WhoAteMyRAM.Services.Dependents(n); return d == null || d.Count > 0; } };
        }

        const int Long = 45; // days
        static readonly Regex Helper = new Regex(@"^(unins|setup|install|update|.*(uninstall|installer|updater|setup))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Part = new Regex(@"\b(python|java|jdk|jre|node\.js|\.net|sdk|runtime|redistributable|driver|git|composer)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); // other programs use these without opening them
        static bool Inside(string file, string dir) { return file != null && file.StartsWith(dir + @"\", StringComparison.OrdinalIgnoreCase); }
        /// Installed programs that nobody opened for a long time. With a record the date is known; without one the program must have been here long enough, have a Start menu entry and be no command-line tool.
        public static List<Unused> Unopened(IEnumerable<Installed> apps, Dictionary<string, DateTime> used, IEnumerable<string> running, DateTime now)
        {
            List<string> run = running.Where(p => !string.IsNullOrEmpty(p)).ToList(); List<Unused> all = new List<Unused>(); HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Installed a in apps)
            {
                if (a.Dir == null || a.Dir.Length < 4 || now - a.Since < TimeSpan.FromDays(Long) || !seen.Add(a.Dir) || run.Any(p => Inside(p, a.Dir))) continue; DateTime? last = null;
                foreach (KeyValuePair<string, DateTime> u in used) if (Inside(u.Key, a.Dir) && !Helper.IsMatch(Owner.Base(u.Key)) && (last == null || u.Value > last)) last = u.Value;
                if (last == null ? a.Menu && !a.OnPath && !Part.IsMatch(a.Name) : now - last.Value > TimeSpan.FromDays(Long)) all.Add(new Unused { Name = a.Name, Dir = a.Dir, Size = a.Size, Last = last });
            }
            return all.OrderByDescending(u => u.Last != null).ThenBy(u => u.Last).ThenByDescending(u => u.Size).ToList();
        }
    }

    /// A program from the list in Settings, Apps.
    public sealed class Installed
    {
        public string Name, Dir; public long Size; public DateTime Since; public bool Menu, OnPath;
        public static List<Installed> All()
        {
            List<Installed> all = new List<Installed>(); List<string> menu = Shortcuts(); string[] path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(p => p.Trim().TrimEnd('\\') + "\\").ToArray();
            string[] shared = new Environment.SpecialFolder[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.CommonApplicationData }.Select(f => Environment.GetFolderPath(f)).ToArray();
            foreach (RegistryKey root in new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser }) foreach (string sub in new string[] { @"Software\Microsoft\Windows\CurrentVersion\Uninstall", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                using (RegistryKey k = root.OpenSubKey(sub)) if (k != null) foreach (string id in k.GetSubKeyNames())
                    try
                    {
                        using (RegistryKey a = k.OpenSubKey(id))
                        {
                            string name = a.GetValue("DisplayName") as string; if (string.IsNullOrEmpty(name) || name == "WhoAteMyRAM" || Equals(a.GetValue("SystemComponent"), 1) || a.GetValue("ParentKeyName") != null) continue;
                            string dir = ((a.GetValue("InstallLocation") as string) ?? "").Trim().Trim('"').Replace('/', '\\'); if (dir == "") { string icon = App.ExeOf((a.GetValue("DisplayIcon") as string) ?? ""); if (icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) dir = Path.GetDirectoryName(icon); }
                            dir = (dir ?? "").TrimEnd('\\'); if (dir.Length < 4 || shared.Contains(dir, StringComparer.OrdinalIgnoreCase) || dir.StartsWith(Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dir)) continue;
                            DateTime since; if (!DateTime.TryParseExact(a.GetValue("InstallDate") as string, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out since)) since = Directory.GetCreationTime(dir);
                            object kb = a.GetValue("EstimatedSize"); all.Add(new Installed { Name = name, Dir = dir, Since = since, Size = kb is int ? (uint)(int)kb * 1024L : 0, Menu = menu.Any(m => m.StartsWith(dir + @"\", StringComparison.OrdinalIgnoreCase)), OnPath = path.Any(p => p.StartsWith(dir + @"\", StringComparison.OrdinalIgnoreCase)) });
                        }
                    }
                    catch (Exception) { } // one unreadable entry must not hide the others
            return all;
        }
        static List<string> Shortcuts()
        {
            List<string> all = new List<string>(); dynamic sh = null;
            foreach (Environment.SpecialFolder f in new Environment.SpecialFolder[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
                try { foreach (string l in Directory.GetFiles(Environment.GetFolderPath(f), "*.lnk", SearchOption.AllDirectories)) { if (sh == null) sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); string t = sh.CreateShortcut(l).TargetPath; if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) all.Add(t); } }
                catch (Exception) { }
            if (sh != null) Marshal.FinalReleaseComObject(sh); return all;
        }
    }

    /// When programs were last opened: from the records Windows keeps, and from what this app saw in front while it was running. Only program paths and times, and only on this computer.
    public sealed class Usage
    {
        readonly string file; readonly Dictionary<string, DateTime> seen = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase); const string Form = "yyyy-MM-dd HH:mm";
        public Usage(string dir)
        {
            file = Path.Combine(dir, "usage.txt"); DateTime t;
            try { foreach (string l in File.ReadAllLines(file)) { int i = l.LastIndexOf('|'); if (i > 0 && DateTime.TryParseExact(l.Substring(i + 1), Form, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) seen[l.Substring(0, i)] = t; } } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        public void Note(string path) { if (!string.IsNullOrEmpty(path)) lock (seen) seen[path] = DateTime.Now; }
        public DateTime? Last(string path) { DateTime t; lock (seen) return path != null && seen.TryGetValue(path, out t) ? t : (DateTime?)null; }
        public void Save() { string[] l; lock (seen) l = seen.Where(s => DateTime.Now - s.Value < TimeSpan.FromDays(730)).Select(s => s.Key + "|" + s.Value.ToString(Form, CultureInfo.InvariantCulture)).ToArray(); if (l.Length > 0) File.WriteAllLines(file, l); }
        public Dictionary<string, DateTime> All() { Dictionary<string, DateTime> all = Windows(); lock (seen) foreach (KeyValuePair<string, DateTime> s in seen) Newer(all, s.Key, s.Value); return all; }

        static void Newer(Dictionary<string, DateTime> d, string path, DateTime t) { DateTime o; if (!d.TryGetValue(path, out o) || t > o) d[path] = t; }
        public static Dictionary<string, DateTime> Windows()
        {
            Dictionary<string, DateTime> all = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            try { all = Pca(File.ReadAllLines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"appcompat\pca\PcaAppLaunchDic.txt"))); } catch (IOException) { } catch (UnauthorizedAccessException) { } // Windows 11
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count"))
                    if (k != null) foreach (string n in k.GetValueNames()) { KeyValuePair<string, DateTime> u = Assist(n, k.GetValue(n) as byte[]); if (u.Key != null) Newer(all, u.Key, u.Value); }
            }
            catch (Exception) { }
            return all;
        }
        /// Lines like "C:\folder\program.exe|2026-01-31 12:00:00.000", in UTC.
        public static Dictionary<string, DateTime> Pca(string[] lines)
        {
            Dictionary<string, DateTime> all = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase); DateTime t;
            foreach (string l in lines) { int i = l.IndexOf('|'); if (i > 0 && DateTime.TryParse(l.Substring(i + 1), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out t)) Newer(all, l.Substring(0, i), t); }
            return all;
        }
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
        /// The Start menu's own counter: the path is written in ROT13 and can begin with the number of a known folder; the time is at byte 60.
        public static KeyValuePair<string, DateTime> Assist(string name, byte[] data)
        {
            KeyValuePair<string, DateTime> none = new KeyValuePair<string, DateTime>(); if (data == null || data.Length < 68) return none; long at = BitConverter.ToInt64(data, 60); if (at <= 0) return none;
            StringBuilder b = new StringBuilder(); foreach (char c in name) b.Append(c >= 'a' && c <= 'z' ? (char)((c - 'a' + 13) % 26 + 'a') : c >= 'A' && c <= 'Z' ? (char)((c - 'A' + 13) % 26 + 'A') : c); string p = b.ToString(); Guid id;
            if (p.Length > 39 && p[0] == '{' && Guid.TryParse(p.Substring(0, 38), out id)) { IntPtr s; if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out s) != 0) return none; p = Marshal.PtrToStringUni(s) + p.Substring(38); Marshal.FreeCoTaskMem(s); }
            if (p.Length < 4 || p[1] != ':' || !p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return none;
            try { return new KeyValuePair<string, DateTime>(p, DateTime.FromFileTimeUtc(at).ToLocalTime()); } catch (ArgumentOutOfRangeException) { return none; }
        }
    }
}
