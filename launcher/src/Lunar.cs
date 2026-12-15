// Everything about the Lunar install: paths, the launch API (same request the official
// launcher 3.8.7 makes), checking installed files and updating them from the CDN.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace SolarLauncher
{
    public sealed class Artifact
    {
        public string Name, Sha1, Url, Type;
        public long Size;
    }

    /// <summary>The parts of the /launcher/launch response the game needs.</summary>
    public sealed class LaunchManifest
    {
        public string MainClass;
        public List<Artifact> Artifacts = new List<Artifact>();
        public List<string> JreExtraArguments = new List<string>();
        public string JreFolderChecksum;
        public List<string> JreExecutablePath = new List<string>();
        public string JreUrl, JreFallbackUrl;
        public string UiSourceSha1, UiSourceUrl, UiAssetsBaseUrl, UiAssetsIndexUrl, UiAssetsIndexSha1;
        public string TexturesIndexUrl, TexturesIndexSha1, TexturesBaseUrl;
        public string CanaryToken;     // never written to disk
        public bool FromCache;
        public string FetchedAt;

        public static LaunchManifest FromResponse(JObj r)
        {
            LaunchManifest m = new LaunchManifest();
            JObj ltd = r.Obj("launchTypeData");
            if (ltd == null) throw new InvalidDataException("Launch response has no launchTypeData");
            m.MainClass = ltd.Str("mainClass");
            foreach (object o in ltd.Arr("artifacts") ?? new JArr())
            {
                JObj a = o as JObj;
                if (a == null) continue;
                Artifact x = new Artifact();
                x.Name = a.Str("name"); x.Sha1 = a.Str("sha1"); x.Url = a.Str("url"); x.Type = a.Str("type");
                long sz; if (long.TryParse(a.Str("size"), out sz)) x.Size = sz;
                m.Artifacts.Add(x);
            }
            JObj jre = r.Obj("jre");
            if (jre == null) throw new InvalidDataException("Launch response has no jre");
            foreach (object o in jre.Arr("extraArguments") ?? new JArr()) m.JreExtraArguments.Add((string)o);
            m.JreFolderChecksum = jre.Str("folderChecksum");
            foreach (object o in jre.Arr("executablePathInArchive") ?? new JArr()) m.JreExecutablePath.Add((string)o);
            JObj dl = jre.Obj("download");
            if (dl != null) { m.JreUrl = dl.Str("url"); m.JreFallbackUrl = dl.Str("fallbackUrl"); }
            JObj ui = r.Obj("ui");
            if (ui != null)
            {
                m.UiSourceSha1 = ui.Str("sourceSha1"); m.UiSourceUrl = ui.Str("sourceUrl");
                JObj ua = ui.Obj("assets");
                if (ua != null) { m.UiAssetsBaseUrl = ua.Str("baseUrl"); m.UiAssetsIndexUrl = ua.Str("indexUrl"); m.UiAssetsIndexSha1 = ua.Str("indexSha1"); }
            }
            JObj tx = r.Obj("textures");
            if (tx != null) { m.TexturesIndexUrl = tx.Str("indexUrl"); m.TexturesIndexSha1 = tx.Str("indexSha1"); m.TexturesBaseUrl = tx.Str("baseUrl"); }
            m.CanaryToken = r.Str("canaryToken");
            m.FetchedAt = DateTime.UtcNow.ToString("o");
            return m;
        }

        public JObj ToCacheJson()
        {
            JObj o = new JObj();
            o.Set("fetchedAt", FetchedAt);
            o.Set("mainClass", MainClass);
            JArr arts = new JArr();
            foreach (Artifact a in Artifacts)
            {
                JObj j = new JObj();
                j.Set("name", a.Name); j.Set("sha1", a.Sha1); j.Set("url", a.Url); j.Set("type", a.Type); j.Set("size", new JNum(a.Size.ToString()));
                arts.Add(j);
            }
            o.Set("artifacts", arts);
            JArr ea = new JArr(); foreach (string s in JreExtraArguments) ea.Add(s);
            o.Set("jreExtraArguments", ea);
            o.Set("jreFolderChecksum", JreFolderChecksum);
            JArr ep = new JArr(); foreach (string s in JreExecutablePath) ep.Add(s);
            o.Set("jreExecutablePath", ep);
            o.Set("jreUrl", JreUrl); o.Set("jreFallbackUrl", JreFallbackUrl);
            o.Set("uiSourceSha1", UiSourceSha1); o.Set("uiSourceUrl", UiSourceUrl);
            o.Set("uiAssetsBaseUrl", UiAssetsBaseUrl); o.Set("uiAssetsIndexUrl", UiAssetsIndexUrl); o.Set("uiAssetsIndexSha1", UiAssetsIndexSha1);
            o.Set("texturesIndexUrl", TexturesIndexUrl); o.Set("texturesIndexSha1", TexturesIndexSha1); o.Set("texturesBaseUrl", TexturesBaseUrl);
            return o;
        }

        public static LaunchManifest FromCacheJson(JObj o)
        {
            LaunchManifest m = new LaunchManifest();
            m.FromCache = true;
            m.FetchedAt = o.Str("fetchedAt");
            m.MainClass = o.Str("mainClass");
            foreach (object x in o.Arr("artifacts") ?? new JArr())
            {
                JObj a = (JObj)x;
                Artifact t = new Artifact();
                t.Name = a.Str("name"); t.Sha1 = a.Str("sha1"); t.Url = a.Str("url"); t.Type = a.Str("type");
                long sz; if (long.TryParse(a.Str("size"), out sz)) t.Size = sz;
                m.Artifacts.Add(t);
            }
            foreach (object x in o.Arr("jreExtraArguments") ?? new JArr()) m.JreExtraArguments.Add((string)x);
            m.JreFolderChecksum = o.Str("jreFolderChecksum");
            foreach (object x in o.Arr("jreExecutablePath") ?? new JArr()) m.JreExecutablePath.Add((string)x);
            m.JreUrl = o.Str("jreUrl"); m.JreFallbackUrl = o.Str("jreFallbackUrl");
            m.UiSourceSha1 = o.Str("uiSourceSha1"); m.UiSourceUrl = o.Str("uiSourceUrl");
            m.UiAssetsBaseUrl = o.Str("uiAssetsBaseUrl"); m.UiAssetsIndexUrl = o.Str("uiAssetsIndexUrl"); m.UiAssetsIndexSha1 = o.Str("uiAssetsIndexSha1");
            m.TexturesIndexUrl = o.Str("texturesIndexUrl"); m.TexturesIndexSha1 = o.Str("texturesIndexSha1"); m.TexturesBaseUrl = o.Str("texturesBaseUrl");
            return m;
        }

        public IEnumerable<Artifact> OfType(string t) { return Artifacts.Where(a => a.Type == t); }

        /// <summary>natives/&lt;hash&gt;: sha1 of the sorted "name:sha1" lines of NATIVES artifacts, first 16 hex chars (launcher WY()).</summary>
        public string NativesHash()
        {
            List<string> lines = OfType("NATIVES").Select(a => a.Name + ":" + a.Sha1).ToList();
            lines.Sort(StringComparer.Ordinal);
            return Util.Sha1(Encoding.UTF8.GetBytes(string.Join("\n", lines))).Substring(0, 16);
        }
    }

    public sealed class FileReport
    {
        public List<Artifact> BadArtifacts = new List<Artifact>();
        public bool NativesMissing, UiMissing, JreMissing, AssetIndexMissing;
        public string NativesDir, UiDir, JavaPath;
        public bool UpToDate { get { return BadArtifacts.Count == 0 && !UiMissing && !JreMissing; } }

        public string Describe()
        {
            StringBuilder sb = new StringBuilder();
            if (BadArtifacts.Count > 0)
            {
                sb.AppendLine(BadArtifacts.Count + " game file(s) differ from what Lunar's launch API lists:");
                foreach (Artifact a in BadArtifacts.Take(15)) sb.AppendLine("   " + a.Type + "  " + a.Name);
                if (BadArtifacts.Count > 15) sb.AppendLine("   ...");
            }
            if (UiMissing) sb.AppendLine("Game UI is not installed: " + UiDir);
            if (JreMissing) sb.AppendLine("Java runtime is not installed: " + JavaPath);
            if (NativesMissing) sb.AppendLine("Natives folder will be created: " + NativesDir);
            if (AssetIndexMissing) sb.AppendLine("Warning: Minecraft asset index is missing (open the official launcher once).");
            if (sb.Length == 0) sb.AppendLine("All game files are up to date.");
            return sb.ToString();
        }
    }

    public static class Lunar
    {
        public const string DefaultLauncherVersion = "3.8.7-ow";
        public static string LauncherVersion = DefaultLauncherVersion;
        public static string UserAgent { get { return "Lunar Client Launcher v" + LauncherVersion; } }

        /// <summary>Same as the launcher: LUNAR_CLIENT_DIRECTORY or %USERPROFILE%\.lunarclient.</summary>
        public static string Dir
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("LUNAR_CLIENT_DIRECTORY");
                if (!string.IsNullOrEmpty(env)) return Path.GetFullPath(env);
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".lunarclient");
            }
        }

        public static string Multiver { get { return Path.Combine(Dir, "offline", "multiver"); } }
        public static string NativesRoot { get { return Path.Combine(Multiver, "natives"); } }
        public static string UiRoot { get { return Path.Combine(Dir, "ui"); } }
        public static string SharedDir { get { return Path.Combine(Dir, "shared"); } }
        public static string TexturesDir { get { return Path.Combine(Dir, "textures"); } }
        public static string LauncherCache { get { return Path.Combine(Dir, "launcher-cache"); } }
        public static string JreRoot { get { return Path.Combine(Dir, "jre"); } }
        public static string SettingsGameDir { get { return Path.Combine(Dir, "settings", "game"); } }
        public static string AccountsFile { get { return Path.Combine(SettingsGameDir, "accounts.json"); } }
        public static string LauncherJson { get { return Path.Combine(Dir, "settings", "launcher.json"); } }

        public static JObj ReadLauncherSettings()
        {
            try { return ((JObj)Json.Parse(Util.ReadText(LauncherJson))).Obj("settings"); }
            catch { return null; }
        }

        /// <summary>Lunar's recent launch profiles (settings/cache.json, profileSelectHistory.lunar), newest first.</summary>
        public static JArr RecentProfiles()
        {
            JArr result = new JArr();
            try
            {
                string file = Path.Combine(Dir, "settings", "cache.json");
                JObj root = Json.Parse(Util.ReadText(file)) as JObj;
                JObj hist = root == null ? null : root.Obj("profileSelectHistory");
                JArr lunar = hist == null ? null : hist.Arr("lunar");
                if (lunar == null) return result;
                for (int i = 0; i < lunar.Count && result.Count < 40; i++)
                {
                    JObj e = lunar[i] as JObj;
                    if (e == null) continue;
                    string version = e.Str("version"), module = e.Str("module"), profileId = e.Str("profileId");
                    if (string.IsNullOrEmpty(version) || string.IsNullOrEmpty(profileId)) continue;
                    JObj p = new JObj();
                    p.Set("version", version);
                    p.Set("module", module ?? "");
                    p.Set("profileId", profileId);
                    p.Set("time", e.Get("time"));
                    result.Add(p);
                }
            }
            catch { }
            return result;
        }

        public static string InstalledLauncherVersion()
        {
            try
            {
                JObj root = (JObj)Json.Parse(Util.ReadText(LauncherJson));
                JObj i = root.Obj("__internal__");
                JObj m = i == null ? null : i.Obj("migrations");
                string v = m == null ? null : m.Str("version");
                if (!string.IsNullOrEmpty(v)) return v;
            }
            catch { }
            return DefaultLauncherVersion;
        }

        /// <summary>The launcher's installation id (launcher-cache/installation-id). Sent to Lunar exactly as the launcher does.</summary>
        public static string InstallationId()
        {
            try
            {
                string s = File.ReadAllText(Path.Combine(LauncherCache, "installation-id")).Trim();
                Guid g;
                if (Guid.TryParse(s, out g)) return s;
            }
            catch { }
            return null;
        }

        public static string OsRelease()
        {
            Version v = Environment.OSVersion.Version;
            return v.Major + "." + v.Minor + "." + v.Build;
        }

        /// <summary>
        /// POST https://api.lunarclientprod.com/launcher/launch, body = launcher base data + launch data,
        /// identical to PQe.call() in the launcher's main process.
        /// </summary>
        public static LaunchManifest FetchLaunch(LauncherSettings s, string installationId, Action<string> log)
        {
            JObj body = new JObj();
            body.Set("installation_id", installationId ?? "not specified");
            body.Set("os", "win32");
            body.Set("os_release", OsRelease());
            body.Set("arch", Environment.Is64BitOperatingSystem ? "x64" : "ia32");
            body.Set("launcher_version", LauncherVersion);
            body.Set("version", s.Version);
            body.Set("branch", s.Branch);
            body.Set("args", new JArr());
            body.Set("module", s.Module);
            if (!string.IsNullOrEmpty(s.CanaryPreference)) body.Set("canary_preference", s.CanaryPreference);
            JObj profile = new JObj();
            profile.Set("id", s.ProfileId);
            profile.Set("name", s.ProfileName);
            body.Set("profile", profile);

            Dictionary<string, string> h = new Dictionary<string, string>();
            h["User-Agent"] = UserAgent;
            h["sentry-trace"] = "not specified";
            h["X-Installation-Id"] = installationId ?? "not specified";
            log("Asking the launch API for " + s.Version + " (" + s.Module + ", branch " + s.Branch + ")...");
            HttpResult r = Http.Send("POST", "https://api.lunarclientprod.com/launcher/launch", Json.Compact(body), "application/json", h, 30000);
            if (!r.Ok) throw new IOException("Launch API returned HTTP " + r.Status);
            JObj resp = Json.Parse(r.Body) as JObj;
            if (resp == null) throw new IOException("Launch API returned something that is not JSON");
            JObj err = resp.Obj("error");
            if (err != null) throw new IOException("Launch API error: " + err.Str("code") + " " + err.Str("message"));
            if (!resp.Bool("success", true)) throw new IOException("Launch API said success=false");
            return LaunchManifest.FromResponse(resp);
        }

        // ------------------------------------------------------------ verification
        static Dictionary<string, string> hashCache;
        static string HashCacheFile { get { return Path.Combine(AppPaths.CacheDir, "hashes.json"); } }

        /// <summary>SHA-1 of a file, cached by size + mtime so repeated checks are instant.</summary>
        public static string CachedSha1(string path)
        {
            if (hashCache == null)
            {
                hashCache = new Dictionary<string, string>();
                try
                {
                    JObj o = (JObj)Json.Parse(Util.ReadText(HashCacheFile));
                    foreach (KeyValuePair<string, object> kv in o) hashCache[kv.Key] = (string)kv.Value;
                }
                catch { }
            }
            FileInfo fi = new FileInfo(path);
            string key = path.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            string h;
            if (hashCache.TryGetValue(key, out h)) return h;
            h = Util.Sha1File(path);
            hashCache[key] = h;
            return h;
        }

        public static void SaveHashCache()
        {
            if (hashCache == null) return;
            try
            {
                JObj o = new JObj();
                foreach (KeyValuePair<string, string> kv in hashCache)
                {
                    string file = kv.Key.Split('|')[0];
                    if (File.Exists(file)) o.Set(kv.Key, kv.Value);
                }
                Util.WriteTextAtomic(HashCacheFile, Json.Write(o, " "));
            }
            catch { }
        }

        public static string JavaFor(LaunchManifest m)
        {
            List<string> parts = new List<string>();
            parts.Add(JreRoot);
            parts.Add(m.JreFolderChecksum ?? "");
            parts.AddRange(m.JreExecutablePath);
            return Path.Combine(parts.ToArray());
        }

        public static string UiDirFor(LaunchManifest m)
        {
            return string.IsNullOrEmpty(m.UiSourceSha1) ? UiRoot : Path.Combine(UiRoot, m.UiSourceSha1);
        }

        public static FileReport Verify(LaunchManifest m, string assetIndex)
        {
            FileReport r = new FileReport();
            foreach (Artifact a in m.Artifacts)
            {
                string p = Path.Combine(Multiver, a.Name.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(p) || !string.Equals(CachedSha1(p), a.Sha1, StringComparison.OrdinalIgnoreCase)) r.BadArtifacts.Add(a);
            }
            r.NativesDir = Path.Combine(NativesRoot, m.NativesHash());
            r.NativesMissing = !Directory.Exists(r.NativesDir) || Directory.GetFiles(r.NativesDir).Length == 0;
            r.UiDir = UiDirFor(m);
            if (!string.IsNullOrEmpty(m.UiSourceSha1))
            {
                string marker = Path.Combine(r.UiDir, ".sha1");
                r.UiMissing = !File.Exists(marker) || File.ReadAllText(marker).Trim() != m.UiSourceSha1;
            }
            r.JavaPath = JavaFor(m);
            r.JreMissing = !File.Exists(r.JavaPath);
            r.AssetIndexMissing = !File.Exists(Path.Combine(SharedDir, "assets", "indexes", assetIndex + ".json"));
            SaveHashCache();
            return r;
        }

        // ------------------------------------------------------------ updating (user-triggered)
        public static void ExtractNatives(LaunchManifest m, string dir, Action<string> log)
        {
            Directory.CreateDirectory(dir);
            foreach (Artifact a in m.OfType("NATIVES"))
            {
                string zip = Path.Combine(Multiver, a.Name);
                log("Extracting " + a.Name + " -> " + dir);
                using (ZipArchive z = ZipFile.OpenRead(zip))
                {
                    foreach (ZipArchiveEntry e in z.Entries)
                    {
                        if (string.IsNullOrEmpty(e.Name)) continue;
                        string target = Path.GetFullPath(Path.Combine(dir, e.FullName));
                        if (!target.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        e.ExtractToFile(target, true);
                    }
                }
            }
        }

        public static void Update(LaunchManifest m, FileReport r, Action<string> log)
        {
            foreach (Artifact a in r.BadArtifacts)
            {
                string dest = Path.Combine(Multiver, a.Name.Replace('/', Path.DirectorySeparatorChar));
                log("Downloading " + a.Name + (a.Size > 0 ? " (" + (a.Size / 1024) + " KB)" : "") + "...");
                Http.DownloadVerified(a.Url, dest, a.Sha1, log);
            }
            if (r.BadArtifacts.Any(a => a.Type == "NATIVES") || r.NativesMissing) ExtractNatives(m, r.NativesDir, log);

            if (r.JreMissing && !string.IsNullOrEmpty(m.JreFolderChecksum))
            {
                string zip = Path.Combine(JreRoot, m.JreFolderChecksum + ".zip");
                log("Downloading Java runtime " + string.Join("/", m.JreExecutablePath.Take(1)) + "...");
                try { Http.DownloadVerified(m.JreUrl, zip, null, log); }
                catch (Exception e) { log("Primary JRE download failed (" + e.Message + "), trying the mirror..."); Http.DownloadVerified(m.JreFallbackUrl, zip, null, log); }
                string dir = Path.Combine(JreRoot, m.JreFolderChecksum);
                log("Extracting Java runtime...");
                ZipFile.ExtractToDirectory(zip, dir);
                File.Delete(zip);
            }

            if (r.UiMissing && !string.IsNullOrEmpty(m.UiSourceSha1))
            {
                string zip = Path.Combine(LauncherCache, "ui-" + m.UiSourceSha1 + ".zip");
                if (!File.Exists(zip) || Util.Sha1File(zip) != m.UiSourceSha1)
                {
                    log("Downloading game UI " + m.UiSourceSha1.Substring(0, 8) + "...");
                    Http.DownloadVerified(m.UiSourceUrl, zip, m.UiSourceSha1, log);
                }
                string dir = Path.Combine(UiRoot, m.UiSourceSha1);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                log("Extracting game UI...");
                ZipFile.ExtractToDirectory(zip, dir);
                if (!string.IsNullOrEmpty(m.UiAssetsIndexUrl))
                    SyncIndex(m.UiAssetsIndexUrl, m.UiAssetsIndexSha1, m.UiAssetsBaseUrl, Path.Combine(dir, "assets"), "uiIndex-" + m.UiSourceSha1 + ".txt", log);
                File.WriteAllText(Path.Combine(dir, ".sha1"), m.UiSourceSha1);
            }
            if (!string.IsNullOrEmpty(m.TexturesIndexUrl))
            {
                try { SyncIndex(m.TexturesIndexUrl, m.TexturesIndexSha1, m.TexturesBaseUrl, TexturesDir, "texturesIndex.txt", log); }
                catch (Exception e) { log("Texture update skipped: " + e.Message); }   // the launcher treats this as non-fatal too
            }
            SaveHashCache();
        }

        /// <summary>
        /// Lunar's indexed downloader (V0): an index of "path sha1 size mtime" lines; each file is baseUrl + sha1.
        /// The index itself is cached in launcher-cache and checked against indexSha1.
        /// </summary>
        public static int SyncIndex(string indexUrl, string indexSha1, string baseUrl, string destination, string cacheName, Action<string> log)
        {
            string cached = Path.Combine(LauncherCache, cacheName);
            string text = null;
            if (File.Exists(cached) && Util.Sha1File(cached) == indexSha1) text = File.ReadAllText(cached);
            else
            {
                Http.DownloadVerified(indexUrl, cached, indexSha1, log);
                text = File.ReadAllText(cached);
            }
            int fetched = 0;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim('\r');
                if (line.Trim().Length == 0) continue;
                string[] p = line.Split(' ');
                if (p.Length < 4) continue;
                string sha = p[p.Length - 3];
                long size; long.TryParse(p[p.Length - 2], out size);
                string rel = string.Join(" ", p, 0, p.Length - 3);
                string dest = Path.GetFullPath(Path.Combine(destination, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(dest) && new FileInfo(dest).Length == size) continue;
                Http.DownloadVerified(baseUrl + sha, dest, sha, log);
                fetched++;
            }
            if (fetched > 0) log("Fetched " + fetched + " file(s) into " + destination);
            return fetched;
        }

        public static string CachedManifestPath(LauncherSettings s)
        {
            return Path.Combine(AppPaths.CacheDir, "manifest-" + s.Version + "-" + s.Module + ".json");
        }

        public static void SaveManifest(LauncherSettings s, LaunchManifest m)
        {
            try { Util.WriteTextAtomic(CachedManifestPath(s), Json.Write(m.ToCacheJson(), "  ")); } catch { }
        }

        public static LaunchManifest LoadCachedManifest(LauncherSettings s)
        {
            string p = CachedManifestPath(s);
            if (!File.Exists(p)) return null;
            return LaunchManifest.FromCacheJson((JObj)Json.Parse(Util.ReadText(p)));
        }

        /// <summary>All Lunar-managed Java runtimes, newest first.</summary>
        public static List<string> InstalledJres()
        {
            List<string> r = new List<string>();
            if (!Directory.Exists(JreRoot)) return r;
            foreach (string hashDir in Directory.GetDirectories(JreRoot))
                foreach (string sub in Directory.GetDirectories(hashDir))
                {
                    string j = Path.Combine(sub, "bin", "javaw.exe");
                    if (File.Exists(j)) r.Add(j);
                }
            r.Sort((a, b) => File.GetLastWriteTimeUtc(Path.GetDirectoryName(Path.GetDirectoryName(b))).CompareTo(File.GetLastWriteTimeUtc(Path.GetDirectoryName(Path.GetDirectoryName(a)))));
            return r;
        }

        public const string Log4jTemplate =
"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Configuration status=\"WARN\">\n    <Appenders>\n        <Console name=\"SysOut\" target=\"SYSTEM_OUT\">\n            <PatternLayout pattern=\"[%d{HH:mm:ss}] [%t/%level]: %msg{nolookups}%n\"/>\n        </Console>\n        <Queue name=\"ServerGuiConsole\">\n            <PatternLayout pattern=\"[%d{HH:mm:ss} %level]: %msg{nolookups}%n\"/>\n        </Queue>\n        <RollingRandomAccessFile name=\"File\" fileName=\"absolute-path-here\" filePattern=\"gz-absolute-path-here\">\n            <PatternLayout pattern=\"[%d{HH:mm:ss}] [%t/%level]: %msg{nolookups}%n\"/>\n            <Policies>\n                <TimeBasedTriggeringPolicy/>\n                <OnStartupTriggeringPolicy/>\n            </Policies>\n        </RollingRandomAccessFile>\n        <Async name=\"AsyncFile\">\n            <AppenderRef ref=\"File\"/>\n        </Async>\n        <Listener name=\"Tracy\">\n            <PatternLayout pattern=\"(%F:%L): %msg{nolookups}%n\"/>\n        </Listener>\n    </Appenders>\n    <Loggers>\n        <Root level=\"info\">\n            <filters>\n                <MarkerFilter marker=\"NETWORK_PACKETS\" onMatch=\"DENY\" onMismatch=\"NEUTRAL\"/>\n            </filters>\n            <AppenderRef ref=\"SysOut\"/>\n            <AppenderRef ref=\"AsyncFile\"/>\n            <AppenderRef ref=\"ServerGuiConsole\"/>\n            <AppenderRef ref=\"Tracy\"/>\n        </Root>\n    </Loggers>\n</Configuration>\n";
    }
}
