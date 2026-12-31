// Windows services: list them, say what stopping one means, and stop or start one.
// WhoAteMyRAM itself never runs as administrator. Each change runs in its own short-lived PowerShell, which Windows asks the user to allow.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WhoAteMyRAM
{
    public sealed class Svc
    {
        public string Name = "", Title = "", About = "", Path = "", Maker = ""; public uint Pid; public int State, Start, Accepts;
        public bool Running { get { return State == 4; } }
        public bool Stopped { get { return State == 1; } }
        public bool CanStop { get { return Running && (Accepts & 1) != 0; } }
        public bool CanStart { get { return Stopped && Start != 4; } }
        public string Starts { get { return Start == 2 ? "With Windows" : Start == 3 ? "When needed" : Start == 4 ? "Turned off" : ""; } }
        public bool Matches(string q) { foreach (string s in new string[] { Title, Name, Maker, Path, Pid == 0 ? "" : Pid.ToString() }) if (s != null && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true; return false; }
    }

    public static class Services
    {
        const string ADV = "advapi32.dll"; const int NoAccess = 5, Gone = 1060, Cancelled = 1223;
        [DllImport(ADV, CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenSCManagerW(string m, string db, uint access);
        [DllImport(ADV, CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenServiceW(IntPtr m, string name, uint access);
        [DllImport(ADV)] static extern bool CloseServiceHandle(IntPtr h);
        [DllImport(ADV, CharSet = CharSet.Unicode)] static extern bool EnumServicesStatusExW(IntPtr m, int level, int type, int state, IntPtr buf, int size, out int need, out int count, ref int resume, string group);
        [DllImport(ADV, CharSet = CharSet.Unicode)] static extern bool EnumDependentServicesW(IntPtr s, int state, IntPtr buf, int size, out int need, out int count);
        [DllImport(ADV, CharSet = CharSet.Unicode)] static extern bool QueryServiceConfigW(IntPtr s, IntPtr buf, int size, out int need);
        [DllImport(ADV, CharSet = CharSet.Unicode)] static extern bool QueryServiceConfig2W(IntPtr s, int level, IntPtr buf, int size, out int need);
        [DllImport(ADV)] static extern bool QueryServiceStatus(IntPtr s, int[] status);
        const uint Config = 1, Status = 4, Depend = 8, MayStart = 0x10, MayStop = 0x20;

        static T With<T>(string name, uint access, Func<IntPtr, T> f, T otherwise)
        {
            IntPtr m = OpenSCManagerW(null, null, 1); if (m == IntPtr.Zero) return otherwise;
            try { IntPtr s = OpenServiceW(m, name, access); if (s == IntPtr.Zero) return otherwise; try { return f(s); } finally { CloseServiceHandle(s); } }
            finally { CloseServiceHandle(m); }
        }
        static string Str(IntPtr p, int o) { return Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, o)) ?? ""; }

        // ---- reading. What a service is changes rarely, so that part is remembered for ten minutes.
        static readonly object sync = new object(); static Dictionary<string, Svc> known = new Dictionary<string, Svc>(); static readonly Stopwatch age = Stopwatch.StartNew();
        public static List<Svc> List()
        {
            lock (sync)
            {
                Dictionary<string, Svc> old = age.ElapsedMilliseconds < 600000 ? known : new Dictionary<string, Svc>(), now = new Dictionary<string, Svc>(); if (old.Count == 0) age.Restart();
                Dictionary<string, string> makers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); List<Svc> all = new List<Svc>();
                IntPtr m = OpenSCManagerW(null, null, 5); if (m == IntPtr.Zero) return all; IntPtr b = IntPtr.Zero;
                try
                {
                    int need, n, resume = 0; EnumServicesStatusExW(m, 0, 0x30, 3, IntPtr.Zero, 0, out need, out n, ref resume, null); int size = need + 16384; b = Marshal.AllocHGlobal(size); resume = 0;
                    if (!EnumServicesStatusExW(m, 0, 0x30, 3, b, size, out need, out n, ref resume, null)) return all;
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr e = (IntPtr)((long)b + i * 56); string name = Str(e, 0); Svc c;
                        if (!old.TryGetValue(name, out c)) { c = new Svc { Name = name }; Describe(m, c, makers); } now[name] = c;
                        all.Add(new Svc { Name = name, Title = Str(e, 8), State = Marshal.ReadInt32(e, 20), Accepts = Marshal.ReadInt32(e, 24), Pid = (uint)Marshal.ReadInt32(e, 44), About = c.About, Path = c.Path, Maker = c.Maker, Start = c.Start });
                    }
                    known = now; return all;
                }
                finally { if (b != IntPtr.Zero) Marshal.FreeHGlobal(b); CloseServiceHandle(m); }
            }
        }
        static void Describe(IntPtr m, Svc c, Dictionary<string, string> makers)
        {
            IntPtr s = OpenServiceW(m, c.Name, Config); if (s == IntPtr.Zero) return; IntPtr b = Marshal.AllocHGlobal(8192);
            try
            {
                int need; if (QueryServiceConfigW(s, b, 8192, out need)) { c.Start = Marshal.ReadInt32(b, 4); c.Path = Dll(c.Name) ?? Full(Str(b, 16)); }
                if (QueryServiceConfig2W(s, 1, b, 8192, out need)) c.About = Str(b, 0);
            }
            finally { Marshal.FreeHGlobal(b); CloseServiceHandle(s); }
            if (c.Path != "" && !makers.TryGetValue(c.Path, out c.Maker)) { try { c.Maker = (FileVersionInfo.GetVersionInfo(c.Path).CompanyName ?? "").Trim(); } catch (Exception) { c.Maker = ""; } makers[c.Path] = c.Maker; }
        }
        /// A service inside svchost.exe is really a DLL.
        static string Dll(string name)
        {
            foreach (string sub in new string[] { @"\Parameters", "" })
                try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name + sub)) { string v = k == null ? null : k.GetValue("ServiceDll") as string; if (!string.IsNullOrEmpty(v)) return Full(v); } } catch (Exception) { }
            return null;
        }
        static string Full(string cmd)
        {
            string p = App.ExeOf(Environment.ExpandEnvironmentVariables(cmd)), win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (p.StartsWith(@"\??\")) p = p.Substring(4); if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) p = win + p.Substring(11); else if (p.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) p = win + @"\" + p; return p;
        }
        /// Titles of the running services that need this one, which Windows stops too. Null if Windows does not tell.
        public static List<string> Dependents(string name) { List<KeyValuePair<string, string>> n = Needing(name); return n == null ? null : n.Select(k => k.Value).ToList(); }
        static List<KeyValuePair<string, string>> Needing(string name)
        {
            return With(name, Depend, s =>
            {
                List<KeyValuePair<string, string>> r = new List<KeyValuePair<string, string>>(); int need, n; EnumDependentServicesW(s, 1, IntPtr.Zero, 0, out need, out n); if (need == 0) return r;
                IntPtr b = Marshal.AllocHGlobal(need); try { if (EnumDependentServicesW(s, 1, b, need, out need, out n)) for (int i = 0; i < n; i++) { IntPtr e = (IntPtr)((long)b + i * 48); r.Add(new KeyValuePair<string, string>(Str(e, 0), Str(e, 8))); } } finally { Marshal.FreeHGlobal(b); }
                return r;
            }, null);
        }
        static int StateOf(string name) { return With(name, Status, s => { int[] st = new int[7]; return QueryServiceStatus(s, st) ? st[1] : 0; }, 0); }

        // ---- what stopping means
        static readonly string[] Effects = {
            "audiosrv audioendpointbuilder", "Sound stops working.",
            "dhcp nsi nlasvc netprofm wlansvc wwansvc netman wcmsvc rasman iphlpsvc", "Your internet or Wi-Fi connection can drop.",
            "spooler", "Printing stops working.", "bthserv bthavctpsvc", "Bluetooth devices disconnect.",
            "profsvc usermanager systemeventsbroker staterepository gpsvc schedule sens plugplay deviceinstall", "Windows itself depends on this. The Start menu, sign-in or connected devices can stop working until you restart the computer.",
            "bfe mpssvc wscsvc webthreatdefsvc", "This protects your computer. Without it the firewall or security warnings stop working.",
            "cryptsvc keyiso", "Secure connections, updates and sign-ins can fail.", "eventlog", "Windows stops recording errors and security events.",
            "lanmanworkstation lanmanserver", "Shared folders on the network stop working.", "termservice", "Remote Desktop connections are cut.", "vmms vmcompute hns lxssmanager wslservice com.docker.service", "Virtual machines, WSL and Docker can stop.",
            "wsearch", "Searching files becomes slower.", "wuauserv", "Windows updates pause.", "themes", "Windows falls back to a plain look.", "appinfo", "Windows can no longer ask for administrator permission until it runs again.", "tabletinputservice textinputmanagementservice", "Typing in some apps can stop working." };
        /// `sharing`: how many other services live in the same process.
        public static string Warning(Svc s, ICollection<string> dependents, int sharing)
        {
            string id = Regex.Replace(s.Name, "_[0-9a-f]{4,}$", "").ToLowerInvariant(), what = null; // services of one user end in a number
            for (int i = 0; i < Effects.Length; i += 2) if (Effects[i].Split(' ').Contains(id)) what = Effects[i + 1];
            List<string> t = new List<string> { what ?? (s.Maker.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ? "This belongs to Microsoft. Features that use it stop working." : "Programs that use it can stop working. Unsaved work in them can be lost.") };
            if (dependents == null) t.Add("Windows does not say which other services need it. They would stop too."); else if (dependents.Count > 0) t.Add((dependents.Count == 1 ? "This service needs it and stops too: " : "These " + dependents.Count + " services need it and stop too: ") + string.Join(", ", dependents.Take(6).ToArray()) + (dependents.Count > 6 ? " and " + (dependents.Count - 6) + " more" : "") + ".");
            if (sharing > 0) t.Add("It shares its process with " + sharing + " other " + (sharing == 1 ? "service" : "services") + ", so little RAM comes back.");
            t.Add(s.Start == 2 ? "It starts again the next time Windows starts." : "Windows can start it again when something needs it."); return string.Join("\n", t.ToArray());
        }

        static readonly string[] Optional = { "retaildemo", "wmpnetworksvc", "spooler", "wsearch", "bthserv", "termservice", "sysmain", "diagtrack", "themes", "fax", "mapsbroker", "wersvc", "lfsvc", "xblauthmanager", "xblgamesave", "xboxnetapisvc", "xboxgipsvc" };
        /// Keeping a part of Windows off can stop the computer from starting, so that is offered only for other makers and for known optional parts.
        public static bool CanKeepOff(Svc s) { return s.Maker != "" && s.Maker.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) < 0 || Optional.Contains(s.Name.ToLowerInvariant()); }

        // ---- changing. The start type from before is kept in a small file, so turning a service on again restores it.
        static readonly string[] Modes = { "disabled", "demand", "auto", "delayed-auto" };
        public static string Mode(Svc s)
        {
            if (s.Start != 2) return s.Start == 4 ? "disabled" : "demand";
            try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + s.Name)) return k != null && Equals(k.GetValue("DelayedAutostart"), 1) ? "delayed-auto" : "auto"; } catch (Exception) { return "auto"; }
        }
        public static void Remember(string file, string name, string mode) { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)); File.AppendAllText(file, name + "|" + mode + "\r\n"); }
        public static string Before(string file, string name)
        {
            string m = null; try { foreach (string l in File.ReadAllLines(file)) if (l.StartsWith(name + "|")) m = l.Substring(name.Length + 1); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return Modes.Contains(m) && m != "disabled" ? m : "demand";
        }
        static readonly Regex Safe = new Regex(@"^[\p{L}\p{N}_ .$@+#(){}-]{1,256}\z");
        /// The script for the helper. It uses .NET only: cmdlets would load modules from folders that any program of this user can write to.
        public static string Command(string name, bool stop, string mode = null)
        {
            if (mode != null && !Modes.Contains(mode)) throw new ArgumentException("mode");
            if (!Safe.IsMatch(name)) throw new Exception("This service has an unusual name. Use the Services app of Windows for it.");
            return "try { " + (mode == null ? "" : "[void](& ([Environment]::SystemDirectory + '\\sc.exe') config '" + name + "' start= " + mode + "); if ($LASTEXITCODE) { exit $LASTEXITCODE }; ") + "[void][Reflection.Assembly]::Load('System.ServiceProcess, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a'); $s = [ServiceProcess.ServiceController]::new('" + name + "'); "
                + (stop ? "if ($s.Status -ne 'Stopped') { $s.Stop() }; $s.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))" : "$s.Start(); $s.WaitForStatus('Running', [TimeSpan]::FromSeconds(30))") + "; exit 0 } "
                + "catch { $e = $_.Exception; while ($e) { if ($e -is [ComponentModel.Win32Exception]) { exit $e.NativeErrorCode }; if ($e -is [ServiceProcess.TimeoutException]) { exit 1053 }; $e = $e.InnerException }; exit 1 }";
        }
        /// One script for several services, so that Windows asks only once. Pairs of name and start type.
        public static string Batch(List<KeyValuePair<string, string>> list, bool stop)
        {
            foreach (KeyValuePair<string, string> i in list) if (!Safe.IsMatch(i.Key) || !Modes.Contains(i.Value)) throw new ArgumentException("Unusual name: " + i.Key);
            return "[void][Reflection.Assembly]::Load('System.ServiceProcess, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a'); $l = @(" + string.Join(",", list.Select(i => "'" + i.Key + "','" + i.Value + "'").ToArray()) + "); "
                + "for ($i = 0; $i -lt $l.Count; $i += 2) { try { [void](& ([Environment]::SystemDirectory + '\\sc.exe') config $l[$i] start= $l[$i + 1]); if ($LASTEXITCODE) { continue }; $s = [ServiceProcess.ServiceController]::new($l[$i]); "
                + (stop ? "if ($s.Status -ne 'Stopped') { $s.Stop() }; $s.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))" : "if ($s.Status -eq 'Stopped') { $s.Start() }; $s.WaitForStatus('Running', [TimeSpan]::FromSeconds(20))") + " } catch { } }; exit 0";
        }
        static int StartOf(string name) { try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name)) return k == null ? 0 : Convert.ToInt32(k.GetValue("Start")); } catch (Exception) { return 0; } }
        /// Stops services and keeps them off, or brings them back as they were. Returns the names for which it really worked.
        public static List<string> ChangeAll(List<Svc> list, bool stop, string file)
        {
            if (list.Count == 0) return new List<string>(); List<KeyValuePair<string, string>> was = list.Select(s => new KeyValuePair<string, string>(s.Name, stop ? Mode(s) : Before(file, s.Name))).ToList();
            int code = Launch(Batch(stop ? was.Select(i => new KeyValuePair<string, string>(i.Key, "disabled")).ToList() : was, stop), true); if (code == Cancelled) throw new Exception("You did not give permission, so no service was changed.");
            List<string> done = new List<string>(); foreach (KeyValuePair<string, string> i in was) { bool off = StartOf(i.Key) == 4; if (off && stop) Remember(file, i.Key, i.Value); if (off == stop && StateOf(i.Key) == (stop ? 1 : 4)) done.Add(i.Key); }
            lock (sync) foreach (Svc s in list) known.Remove(s.Name); return done;
        }
        /// Services that this app turned off and that are still off.
        public static List<Svc> KeptOff(string file, List<Svc> all)
        {
            HashSet<string> mine = new HashSet<string>(); try { foreach (string l in File.ReadAllLines(file)) { int i = l.LastIndexOf('|'); if (i > 0) mine.Add(l.Substring(0, i)); } } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return all.Where(s => s.Start == 4 && mine.Contains(s.Name)).ToList();
        }
        /// Runs the helper and returns the Windows error number, 0 if all went well.
        public static int Run(string name, bool stop, bool elevate, string mode = null) { return Launch(Command(name, stop, mode), elevate); }
        static int Launch(string command, bool elevate)
        {
            ProcessStartInfo i = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -Command \"" + command + "\"") { WorkingDirectory = Environment.SystemDirectory, WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true, UseShellExecute = elevate };
            if (elevate) i.Verb = "runas";
            try { using (Process p = Process.Start(i)) return p.WaitForExit(180000) ? p.ExitCode : 1053; } catch (Win32Exception e) { return e.NativeErrorCode; }
        }
        /// Stops or starts a service and checks that it really happened. Throws with a message for the user.
        public static void Change(string name, bool stop, string mode = null)
        {
            Command(name, stop, mode); int want = stop ? 1 : 4, state = StateOf(name); if (state == 0) throw new Exception("This service no longer exists."); if (state == want && mode == null) return;
            uint right = stop ? MayStop : MayStart; List<KeyValuePair<string, string>> also = stop ? Needing(name) : null; bool allowed = mode == null && (!stop || also != null) && new string[] { name }.Concat(also == null ? new string[0] : also.Select(k => k.Key)).All(n => With(n, right, s => true, false));
            int code = Run(name, stop, !allowed, mode); lock (sync) known.Remove(name); if (StateOf(name) == want && (mode == null || code == 0)) return;
            throw new Exception(code == Cancelled ? "You did not give permission, so nothing was changed." : code == NoAccess ? "Windows protects this service and refused." : code == Gone ? "This service no longer exists."
                : code == 1058 ? "This service is turned off. Change its start type in the Services app of Windows first." : code == 1053 ? "It did not answer in time. It may still be " + (stop ? "stopping." : "starting.")
                : code == 0 ? (stop ? "It stopped, but something started it again right away." : "It started, but ended again right away.") : (stop ? "It could not be stopped. " : "It could not be started. ") + new Win32Exception(code).Message);
        }
    }
}
