using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CamFinderSetup
{
    /// <summary>
    /// Self-contained installer for TotalCamFinder. Embeds TotalCamFinder.exe, installs it per-user to
    /// %LOCALAPPDATA%\TotalCamFinder, creates Start-menu + desktop shortcuts (flagged Run-as-administrator so
    /// the temporary-IP feature works), and registers an uninstaller in Add/Remove Programs. Run with
    /// /uninstall to remove. No admin needed to install; no external tools.
    /// </summary>
    public class SetupForm : Form
    {
        const string AppName = "TotalCamFinder";
        const string ExeName = "TotalCamFinder.exe";

        static string InstallDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName); } }
        static string StartMenuDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName); } }
        static string StartLnk { get { return Path.Combine(StartMenuDir, AppName + ".lnk"); } }
        static string DesktopLnk { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); } }

        CheckBox _desktop, _launch;
        Button _go;
        Label _status;

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0].ToLowerInvariant().Contains("uninstall")) { Uninstall(); return; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
        }

        public SetupForm()
        {
            Text = AppName + " Setup";
            Width = 450; Height = 250; StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; Font = new Font("Segoe UI", 9.5f);

            var title = new Label { Text = "Install " + AppName, Font = new Font("Segoe UI", 13f, FontStyle.Bold), AutoSize = true, Location = new Point(18, 16) };
            var where = new Label { Text = "Installs for your user and adds a Start-menu shortcut,\nso you always launch the current version from one place.", AutoSize = true, Location = new Point(20, 52), ForeColor = Color.DimGray };
            _desktop = new CheckBox { Text = "Also create a desktop shortcut", Checked = true, AutoSize = true, Location = new Point(20, 96) };
            _launch = new CheckBox { Text = "Launch when done", Checked = true, AutoSize = true, Location = new Point(20, 122) };
            _status = new Label { Text = "", AutoSize = true, Location = new Point(20, 165), ForeColor = Color.DimGray, MaximumSize = new Size(300, 0) };
            _go = new Button { Text = "Install", Location = new Point(338, 170), Width = 92, Height = 30, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            _go.Click += delegate { DoInstall(); };
            Controls.Add(title); Controls.Add(where); Controls.Add(_desktop); Controls.Add(_launch); Controls.Add(_status); Controls.Add(_go);
            AcceptButton = _go;
        }

        void DoInstall()
        {
            try
            {
                _go.Enabled = false; _status.Text = "Installing…"; Application.DoEvents();
                Directory.CreateDirectory(InstallDir);
                string exePath = Path.Combine(InstallDir, ExeName);

                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app"))
                {
                    if (s == null) throw new Exception("Installer is missing the embedded application.");
                    using (var fs = File.Create(exePath)) s.CopyTo(fs);
                }

                // ffmpeg for smooth H.264/H.265 live video. Optional — if it's missing the app still shows snapshots.
                try
                {
                    using (Stream s2 = Assembly.GetExecutingAssembly().GetManifestResourceStream("ffmpeg"))
                    {
                        if (s2 != null)
                            using (var fo = File.Create(Path.Combine(InstallDir, "ffmpeg.exe"))) s2.CopyTo(fo);
                    }
                }
                catch { }

                string uninst = Path.Combine(InstallDir, "uninstall.exe");
                try { File.Copy(Assembly.GetExecutingAssembly().Location, uninst, true); } catch { }

                Directory.CreateDirectory(StartMenuDir);
                CreateShortcut(StartLnk, exePath, true);
                if (_desktop.Checked) CreateShortcut(DesktopLnk, exePath, true);

                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppName))
                {
                    k.SetValue("DisplayName", AppName);
                    k.SetValue("DisplayIcon", exePath);
                    k.SetValue("DisplayVersion", "1.0");
                    k.SetValue("Publisher", "Luton Security Inc.");
                    k.SetValue("InstallLocation", InstallDir);
                    k.SetValue("UninstallString", "\"" + uninst + "\" /uninstall");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }

                _status.Text = "Done.";
                if (_launch.Checked)
                {
                    try { Process.Start(new ProcessStartInfo(StartLnk) { UseShellExecute = true }); } catch { }
                }
                MessageBox.Show(this, AppName + " is installed.\n\nLaunch it from the Start menu" + (_desktop.Checked ? " or the desktop icon." : ".") +
                    "\nTo update later, just run a newer installer.", "Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            }
            catch (Exception ex)
            {
                _status.Text = "Failed."; _go.Enabled = true;
                MessageBox.Show(this, "Install failed:\n" + ex.Message + "\n\nIf the app is open, close it and try again.", "Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        static void Uninstall()
        {
            try
            {
                try { if (File.Exists(DesktopLnk)) File.Delete(DesktopLnk); } catch { }
                try { if (Directory.Exists(StartMenuDir)) Directory.Delete(StartMenuDir, true); } catch { }
                try { Registry.CurrentUser.DeleteSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppName, false); } catch { }
                string exePath = Path.Combine(InstallDir, ExeName);
                try { if (File.Exists(exePath)) File.Delete(exePath); } catch { }
                // Remove the install folder (incl. this uninstaller) after we exit.
                try
                {
                    var psi = new ProcessStartInfo("cmd.exe", "/c timeout /t 2 >nul & rd /s /q \"" + InstallDir + "\"")
                    { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
                    Process.Start(psi);
                }
                catch { }
                MessageBox.Show(AppName + " has been removed.", "Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show("Uninstall error: " + ex.Message); }
        }

        /// <summary>Create a .lnk via WScript.Shell (late-bound COM), then flag it Run-as-administrator.</summary>
        static void CreateShortcut(string lnkPath, string target, bool runAsAdmin)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                Type st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "Find IP cameras on the network" });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            }
            catch { }
            if (runAsAdmin) TrySetRunAsAdmin(lnkPath);
        }

        /// <summary>Set the Run-as-administrator bit (LinkFlags byte at offset 0x15, bit 0x20) in a .lnk file.</summary>
        static void TrySetRunAsAdmin(string lnkPath)
        {
            try
            {
                using (var fs = new FileStream(lnkPath, FileMode.Open, FileAccess.ReadWrite))
                {
                    fs.Seek(0x15, SeekOrigin.Begin);
                    int b = fs.ReadByte();
                    if (b < 0) return;
                    fs.Seek(0x15, SeekOrigin.Begin);
                    fs.WriteByte((byte)(b | 0x20));
                }
            }
            catch { }
        }
    }
}
