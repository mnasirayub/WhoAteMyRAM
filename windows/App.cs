// Sampling rhythm, deep scan, settings and the life of the process.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace WhoAteMyRAM
{
    public sealed class ScanResult { public DateTime At; public double Seconds; public List<StartItem> Startup; public List<Place> Places; public List<DriveInfo> Drives; }
    public sealed class StartItem { public Starter Is; public string Exe; public bool Running; public long PrivWs; public double CpuSeconds; }

    public sealed class App : IDisposable
    {
        public const int Fast = 2000, Slow = 10000;
        public readonly Engine Engine; public readonly string Dir; public volatile View View; public volatile string Error; public volatile ScanResult Result; public volatile List<Svc> Services; public volatile bool WantServices; // only read while their page is open
        public readonly Usage Usage; public readonly Updates Updates; long notedAt = -1000000; public volatile Advice Advice; public bool Told; int looking; long lookedAt = -1000000, unusedAt = -1; List<Unused> unused = new List<Unused>();
        public bool Background = true; public volatile bool Watched; // Watched: somebody can see the window
        public event Action Changed;
        readonly AutoResetEvent wake = new AutoResetEvent(false); readonly Thread loop; volatile bool quit; Dictionary<uint, string[]> drivers; int scanning; long kernelAt = -1000000, savedAt;
        readonly Stopwatch clock = Stopwatch.StartNew();

        public App(string dir)
        {
            Dir = dir; Engine = new Engine(dir); Usage = new Usage(dir); Updates = new Updates(dir);
            try { string s = File.ReadAllText(Prefs); Background = !s.Contains("\"background\":false"); Told = s.Contains("\"told\":true"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            loop = new Thread(Loop) { IsBackground = true, Name = "sampling" };
        }
        string Prefs { get { return Path.Combine(Dir, "settings.json"); } }
        public void Start() { loop.Start(); }
        public void Wake() { wake.Set(); }

        public void Tick()
        {
            Engine.Ingest(Probe.Snap());
            long now = clock.ElapsedMilliseconds;
            if (now - kernelAt > (Watched ? 30000 : 120000)) { kernelAt = now; ReadKernel(); }
            if (now - savedAt > 300000) { savedAt = now; Engine.Save(); Usage.Save(); }
            View v = Engine.View();
            if (now - notedAt > 300000) { notedAt = now; Watch(v); }
            v.Programs = Updates.Programs; v.Since = Updates.Since; View = v; uint front = Probe.InFront(); if (front != 0 && front != Owner.Self) { Proc p = v.Now.Procs.FirstOrDefault(i => i.Pid == front); if (p != null) Usage.Note(p.Path); }
            if (loop.IsAlive && now > 4000 && now - lookedAt > 600000) Look(null); if (WantServices && Watched) Services = WhoAteMyRAM.Services.List();
        }
        /// Notes how much each program holds and in which version. A record that cannot be written must not stop the readings.
        void Watch(View v)
        {
            try { Updates.Note(v.Groups, DateTime.Now, Probe.Version); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Engine.Changes = v.Changes = Updates.Changes(DateTime.Now);
        }
        void ReadKernel() { Engine.SetKernel((int)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds, Probe.Tags(), Probe.Zombies(), drivers); }
        void Loop()
        {
            bool first = true;
            while (!quit)
            {
                try { Tick(); Error = null; } catch (Exception e) { Error = "Reading the system failed: " + e.Message; }
                Action c = Changed; if (c != null) c();
                if (first) { first = false; Tidy(); }
                wake.WaitOne(Watched ? Fast : Slow);
            }
        }
        /// Gives back what start-up or a scan needed once. This frees memory for real; it does not page anything out.
        static void Tidy() { GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce; GC.Collect(); }

        /// Looks for what is not used. Reads only. The list of installed programs changes rarely, so that part is read once in six hours.
        public void Look(Action done)
        {
            if (Interlocked.Exchange(ref looking, 1) != 0) return; lookedAt = clock.ElapsedMilliseconds;
            Thread t = new Thread(delegate()
            {
                try
                {
                    View v = View; if (v == null) return; Facts f = Advisor.Gather(v.Now.Procs, v.Findings, Usage.Last);
                    if (unusedAt < 0 || lookedAt - unusedAt > 21600000) { unused = Advisor.Unopened(WhoAteMyRAM.Installed.All(), Usage.All(), v.Now.Procs.Select(p => p.Path).Concat(f.Services.Where(s => !s.Stopped).Select(s => s.Path)), DateTime.Now); unusedAt = lookedAt; }
                    Advice = new Advice { Tips = Advisor.Find(f), Unused = unused, KeptOff = WhoAteMyRAM.Services.KeptOff(ServiceFile, f.Services) };
                }
                catch (Exception e) { Error = "Looking for unused things failed: " + e.Message; }
                finally { looking = 0; Action c = done ?? Changed; if (c != null) c(); }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA); t.Start(); // the shortcut reader is a COM object that wants this
        }
        /// True if the user has been told about all of these before, also in an earlier run. Remembers them.
        public bool Knows(IEnumerable<string> ids)
        {
            string f = Path.Combine(Dir, "told.txt"); HashSet<string> old = new HashSet<string>(); try { foreach (string s in File.ReadAllLines(f)) old.Add(s); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            string[] add = ids.Where(i => !old.Contains(i)).ToArray(); if (add.Length == 0) return true; try { Directory.CreateDirectory(Dir); File.AppendAllLines(f, add); } catch (IOException) { } catch (UnauthorizedAccessException) { } return false;
        }
        /// Does what the user ticked and agreed to. Returns what happened, in words.
        public string Optimize(List<Tip> list)
        {
            List<string> bad = new List<string>(); int done = 0; long ram = 0; string refused = null;
            foreach (Tip t in list.Where(i => i.Start != null)) try { Probe.SetStartup(t.Start, false); done++; } catch (Exception) { bad.Add(t.Title); }
            foreach (Tip t in list.Where(i => i.Proc != null)) try { if (t.Id.StartsWith("program:") && Probe.Window(t.Proc) != IntPtr.Zero) { if (!Probe.Close(t.Proc)) { bad.Add(t.Title); continue; } } else Kill(t.Proc); done++; ram += t.Ram; } catch (Exception) { bad.Add(t.Title); }
            List<Tip> svc = list.Where(i => i.Svc != null).ToList();
            try { List<string> ok = WhoAteMyRAM.Services.ChangeAll(svc.Select(i => i.Svc).ToList(), true, ServiceFile); foreach (Tip t in svc) if (ok.Contains(t.Svc.Name)) { done++; ram += t.Ram; } else bad.Add(t.Title); } catch (Exception e) { refused = e.Message; }
            string say = done == 0 ? "" : "Done: " + Fmt.Plural(done, "thing") + " turned off" + (ram > 0 ? ", " + Fmt.Size(ram) + " of RAM given back" : "") + ".";
            if (refused != null) say += " " + refused; if (bad.Count > 0) say += " Still running: " + string.Join(", ", bad.ToArray()) + "."; return say.Trim();
        }

        public bool Scanning { get { return scanning != 0; } }
        /// Reads driver files, start-up programs and disk usage: too heavy to repeat all the time.
        public void Scan(Action<string> done)
        {
            if (Interlocked.Exchange(ref scanning, 1) != 0) return;
            Thread t = new Thread(delegate()
            {
                string error = null;
                try { Result = DeepScan(); } catch (Exception e) { error = "The scan failed: " + e.Message; }
                Tidy(); scanning = 0; kernelAt = -1000000; Wake(); done(error);
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA); t.Start(); // the shortcut reader is a COM object that wants this
        }
        ScanResult DeepScan()
        {
            Stopwatch w = Stopwatch.StartNew(); List<Place> places = null;
            Thread disk = new Thread(delegate() { places = Space.Scan(20000); }) { IsBackground = true }; disk.Start();
            drivers = Probe.Drivers(Probe.Tags().Take(40).Select(t => t.Raw));
            List<StartItem> items = new List<StartItem>(); View v = View;
            foreach (Starter s in Probe.Startup())
            {
                StartItem i = new StartItem { Is = s, Exe = ExeOf(s.Command) }; string name = Owner.Base(i.Exe);
                if (v != null) foreach (Proc p in v.Now.Procs) if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { i.Running = true; i.PrivWs += p.PrivWs; i.CpuSeconds += p.CpuTime / 1e7; }
                items.Add(i);
            }
            disk.Join();
            return new ScanResult { At = DateTime.Now, Seconds = w.Elapsed.TotalSeconds, Places = places, Drives = Space.Drives(), Startup = items.OrderByDescending(i => i.PrivWs).ToList() };
        }
        public static string ExeOf(string cmd)
        {
            cmd = (cmd ?? "").Trim();
            if (cmd.StartsWith("\"")) { int e = cmd.IndexOf('"', 1); return e > 0 ? cmd.Substring(1, e - 1) : cmd.Substring(1); }
            int x = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (x > 0) return cmd.Substring(0, x + 4);
            int b = cmd.IndexOf(' '); return b > 0 ? cmd.Substring(0, b) : cmd;
        }
        public void Kill(Proc p)
        {
            if (p.System) throw new Exception(p.Name + " is part of the operating system. Ending it would crash the computer or log you out.");
            if (p.Pid == Owner.Self) throw new Exception("This is WhoAteMyRAM itself. Close its window instead.");
            Probe.Kill(p.Pid, p.Start); Wake();
        }

        // ---- settings
        public string ServiceFile { get { return Path.Combine(Dir, "services.txt"); } }
        public void SetBackground(bool on) { Background = on; SavePrefs(); }
        public void SetTold() { Told = true; SavePrefs(); }
        void SavePrefs() { Directory.CreateDirectory(Dir); File.WriteAllText(Prefs, "{\"background\":" + (Background ? "true" : "false") + ",\"told\":" + (Told ? "true" : "false") + "}"); }
        static string Startup { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "WhoAteMyRAM.lnk"); } }
        static string Menu { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "WhoAteMyRAM.lnk"); } }
        public bool Installed { get { return File.Exists(Menu); } }
        public bool Autostart { get { return File.Exists(Startup); } }
        public void SetAutostart(bool on)
        {
            if (!on) { File.Delete(Startup); return; }
            // The same shortcut as in the Start menu, plus the word that keeps the window closed.
            Type t = Type.GetTypeFromProgID("WScript.Shell"); dynamic sh = Activator.CreateInstance(t), from = sh.CreateShortcut(Menu), to = sh.CreateShortcut(Startup);
            to.TargetPath = from.TargetPath; to.Arguments = from.Arguments + " hidden"; to.WorkingDirectory = from.WorkingDirectory; to.IconLocation = from.IconLocation; to.Description = from.Description; to.Save();
        }
        public void Dispose()
        {
            quit = true; Wake(); if (loop.IsAlive) loop.Join(3000);
            try { Engine.Save(); Usage.Save(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static class Program
    {
        [DllImport("kernel32.dll")] static extern bool FreeConsole();
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SetCurrentProcessExplicitAppUserModelID(string id);
        public const string Show = @"Local\WhoAteMyRAM.Show", Quit = @"Local\WhoAteMyRAM.Quit";

        /// Runs until the window is closed (or, when watching in the background, until told to quit).
        public static void Run(string home, bool hidden)
        {
            bool first; EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, Show, out first), quit = new EventWaitHandle(false, EventResetMode.AutoReset, Quit);
            if (!first) { show.Set(); return; }
            FreeConsole(); // the console host would cost memory for nothing
            SetCurrentProcessExplicitAppUserModelID("WhoAteMyRAM");
            try { SetThreadDpiAwarenessContext((IntPtr)(-4)); } catch (EntryPointNotFoundException) { }
            Application.EnableVisualStyles();
            using (App app = new App(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhoAteMyRAM")))
            using (Icon icon = new Icon(Path.Combine(home, "icon.ico")))
            using (Shell shell = new Shell(app, icon, hidden && app.Background))
            {
                Application.ThreadException += (o, e) => { app.Error = "Something went wrong: " + e.Exception.Message; };
                Thread listen = new Thread(() => { WaitHandle[] h = { show, quit }; while (true) { bool open = WaitHandle.WaitAny(h) == 0; shell.Post(open ? new Action(shell.Open) : shell.Exit); if (!open) return; } }, 128 * 1024) { IsBackground = true };
                listen.Start(); app.Start();
                Application.Run(shell);
            }
        }
    }

    /// Opens and closes the window and the panel. The tray icon is there as long as the app runs.
    public sealed class Shell : ApplicationContext
    {
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how); // the first call only obeys the launcher, which starts everything hidden
        readonly App app; readonly Icon icon; readonly Control ui = new Control(); NotifyIcon tray; Window win; Popup pop; DateTime popClosed; string tip; readonly HashSet<string> told = new HashSet<string>(); DateTime lowAt;
        public Shell(App app, Icon icon, bool hidden)
        {
            this.app = app; this.icon = icon; IntPtr h = ui.Handle; // the handle lets other threads post work here
            app.Changed += () => Post(Fresh);
            Tray(); if (!hidden) Open();
        }
        public void Post(Action a) { try { ui.BeginInvoke(a); } catch (InvalidOperationException) { } }
        void Fresh() { if (win != null) win.Canvas.Fresh(); else Tell(); if (pop != null) pop.Fresh(); View v = app.View; if (v == null || tray == null) return; string t = "WhoAteMyRAM: RAM " + Fmt.Pct((1 - (double)v.Now.Available / v.Now.Total) * 100) + ", CPU " + Fmt.Pct(v.Cpu); if (t != tip) tray.Text = tip = t; }
        public void Open() { Open(-1, false); }
        void Open(int page, bool optimize)
        {
            if (pop != null) pop.Close();
            if (win == null) { win = new Window(app, icon); win.FormClosed += (o, e) => { win.Dispose(); win = null; app.WantServices = false; app.Watched = pop != null; if (app.Background) Stay(); else ExitThread(); }; win.Show(); ShowWindow(win.Handle, 5); }
            if (win.WindowState == FormWindowState.Minimized) win.WindowState = FormWindowState.Normal;
            win.Activate(); app.Watched = true; app.Wake(); if (page >= 0) win.Canvas.Go(page); if (optimize) win.Canvas.AskOptimize();
        }
        public void Exit() { if (tray != null) tray.Visible = false; ExitThread(); }
        /// The window is closed, the app goes on. The first time it says so, because a program that seems to be gone must not surprise anybody.
        void Stay()
        {
            View v = app.View; if (v != null) foreach (Finding f in v.Findings) told.Add(f.Id); GC.Collect();
            if (!app.Told) { try { app.SetTold(); } catch (Exception) { } tray.ShowBalloonTip(8000, "WhoAteMyRAM is still watching", "Click this icon to see your memory. You can turn this off in Settings.", ToolTipIcon.Info); }
        }
        void Toggle()
        {
            if (pop != null) { pop.Close(); return; } if (DateTime.Now - popClosed < TimeSpan.FromMilliseconds(300)) return; // the click on the icon has just closed it
            pop = new Popup(app, Cursor.Position); pop.Canvas.OpenMain = Open; pop.Canvas.Quit = Exit; Popup mine = pop;
            pop.FormClosed += (o, e) => { popClosed = DateTime.Now; if (pop == mine) pop = null; app.Watched = win != null && win.WindowState != FormWindowState.Minimized; Post(mine.Dispose); };
            pop.Show(); ShowWindow(pop.Handle, 5); pop.Activate(); app.Watched = true; app.Wake();
        }
        void Tray()
        {
            tray = new NotifyIcon { Icon = icon, Text = "WhoAteMyRAM", Visible = true, ContextMenu = new ContextMenu(new MenuItem[] { new MenuItem("Open WhoAteMyRAM", (o, e) => Open()), new MenuItem("Optimize\u2026", (o, e) => Open(8, true)), new MenuItem("Settings", (o, e) => Open(6, false)), new MenuItem("-"), new MenuItem("Quit", (o, e) => Exit()) }) };
            tray.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left) Toggle(); }; tray.MouseDoubleClick += (o, e) => { if (e.Button == MouseButtons.Left) Open(); }; tray.BalloonTipClicked += (o, e) => Open();
        }
        void Tell()
        {
            View v = app.View; if (tray == null || v == null) return;
            foreach (Finding f in v.Findings) if (f.Severity == 0 && (f.Kind == "pressure" || f.Kind == "commit") && DateTime.Now - lowAt > TimeSpan.FromMinutes(30))
            { lowAt = DateTime.Now; Group g = Answer.Eater(v.Groups, v.Now.Total); tray.ShowBalloonTip(10000, "Your computer is running out of memory", g == null ? f.Evidence[0] : g.Label + " holds " + Fmt.Size(g.PrivWs) + " of RAM.", ToolTipIcon.Warning); return; }
            foreach (Finding f in v.Findings) if (f.Severity < 2 && f.Kind.EndsWith("-leak") && told.Add(f.Id)) { tray.ShowBalloonTip(10000, f.Title.Length > 60 ? f.Title.Substring(0, 60) : f.Title, f.Evidence[0], ToolTipIcon.Warning); return; }
            foreach (Finding f in v.Findings) if (f.Severity < 2 && f.Kind == "update" && told.Add(f.Id) && !app.Knows(new string[] { f.Id })) { tray.ShowBalloonTip(10000, "An update made a program heavier", f.Title + ". Click the icon to see the comparison.", ToolTipIcon.Info); return; }
            Advice a = app.Advice; List<Tip> safe = a == null ? new List<Tip>() : a.Tips.Where(i => i.Safe).ToList(); bool fresh = false; foreach (Tip i in safe) fresh |= told.Add(i.Id);
            if (fresh && !app.Knows(safe.Select(i => i.Id))) tray.ShowBalloonTip(10000, Fmt.Plural(safe.Count, "thing") + " can be stopped safely", string.Join(", ", safe.Take(4).Select(i => i.Title).ToArray()) + ". Click the icon to see them.", ToolTipIcon.Info);
        }
        protected override void Dispose(bool d) { if (d) { if (tray != null) tray.Dispose(); if (pop != null) pop.Dispose(); if (win != null) win.Dispose(); ui.Dispose(); } base.Dispose(d); }
    }
}
