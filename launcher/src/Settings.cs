using System;
using System.IO;
using System.Reflection;

namespace SolarLauncher
{
    public static class AppPaths
    {
        /// <summary>Folder that holds SolarLauncher.exe (the "launcher" folder).</summary>
        public static string Home
        {
            get { return Path.GetDirectoryName(Path.GetFullPath(Assembly.GetExecutingAssembly().Location)); }
        }

        /// <summary>The solar-modern folder (parent of launcher\).</summary>
        public static string SolarHome { get { return Path.GetFullPath(Path.Combine(Home, "..")); } }
        public static string CacheDir { get { string d = Path.Combine(Home, "cache"); Directory.CreateDirectory(d); return d; } }
        public static string LogsDir { get { string d = Path.Combine(Home, "logs"); Directory.CreateDirectory(d); return d; } }
        public static string SettingsFile = null;
        public static string Settings { get { return SettingsFile ?? Path.Combine(Home, "launcher-settings.json"); } }
        /// <summary>Written while a game this launcher started is running, so a reopened window can attach to it.</summary>
        public static string RunningFile { get { return Path.Combine(Home, "running.json"); } }
        /// <summary>Overridable for testing; defaults to Lunar's real accounts file.</summary>
        public static string AccountsFileOverride = null;
        public static string AccountsFile { get { return AccountsFileOverride ?? Lunar.AccountsFile; } }
    }

    /// <summary>Launcher options, stored in launcher-settings.json (unknown keys are kept).</summary>
    public sealed class LauncherSettings
    {
        public JObj Data = new JObj();

        string S(string k, string def) { string v = Data.Str(k); return string.IsNullOrEmpty(v) ? def : v; }
        void Put(string k, object v) { Data.Set(k, v); }

        public string Version { get { return S("version", "1.8.9"); } set { Put("version", value); } }
        public string Module { get { return S("module", "forge"); } set { Put("module", value); } }
        public string Branch { get { return S("branch", "master"); } set { Put("branch", value); } }
        public string CanaryPreference { get { return S("canaryPreference", ""); } set { Put("canaryPreference", value); } }
        public string AssetIndex { get { return S("assetIndex", ""); } set { Put("assetIndex", value); } }
        public string ProfileId { get { return S("profileId", ""); } set { Put("profileId", value); } }
        public string ProfileName { get { return S("profileName", "Minecraft 1.8"); } set { Put("profileName", value); } }
        public string ProfileFolder { get { return S("profileFolder", "1.8"); } set { Put("profileFolder", value); } }
        public string GameDirectory { get { return S("gameDirectory", ""); } set { Put("gameDirectory", value); } }
        public int MemoryMb { get { return Data.Int("memoryMb", 3072); } set { Put("memoryMb", new JNum(value.ToString())); } }
        public int MinMemoryMb { get { return Data.Int("minMemoryMb", 0); } set { Put("minMemoryMb", new JNum(value.ToString())); } }
        public int Width { get { return Data.Int("width", 1280); } set { Put("width", new JNum(value.ToString())); } }
        public int Height { get { return Data.Int("height", 720); } set { Put("height", new JNum(value.ToString())); } }
        public bool Fullscreen { get { return Data.Bool("fullscreen", false); } set { Put("fullscreen", value); } }
        public string ExtraJvmArgs { get { return S("extraJvmArgs", ""); } set { Put("extraJvmArgs", value); } }
        public string ExtraGameArgs { get { return S("extraGameArgs", ""); } set { Put("extraGameArgs", value); } }
        public string Server { get { return S("server", ""); } set { Put("server", value); } }
        public string Jre { get { return S("jre", "auto"); } set { Put("jre", value); } }
        public bool SolarEnabled { get { return Data.Bool("solarEnabled", true); } set { Put("solarEnabled", value); } }
        public string AgentJar { get { return S("agentJar", Path.Combine(AppPaths.SolarHome, "solar-engine-modern.jar")); } set { Put("agentJar", value); } }
        public string ConfigPath { get { return S("configPath", Path.Combine(AppPaths.SolarHome, "config.json")); } set { Put("configPath", value); } }
        public string SchemaPath
        {
            get
            {
                // engine\ in the repo and the installed copy; src\solar-engine-src\ in older setups.
                string rel = Path.Combine("agent", "src", "main", "kotlin", "com", "solartweaks", "engine", "Configuration.kt");
                string path = Path.Combine(AppPaths.SolarHome, "engine", rel);
                if (!File.Exists(path)) path = Path.Combine(AppPaths.SolarHome, "src", "solar-engine-src", rel);
                return S("schemaPath", path);
            }
            set { Put("schemaPath", value); }
        }
        /// <summary>Which client to launch: "lunar" (our direct Lunar launch) or "openlunar" (the OpenLunar instance).</summary>
        public string LaunchMethod { get { return S("launchMethod", "lunar"); } set { Put("launchMethod", value); } }
        /// <summary>Optional: the OpenLunar instance folder (or its game dir). Empty = auto-detect an openlunar-* instance.</summary>
        public string OpenLunarInstanceDir { get { return S("openLunarInstanceDir", ""); } set { Put("openLunarInstanceDir", value); } }
        /// <summary>When no OpenLunar instance is set or found, download one from OpenLunar's Codeberg releases.</summary>
        public bool OpenLunarAutoDownload { get { return Data.Bool("openLunarAutoDownload", true); } set { Put("openLunarAutoDownload", value); } }
        /// <summary>Which OpenLunar 1.8.9 variant to download (index.json id). Default is Lunar + OptiFine.</summary>
        public string OpenLunarVariant { get { return S("openLunarVariant", "lunar-1.8-lunar"); } set { Put("openLunarVariant", value); } }
        public bool UseLaunchApi { get { return Data.Bool("useLaunchApi", true); } set { Put("useLaunchApi", value); } }
        public bool EnableAttach { get { return Data.Bool("enableAttach", false); } set { Put("enableAttach", value); } }
        public string LauncherVersion { get { return S("launcherVersion", "auto"); } set { Put("launcherVersion", value); } }

        public static LauncherSettings Load()
        {
            LauncherSettings s = new LauncherSettings();
            try
            {
                if (File.Exists(AppPaths.Settings)) s.Data = (JObj)Json.Parse(Util.ReadText(AppPaths.Settings));
            }
            catch { s.Data = new JObj(); }
            s.FillFromLunar();
            return s;
        }

        /// <summary>First run: take the profile / directory / branch from Lunar's own launcher.json.</summary>
        void FillFromLunar()
        {
            JObj ls = Lunar.ReadLauncherSettings();
            if (ls == null) return;
            if (!Data.Has("profileId") && !string.IsNullOrEmpty(ls.Str("gameProfile"))) ProfileId = ls.Str("gameProfile");
            if (!Data.Has("gameDirectory") && !string.IsNullOrEmpty(ls.Str("gameDirectory"))) GameDirectory = ls.Str("gameDirectory");
            if (!Data.Has("branch") && !string.IsNullOrEmpty(ls.Str("gameBranch"))) Branch = ls.Str("gameBranch");
            if (!Data.Has("canaryPreference") && !string.IsNullOrEmpty(ls.Str("gameUpdatePreference"))) CanaryPreference = ls.Str("gameUpdatePreference");
        }

        public void Save() { Util.WriteTextAtomic(AppPaths.Settings, Json.Write(Data, "  ")); }

        public string EffectiveGameDirectory
        {
            get
            {
                if (!string.IsNullOrEmpty(GameDirectory)) return GameDirectory;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
            }
        }

        /// <summary>Mojang asset index id ("1.8" for 1.8.9, like the launcher's subversionAssets metadata).</summary>
        public string EffectiveAssetIndex
        {
            get
            {
                if (!string.IsNullOrEmpty(AssetIndex)) return AssetIndex;
                if (Version.StartsWith("1.8")) return "1.8";
                string[] p = Version.Split('.');
                return p.Length >= 2 ? p[0] + "." + p[1] : Version;
            }
        }

        public string ProfileDir { get { return Path.Combine(Lunar.Dir, "profiles", ProfileFolder); } }
        public string EffectiveLauncherVersion
        {
            get { return LauncherVersion == "auto" || string.IsNullOrEmpty(LauncherVersion) ? Lunar.InstalledLauncherVersion() : LauncherVersion; }
        }
    }
}
