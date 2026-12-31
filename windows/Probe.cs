// Reads facts straight from the Windows kernel. Needs no administrator rights.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WhoAteMyRAM
{
public sealed class Tag { public string Name, Owner; public uint Raw; public long Paged, Nonpaged, Live; public string[] Drivers = new string[0]; public Trend Trend; public long Bytes { get { return Paged + Nonpaged; } } }
public sealed class Zombie { public string Name, Parent; }
public sealed class Item { public string Label; public long Bytes; public int Count; public double Cpu; }
public sealed class Inside { public string Note = ""; public List<Item> Kinds, Files, Largest, Handles, Threads; }
public sealed class Starter { public string Name, Command, Source, Id, Approved; public bool Enabled, Mine; }
/// One reading of the whole system. Bytes, unless the name says otherwise.
public sealed class Sample
{
    public long Time, BootMs, CommitUsed, CommitLimit, Total, Available, Paged, Nonpaged, Installed, GpuShared; public long[] Kinds;
    public long[] Idle, Busy; public long Interrupt; public List<Proc> Procs = new List<Proc>();
}

public static class Probe
{
    const string NT = "ntdll.dll", K = "kernel32.dll", PS = "psapi.dll", PDH = "pdh.dll", ADV = "advapi32.dll";
    [DllImport(NT)] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int need);
    [DllImport(NT)] static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int need);
    [DllImport(NT)] static extern int NtQueryInformationThread(IntPtr h, int cls, out IntPtr val, int len, IntPtr need);
    [DllImport(NT)] static extern int NtQueryObject(IntPtr h, int cls, IntPtr buf, int len, out int need);
    [DllImport(K, SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport(K)] static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport(K)] static extern bool CloseHandle(IntPtr h);
    [DllImport(K)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport(K)] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport(K)] static extern bool GetProcessTimes(IntPtr h, out long create, out long exit, out long kernel, out long user);
    [DllImport(K, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder s, ref int len);
    [DllImport(K)] static extern bool ReadProcessMemory(IntPtr h, IntPtr at, IntPtr buf, IntPtr len, out IntPtr read);
    [DllImport(K)] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr at, IntPtr buf, IntPtr len);
    [DllImport(K)] static extern bool GetPhysicallyInstalledSystemMemory(out long kb);
    [DllImport(K, CharSet = CharSet.Unicode)] static extern int QueryDosDeviceW(string dev, StringBuilder s, int len);
    [DllImport(PS)] static extern bool GetPerformanceInfo(IntPtr buf, int len);
    [DllImport(PS, CharSet = CharSet.Unicode)] static extern int GetMappedFileNameW(IntPtr h, IntPtr at, StringBuilder s, int len);
    [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr h, uint what);
    [DllImport(PDH, CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string src, IntPtr user, out IntPtr q);
    [DllImport(PDH, CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport(PDH)] static extern int PdhCollectQueryData(IntPtr q);
    [DllImport(PDH)] static extern int PdhGetFormattedCounterValue(IntPtr c, uint fmt, IntPtr type, IntPtr val);
    [DllImport(PDH, CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArrayW(IntPtr c, uint fmt, ref int size, out int count, IntPtr buf);
    [DllImport(ADV, CharSet = CharSet.Unicode)] static extern IntPtr OpenSCManagerW(string m, string db, uint access);
    [DllImport(ADV)] static extern bool CloseServiceHandle(IntPtr h);
    [DllImport(ADV, CharSet = CharSet.Unicode)] static extern bool EnumServicesStatusExW(IntPtr m, int level, int type, int state, IntPtr buf, int size, out int need, out int count, ref int resume, string group);

    const uint LIMITED = 0x1000, QUERY = 0x400, READ = 0x10, SYNC = 0x100000, TERMINATE = 1;
    const long EPOCH = 116444736000000000;

    // ---- small helpers
    static long L(IntPtr p, int o) { return Marshal.ReadInt64(p, o); }
    static uint U(IntPtr p, int o) { return (uint)Marshal.ReadInt32(p, o); }
    static long Ms(long ft) { return ft <= EPOCH ? 0 : (ft - EPOCH) / 10000; }

    sealed class Buf : IDisposable
    {
        public IntPtr P; public int Size;
        public Buf(int n) { Size = n; P = Marshal.AllocHGlobal(n); }
        public void Dispose() { Marshal.FreeHGlobal(P); }
    }
    static readonly Dictionary<int, int> sizes = new Dictionary<int, int>();
    static Buf Sys(int cls, int guess)
    {
        int size; lock (sizes) if (!sizes.TryGetValue(cls, out size)) size = guess;
        for (int i = 0; i < 12; i++)
        {
            Buf b = new Buf(size); int need;
            int st = NtQuerySystemInformation(cls, b.P, size, out need);
            if (st == 0) { lock (sizes) sizes[cls] = size; return b; }
            b.Dispose();
            if (st != unchecked((int)0xC0000004)) return null;
            size = Math.Max(size * 2, need + 65536);
        }
        return null;
    }
    static string UStr(IntPtr p) { int n = (ushort)Marshal.ReadInt16(p); IntPtr s = Marshal.ReadIntPtr(p, 8); return n == 0 || s == IntPtr.Zero ? "" : Marshal.PtrToStringUni(s, n / 2); }
    static string Last(string p) { return p.Substring(p.LastIndexOf('\\') + 1); }

    static List<KeyValuePair<string, string>> devices;
    static string DosPath(string nt)
    {
        if (devices == null)
        {
            devices = new List<KeyValuePair<string, string>>();
            for (char c = 'A'; c <= 'Z'; c++)
            {
                StringBuilder s = new StringBuilder(260);
                if (QueryDosDeviceW(c + ":", s, 260) > 0) devices.Add(new KeyValuePair<string, string>(s + "\\", c + ":\\"));
            }
        }
        foreach (KeyValuePair<string, string> d in devices)
            if (nt.StartsWith(d.Key, StringComparison.OrdinalIgnoreCase)) return d.Value + nt.Substring(d.Key.Length);
        return nt;
    }

    static readonly Regex package = new Regex(@"\\WindowsApps\\[^\\_]+_([\d.]+)_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Dictionary<string, KeyValuePair<DateTime, string>> versions = new Dictionary<string, KeyValuePair<DateTime, string>>(StringComparer.OrdinalIgnoreCase);
    static string Tidy(string v) { return v.EndsWith(".0") && v.Split('.').Length > 3 ? v.Substring(0, v.Length - 2) : v; }
    /// Store apps carry their version in the name of their folder; the one inside the file is often never changed.
    public static string Packaged(string path) { Match m = package.Match(path); return m.Success ? Tidy(m.Groups[1].Value) : ""; }
    /// The version of a running program, or "" if it cannot be read or the file was replaced after the program started.
    public static string Version(Proc p)
    {
        if (p.Path == "") return ""; string v = Packaged(p.Path); if (v != "") return v;
        try
        {
            FileInfo f = new FileInfo(p.Path); if (!f.Exists) return ""; DateTime at = f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc; if ((at - new DateTime(1970, 1, 1)).TotalMilliseconds > p.Start) return "";
            KeyValuePair<DateTime, string> old; lock (versions) if (versions.TryGetValue(p.Path, out old) && old.Key == at) return old.Value;
            FileVersionInfo i = FileVersionInfo.GetVersionInfo(p.Path); v = i.FileMajorPart + i.FileMinorPart + i.FileBuildPart + i.FilePrivatePart == 0 ? "" : Tidy(i.FileMajorPart + "." + i.FileMinorPart + "." + i.FileBuildPart + "." + i.FilePrivatePart);
            lock (versions) versions[p.Path] = new KeyValuePair<DateTime, string>(at, v); return v;
        }
        catch { return ""; } // no right to read it, or not a path of this computer
    }

    // ---- per-process details that do not change, read once
    static readonly Dictionary<string, string> descs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static string Describe(string path)
    {
        string d;
        if (path == "") return "";
        lock (descs) if (descs.TryGetValue(path, out d)) return d;
        try { d = (FileVersionInfo.GetVersionInfo(path).FileDescription ?? "").Trim(); } catch { d = ""; }
        lock (descs) return descs[path] = d;
    }
    static string ImagePath(IntPtr h) { StringBuilder s = new StringBuilder(1024); int n = 1024; return QueryFullProcessImageNameW(h, 0, s, ref n) ? s.ToString() : ""; }
    static string CommandLine(IntPtr h)
    {
        using (Buf b = new Buf(70000)) { int need; return NtQueryInformationProcess(h, 60, b.P, b.Size, out need) == 0 ? UStr(b.P) : ""; }
    }
    static string WorkingDir(uint pid)
    {
        IntPtr h = OpenProcess(LIMITED | QUERY | READ, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            using (Buf b = new Buf(1024))
            {
                int need; IntPtr got;
                if (NtQueryInformationProcess(h, 0, b.P, 48, out need) != 0) return "";
                IntPtr peb = Marshal.ReadIntPtr(b.P, 8);
                if (peb == IntPtr.Zero || !ReadProcessMemory(h, (IntPtr)((long)peb + 0x20), b.P, (IntPtr)8, out got)) return "";
                IntPtr prm = Marshal.ReadIntPtr(b.P);
                if (!ReadProcessMemory(h, (IntPtr)((long)prm + 0x38), b.P, (IntPtr)16, out got)) return "";
                int len = Math.Min((int)(ushort)Marshal.ReadInt16(b.P), 1000); IntPtr at = Marshal.ReadIntPtr(b.P, 8);
                if (len == 0 || !ReadProcessMemory(h, at, b.P, (IntPtr)len, out got)) return "";
                return Marshal.PtrToStringUni(b.P, len / 2);
            }
        }
        finally { CloseHandle(h); }
    }

    static Dictionary<uint, string[]> services = new Dictionary<uint, string[]>();
    static void LoadServices()
    {
        IntPtr m = OpenSCManagerW(null, null, 5);
        if (m == IntPtr.Zero) return;
        Dictionary<uint, List<string>> map = new Dictionary<uint, List<string>>();
        int need, n, resume = 0;
        EnumServicesStatusExW(m, 0, 0x30, 1, IntPtr.Zero, 0, out need, out n, ref resume, null);
        using (Buf b = new Buf(need + 16384))
        {
            resume = 0;
            if (EnumServicesStatusExW(m, 0, 0x30, 1, b.P, b.Size, out need, out n, ref resume, null))
                for (int i = 0; i < n; i++)
                {
                    IntPtr e = (IntPtr)((long)b.P + i * 56);
                    uint pid = U(e, 44);
                    if (!map.ContainsKey(pid)) map[pid] = new List<string>();
                    map[pid].Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(e, 8)));
                }
        }
        CloseServiceHandle(m);
        Dictionary<uint, string[]> r = new Dictionary<uint, string[]>();
        foreach (KeyValuePair<uint, List<string>> k in map) r[k.Key] = k.Value.ToArray();
        services = r;
    }

    // ---- performance counters: only what the kernel calls above do not give
    static IntPtr query, cPaged, cDriver, cCode, cGpu;
    static void OpenCounters()
    {
        if (query != IntPtr.Zero || PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) return;
        PdhAddEnglishCounterW(query, @"\Memory\Pool Paged Resident Bytes", IntPtr.Zero, out cPaged);
        PdhAddEnglishCounterW(query, @"\Memory\System Driver Resident Bytes", IntPtr.Zero, out cDriver);
        PdhAddEnglishCounterW(query, @"\Memory\System Code Resident Bytes", IntPtr.Zero, out cCode);
        PdhAddEnglishCounterW(query, @"\GPU Process Memory(*)\Shared Usage", IntPtr.Zero, out cGpu);
    }
    static long Counter(IntPtr c)
    {
        if (c == IntPtr.Zero) return 0;
        using (Buf b = new Buf(16)) return PdhGetFormattedCounterValue(c, 0x400, IntPtr.Zero, b.P) == 0 ? Math.Max(0, L(b.P, 8)) : 0;
    }
    static Dictionary<uint, long> gpu = new Dictionary<uint, long>();
    static void LoadGpu()
    {
        Dictionary<uint, long> map = new Dictionary<uint, long>();
        int size = 0, n;
        if (cGpu == IntPtr.Zero) return;
        PdhGetFormattedCounterArrayW(cGpu, 0x400, ref size, out n, IntPtr.Zero);
        if (size <= 0) return;
        using (Buf b = new Buf(size + 4096))
        {
            size = b.Size;
            if (PdhGetFormattedCounterArrayW(cGpu, 0x400, ref size, out n, b.P) != 0) return;
            for (int i = 0; i < n; i++)
            {
                IntPtr e = (IntPtr)((long)b.P + i * 24);
                string[] name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(e)).Split('_'); // pid_123_luid_...
                uint pid; long old;
                if (name.Length < 2 || !uint.TryParse(name[1], out pid)) continue;
                map.TryGetValue(pid, out old);
                map[pid] = old + L(e, 16);
            }
        }
        gpu = map;
    }

    // ---- snapshot
    static readonly Dictionary<uint, Proc> known = new Dictionary<uint, Proc>();
    static int round; static long resident; // kernel parts that only the performance counters know

    /// Reads everything once. The same Proc object stands for a process as long as it lives.
    public static Sample Snap()
    {
        Sample s = new Sample(); s.Time = Ms(DateTime.UtcNow.ToFileTimeUtc());
        if (round == 0) OpenCounters();
        bool newServices = round % 15 == 0;
        if (newServices) LoadServices();
        if (round % 3 == 0) { PdhCollectQueryData(query); resident = Counter(cPaged) + Counter(cDriver) + Counter(cCode); LoadGpu(); } // the slowest part
        bool guiRound = round % 5 == 0;
        round++;

        int page;
        using (Buf p = new Buf(104))
        {
            Marshal.WriteInt32(p.P, 104);
            GetPerformanceInfo(p.P, 104);
            page = (int)L(p.P, 80);
            long kb; GetPhysicallyInstalledSystemMemory(out kb);
            s.CommitUsed = L(p.P, 8) * page; s.CommitLimit = L(p.P, 16) * page; s.Total = L(p.P, 32) * page; s.Available = L(p.P, 40) * page;
            s.Paged = L(p.P, 64) * page; s.Nonpaged = L(p.P, 72) * page; s.Installed = kb * 1024;
        }
        foreach (long v in gpu.Values) s.GpuShared += v;
        long[] k = new long[7]; k[Kinds.Kernel] = s.Nonpaged + resident; k[Kinds.Cached] = s.Available;
        using (Buf m = new Buf(176))
        {
            int need;
            if (NtQuerySystemInformation(80, m.P, 176, out need) == 0)
            {
                long standby = 0;
                for (int i = 0; i < 8; i++) standby += L(m.P, 40 + i * 8);
                k[Kinds.Free] = (L(m.P, 0) + L(m.P, 8)) * page; k[Kinds.Modified] = (L(m.P, 16) + L(m.P, 24)) * page; k[Kinds.Cached] = standby * page;
            }
        }
        using (Buf t = Sys(3, 48)) s.BootMs = t == null ? 0 : Ms(L(t.P, 0));
        int cpus = Environment.ProcessorCount; s.Idle = new long[cpus]; s.Busy = new long[cpus];
        using (Buf c = new Buf(cpus * 48))
        {
            int need;
            if (NtQuerySystemInformation(8, c.P, c.Size, out need) == 0)
                for (int i = 0; i < cpus; i++) { IntPtr e = (IntPtr)((long)c.P + i * 48); s.Idle[i] = L(e, 0); s.Busy[i] = L(e, 8) - L(e, 0) + L(e, 16); s.Interrupt += L(e, 24) + L(e, 32); }
        }
        using (Buf b = Sys(5, 1 << 20))
            for (IntPtr e = b.P; ; e = (IntPtr)((long)e + U(e, 0)))
            {
                uint pid = (uint)L(e, 80);
                if (pid != 0)
                {
                    Proc p = One(e, pid, guiRound, newServices); s.Procs.Add(p);
                    if (p.Squeezed) k[Kinds.Compressed] = p.Ws; else k[Kinds.Apps] += p.PrivWs;
                }
                if (U(e, 0) == 0) break;
            }
        List<uint> gone = new List<uint>();
        foreach (Proc p in known.Values) if (p.Round != round) gone.Add(p.Pid);
        foreach (uint pid in gone) known.Remove(pid);
        s.Kinds = Kinds.Fill(s.Total, k);
        return s;
    }

    static Proc One(IntPtr e, uint pid, bool guiRound, bool newServices)
    {
        long start = Ms(L(e, 32)); Proc p;
        bool fresh = !known.TryGetValue(pid, out p) || p.Start != start;
        if (fresh)
        {
            known[pid] = p = new Proc { Pid = pid, Start = start, Name = pid == 4 ? "System" : UStr((IntPtr)((long)e + 56)) };
            IntPtr h = OpenProcess(LIMITED, false, pid);
            if (h != IntPtr.Zero) { p.Path = ImagePath(h); p.Cmd = CommandLine(h); CloseHandle(h); }
            if (p.Cmd.Length > 2000) p.Cmd = p.Cmd.Substring(0, 2000);
            p.Cwd = WorkingDir(pid); p.Desc = Describe(p.Path); p.System = Owner.Critical(pid, p.Name); p.Squeezed = p.Name == "Memory Compression" || p.Name == "MemCompression";
        }
        p.Round = round; p.Ppid = (uint)L(e, 88);
        p.Private = L(e, 200); p.PrivWs = L(e, 8); p.Ws = L(e, 144); p.Handles = (int)U(e, 96); p.Threads = (int)U(e, 4);
        p.CpuTime = L(e, 40) + L(e, 48); p.Read = L(e, 232); p.Write = L(e, 240);
        long g; p.Gpu = gpu.TryGetValue(pid, out g) ? g : 0;
        if (guiRound || fresh)
        {
            IntPtr h = OpenProcess(QUERY, false, pid);
            if (h != IntPtr.Zero) { p.Gdi = (int)GetGuiResources(h, 0); p.User = (int)GetGuiResources(h, 1); CloseHandle(h); }
        }
        if (fresh || newServices) { services.TryGetValue(pid, out p.Services); Owner.Resolve(p); }
        return p;
    }

    // ---- kernel pool tags, and the driver files that contain a tag
    public static List<Tag> Tags()
    {
        List<Tag> r = new List<Tag>();
        using (Buf s = Sys(22, 1 << 18))
            for (int i = 0, n = s == null ? 0 : (int)U(s.P, 0); i < n; i++)
            {
                IntPtr e = (IntPtr)((long)s.P + 8 + i * 40);
                long paged = L(e, 16), non = L(e, 32);
                if (paged + non < 1 << 18) continue;
                StringBuilder t = new StringBuilder(4);
                for (int k = 0; k < 4; k++) { byte c = Marshal.ReadByte(e, k); t.Append(c >= 32 && c < 127 ? (char)c : '?'); }
                r.Add(new Tag { Name = t.ToString(), Raw = U(e, 0), Paged = paged, Nonpaged = non, Live = (long)(U(e, 4) - U(e, 8)) + (long)(U(e, 24) - U(e, 28)) });
            }
        r.Sort(delegate(Tag a, Tag b) { return b.Bytes.CompareTo(a.Bytes); });
        return r;
    }

    /// Finds which loaded driver files contain a tag. Reads them piece by piece through one small buffer.
    public static Dictionary<uint, string[]> Drivers(IEnumerable<uint> tags)
    {
        Dictionary<uint, List<string>> hits = new Dictionary<uint, List<string>>();
        bool[] first = new bool[65536]; byte[] d = new byte[1 << 18];
        foreach (uint v in tags) { hits[v] = new List<string>(); first[v & 0xffff] = true; }
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        using (Buf s = Sys(11, 1 << 18))
            for (int i = 0, n = s == null ? 0 : (int)U(s.P, 0); i < n; i++)
            {
                string path = Marshal.PtrToStringAnsi((IntPtr)((long)s.P + 8 + i * 296 + 40));
                if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) path = win + path.Substring(11);
                else if (path.StartsWith(@"\??\")) path = path.Substring(4);
                HashSet<uint> had = new HashSet<uint>();
                try
                {
                    using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                        for (int keep = 0, got; (got = f.Read(d, keep, d.Length - keep)) > 0;)
                        {
                            int len = keep + got;
                            for (int k = 0; k + 3 < len; k++)
                            {
                                if (!first[d[k] | d[k + 1] << 8]) continue;
                                uint v = (uint)(d[k] | d[k + 1] << 8 | d[k + 2] << 16 | d[k + 3] << 24);
                                if (hits.ContainsKey(v) && had.Add(v)) { string x = Describe(path); hits[v].Add(Last(path) + (x == "" ? "" : " - " + x)); }
                            }
                            keep = Math.Min(3, len); Array.Copy(d, len - keep, d, 0, keep); // a tag may lie across two pieces
                        }
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { } catch (ArgumentException) { } catch (NotSupportedException) { }
            }
        Dictionary<uint, string[]> r = new Dictionary<uint, string[]>();
        foreach (KeyValuePair<uint, List<string>> h in hits) r[h.Key] = h.Value.ToArray();
        return r;
    }

    // ---- processes that exited but are still held by an open handle
    public static List<Zombie> Zombies()
    {
        List<Zombie> b = new List<Zombie>();
        Dictionary<uint, string> live = new Dictionary<uint, string>();
        uint max = 0;
        using (Buf s = Sys(5, 1 << 20))
            for (IntPtr e = s.P; ; e = (IntPtr)((long)e + U(e, 0)))
            {
                uint pid = (uint)L(e, 80); live[pid] = UStr((IntPtr)((long)e + 56)); max = Math.Max(max, pid);
                if (U(e, 0) == 0) break;
            }
        long now = DateTime.UtcNow.ToFileTimeUtc();
        max = Math.Min(Math.Max(max + 20000, 65536), 400000);
        using (Buf q = new Buf(2048))
            for (uint pid = 8; pid < max; pid += 4)
            {
                if (live.ContainsKey(pid)) continue;
                IntPtr h = OpenProcess(LIMITED | SYNC, false, pid);
                if (h == IntPtr.Zero) continue;
                long c, x, k, u; int need; string parent;
                if (WaitForSingleObject(h, 0) == 0 && GetProcessTimes(h, out c, out x, out k, out u) && now - x > 60 * 10000000L)
                {
                    string name = NtQueryInformationProcess(h, 27, q.P, q.Size, out need) == 0 ? Last(UStr(q.P)) : "";
                    uint ppid = NtQueryInformationProcess(h, 0, q.P, 48, out need) == 0 ? (uint)L(q.P, 40) : 0;
                    live.TryGetValue(ppid, out parent);
                    b.Add(new Zombie { Name = name == "" ? "unknown" : name, Parent = parent });
                }
                CloseHandle(h);
            }
        return b;
    }

    // ---- the inside of one process
    static void Add(Dictionary<string, Item> m, string k, long bytes) { Item i; if (!m.TryGetValue(k, out i)) m[k] = i = new Item { Label = k }; i.Bytes += bytes; i.Count++; }
    static List<Item> Top(IEnumerable<Item> src, int max, bool byCount)
    {
        List<Item> l = new List<Item>(src);
        l.Sort(delegate(Item x, Item y) { return byCount ? y.Count.CompareTo(x.Count) : y.Bytes.CompareTo(x.Bytes); });
        if (l.Count > max) l.RemoveRange(max, l.Count - max);
        return l;
    }
    static string Mapped(IntPtr h, long at) { StringBuilder s = new StringBuilder(1024); return GetMappedFileNameW(h, (IntPtr)at, s, 1024) > 0 ? DosPath(s.ToString()) : ""; }

    /// Looks inside one process. Takes 0.6 seconds, because it measures its threads.
    public static Inside Inspect(uint pid)
    {
        Inside b = new Inside();
        Dictionary<string, Item> kinds = new Dictionary<string, Item>(), files = new Dictionary<string, Item>(), blocks = new Dictionary<string, Item>();
        IntPtr h = OpenProcess(QUERY | READ, false, pid);
        if (h == IntPtr.Zero) b.Note = "Windows protects this process, so its inside cannot be read without administrator rights.";
        else using (Buf m = new Buf(48))
        {
            long at = 0;
            while (VirtualQueryEx(h, (IntPtr)at, m.P, (IntPtr)48) != IntPtr.Zero)
            {
                long bas = L(m.P, 0), size = L(m.P, 24); uint state = U(m.P, 32), prot = U(m.P, 36), type = U(m.P, 40);
                if (state == 0x1000)
                {
                    bool exec = (prot & 0xF0) != 0;
                    if (type == 0x20000)
                    {
                        Add(kinds, exec ? "Generated code (JIT)" : "Private data (heaps, stacks, buffers)", size);
                        Add(blocks, "Block at 0x" + L(m.P, 8).ToString("x"), size);
                    }
                    else
                    {
                        string f = Mapped(h, bas);
                        Add(kinds, type == 0x1000000 ? "Program files (exe, dll)" : f != "" ? "Mapped files" : "Memory shared with other programs", size);
                        if (f != "") Add(files, f, size);
                    }
                }
                else if (state == 0x2000) Add(kinds, "Addresses set aside (no memory behind them)", size);
                if (bas + size <= at) break;
                at = bas + size;
            }
        }
        b.Kinds = Top(kinds.Values, 10, false); b.Files = Top(files.Values, 12, false); b.Largest = Top(blocks.Values, 8, false); b.Threads = new List<Item>();

        Dictionary<uint, long> before = Threads(pid);
        Stopwatch w = Stopwatch.StartNew();
        System.Threading.Thread.Sleep(600);
        Dictionary<uint, long> after = Threads(pid);
        double secs = w.Elapsed.TotalSeconds;
        List<KeyValuePair<uint, double>> use = new List<KeyValuePair<uint, double>>();
        foreach (KeyValuePair<uint, long> t in after) { long o; if (before.TryGetValue(t.Key, out o)) use.Add(new KeyValuePair<uint, double>(t.Key, (t.Value - o) / 1e7 / secs * 100)); }
        use.Sort(delegate(KeyValuePair<uint, double> x, KeyValuePair<uint, double> y) { return y.Value.CompareTo(x.Value); });
        for (int i = 0; i < use.Count && i < 8; i++)
        {
            string mod = ""; IntPtr st, th = OpenThread(0x40, false, use[i].Key);
            if (th != IntPtr.Zero) { if (h != IntPtr.Zero && NtQueryInformationThread(th, 9, out st, 8, IntPtr.Zero) == 0) mod = Last(Mapped(h, (long)st)); CloseHandle(th); }
            b.Threads.Add(new Item { Label = (mod == "" ? "unknown" : mod) + " (thread " + use[i].Key + ")", Cpu = use[i].Value });
        }
        if (h != IntPtr.Zero) CloseHandle(h);
        b.Handles = Top(HandleKinds(pid).Values, 12, true);
        return b;
    }

    static Dictionary<uint, long> Threads(uint pid)
    {
        Dictionary<uint, long> r = new Dictionary<uint, long>();
        using (Buf s = Sys(5, 1 << 20))
            for (IntPtr e = s.P; ; e = (IntPtr)((long)e + U(e, 0)))
            {
                if ((uint)L(e, 80) == pid)
                    for (int i = 0, n = (int)U(e, 4); i < n; i++) { IntPtr t = (IntPtr)((long)e + 256 + i * 80); r[(uint)L(t, 48)] = L(t, 0) + L(t, 8); }
                if (U(e, 0) == 0) break;
            }
        return r;
    }

    static Dictionary<int, string> typeNames;
    static Dictionary<string, Item> HandleKinds(uint pid)
    {
        Dictionary<string, Item> r = new Dictionary<string, Item>();
        if (typeNames == null)
        {
            typeNames = new Dictionary<int, string>();
            using (Buf t = new Buf(1 << 16))
            {
                int need;
                if (NtQueryObject(IntPtr.Zero, 3, t.P, t.Size, out need) == 0)
                {
                    long e = (long)t.P + 8;
                    for (int i = 0, n = (int)U(t.P, 0); i < n; i++)
                    {
                        typeNames[Marshal.ReadByte((IntPtr)e, 90)] = UStr((IntPtr)e);
                        e += 104 + (((ushort)Marshal.ReadInt16((IntPtr)e, 2) + 7) & ~7);
                    }
                }
            }
        }
        using (Buf s = Sys(64, 1 << 22))
        {
            if (s == null) return r;
            long n = L(s.P, 0);
            for (long i = 0; i < n; i++)
            {
                IntPtr e = (IntPtr)((long)s.P + 16 + i * 40);
                if ((uint)L(e, 8) != pid) continue;
                string name; int ty = (ushort)Marshal.ReadInt16(e, 30);
                Add(r, typeNames.TryGetValue(ty, out name) ? name : "Type " + ty, 0);
            }
        }
        return r;
    }

    // ---- who is in use
    [DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(IntPtr b, ref int size, bool order, int family, int table, int zero);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);
    /// Programs with an open TCP connection, to this computer or another one.
    public static HashSet<uint> Connected()
    {
        HashSet<uint> all = new HashSet<uint>();
        foreach (int[] t in new int[][] { new int[] { 2, 24, 0, 20 }, new int[] { 23, 56, 48, 52 } }) // IPv4 and IPv6: family, size of a row, where the state and the PID are
        {
            int size = 0; GetExtendedTcpTable(IntPtr.Zero, ref size, false, t[0], 5, 0); size += 4096; IntPtr b = Marshal.AllocHGlobal(size);
            try { if (GetExtendedTcpTable(b, ref size, false, t[0], 5, 0) == 0) for (int i = 0, n = Marshal.ReadInt32(b); i < n; i++) if (Marshal.ReadInt32(b, 4 + i * t[1] + t[2]) == 5) all.Add((uint)Marshal.ReadInt32(b, 4 + i * t[1] + t[3])); } finally { Marshal.FreeHGlobal(b); }
        }
        return all;
    }
    public static uint InFront() { uint pid; IntPtr w = GetForegroundWindow(); return w != IntPtr.Zero && GetWindowThreadProcessId(w, out pid) != 0 ? pid : 0; }
    static System.Diagnostics.Process Same(Proc p)
    {
        System.Diagnostics.Process q = null; try { q = System.Diagnostics.Process.GetProcessById((int)p.Pid); if (Math.Abs((q.StartTime.ToUniversalTime() - new DateTime(1970, 1, 1)).TotalMilliseconds - p.Start) < 1000) return q; } catch (Exception) { }
        if (q != null) q.Dispose(); return null;
    }
    public static IntPtr Window(Proc p) { using (System.Diagnostics.Process q = Same(p)) try { return q == null ? IntPtr.Zero : q.MainWindowHandle; } catch (Exception) { return IntPtr.Zero; } }
    /// Asks a program to close, as its X button does. False if it is still open after a few seconds, for example because it asks about unsaved work.
    public static bool Close(Proc p) { using (System.Diagnostics.Process q = Same(p)) { if (q == null) return true; q.CloseMainWindow(); return q.WaitForExit(6000); } }

    // ---- programs that start with Windows
    public static List<Starter> Startup()
    {
        List<Starter> b = new List<Starter>();
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run", ok = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        FromKey(b, Registry.CurrentUser, run, ok + "Run", "Your account");
        FromKey(b, Registry.LocalMachine, run, ok + "Run", "All users");
        FromKey(b, Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", ok + "Run32", "All users (32-bit)");
        FromDir(b, Environment.SpecialFolder.Startup, Registry.CurrentUser, ok + "StartupFolder", "Your Startup folder");
        FromDir(b, Environment.SpecialFolder.CommonStartup, Registry.LocalMachine, ok + "StartupFolder", "Shared Startup folder");
        return b;
    }
    static bool Approved(RegistryKey root, string path, string name)
    {
        using (RegistryKey k = root.OpenSubKey(path)) { byte[] v = k == null ? null : k.GetValue(name) as byte[]; return v == null || v.Length == 0 || (v[0] & 1) == 0; }
    }
    static void Entry(List<Starter> b, string name, string cmd, string src, RegistryKey root, string approved, string id) { b.Add(new Starter { Name = name, Command = cmd, Source = src, Id = id, Approved = approved, Mine = root == Registry.CurrentUser, Enabled = Approved(root, approved, id) }); }
    /// Turns an entry of this user on or off, the way Task Manager does it. The entry itself stays.
    public static void SetStartup(Starter s, bool on)
    {
        if (!s.Mine) throw new Exception("This one is set for all users. Turn it off in Task Manager, Startup apps.");
        byte[] v = new byte[12]; v[0] = (byte)(on ? 2 : 3); if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(v, 4);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(s.Approved)) k.SetValue(s.Id, v, RegistryValueKind.Binary); s.Enabled = Approved(Registry.CurrentUser, s.Approved, s.Id);
    }
    static void FromKey(List<Starter> b, RegistryKey root, string path, string approved, string src)
    {
        using (RegistryKey k = root.OpenSubKey(path)) if (k != null) foreach (string n in k.GetValueNames()) Entry(b, n, Convert.ToString(k.GetValue(n)), src, root, approved, n);
    }
    static void FromDir(List<Starter> b, Environment.SpecialFolder f, RegistryKey root, string approved, string src)
    {
        string dir = Environment.GetFolderPath(f);
        if (!Directory.Exists(dir)) return;
        Type t = Type.GetTypeFromProgID("WScript.Shell"); object sh = null;
        foreach (string p in Directory.GetFiles(dir))
        {
            string name = Path.GetFileName(p), cmd = p;
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                try
                {
                    if (sh == null) sh = Activator.CreateInstance(t);
                    object l = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { p });
                    cmd = "\"" + l.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, l, null) + "\" " + l.GetType().InvokeMember("Arguments", System.Reflection.BindingFlags.GetProperty, null, l, null);
                }
                catch { }
            Entry(b, Path.GetFileNameWithoutExtension(name), cmd, src, root, approved, name);
        }
    }

    public static void Kill(uint pid, long start)
    {
        IntPtr h = OpenProcess(TERMINATE | LIMITED | SYNC, false, pid);
        if (h == IntPtr.Zero) throw new Exception(Marshal.GetLastWin32Error() == 87 ? "That process has already ended." : "Windows did not allow it. This process needs administrator rights to end.");
        try
        {
            long c, x, k, u;
            if (!GetProcessTimes(h, out c, out x, out k, out u) || Ms(c) != start || WaitForSingleObject(h, 0) == 0) throw new Exception("That process has already ended.");
            if (!TerminateProcess(h, 1)) throw new Exception("Windows refused to end it.");
            WaitForSingleObject(h, 3000);
        }
        finally { CloseHandle(h); }
    }

}
}
