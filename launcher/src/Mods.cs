// Forge mods in the profile's mods/<module>-<version> folder (for 1.8.9: mods/forge-1.8.9).
// Enabled mods are .jar/.zip; disabled ones get a .disabled suffix, which Forge ignores.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SolarLauncher
{
    public static class Mods
    {
        public static bool IsForge(LauncherSettings s)
        {
            return string.Equals(s.Module, "forge", StringComparison.OrdinalIgnoreCase);
        }

        public static string ModsDir(LauncherSettings s)
        {
            return Path.Combine(s.ProfileDir, "mods", (s.Module ?? "").ToLowerInvariant() + "-" + s.Version);
        }

        static string EnabledName(string file)
        {
            return file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? file.Substring(0, file.Length - 9) : file;
        }

        public static bool IsMod(string file)
        {
            string n = EnabledName(file);
            return n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The mods list as JSON for the UI, including the folder and why it is unavailable.</summary>
        public static JObj Json(LauncherSettings s)
        {
            bool forge = IsForge(s);
            string dir = ModsDir(s);
            JObj o = new JObj();
            o.Set("supported", forge);
            o.Set("module", s.Module);
            o.Set("version", s.Version);
            o.Set("profileDir", s.ProfileDir);
            o.Set("directory", forge ? dir : null);
            JArr arr = new JArr();
            if (forge && Directory.Exists(dir))
            {
                List<Entry> list = new List<Entry>();
                foreach (string path in Directory.GetFiles(dir))
                {
                    string file = Path.GetFileName(path);
                    if (!IsMod(file)) continue;
                    Entry e = new Entry();
                    e.File = file;
                    e.Name = EnabledName(file);
                    e.Enabled = !file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                    e.Size = new FileInfo(path).Length;
                    list.Add(e);
                }
                foreach (Entry e in list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Enabled ? 0 : 1))
                {
                    JObj m = new JObj();
                    m.Set("file", e.File);
                    m.Set("name", e.Name);
                    m.Set("enabled", e.Enabled);
                    m.Set("size", new JNum(e.Size.ToString()));
                    arr.Add(m);
                }
            }
            o.Set("mods", arr);
            return o;
        }

        sealed class Entry { public string File, Name; public bool Enabled; public long Size; }

        /// <summary>Copies a .jar/.zip into the Forge mods folder and enables it. Returns its file name.</summary>
        public static string Import(LauncherSettings s, string source, Action<string> log)
        {
            if (!IsForge(s)) throw new InvalidOperationException("Mods are managed for the Forge game module only (current: " + s.Module + ").");
            if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("Missing mod file.");
            string sourceFull = Path.GetFullPath(source);
            if (!File.Exists(sourceFull)) throw new FileNotFoundException("Mod file not found: " + source);
            string sourceName = Path.GetFileName(sourceFull);
            if (!IsMod(sourceName)) throw new InvalidOperationException("Not a .jar or .zip mod: " + sourceName);

            string baseName = EnabledName(sourceName);
            string dir = ModsDir(s);
            string target = Path.Combine(dir, baseName);
            string disabled = target + ".disabled";
            Directory.CreateDirectory(dir);

            if (string.Equals(sourceFull, target, StringComparison.OrdinalIgnoreCase))
            {
                // Already enabled; remove a stale disabled twin so Forge cannot see two copies.
                if (File.Exists(disabled)) File.Delete(disabled);
                return baseName;
            }
            if (string.Equals(sourceFull, disabled, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(target)) throw new IOException(baseName + " is already enabled in the mods folder.");
                File.Move(disabled, target);
                if (log != null) log("Enabled " + baseName + ".");
                return baseName;
            }

            File.Copy(sourceFull, target, true);
            if (File.Exists(disabled)) File.Delete(disabled);
            if (log != null) log("Imported " + baseName + " into the Forge mods folder.");
            return baseName;
        }

        /// <summary>Enables or disables a mod by adding/removing the .disabled suffix.</summary>
        public static void SetEnabled(LauncherSettings s, string file, bool enable, Action<string> log)
        {
            if (!IsForge(s)) throw new InvalidOperationException("Mods are managed for the Forge game module only (current: " + s.Module + ").");
            if (string.IsNullOrEmpty(file) || !string.Equals(Path.GetFileName(file), file, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Invalid mod file name.");
            if (!IsMod(file)) throw new InvalidOperationException("Not a .jar or .zip mod: " + file);

            string dir = ModsDir(s);
            string current = Path.Combine(dir, file);
            if (!File.Exists(current)) throw new FileNotFoundException("Mod not found: " + file);
            string baseName = EnabledName(file);
            string targetName = enable ? baseName : baseName + ".disabled";
            if (string.Equals(file, targetName, StringComparison.Ordinal)) return;
            string target = Path.Combine(dir, targetName);
            if (File.Exists(target)) throw new IOException(targetName + " already exists in the mods folder.");

            File.Move(current, target);
            if (log != null) log((enable ? "Enabled " : "Disabled ") + baseName + ".");
        }
    }
}
