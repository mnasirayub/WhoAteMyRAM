// WhoAteMyRAM-Setup.exe: carries the program's files, unpacks them to a temporary folder and runs the same install.ps1 as install.cmd does.
// For one user, without administrator rights. "/S" installs without a window.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("WhoAteMyRAM Setup")]
[assembly: AssemblyProduct("WhoAteMyRAM")]
[assembly: AssemblyVersion("VERSION")]

namespace WhoAteMyRAMSetup
{
    public static class Work
    {
        public static readonly string Menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "WhoAteMyRAM.lnk");
        /// Unpacks the files, installs, cleans up. Throws with a message for the user.
        public static void Install(IEnumerable<string> names, Func<string, Stream> open, bool autostart, string script = "install.ps1")
        {
            string dir = Path.Combine(Path.GetTempPath(), "WhoAteMyRAM-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            try
            {
                foreach (string n in names) using (Stream s = open(n)) using (FileStream f = File.Create(Path.Combine(dir, Path.GetFileName(n)))) s.CopyTo(f);
                ProcessStartInfo i = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + Path.Combine(dir, script) + "\"" + (autostart ? " -Autostart" : "")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, WorkingDirectory = dir };
                using (Process p = Process.Start(i)) { string error = p.StandardError.ReadToEnd().Trim(); p.WaitForExit(); if (p.ExitCode != 0) throw new Exception(error == "" ? "Windows PowerShell ended with error " + p.ExitCode + "." : error.Split('\n')[0].Trim()); }
            }
            finally { for (int t = 0; t < 10 && Directory.Exists(dir); t++) try { Directory.Delete(dir, true); } catch (IOException) { Thread.Sleep(200); } catch (UnauthorizedAccessException) { Thread.Sleep(200); } } // a virus scanner can hold new files for a moment
        }
    }

    public sealed class Form1 : Form
    {
        static readonly Color Page = Color.FromArgb(24, 32, 44), Ink = Color.FromArgb(231, 236, 243), Soft = Color.FromArgb(160, 173, 189), Blue = Color.FromArgb(43, 127, 209);
        readonly Label title, text; readonly CheckBox auto; readonly Button go; readonly ProgressBar bar; bool done; float k;
        int S(double v) { return (int)Math.Round(v * k); }
        Font F(string name, double px) { return new Font(name, (float)(px * k), GraphicsUnit.Pixel); }
        public Form1(Icon icon, Image logo, Action<bool> install)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f; Text = "WhoAteMyRAM Setup"; Icon = icon; AutoScaleMode = AutoScaleMode.None; ClientSize = new Size(S(460), S(300)); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen; BackColor = Page; ForeColor = Ink; Font = F("Segoe UI", 14);
            Controls.Add(new PictureBox { Image = logo, SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(S(32), S(30), S(56), S(56)) });
            title = new Label { Text = "WhoAteMyRAM", Font = F("Segoe UI Semibold", 24), AutoSize = false, Bounds = new Rectangle(S(102), S(38), S(330), S(40)), TextAlign = ContentAlignment.MiddleLeft };
            text = new Label { Text = "See what eats your memory and turn off what you do not use. It is installed only for you and needs no administrator rights.", ForeColor = Soft, Bounds = new Rectangle(S(32), S(106), S(396), S(66)) };
            auto = new CheckBox { Text = "Start with Windows, as an icon near the clock", Checked = true, FlatStyle = FlatStyle.Flat, Bounds = new Rectangle(S(34), S(178), S(396), S(28)) };
            bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Visible = false, Bounds = new Rectangle(S(32), S(188), S(396), S(6)) };
            go = new Button { Text = "Install", FlatStyle = FlatStyle.Flat, BackColor = Blue, ForeColor = Color.White, Font = F("Segoe UI Semibold", 14), Bounds = new Rectangle(S(308), S(236), S(120), S(38)) }; go.FlatAppearance.BorderSize = 0;
            Controls.AddRange(new Control[] { title, text, auto, bar, go }); AcceptButton = go;
            go.Click += (o, e) =>
            {
                if (done) { try { Process.Start(Work.Menu); } catch (Exception x) { text.Text = x.Message; return; } Close(); return; }
                bool on = auto.Checked; auto.Visible = go.Enabled = false; bar.Visible = true; text.Text = "Installing\u2026";
                new Thread(() => { string error = null; try { install(on); } catch (Exception x) { error = x.Message; } BeginInvoke(new Action(() => { bar.Visible = false; go.Enabled = true; done = error == null; auto.Visible = !done; title.Text = done ? "Ready to use" : "It could not be installed"; text.Text = error ?? "WhoAteMyRAM is in your Start menu. While it runs, its icon is near the clock."; go.Text = done ? "Open it" : "Try again"; })); }) { IsBackground = true }.Start();
            };
            FormClosing += (o, e) => { if (bar.Visible) e.Cancel = true; };
        }
    }

    public static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [STAThread] public static int Main(string[] args)
        {
            Assembly me = Assembly.GetExecutingAssembly(); string[] names = me.GetManifestResourceNames().Where(n => n != "logo.png").ToArray(); Action<bool> install = on => Work.Install(names, me.GetManifestResourceStream, on);
            if (args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase))) { try { install(false); return 0; } catch (Exception) { return 1; } }
            SetProcessDPIAware(); Application.EnableVisualStyles(); using (Stream s = me.GetManifestResourceStream("icon.ico")) using (Icon i = new Icon(s)) using (Stream l = me.GetManifestResourceStream("logo.png")) using (Image logo = Image.FromStream(l)) Application.Run(new Form1(i, logo, install)); return 0;
        }
    }
}
