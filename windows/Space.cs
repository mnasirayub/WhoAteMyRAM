// Measures the usual places where disk space piles up. Reads only; never deletes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace WhoAteMyRAM
{
    public sealed class Place { public string Label, Path, How; public long Bytes, Files; public bool Partial; }
    public static class Space
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        struct Found
        {
            public uint Attr; public long Created, Read, Written; public uint SizeHigh, SizeLow, R0, R1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Short;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindFirstFileExW(string p, int level, out Found f, int op, IntPtr z, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool FindNextFileW(IntPtr h, out Found f);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr h);
        static readonly IntPtr None = (IntPtr)(-1);
        static IntPtr First(string p, out Found f) { return FindFirstFileExW(p.StartsWith(@"\\") ? p : @"\\?\" + p, 1, out f, 0, IntPtr.Zero, 2); }

        /// Adds up a file or folder. Links are not followed; stops when time is up and says so.
        public static bool Measure(Place p, Func<bool> late)
        {
            Found f; IntPtr h = First(p.Path, out f);
            if (h == None) return false;
            FindClose(h);
            if ((f.Attr & 0x10) == 0) { p.Bytes = Size(f); p.Files = 1; return true; }
            Stack<string> todo = new Stack<string>(); todo.Push(p.Path);
            while (todo.Count > 0)
            {
                if (late()) { p.Partial = true; break; }
                string d = todo.Pop(); h = First(d + @"\*", out f);
                if (h == None) { p.Partial = true; continue; }
                do
                {
                    if ((f.Attr & 0x10) == 0) { p.Bytes += Size(f); p.Files++; }
                    else if ((f.Attr & 0x400) == 0 && f.Name != "." && f.Name != "..") todo.Push(d + "\\" + f.Name);
                } while (FindNextFileW(h, out f));
                FindClose(h);
            }
            return true;
        }
        static long Size(Found f) { return ((long)f.SizeHigh << 32) | f.SizeLow; }

        static List<Place> Places()
        {
            string H = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), L = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), W = Environment.GetFolderPath(Environment.SpecialFolder.Windows), C = W.Substring(0, 3);
            const string settings = "Clear it in Settings, System, Storage, Temporary files.";
            string[] a = {
                "npx packages", L + @"\npm-cache\_npx", "Tools downloaded by npx. They download again when needed.", "npm cache", L + @"\npm-cache\_cacache", "Clear it with: npm cache clean --force",
                "Gradle cache", H + @"\.gradle\caches", "Build files for Android and Java projects.", "Maven repository", H + @"\.m2\repository", "Java libraries. They download again when needed.",
                "NuGet packages", H + @"\.nuget\packages", "Clear it with: dotnet nuget locals all --clear", "Hugging Face models", H + @"\.cache\huggingface", "Downloaded AI models.",
                "Ollama models", H + @"\.ollama\models", "Remove single models with: ollama rm <name>", "Your temporary files", L + @"\Temp", settings, "Windows temporary files", W + @"\Temp", settings,
                "Windows Update downloads", W + @"\SoftwareDistribution\Download", settings, "Crash dumps", L + @"\CrashDumps", "Memory copies of crashed programs. Safe to delete unless you are investigating one.",
                "Full memory dump", W + @"\MEMORY.DMP", "Written after a blue screen.", "Chrome data", L + @"\Google\Chrome\User Data", "Profiles and cache. Clear the cache inside Chrome.",
                "Edge data", L + @"\Microsoft\Edge\User Data", "Profiles and cache. Clear the cache inside Edge.", "Docker disks", L + @"\Docker", "Check with: docker system df",
                "Playwright browsers", L + @"\ms-playwright", "Test browsers. Remove with: npx playwright uninstall --all", "Hibernation file", C + "hiberfil.sys", "Holds RAM while hibernating. Also used by Fast Startup.",
                "Page file", C + "pagefile.sys", "Extends RAM onto disk. Windows sizes it itself." };
            List<Place> r = new List<Place>(); for (int i = 0; i < a.Length; i += 3) r.Add(new Place { Label = a[i], Path = a[i + 1], How = a[i + 2] });
            return r;
        }
        public static List<Place> Scan(int budgetMs)
        {
            Stopwatch w = Stopwatch.StartNew(); Queue<Place> todo = new Queue<Place>(Places()); List<Place> done = new List<Place>(); Thread[] ts = new Thread[3];
            for (int i = 0; i < ts.Length; i++)
            {
                ts[i] = new Thread(delegate()
                {
                    while (true)
                    {
                        Place p; lock (todo) { if (todo.Count == 0) return; p = todo.Dequeue(); }
                        if (Measure(p, delegate { return w.ElapsedMilliseconds > budgetMs; }) && p.Bytes > 1000000) lock (done) done.Add(p);
                    }
                }, 256 * 1024) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
                ts[i].Start();
            }
            foreach (Thread t in ts) t.Join();
            done.Sort(delegate(Place a, Place b) { return b.Bytes.CompareTo(a.Bytes); });
            return done;
        }
        public static List<DriveInfo> Drives()
        {
            List<DriveInfo> r = new List<DriveInfo>();
            foreach (DriveInfo d in DriveInfo.GetDrives()) try { if (d.DriveType != DriveType.Network && d.IsReady && d.TotalSize > 0) r.Add(d); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return r;
        }
    }
}
