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
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

static partial class Installer
{
    const string AppName = "Solar Tweaks Reborn";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SolarTweaksReborn";
    const string Marker = ".solar-tweaks-reborn";
    const string Manifest = ".solar-tweaks-reborn.files";
    // Files the user (or the launcher) edits: kept when installing over an existing copy.
    static readonly string[] Keep = { "config.json", "launcher/launcher-settings.json" };

    sealed class FileState
    {
        public string Shipped;    // hash of the copy shipped in this release
        public string Installed;  // hash of the copy that was on disk after installing
    }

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
            Application.Run(new SetupForm(dir));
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
        Install(dir, startMenu, desktop, status, null);
    }

    static void Install(string dir, bool startMenu, bool desktop, Action<string> status, Action<int> progress)
    {
        dir = Path.GetFullPath(dir);
        if (status == null) status = delegate { };
        if (progress == null) progress = delegate { };
        if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length > 0 && !File.Exists(Path.Combine(dir, Marker)))
            throw new IOException(dir + " already holds other files. Pick an empty folder or an earlier Solar Tweaks Reborn install.");
        Directory.CreateDirectory(dir);
        Dictionary<string, FileState> previous = ReadManifest(dir);
        // Installs from before the manifest existed have no way to know which shipped files were
        // edited. Treat a changed overrides file as the user's on that first upgrade.
        bool legacy = !File.Exists(Path.Combine(dir, Manifest));
        Dictionary<string, FileState> state = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);

        status("Unpacking…");
        using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        {
            if (payload == null) throw new InvalidOperationException("This installer has no payload (build it with build-installer.ps1).");
            using (ZipArchive zip = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                int done = 0, total = Math.Max(1, zip.Entries.Count);
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    progress(++done * 90 / total);
                    string target = Path.GetFullPath(Path.Combine(dir, e.FullName));
                    if (!target.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (e.FullName.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                    string rel = target.Substring(dir.TrimEnd('\\').Length + 1).Replace('\\', '/');
                    string shipped = HashEntry(e);
                    bool exists = File.Exists(target);
                    string current = exists ? HashFile(target) : null;
                    bool keep = false;
                    FileState old;
                    if (exists)
                    {
                        if (Array.IndexOf(Keep, rel) >= 0) keep = true;
                        else if (previous.TryGetValue(rel, out old)) keep = !Same(current, old.Shipped);
                        else if (legacy && rel.StartsWith("overrides/", StringComparison.OrdinalIgnoreCase)) keep = !Same(current, shipped);
                    }
                    FileState now = new FileState();
                    now.Shipped = shipped;
                    now.Installed = keep ? current : shipped;
                    state[rel] = now;
                    if (keep) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    e.ExtractToFile(target, true);
                }
            }
        }
        WriteManifest(dir, state);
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

        progress(95);
        status("Adding shortcuts…");
        if (startMenu) Shortcut(StartMenuLink, exe);
        if (desktop) Shortcut(DesktopLink, exe);
        progress(100);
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

    static Dictionary<string, FileState> ReadManifest(string dir)
    {
        Dictionary<string, FileState> map = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string file = Path.Combine(dir, Manifest);
            if (!File.Exists(file)) return map;
            foreach (string line in File.ReadAllLines(file))
            {
                string[] p = line.Split('\t');
                if (p.Length != 3) continue;
                FileState s = new FileState();
                s.Shipped = p[0];
                s.Installed = p[1];
                map[p[2]] = s;
            }
        }
        catch { }
        return map;
    }

    static void WriteManifest(string dir, Dictionary<string, FileState> state)
    {
        StringBuilder sb = new StringBuilder();
        foreach (KeyValuePair<string, FileState> kv in state)
            sb.Append(kv.Value.Shipped).Append('\t').Append(kv.Value.Installed).Append('\t').Append(kv.Key).Append('\n');
        File.WriteAllText(Path.Combine(dir, Manifest), sb.ToString(), new UTF8Encoding(false));
    }

    static string HashEntry(ZipArchiveEntry e)
    {
        using (Stream s = e.Open()) return HashStream(s);
    }

    static string HashFile(string file)
    {
        using (FileStream s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            return HashStream(s);
    }

    static string HashStream(Stream s)
    {
        using (SHA256 sha = SHA256.Create())
        {
            StringBuilder sb = new StringBuilder(64);
            foreach (byte b in sha.ComputeHash(s)) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }

    static bool Same(string a, string b)
    {
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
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
}
