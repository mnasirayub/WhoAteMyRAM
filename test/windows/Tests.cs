// Runs inside Windows PowerShell with the app's own sources. Starts its own small helpers and ends only those.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using WhoAteMyRAM;

public static class Tests
{
    const long MB = Fmt.MB, GB = Fmt.GB; static int failed, passed;
    static void Ok(bool c, string what) { if (!c) throw new Exception(what); }
    static void Eq(object a, object b) { if (!Equals(a, b)) throw new Exception("got '" + a + "', expected '" + b + "'"); }
    static void Test(string name, Action a) { try { a(); passed++; } catch (Exception e) { failed++; Console.WriteLine("FAILED " + name + ": " + e.Message); } }

    static Proc P(uint pid, string name, string cmd = "", string cwd = "", uint ppid = 1, long start = 1, string desc = "", string svc = null, long priv = 0)
    { Proc p = new Proc { Pid = pid, Name = name, Cmd = cmd, Cwd = cwd, Ppid = ppid, Start = start, Desc = desc, Services = svc == null ? null : new string[] { svc }, Private = priv, PrivWs = priv }; Owner.Resolve(p); return p; }
    static Sample S(double sec, params Proc[] ps)
    { Sample s = new Sample { Time = (long)(sec * 1000), Total = 16 * GB, Available = 8 * GB, CommitUsed = 8 * GB, CommitLimit = 32 * GB, Idle = new long[] { (long)(sec * 5e6), (long)(sec * 1e7) }, Busy = new long[] { (long)(sec * 5e6), 0 }, Kinds = new long[7] }; s.Procs.AddRange(ps); return s; }
    static Finding Find(Engine e, string kind) { return e.Findings().FirstOrDefault(f => f.Kind == kind); }
    static Trend T(int n, int step, Func<int, double> f) { Series s = new Series(240, 1); for (int i = 0; i < n; i++) s.Add(i * step, (long)(f(i) * MB)); return s.Analyse(20 * MB, .05); }

    public static int Unit()
    {
        Test("every page has an icon that stays inside its box", () => { foreach (string t in Canvas.Tabs) Ok(Icons.Data.ContainsKey(t), t); foreach (string k in Icons.Data.Keys) { System.Drawing.RectangleF b = Icons.Shape(k).GetBounds(); Ok(b.X >= 1 && b.Y >= 1 && b.Right <= 23 && b.Bottom <= 23 && b.Width > 4, k + " " + b); } });
        Test("a steady climb is a leak after 5 minutes, likely after 30", () => { Eq(T(70, 5, i => 100 + i).Verdict, Verdict.Suspected); Eq(T(200, 10, i => 100 + i).Verdict, Verdict.Likely); Eq(T(30, 5, i => 100 + i * 2).Verdict, Verdict.Watching); });
        Test("the rate is right", () => Ok(Math.Abs(T(100, 10, i => 100 + i).PerHour / MB - 360) < 5, "rate"));
        Test("garbage collection, one jump and warm-up are not leaks", () => { Eq(T(200, 10, i => 100 + i % 20 * 10).Verdict, Verdict.Stable); Eq(T(200, 10, i => i < 100 ? 100 : 400).Verdict, Verdict.Stable); Eq(T(200, 10, i => 400 - 300 * Math.Exp(-i / 10.0)).Verdict, Verdict.Stable); });
        Test("a leak hidden under garbage collection is found", () => Eq(T(200, 10, i => 100 + i + i % 20 * 10).Verdict, Verdict.Likely));
        Test("a series keeps its whole span in bounded memory", () => { Series s = new Series(100, 1); for (int i = 0; i < 5000; i++) s.Add(i, i); Ok(s.N <= 100 && s.T[0] == 0 && s.T[s.N - 1] > 4800, "span"); });
        Test("owners", () => {
            Eq(P(9, "node.exe", "node server.js", @"D:\Work\shop-api\").Label, "node: shop-api");
            Eq(P(9, "node.exe", "\"C:\\Program Files\\nodejs\\node.exe\" \"D:\\Work\\web\\node_modules\\vite\\bin\\vite.js\"", @"C:\Windows\System32\").Label, "node: web");
            Eq(P(9, "msedgewebview2.exe", "x.exe --type=renderer --webview-exe-name=SearchHost.exe --y", desc: "Microsoft Edge WebView2").Label, "SearchHost");
            Eq(P(9, "svchost.exe", svc: "Windows Search").Label, "Service: Windows Search"); Eq(P(9, "chrome.exe", desc: "Google Chrome").Label, "Google Chrome");
            Eq(P(9, "Noteboard.exe", desc: "Electron").Label, "Noteboard"); Eq(P(9, "thing.exe").Label, "thing"); Eq(P(Owner.Self, "powershell.exe").Label, "WhoAteMyRAM"); Eq(P(9, "powershell.exe").Label, "powershell"); });
        Test("tasks", () => { Eq(P(9, "node.exe", "node \"D:\\w\\node_modules\\vite\\bin\\vite.js\" build").Task, "vite build"); Eq(P(9, "node.exe", "node D:\\w\\server.js").Task, "server.js"); Eq(P(9, "chrome.exe", "chrome.exe --type=gpu-process --x").Task, "gpu-process"); Eq(P(9, "notepad.exe", "notepad.exe C:\\secret.txt").Task, ""); });
        Test("CPU is a share of the whole machine; history starts with the process", () => { Engine e = new Engine(null); Proc p = P(9, "a.exe"); e.Ingest(S(100, p)); p.CpuTime = 100000000; e.Ingest(S(110, p)); Ok(Math.Abs(p.Cpu - 50) < 1, "process " + p.Cpu); Ok(Math.Abs(e.View().Cpu - 25) < 1, "system"); });
        Test("leaks are pinned on the right process", () => { Engine e = new Engine(null); Proc a = P(9, "leaky.exe"), b = P(10, "calm.exe", priv: 400 * MB); for (int i = 0; i < 100; i++) { a.Private = (100 + i * 3) * MB; b.Handles = 200 + i * 20; e.Ingest(S(1000 + i * 5, a, b)); } Eq(Find(e, "memory-leak").Proc, a); Eq(Find(e, "handle-leak").Proc, b); Eq(e.View().Group("app:leaky").Verdict, Verdict.Suspected); });
        Test("start-up growth is not evidence", () => { Engine e = new Engine(null); Proc a = P(9, "new.exe", start: 1000000); for (int i = 0; i < 30; i++) { a.Private = (100 + Math.Min(i, 12) * 30) * MB; e.Ingest(S(1000 + i * 5, a)); } Ok(a.Track.Trends[0].Growth < MB, "growth"); });
        Test("a dev process that lost its parent is reported, one that did not is not", () => { Engine e = new Engine(null); long old = 6400000; Proc a = P(5, "node.exe", "node a", @"D:\w\api", 777, old), b = P(6, "node.exe", "node b", @"D:\w\web", 7, old); e.Ingest(S(10000, a, b, P(7, "pwsh.exe", start: old - 1000))); List<Finding> f = e.Findings().Where(x => x.Kind == "orphan").ToList(); Eq(f.Count, 1); Eq(f[0].Proc, a); });
        Test("a parent younger than its child is a reused PID", () => { Engine e = new Engine(null); e.Ingest(S(10000, P(5, "node.exe", ppid: 7, start: 1000000), P(7, "other.exe", start: 2000000))); Ok(Find(e, "orphan") != null, "orphan"); });
        Test("duplicates are found, workers are not duplicates", () => { Engine e = new Engine(null); Func<uint, uint, Proc> d = (pid, ppid) => P(pid, "node.exe", "node dev.js", @"D:\w\api", ppid); e.Ingest(S(10, d(5, 50), d(6, 60))); Ok(Find(e, "duplicate") != null, "duplicate"); e = new Engine(null); e.Ingest(S(10, d(5, 50), d(6, 50), d(7, 5))); Ok(Find(e, "duplicate") == null, "workers"); });
        Test("idle needs ten minutes, and WhoAteMyRAM never reports itself", () => { Engine e = new Engine(null); Proc a = P(9, "big.exe", priv: 900 * MB), me = P(Owner.Self, "powershell.exe", priv: 900 * MB); e.Ingest(S(0, a, me)); e.Ingest(S(5, a, me)); Ok(Find(e, "idle") == null, "too early"); for (int i = 2; i < 140; i++) e.Ingest(S(i * 5, a, me)); Eq(e.Findings().Count, 1); Eq(Find(e, "idle").Proc, a); });
        Test("a core held for minutes is reported", () => { Engine e = new Engine(null); Proc a = P(9, "spin.exe"); for (int i = 0; i < 60; i++) { a.CpuTime = i * 50000000L; e.Ingest(S(i * 5, a)); } Eq(Find(e, "cpu").Proc, a); });
        Test("the kernel finding names the driver, zombies are counted", () => { Engine e = new Engine(null); Sample s = S(10); s.Nonpaged = 2 * GB; e.Ingest(s); e.SetKernel(10, new List<Tag> { new Tag { Name = "Abcd", Raw = 7, Nonpaged = 1500 * MB } }, Enumerable.Repeat(new Zombie { Name = "git.exe", Parent = "ide.exe" }, 40).ToList(), new Dictionary<uint, string[]> { { 7, new string[] { "badnic.sys" } } }); Ok(string.Join(" ", Find(e, "kernel-pool").Evidence).Contains("badnic.sys"), "driver"); Ok(Find(e, "zombie").Title.StartsWith("40 "), "zombie"); });
        Test("evidence survives a restart; a damaged file does no harm", () => {
            string dir = Path.Combine(Path.GetTempPath(), "whoatemyram-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Engine e = new Engine(dir); Proc a = P(9, "leaky.exe"); for (int i = 0; i < 50; i++) { a.Private = (100 + i * 3) * MB; e.Ingest(S(1000 + i * 5, a)); } e.Save(); e.Save();
                e = new Engine(dir); a = P(9, "leaky.exe"); for (int i = 50; i < 100; i++) { a.Private = (100 + i * 3) * MB; e.Ingest(S(1000 + i * 5, a)); }
                Ok(Find(e, "memory-leak") != null, "leak lost");
                File.WriteAllBytes(Path.Combine(dir, "history.bin"), new byte[] { 1, 0, 0, 0, 9, 9, 9, 9, 9, 9, 9, 9, 255, 0, 0, 0, 3 }); new Engine(dir).Ingest(S(10));
            }
            finally { Directory.Delete(dir, true); } });
        Test("kinds always add up to all RAM", () => { long[] k = Kinds.Fill(100, new long[] { 10, 0, 0, 40, 0, 0, 20 }); Eq(k.Sum(), 100L); Eq(k[Kinds.Shared], 30L); Eq(Kinds.Fill(100, new long[] { 20, 0, 0, 90, 0, 0, 20 }).Sum(), 100L); });
        Test("layers rest on the kernel, end with empty RAM and fill all of it", () => {
            Moment a = new Moment { T = 0, Kinds = new long[] { 10, 20, 0, 50, 0, 15, 5 }, Keys = new string[] { "a", "b", "gone" }, Bytes = new long[] { 30, 10, 5 } }, b = new Moment { T = 2, Kinds = new long[] { 10, 20, 0, 40, 0, 20, 10 }, Keys = new string[] { "a", "b" }, Bytes = new long[] { 40, 40 } };
            List<Layer> l = Layer.Build(new Moment[] { a, b }, 100, 2); Eq(string.Join(" ", l.Select(x => x.Key).ToArray()), "kind:0 kind:1 a b rest kind:5 kind:6"); Eq(l.Last().Hi[0], 100.0); Eq(l.Last().Hi[1], 100.0); Eq(l[4].Size(0), 10.0); });
        Test("labels keep their distance and stay inside", () => { double[] y = Layer.Spread(new double[] { 5, 6, 7, 95, 99 }, 10, 0, 100); for (int i = 0; i < 5; i++) { Ok(y[i] >= 5 && y[i] <= 95, "inside"); if (i > 0) Ok(y[i] - y[i - 1] > 9.99, "distance"); } });
        Test("search finds a process by name, PID, folder and command", () => { Proc p = new Proc { Pid = 4711, Name = "node.exe", Cwd = @"C:\work\shop", Cmd = "node server.js --port 80" }; foreach (string q in new string[] { "NODE", "471", "shop", "--port" }) Ok(p.Matches(q), q); Ok(!p.Matches("python"), "python"); });
        Test("the service command quotes nothing it was not given", () => {
            string c = Services.Command("MSSQL$SHOP 1", true); Ok(c.Contains("'MSSQL$SHOP 1'") && c.Contains(".Stop()") && !c.Contains("\""), c); Ok(Services.Command("a", false).Contains(".Start()"), "start");
            foreach (string bad in new string[] { "", "a'b", "a\u2019b", "a\"b", "a`b", "a;b", "a\nb", "a|b", new string('x', 257) }) { bool no = false; try { Services.Command(bad, true); } catch (Exception) { no = true; } Ok(no, "accepted " + bad); } });
        Test("a warning names what will stop working", () => {
            Ok(Services.Warning(new Svc { Name = "Audiosrv", Title = "Windows Audio", Start = 2 }, new string[0], 0).Contains("Sound"), "sound");
            string w = Services.Warning(new Svc { Name = "x", Title = "X", Maker = "Shop Ltd", Start = 2 }, new string[] { "Y", "Z" }, 3); Ok(w.Contains("Y, Z") && w.Contains("next time Windows starts") && w.Contains("3 other"), w);
            Ok(Services.Warning(new Svc { Name = "x" }, null, 0).Contains("does not say"), "unknown"); Ok(!Services.Warning(new Svc { Name = "x", Title = "X", Start = 3 }, new string[0], 0).Contains("next time Windows starts"), "manual"); });
        Test("only a running service that accepts it can be stopped", () => { Ok(new Svc { State = 4, Accepts = 1 }.CanStop, "yes"); Ok(!new Svc { State = 4, Accepts = 4 }.CanStop, "refuses"); Ok(!new Svc { State = 1, Accepts = 1 }.CanStop, "stopped"); Ok(new Svc { State = 1, Start = 3 }.CanStart && !new Svc { State = 1, Start = 4 }.CanStart, "start"); });
        Test("the answer names the biggest eater, or nobody", () => {
            WhoAteMyRAM.Group g = new WhoAteMyRAM.Group { Key = "a", Label = "node: secret-client", Dir = @"C:\secret-client", PrivWs = 6 * GB }, self = new WhoAteMyRAM.Group { Key = "app:self", Label = "x", PrivWs = 9 * GB };
            Eq(Answer.Eater(new List<WhoAteMyRAM.Group> { self, g }, 16 * GB).Key, "a"); Ok(Answer.Eater(new List<WhoAteMyRAM.Group> { new WhoAteMyRAM.Group { Key = "b", PrivWs = GB } }, 16 * GB) == null, "small ones are not to blame"); Eq(Answer.Eater(new List<WhoAteMyRAM.Group> { new WhoAteMyRAM.Group { Key = "sys", Label = "Memory Compression", PrivWs = 5 * GB, Procs = { new Proc { System = true } } }, g }, 16 * GB).Key, "a");
            Eq(Answer.Public(g), "node"); Eq(Answer.Public(new WhoAteMyRAM.Group { Label = "Google Chrome" }), "Google Chrome"); });
        Test("the diary tells who took and gave back memory, newest first", () => {
            Moment[] m = Enumerable.Range(0, 60).Select(i => new Moment { T = i * 10, Keys = new string[] { "ai", "calm" }, Bytes = new long[] { i < 10 ? GB : i < 14 ? GB + (i - 9) * 2 * GB : i < 40 ? 9 * GB : GB, GB + i % 2 * 50 * MB } }).ToArray();
            List<Change> c = Change.Find(m, 16 * GB); Eq(c.Count, 2); Ok(c[0].Key == "ai" && c[0].Bytes == -8 * GB && c[0].To == 400, "gave back " + c[0].Bytes + " " + c[0].To); Ok(c[1].Bytes == 8 * GB && c[1].From == 90 && c[1].To == 130, "took " + c[1].From + " " + c[1].To); });
        Test("turning a service off sets its start type before stopping it", () => { string c = Services.Command("Spooler", true, "disabled"); Ok(c.IndexOf("start= disabled") > 0 && c.IndexOf("start= disabled") < c.IndexOf(".Stop()"), c); bool no = false; try { Services.Command("a", true, "auto; x"); } catch (Exception) { no = true; } Ok(no, "accepted a strange start type"); });
        Test("parts of Windows are never offered to be kept off", () => { Ok(!Services.CanKeepOff(new Svc { Name = "ProfSvc", Maker = "Microsoft Corporation" }) && !Services.CanKeepOff(new Svc { Name = "x", Maker = "" }), "risky"); Ok(Services.CanKeepOff(new Svc { Name = "HpTouchpointAnalyticsService", Maker = "HP Inc." }) && Services.CanKeepOff(new Svc { Name = "Spooler", Maker = "Microsoft Corporation" }), "optional"); });
        Test("turning a service on again restores its earlier start type", () => { string f = Path.Combine(Path.GetTempPath(), "whoatemyram-" + Guid.NewGuid().ToString("N"), "services.txt"); try { Eq(Services.Before(f, "a"), "demand"); Services.Remember(f, "a", "demand"); Services.Remember(f, "a", "delayed-auto"); Eq(Services.Before(f, "a"), "delayed-auto"); Eq(Services.Before(f, "ab"), "demand"); } finally { if (Directory.Exists(Path.GetDirectoryName(f))) Directory.Delete(Path.GetDirectoryName(f), true); } });
        Func<string, string, int, Svc> svc = (n, maker, start) => new Svc { Name = n, Title = n, Maker = maker, State = 4, Accepts = 1, Start = start, Pid = 77 };
        Func<Facts> facts = () => new Facts { Printer = true, Ram = p => 10 * MB, HasWindow = p => true, LastUsed = p => null, Needed = n => false };
        Test("only known services are suggested, and only harmless ones are ticked", () => {
            Facts f = facts(); f.Services = new List<Svc> { svc("DiagTrack", "Microsoft Corporation", 2), svc("HpTouchpointAnalyticsService", "HP Inc.", 2), svc("postgresql-x64-19", "PostgreSQL", 2), svc("UltraViewService", "", 2), svc("RpcSs", "Microsoft Corporation", 2), svc("SysMain", "Microsoft Corporation", 2), svc("SomeUpdater", "Shop Ltd", 2) };
            List<Tip> t = Advisor.Find(f); Eq(string.Join(",", t.Where(i => i.Safe).Select(i => i.Svc.Name).OrderBy(i => i).ToArray()), "DiagTrack,HpTouchpointAnalyticsService"); Eq(string.Join(",", t.Where(i => !i.Safe).Select(i => i.Svc.Name).OrderBy(i => i).ToArray()), "postgresql-x64-19,UltraViewService"); Ok(t.All(i => i.Why != "" && i.Loses != ""), "every suggestion explains itself"); });
        Test("a service that is in use, needed or cannot be stopped is not suggested", () => {
            Facts f = facts(); f.Connected.Add(77); Svc no = svc("DiagTrack", "Microsoft Corporation", 2); no.Accepts = 0; f.Services = new List<Svc> { svc("postgresql-x64-19", "x", 2), no }; Eq(Advisor.Find(f).Count, 0);
            f = facts(); f.Services = new List<Svc> { svc("DiagTrack", "Microsoft Corporation", 2) }; f.Needed = n => true; Eq(Advisor.Find(f).Count, 0); f.Needed = n => false; f.Services[0].State = 1; Eq(Advisor.Find(f).Count, 0); });
        Test("the print service is suggested only without a real printer", () => { Facts f = facts(); f.Services = new List<Svc> { svc("Spooler", "Microsoft Corporation", 2) }; Eq(Advisor.Find(f).Count, 0); f.Printer = false; Eq(Advisor.Find(f).Count, 1); Ok(!Advisor.Find(f)[0].Safe, "not ticked"); Ok(Advisor.RealPrinter("HP LaserJet 400") && !Advisor.RealPrinter("Microsoft Print to PDF") && !Advisor.RealPrinter("OneNote (Desktop)"), "names"); });
        Test("idle programs are never ticked; helpers and windowless ones are left alone", () => {
            Proc main = P(9, "big.exe"), helper = P(10, "big.exe", ppid: 9), bare = P(11, "agent.exe"), dev = P(12, "node.exe", "node D:\\w\\server.js"); Facts f = facts(); f.HasWindow = p => p.Pid == 9 || p.Pid == 10; f.Procs = new List<Proc> { main, helper, bare, dev };
            f.Findings = new List<Finding> { new Finding { Kind = "idle", Proc = main }, new Finding { Kind = "idle", Proc = helper }, new Finding { Kind = "idle", Proc = bare }, new Finding { Kind = "orphan", Proc = dev }, new Finding { Kind = "cpu", Proc = main } };
            List<Tip> t = Advisor.Find(f); Eq(string.Join(",", t.Select(i => i.Proc.Pid.ToString()).ToArray()), "9,12"); Ok(t.All(i => !i.Safe), "ticked"); f.LastUsed = p => DateTime.Now.AddMinutes(-20); Eq(string.Join(",", Advisor.Find(f).Select(i => i.Proc.Pid.ToString()).ToArray()), "12"); });
        Test("start-up suggestions: only this user's, only those that are on, never this app", () => {
            Facts f = facts(); f.Starters = new List<Starter> { new Starter { Name = "A", Mine = true, Enabled = true, Command = "C:\\a\\a.exe" }, new Starter { Name = "B", Mine = true }, new Starter { Name = "C", Enabled = true }, new Starter { Name = "WhoAteMyRAM", Mine = true, Enabled = true } }; List<Tip> t = Advisor.Find(f); Eq(t.Count, 1); Eq(t[0].Start.Name, "A"); Ok(!t[0].Safe, "ticked"); });
        Test("what Windows recorded about opened programs is read", () => {
            Dictionary<string, DateTime> u = Usage.Pca(new string[] { @"C:\A\a.exe|2026-07-03 14:37:38.872", "broken", @"C:\a\A.exe|2026-08-01 10:00:00.000", @"C:\B\b.exe|nonsense" }); Eq(u.Count, 1); Eq(u[@"c:\a\a.exe"].ToUniversalTime(), new DateTime(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc));
            byte[] b = new byte[72]; DateTime at = new DateTime(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc); BitConverter.GetBytes(at.ToFileTimeUtc()).CopyTo(b, 60); KeyValuePair<string, DateTime> k = Usage.Assist(@"P:\Gbbyf\n.rkr", b); Eq(k.Key, @"C:\Tools\a.exe"); Eq(k.Value.ToUniversalTime(), at); Ok(Usage.Assist("HRZR_PGYFRFFVBA", new byte[4]).Key == null, "other values"); });
        Test("an app counts as unused only with proof", () => {
            DateTime now = new DateTime(2026, 12, 31); Func<string, Installed> app = n => new Installed { Name = n, Dir = @"C:\Apps\" + n, Since = now.AddDays(-300), Menu = true }; Dictionary<string, DateTime> used = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase) { { @"C:\Apps\Old\old.exe", now.AddDays(-90) }, { @"C:\Apps\Fresh\f.exe", now.AddDays(-3) }, { @"C:\Apps\Setup\unins000.exe", now.AddDays(-1) }, { @"C:\Apps\Older\x.exe", now.AddDays(-2) }, { @"C:\Apps\Busy\b.exe", now.AddDays(-90) } };
            Installed young = app("New"), tool = app("Tool"), hidden = app("Lib"); young.Since = now.AddDays(-5); tool.OnPath = true; hidden.Menu = false; Installed py = app("Python 3.14"), sdk = app("Some SDK");
            List<Unused> l = Advisor.Unopened(new Installed[] { app("Old"), app("Fresh"), app("Setup"), app("Busy"), young, tool, hidden, py, sdk, new Installed { Name = "Bad", Dir = @"C:\", Since = now.AddDays(-300), Menu = true } }, used, new string[] { @"C:\Apps\Busy\service.exe" }, now);
            Eq(string.Join(",", l.Select(i => i.Name).OrderBy(i => i).ToArray()), "Old,Setup"); Eq(l.First(i => i.Name == "Old").Last, (DateTime?)now.AddDays(-90)); Ok(l.First(i => i.Name == "Setup").Last == null, "an uninstaller is not use"); });
        Test("one helper changes several services and accepts nothing unusual", () => {
            string c = Services.Batch(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("DiagTrack", "disabled"), new KeyValuePair<string, string>("MSSQL$X", "disabled") }, true); Ok(c.Contains("'DiagTrack','disabled','MSSQL$X','disabled'") && !c.Contains("\"") && c.Contains(".Stop()"), c); Ok(Services.Batch(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("a", "auto") }, false).Contains(".Start()"), "start");
            foreach (string[] bad in new string[][] { new string[] { "a'b", "disabled" }, new string[] { "a", "x" }, new string[] { "a\u2019b", "auto" } }) { bool no = false; try { Services.Batch(new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(bad[0], bad[1]) }, true); } catch (Exception) { no = true; } Ok(no, "accepted " + bad[0]); } });
        Test("services kept off by this app are found again", () => { string f = Path.GetTempFileName(); try { Services.Remember(f, "A", "auto"); Services.Remember(f, "B", "demand"); Services.Remember(f, "A", "auto"); Eq(string.Join(",", Services.KeptOff(f, new List<Svc> { new Svc { Name = "A", State = 1, Start = 4 }, new Svc { Name = "B", State = 1, Start = 3 }, new Svc { Name = "C", State = 1, Start = 4 } }).Select(i => i.Name).ToArray()), "A"); } finally { File.Delete(f); } });
        Test("closing the window keeps the app running unless the user turned that off", () => { string d = Path.Combine(Path.GetTempPath(), "whoatemyram-" + Guid.NewGuid().ToString("N")); try { Ok(new App(d).Background, "on at first"); new App(d).SetBackground(false); Ok(!new App(d).Background, "off is remembered"); App a = new App(d); a.SetTold(); Ok(new App(d).Told && !new App(d).Background, "both settings are kept"); } finally { Directory.Delete(d, true); } });
        Test("the number in a badge sits exactly in the middle", () => {
            foreach (double z in new double[] { 1, 1.25, 1.5, 2 }) foreach (string n in new string[] { "1", "3", "7", "12", "47", "99+" }) using (System.Drawing.Font f = new System.Drawing.Font("Segoe UI Semibold", (float)(12 * z), System.Drawing.GraphicsUnit.Pixel)) using (System.Drawing.Bitmap b = new System.Drawing.Bitmap(120, 80))
            {
                using (System.Drawing.Graphics q = System.Drawing.Graphics.FromImage(b)) { q.Clear(System.Drawing.Color.Black); Canvas.Badge(q, f, n, 100, 40, (float)(20 * z), System.Drawing.Color.Red, System.Drawing.Color.White); }
                int l = 999, r = -1, t = 999, m = -1, L = 999, R = -1, T0 = 999, M = -1; for (int y = 0; y < 80; y++) for (int x = 0; x < 120; x++) { System.Drawing.Color c = b.GetPixel(x, y); if (c.R > 100) { L = Math.Min(L, x); R = Math.Max(R, x); T0 = Math.Min(T0, y); M = Math.Max(M, y); } if (c.G > 100) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); m = Math.Max(m, y); } }
                Ok(r >= 0 && Math.Abs((l - L) - (R - r)) <= 1 && Math.Abs((t - T0) - (M - m)) <= 1 && l - L >= 3 && R - r >= 3, n + " at " + z + ": left " + (l - L) + " right " + (R - r) + " top " + (t - T0) + " bottom " + (M - m)); Ok(Math.Abs(R - 99) <= 1, "right edge " + R);
            } });
        Test("an update is judged by the days before and after it", () => {
            Func<string, int[], int, Seen[]> run = (ver, mb, procs) => mb.Select(m => new Seen { Key = "app:chat", Label = "Chat", Version = ver, Count = 50, Mb = new List<int> { m }, Procs = new List<int> { procs } }).ToArray();
            DateTime d0 = new DateTime(2026, 1, 1, 12, 0, 0); Func<int, Seen[][], Upgrade> cmp = (late, l) => { List<Seen> all = l.SelectMany(i => i).ToList(); for (int i = 0; i < all.Count; i++) all[i].Day = d0.AddDays(i).ToString("yyyy-MM-dd"); return Updates.Compare(all, d0.AddDays(all.Count - 1 + late)); };
            Func<int[], int[], Effect> two = (a, b) => cmp(0, new Seen[][] { run("1", a, 5), run("2", b, 5) }).Effect; int[] low = { 400, 410, 390, 420, 400, 405, 395 }, high = { 550, 560, 555, 545, 570, 550, 552 };
            Ok(cmp(0, new Seen[][] { run("1", low, 5) }) == null, "one version");
            Upgrade c = cmp(0, new Seen[][] { run("4.40", low, 5), run("4.41", high, 5) }); Eq(c.Effect, Effect.Heavier); Eq(c.From + ">" + c.To + " " + c.Day, "4.40>4.41 2026-01-08"); Eq(c.Before, 400.0 * MB); Eq(c.After, 552.0 * MB); Eq(c.DaysBefore + "," + c.DaysAfter + "," + c.Split + "," + c.Bars.Length, "7,7,7,14");
            Eq(two(new int[] { 400, 410, 390, 420 }, new int[] { 550, 560, 555, 545 }), Effect.MaybeHeavier); Eq(two(new int[] { 400, 410, 390, 420 }, new int[] { 550, 560, 555 }), Effect.Learning); Eq(two(new int[] { 400, 410, 390 }, new int[] { 550, 560, 555, 560 }), Effect.Learning);
            Eq(two(high, low), Effect.Lighter);
            Eq(two(new int[] { 300, 900, 350, 700, 400, 800, 300 }, new int[] { 900, 400, 850, 700, 500, 800, 750 }), Effect.Same); Eq(two(new int[] { 100, 101, 100, 102 }, new int[] { 140, 141, 140, 142 }), Effect.Same); Eq(two(new int[] { 2000, 2001, 2000, 2002 }, new int[] { 2100, 2101, 2100, 2102 }), Effect.Same);
            Eq(two(new int[] { 400, 440, 480, 520, 560, 600, 640 }, new int[] { 660, 700, 740, 780, 820, 860, 900 }), Effect.Same);
            Eq(cmp(0, new Seen[][] { run("1", low, 6), run("2", high, 14) }).Effect, Effect.MaybeHeavier);
            c = cmp(0, new Seen[][] { run("1", low, 5), run("2", new int[] { 600, 605, 602 }, 5), run("3", new int[] { 600, 604, 601, 603, 600 }, 5) }); Eq(c.Effect + " " + c.From + ">" + c.To + " now " + c.Now, "Heavier 1>2 now 3");
            Ok(cmp(0, new Seen[][] { run("1", low, 5), run("2", high, 5), run("1", new int[] { 400 }, 5) }) == null, "side by side");
            Seen[] few = run("2", new int[] { 550, 560, 555, 545 }, 5); few[3].Count = 3; Eq(cmp(0, new Seen[][] { run("1", low, 5), few }).Effect, Effect.Learning);
            Eq(cmp(23, new Seen[][] { run("1", low, 5), run("2", high, 5) }).Effect, Effect.Heavier); Ok(cmp(30, new Seen[][] { run("1", low, 5), run("2", high, 5) }) == null, "old news"); });
        Test("the record of versions survives a restart and stays small", () => {
            string dir = Path.Combine(Path.GetTempPath(), "whoatemyram-test-" + Guid.NewGuid().ToString("N")); DateTime d0 = new DateTime(2026, 1, 1, 12, 0, 0); long early = 1000;
            Func<int, Proc[], WhoAteMyRAM.View> view = (n, ps) => { Engine e = new Engine(null); e.Ingest(S(100, ps)); return e.View(); }; Func<Proc, string> one = p => "1";
            try
            {
                Updates u = new Updates(dir); u.Note(view(0, new Proc[] { P(9, "chat.exe", priv: 400 * MB, start: early), P(10, "chat.exe", priv: 100 * MB, start: early), P(11, "tiny.exe", priv: 5 * MB, start: early), P(12, "node.exe", priv: 900 * MB, start: early), P(13, "svchost.exe", svc: "X", priv: 900 * MB, start: early), P(14, "new.exe", priv: 900 * MB, start: (long)(d0.ToUniversalTime() - new DateTime(1970, 1, 1)).TotalMilliseconds - 60000), P(15, "odd.exe", priv: 900 * MB, start: early) }).Groups, d0, p => p.Name == "odd.exe" ? "" : "1");
                Eq(string.Join(" ", u.List.Select(i => i.Key + " " + i.Version + " " + i.Mb[0] + " " + i.Procs[0]).ToArray()), "app:chat 1 500 2");
                Proc a = P(9, "chat.exe", priv: 400 * MB, start: early), b = P(10, "chat.exe", priv: 400 * MB, start: early); a.Path = @"C:\a\chat.exe"; b.Path = @"C:\b\chat.exe"; u.Note(view(0, new Proc[] { a, b }).Groups, d0, p => p == a ? "1" : "2"); Eq(u.List[0].Count, 1);
                foreach (int m in new int[] { 400, 900 }) u.Note(view(0, new Proc[] { P(9, "chat.exe", priv: m * MB, start: early) }).Groups, d0, one);
                u = new Updates(dir); Eq(string.Join(",", u.List[0].Mb.Select(m => m.ToString()).ToArray()), "500,400,900"); Proc[] later = { P(9, "chat.exe", priv: 400 * MB, start: early) };
                u.Note(view(0, later).Groups, d0.AddDays(1), one); Eq(u.List.Count + " " + u.List[0].Mb.Count + " " + u.List[0].Mb[0] + " " + u.List[0].Count, "2 1 500 3");
                u = new Updates(dir); u.Note(view(0, later).Groups, d0.AddDays(61), one); Eq(string.Join(" ", u.List.Select(i => i.Day).ToArray()), "2026-01-02 2026-03-03");
                File.WriteAllText(Path.Combine(dir, "updates.txt"), "x\n2026-01-01|app:a|1|A|x|1|1\n2026-01-01|app:a|1|A|3||\n||||||\n"); u = new Updates(dir); Eq(u.List.Count, 0); u.Note(view(0, later).Groups, d0, p => "1|2\n3"); Eq(new Updates(dir).List.Count, 1);
            }
            finally { Directory.Delete(dir, true); } });
        Test("a heavier program becomes a finding, a lighter one does not", () => {
            Engine e = new Engine(null); Proc p = P(9, "chat.exe"); e.Ingest(S(10, p)); Upgrade c = new Upgrade { Key = "app:chat", Label = "Chat", From = "4.40", To = "4.41", Now = "4.41", Day = "2026-01-08", Before = 400 * MB, After = 552 * MB, DaysBefore = 7, DaysAfter = 7, Agree = 1, Effect = Effect.Heavier };
            e.Changes = new List<Upgrade> { c }; Finding f = Find(e, "update"); Eq(f.Title, "Chat is 38% heavier since version 4.41"); Eq(f.Severity, Engine.Warning); Eq(f.Proc, p); Eq(f.Id, "update:app:chat:4.41"); // the same after a restart of the program, so it is told once
            c.Effect = Effect.MaybeHeavier; f = Find(e, "update"); Ok(f.Title.StartsWith("Chat may be 38% heavier"), f.Title); Eq(f.Severity, Engine.Note); c.Effect = Effect.Lighter; Ok(Find(e, "update") == null, "lighter"); });
        Test("a notification shows its evidence", () => {
            Engine e = new Engine(null); Proc a = P(9, "leaky.exe"); for (int i = 0; i < 100; i++) { a.Private = (100 + i * 3) * MB; e.Ingest(S(1000 + i * 5, a)); } Notice n = Notice.Leak(Find(e, "memory-leak"));
            Eq(n.Title, "leaky may be leaking memory"); Eq(n.Line.Length, 100); Eq(n.Left, "100 MB, 8 minutes ago"); Eq(n.Right, "397 MB now"); a.Label = "node: a-very-long-project-folder-name"; Eq(Notice.Leak(Find(e, "memory-leak")).Title, "node: a-very-long-project-fol\u2026 may be leaking memory"); Ok(Notice.Leak(new Finding { Kind = "driver-leak", Title = "T", Evidence = new string[] { "E" } }).Line == null, "driver");
            Sample s = S(10, P(9, "big.exe", priv: 6 * GB)); s.Available = GB / 2; e = new Engine(null); e.Ingest(s); n = Notice.Low(Find(e, "pressure"), e.View()); Ok(Math.Abs(n.Share.Sum() - 1) < 1e-9 && n.Share[0] == 6 / 16.0, "share"); Eq(n.Left, "big holds 6.0 GB"); Eq(n.Right, "512 MB left");
            Upgrade c = new Upgrade { Key = "app:chat", Label = "Chat", To = "2", Before = 400 * MB, After = 552 * MB, Split = 1, Bars = new double[] { 400, 552 } }; Finding f = new Finding { Id = "update:app:chat:2", Title = "T", Evidence = new string[] { "E" } }; Eq(Notice.Update(f, new Upgrade[] { c }).Title, "Chat got 38% heavier"); Eq(Notice.Update(f, new Upgrade[0]).Title, "T");
            n = Notice.Unused(Enumerable.Range(1, 6).Select(i => new Tip { Title = "t" + i, Ram = i * 10 * MB }).ToList()); Eq(string.Join(" ", n.Rows.Select(r => r[0]).ToArray()), "t6 t5 t4 and 3 more"); Eq(Notice.Unused(new List<Tip> { new Tip { Title = "x" } }).Rows.Count, 1); });
        Test("numbers read well", () => { Eq(Fmt.Size(1.5 * GB), "1.5 GB"); Eq(Fmt.Size(80 * MB), "80 MB"); Eq(Fmt.Pct(0), "0%"); Eq(Fmt.Span(120), "2 minutes"); });
        return Done("unit");
    }

    static Process Helper(string script)
    {
        ProcessStartInfo i = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"" + script + "; 'up'; [Threading.Thread]::Sleep(60000)\"") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        Process p = Process.Start(i); p.StandardOutput.ReadLine(); return p;
    }
    static Proc Of(Sample s, Process p) { return s.Procs.FirstOrDefault(x => x.Pid == p.Id); }
    public static int Live()
    {
        List<Process> mine = new List<Process>();
        try
        {
            Process big = null, small = null, spin = null;
            Thread[] ts = { new Thread(() => big = Helper("$m = New-Object byte[] 83886080; for ($i = 0; $i -lt $m.Length; $i += 4096) { $m[$i] = 1 }; $env:X = 'markér'")), new Thread(() => small = Helper("$m = 1; for ($i = 0; $i -lt 20480; $i++) { $m = 1 }")), new Thread(() => spin = Helper("[void][Threading.ThreadPool]::QueueUserWorkItem([Threading.WaitCallback][Delegate]::CreateDelegate([Threading.WaitCallback], [Threading.Thread], 'SpinWait', $false, $false))")) };
            ts[2] = null; for (int i = 0; i < 2; i++) ts[i].Start(); for (int i = 0; i < 2; i++) ts[i].Join();
            mine.Add(big); mine.Add(small);
            Sample s = Probe.Snap();
            Test("RAM total matches the OS and the kinds add up to it", () => { Eq(s.Kinds.Sum(), s.Total); long os = (long)new Microsoft.VisualBasic.Devices.ComputerInfo().TotalPhysicalMemory; Eq(s.Total, os); Ok(Math.Abs((long)new Microsoft.VisualBasic.Devices.ComputerInfo().AvailablePhysicalMemory - s.Available) < 500 * MB, "available"); });
            Test("an allocation shows up at its true size on the right process", () => { double d = (Of(s, big).Private - Of(s, small).Private) / (double)MB; Ok(d > 65 && d < 100, d + " MB instead of 80"); Ok(Probe.Inspect((uint)big.Id).Largest[0].Bytes >= 80 * MB, "largest block"); });
            Test("command line, folder and parent are read", () => { Proc p = Of(s, big); Ok(p.Cmd.Contains("markér"), "cmd"); Eq(p.Cwd.TrimEnd('\\').ToLower(), Environment.CurrentDirectory.TrimEnd('\\').ToLower()); Eq(p.Ppid, Owner.Self); });
            Test("CPU use lands on the right process", () => {
                bool stop = false; Thread t = new Thread(() => { while (!stop) { } }); t.Start(); Engine e = new Engine(null); e.Ingest(Probe.Snap()); Thread.Sleep(2000); Sample b = Probe.Snap(); e.Ingest(b); stop = true;
                double c = b.Procs.First(x => x.Pid == Owner.Self).Cpu * b.Idle.Length / 100; Ok(c > .7 && c < 1.4, c + " cores instead of 1"); });
            Test("the inside of a process is readable", () => { Inside i = Probe.Inspect((uint)small.Id); Ok(i.Kinds.Count > 2 && i.Files.Count > 2 && i.Handles.Any(x => x.Label == "Thread") && i.Threads.Count > 0, "inside"); });
            Test("ending checks the start time first, then ends exactly that process", () => { Proc p = Of(s, big); bool refused = false; try { Probe.Kill(p.Pid, p.Start + 1); } catch (Exception) { refused = true; } Ok(refused && !big.HasExited, "wrong start time"); Probe.Kill(p.Pid, p.Start); Sample n = Probe.Snap(); Ok(Of(n, big) == null, "still there"); Ok(Of(n, small) != null, "wrong one ended"); });
            Test("kernel tags name their driver, start-up and exited processes are readable", () => { List<Tag> t = Probe.Tags(); Ok(t.Count > 50, "tags"); uint raw = t.First(x => x.Name == "Ntff").Raw; Ok(string.Join(",", Probe.Drivers(new uint[] { raw })[raw]).ToLower().Contains("ntfs.sys"), "ntfs"); Probe.Zombies(); Ok(Probe.Startup() != null, "startup"); });
            Test("services match what Windows itself reports", () => {
                List<Svc> all = Services.List(); ProcessStartInfo i = new ProcessStartInfo("sc.exe", "query state= all type= service bufsize= 200000") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }; Process q = Process.Start(i); string o = q.StandardOutput.ReadToEnd(); q.WaitForExit();
                Dictionary<string, bool> sc = new Dictionary<string, bool>(); string name = null; foreach (string l in o.Split('\n')) { if (l.StartsWith("SERVICE_NAME:")) name = l.Substring(13).Trim(); else if (name != null && l.TrimStart().StartsWith("STATE")) { sc[name] = l.Contains("RUNNING"); name = null; } }
                Ok(sc.Count > 100 && all.Count >= sc.Count, all.Count + " and " + sc.Count); int wrong = sc.Count(x => { Svc m = all.FirstOrDefault(a => a.Name == x.Key); return m == null || m.Running != x.Value; }); Ok(wrong <= 2, wrong + " differ");
                Svc rpc = all.First(a => a.Name == "RpcSs"); Ok(rpc.Running && !rpc.CanStop && rpc.Pid > 0 && rpc.Start == 2 && rpc.About != "" && rpc.Maker.Contains("Microsoft"), "RpcSs"); Ok(Services.Dependents("nsi").Count > 3, "dependents"); Ok(Services.Dependents("RpcSs") == null, "an answer Windows refuses must not look like none"); });
            Test("a service that does not exist gives a clear error and changes nothing", () => { string e = null; try { Services.Change("whoatemyram-no-such-service", true); } catch (Exception x) { e = x.Message; } Ok(e != null && e.Contains("no longer exists"), e); });
            Test("the helper reports the error number of Windows", () => Eq(Services.Run("whoatemyram-no-such-service", true, false), 1060));
            Test("a startup entry can be turned off and on again", () => {
                string n = "whoatemyram-test-" + Guid.NewGuid().ToString("N"); const string run = @"Software\Microsoft\Windows\CurrentVersion\Run", ok = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(run)) k.SetValue(n, "cmd.exe /c exit");
                try { Func<Starter> me = () => Probe.Startup().First(x => x.Name == n); Ok(me().Enabled && me().Mine, "on at first"); Probe.SetStartup(me(), false); Ok(!me().Enabled, "off"); Probe.SetStartup(me(), true); Ok(me().Enabled, "on"); }
                finally { using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(run)) k.DeleteValue(n, false); using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(ok)) k.DeleteValue(n, false); } });
            Test("a program with an open connection is recognised", () => { System.Net.Sockets.TcpListener l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); try { using (System.Net.Sockets.TcpClient c = new System.Net.Sockets.TcpClient()) { c.Connect((System.Net.IPEndPoint)l.LocalEndpoint); Ok(Probe.Connected().Contains(Owner.Self), "own connection"); } } finally { l.Stop(); } });
            Test("looking for unused things works on this computer and is quick", () => {
                Stopwatch w = Stopwatch.StartNew(); Sample n = Probe.Snap(); List<Tip> t = Advisor.Find(Advisor.Gather(n.Procs, new List<Finding>(), p => null)); long a = w.ElapsedMilliseconds; List<Installed> apps = Installed.All(); Dictionary<string, DateTime> used = Usage.Windows(); List<Unused> u = Advisor.Unopened(apps, used, n.Procs.Select(p => p.Path), DateTime.Now);
                Console.WriteLine("  tips " + a + " ms: " + string.Join(", ", t.Select(i => (i.Safe ? "+" : "") + i.Title).ToArray())); Console.WriteLine("  " + apps.Count + " apps, " + used.Count + " records, " + (w.ElapsedMilliseconds - a) + " ms: " + string.Join(", ", u.Select(i => i.Name + (i.Last == null ? "" : " " + i.Last.Value.ToString("yyyy-MM-dd"))).ToArray())); Ok(apps.Count > 5 && w.ElapsedMilliseconds < 8000, "slow or empty"); Ok(t.All(i => i.Svc == null || i.Svc.CanStop), "stoppable"); });
            Test("folder sizes are exact", () => {
                string d = Path.Combine(Path.GetTempPath(), "whoatemyram-space-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d + @"\a\b");
                try { File.WriteAllBytes(d + @"\1", new byte[1000]); File.WriteAllBytes(d + @"\a\b\2", new byte[234]); Place p = new Place { Path = d }; Ok(Space.Measure(p, () => false), "found"); Eq(p.Bytes, 1234L); Eq(p.Files, 2L); Ok(!p.Partial, "partial"); } finally { Directory.Delete(d, true); } });
            Test("the version of a running program is read, and not from a file that is newer than the process", () => { Proc p = Of(Probe.Snap(), small); string v = Probe.Version(p); Ok(v.StartsWith("10.0"), v); Eq(Probe.Version(new Proc { Path = p.Path, Start = 1 }), ""); Eq(Probe.Version(new Proc { Path = @"C:\no\such.exe", Start = p.Start }), ""); Eq(Probe.Packaged(@"C:\Program Files\WindowsApps\Maker.Chat_4.41.105.0_x64__abc123\app\Chat.exe"), "4.41.105"); });
            Test("a reading is fast", () => { Stopwatch w = Stopwatch.StartNew(); for (int i = 0; i < 20; i++) Probe.Snap(); double ms = w.ElapsedMilliseconds / 20.0; Console.WriteLine("  one reading: " + ms + " ms"); Ok(ms < 60, ms + " ms"); });
        }
        finally { foreach (Process p in mine) if (!p.HasExited) p.Kill(); }
        return Done("live");
    }
    static int Done(string what) { Console.WriteLine(what + ": " + passed + " passed, " + failed + " failed"); return failed; }
}
