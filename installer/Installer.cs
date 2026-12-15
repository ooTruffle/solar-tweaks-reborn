// Solar Tweaks Reborn installer: one exe with the app as an embedded zip ("payload.zip").
// Installs for the current user only (no admin): %LOCALAPPDATA%\Programs\Solar Tweaks Reborn,
// Start menu / desktop shortcuts, and an entry in Windows' installed apps with an uninstaller.
//
//   SolarTweaksRebornSetup.exe              the install window
//   SolarTweaksRebornSetup.exe /S [/D=dir] [/NOSHORTCUTS]  silent install
//   uninstall.exe /uninstall [/S]           (the installer copies itself there)
//
// Built by installer\build-installer.ps1 with the .NET Framework 4 C# compiler that ships with Windows.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

static class Installer
{
    const string AppName = "Solar Tweaks Reborn";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SolarTweaksReborn";
    const string Marker = ".solar-tweaks-reborn";
    // Files the user (or the launcher) edits: kept when installing over an existing copy.
    static readonly string[] Keep = { "config.json", @"launcher\launcher-settings.json" };

    static string Version
    {
        get
        {
            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            return v.Major + "." + v.Minor + "." + v.Build;
        }
    }

    static string DefaultDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName); }
    }

    static string StartMenuLink
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); }
    }

    static string DesktopLink
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); }
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool silent = false, uninstall = false, shortcuts = true;
        string dir = null;
        foreach (string a in args)
        {
            if (a.Equals("/S", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)) uninstall = true;
            else if (a.Equals("/NOSHORTCUTS", StringComparison.OrdinalIgnoreCase)) shortcuts = false;
            else if (a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)) dir = a.Substring(3);
        }
        Application.EnableVisualStyles();
        try
        {
            if (uninstall) return Uninstall(silent);
            if (silent)
            {
                Install(dir ?? DefaultDir, shortcuts, shortcuts, null);
                return 0;
            }
            Application.Run(new SetupForm());
            return 0;
        }
        catch (Exception e)
        {
            if (!silent) MessageBox.Show(e.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            else Console.Error.WriteLine(e);
            return 1;
        }
    }

    /// <summary>The launcher's window: the classic-style UI if it was built, else the plain one.</summary>
    static string LauncherExe(string dir)
    {
        string ui = Path.Combine(dir, "launcher", "solar-launcher.exe");
        return File.Exists(ui) ? ui : Path.Combine(dir, "launcher", "SolarLauncher.exe");
    }

    static void Install(string dir, bool startMenu, bool desktop, Action<string> status)
    {
        dir = Path.GetFullPath(dir);
        if (status == null) status = delegate { };
        if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length > 0 && !File.Exists(Path.Combine(dir, Marker)))
            throw new IOException(dir + " already holds other files. Pick an empty folder or an earlier Solar Tweaks Reborn install.");
        Directory.CreateDirectory(dir);

        status("Unpacking…");
        using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        {
            if (payload == null) throw new InvalidOperationException("This installer has no payload (build it with build-installer.ps1).");
            using (ZipArchive zip = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(dir, e.FullName));
                    if (!target.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (e.FullName.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                    string rel = target.Substring(dir.TrimEnd('\\').Length + 1);
                    if (Array.IndexOf(Keep, rel) >= 0 && File.Exists(target)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    e.ExtractToFile(target, true);
                }
            }
        }
        File.WriteAllText(Path.Combine(dir, Marker), Version);

        status("Adding the uninstaller…");
        string uninstaller = Path.Combine(dir, "uninstall.exe");
        string self = Assembly.GetExecutingAssembly().Location;
        if (!string.Equals(Path.GetFullPath(self), uninstaller, StringComparison.OrdinalIgnoreCase))
            File.Copy(self, uninstaller, true);
        string exe = LauncherExe(dir);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Version);
            k.SetValue("Publisher", "Solar Tweaks Reborn");
            k.SetValue("DisplayIcon", exe);
            k.SetValue("InstallLocation", dir);
            k.SetValue("UninstallString", "\"" + uninstaller + "\" /uninstall");
            k.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /uninstall /S");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(FolderSize(dir) / 1024), RegistryValueKind.DWord);
        }

        status("Adding shortcuts…");
        if (startMenu) Shortcut(StartMenuLink, exe);
        if (desktop) Shortcut(DesktopLink, exe);
        status("Installed in " + dir);
    }

    static int Uninstall(bool silent)
    {
        string dir;
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey))
        {
            dir = k == null ? null : k.GetValue("InstallLocation") as string;
        }
        if (dir == null) dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        if (!File.Exists(Path.Combine(dir, Marker)))
        {
            if (!silent) MessageBox.Show("No Solar Tweaks Reborn install was found in " + dir + ".", AppName);
            return 1;
        }
        if (!silent && MessageBox.Show("Remove Solar Tweaks Reborn from " + dir + "?\n\nYour Lunar Client install and accounts are not touched.",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return 1;
        foreach (string link in new[] { StartMenuLink, DesktopLink })
        {
            try { if (File.Exists(link)) File.Delete(link); } catch { }
        }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        // This exe lives in the folder: delete everything else now, the rest once it has exited.
        string self = Assembly.GetExecutingAssembly().Location;
        foreach (string f in Directory.GetFiles(dir))
            if (!string.Equals(f, self, StringComparison.OrdinalIgnoreCase)) TryDelete(f);
        foreach (string d in Directory.GetDirectories(dir))
        {
            try { Directory.Delete(d, true); } catch { }
        }
        ProcessStartInfo p = new ProcessStartInfo("cmd.exe",
            "/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"" + dir + "\"");
        p.CreateNoWindow = true;
        p.UseShellExecute = false;
        Process.Start(p);
        if (!silent) MessageBox.Show("Solar Tweaks Reborn was removed.", AppName);
        return 0;
    }

    static void TryDelete(string f)
    {
        try { File.Delete(f); } catch { }
    }

    static long FolderSize(string dir)
    {
        long n = 0;
        foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) n += new FileInfo(f).Length;
        return n;
    }

    static void Shortcut(string link, string target)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(shellType);
        dynamic s = shell.CreateShortcut(link);
        s.TargetPath = target;
        s.WorkingDirectory = Path.GetDirectoryName(target);
        s.IconLocation = target + ",0";
        s.Description = AppName;
        s.Save();
    }

    sealed class SetupForm : Form
    {
        readonly TextBox folder = new TextBox();
        readonly CheckBox startMenu = new CheckBox();
        readonly CheckBox desktop = new CheckBox();
        readonly CheckBox launch = new CheckBox();
        readonly Button install = new Button();
        readonly Label status = new Label();

        public SetupForm()
        {
            Text = AppName + " " + Version + " setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 250);
            Font = new Font("Segoe UI", 9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            Label title = new Label();
            title.Text = "Install " + AppName;
            title.Font = new Font("Segoe UI Semibold", 14f);
            title.SetBounds(20, 16, 480, 30);
            Label note = new Label();
            note.Text = "Cosmetic and quality-of-life tweaks for Lunar Client. Needs Lunar Client installed and signed in.";
            note.SetBounds(20, 48, 480, 36);

            Label fl = new Label();
            fl.Text = "Install folder";
            fl.SetBounds(20, 92, 480, 20);
            folder.Text = DefaultDir;
            folder.SetBounds(20, 114, 390, 26);
            Button browse = new Button();
            browse.Text = "Browse…";
            browse.SetBounds(418, 113, 82, 28);
            browse.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.SelectedPath = folder.Text;
                    if (d.ShowDialog(this) == DialogResult.OK) folder.Text = Path.Combine(d.SelectedPath, AppName);
                }
            };

            startMenu.Text = "Start menu shortcut";
            startMenu.Checked = true;
            startMenu.SetBounds(20, 150, 170, 24);
            desktop.Text = "Desktop shortcut";
            desktop.Checked = true;
            desktop.SetBounds(195, 150, 150, 24);
            launch.Text = "Open when done";
            launch.Checked = true;
            launch.SetBounds(350, 150, 150, 24);

            status.SetBounds(20, 205, 360, 24);
            status.ForeColor = Color.DimGray;
            install.Text = "Install";
            install.SetBounds(400, 200, 100, 32);
            install.Click += delegate { DoInstall(); };
            AcceptButton = install;

            Controls.AddRange(new Control[] { title, note, fl, folder, browse, startMenu, desktop, launch, status, install });
        }

        void DoInstall()
        {
            install.Enabled = false;
            UseWaitCursor = true;
            try
            {
                string dir = folder.Text.Trim();
                Install(dir, startMenu.Checked, desktop.Checked, delegate (string s) { status.Text = s; status.Refresh(); });
                UseWaitCursor = false;
                if (launch.Checked)
                {
                    string exe = LauncherExe(Path.GetFullPath(dir));
                    ProcessStartInfo p = new ProcessStartInfo(exe);
                    p.WorkingDirectory = Path.GetDirectoryName(exe);
                    Process.Start(p);
                }
                else
                {
                    MessageBox.Show(this, AppName + " is installed.", AppName);
                }
                Close();
            }
            catch (Exception e)
            {
                UseWaitCursor = false;
                install.Enabled = true;
                status.Text = "";
                MessageBox.Show(this, e.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
