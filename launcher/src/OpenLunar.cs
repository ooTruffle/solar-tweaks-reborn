// Launches an OpenLunar (codeberg.org/openclient/OpenLunar, MIT) Lunar instance directly, as a
// separate option to the normal Lunar launch. Our launcher plays the exact role OpenLunar's Prism /
// Forge bootstrap plays: it runs the project's packaged Bun runtime (runtime/launch.js), which
// installs and launches the authentic Lunar client in its own JVM. No Prism process is involved.
//
// The Solar Engine is attached with JAVA_TOOL_OPTIONS: OpenLunar's launch.js spawns the real Lunar
// JVM with env = { ...process.env } and never strips that variable, so the JVM loads our -javaagent
// before Lunar's classes. Lunar ships no anti-cheat and does not encrypt its classes, so this is the
// same clean attach our normal path uses. We reuse the instance the user already created (its client
// files, Bun and account cache); nothing is re-downloaded and no re-sign-in is needed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace SolarLauncher
{
    public static class OpenLunar
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int GetShortPathNameW(string lpszLongPath, StringBuilder lpszShortPath, int cchBuffer);

        // --- Reveal the Lunar window --------------------------------------------------------------
        // OpenLunar's launch.js spawns the Lunar JVM with Bun's child_process default windowsHide = true,
        // which creates the process with STARTF_USESHOWWINDOW | SW_HIDE. LWJGL 2.9.4 shows its window with
        // ShowWindow(SW_SHOWDEFAULT), which honours that flag, so the game runs fully (reaches
        // LUNARCLIENT_STATUS_STARTED) with a correctly sized window that is simply never made visible.
        // We cannot set the flag on Bun's own spawn, so once the game JVM is up we find that hidden window
        // and show it. This affects only invisible, normally sized windows owned by a javaw started after
        // our Bun, so a window the user minimised (still "visible") or an unrelated game is left alone.
        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out WRECT r);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        struct WRECT { public int Left, Top, Right, Bottom; }
        const int SW_SHOW = 5;

        /// <summary>Shows the Lunar window once the game JVM has created it, for as long as Bun runs.</summary>
        static void RevealGameWindows(Process bun, Action<string> log)
        {
            bool loggedOnce = false;
            DateTime bunStart;
            try { bunStart = bun.StartTime.ToUniversalTime().AddSeconds(-2); } catch { bunStart = DateTime.MinValue; }
            while (true)
            {
                try { if (bun.HasExited) return; } catch { return; }

                HashSet<int> gamePids = new HashSet<int>();
                try
                {
                    foreach (Process jp in Process.GetProcessesByName("javaw"))
                    {
                        try { if (jp.StartTime.ToUniversalTime() >= bunStart) gamePids.Add(jp.Id); }
                        catch { }
                        finally { jp.Dispose(); }
                    }
                }
                catch { }

                if (gamePids.Count > 0)
                {
                    EnumWindows((h, l) =>
                    {
                        uint wp; GetWindowThreadProcessId(h, out wp);
                        if (!gamePids.Contains((int)wp)) return true;
                        if (IsWindowVisible(h)) return true;
                        WRECT r; if (!GetWindowRect(h, out r)) return true;
                        if (r.Right - r.Left < 400 || r.Bottom - r.Top < 400) return true;  // skip 1x1/IME/AWT helpers
                        ShowWindow(h, SW_SHOW);
                        try { SetForegroundWindow(h); } catch { }
                        if (!loggedOnce) { loggedOnce = true; log("Revealed the Lunar window (OpenLunar launches it hidden)."); }
                        return true;
                    }, IntPtr.Zero);
                }
                System.Threading.Thread.Sleep(700);
            }
        }

        /// <summary>A space-free 8.3 path, for JAVA_TOOL_OPTIONS which the JVM splits on whitespace.</summary>
        public static string ShortPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.IndexOf(' ') < 0) return path;
            StringBuilder sb = new StringBuilder(600);
            int n = GetShortPathNameW(path, sb, sb.Capacity);
            if (n > 0 && n < sb.Capacity) { string s = sb.ToString(); if (s.IndexOf(' ') < 0) return s; }
            return path;   // no short name on this volume; the caller surfaces the spaces problem
        }

        public sealed class Instance
        {
            public string GameDir;        // <instance>\minecraft  (OpenLunar's bootstrap "game" dir)
            public string WorkDir;        // GameDir\.openclient
            public string BootstrapJar;   // mods\*-bootstrap.jar (for strict mode; may be "")
            public string BundleDir;      // WorkDir\bootstrap\<release>
            public string LaunchJs;       // BundleDir\runtime\launch.js
            public string VariantPath;    // BundleDir\variant.json
            public JObj Variant;
            public string Bun;            // bun.exe
        }

        static IEnumerable<string> PrismInstanceRoots()
        {
            string appdata = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            yield return Path.Combine(appdata, "PrismLauncher", "instances");
            yield return Path.Combine(local, "Programs", "PrismLauncher", "instances");
            yield return Path.Combine(appdata, "PolyMC", "instances");
        }

        /// <summary>
        /// Finds a ready OpenLunar instance. s.OpenLunarInstanceDir may point at the instance folder or
        /// its game dir; otherwise we scan the Prism/PolyMC instance folders for an "openlunar-*" instance.
        /// </summary>
        public static Instance Detect(LauncherSettings s, Action<string> log)
        {
            List<string> candidates = new List<string>();
            if (!string.IsNullOrEmpty(s.OpenLunarInstanceDir)) candidates.Add(s.OpenLunarInstanceDir);
            else
                foreach (string root in PrismInstanceRoots())
                    if (Directory.Exists(root))
                        foreach (string dir in Directory.GetDirectories(root))
                            if (Path.GetFileName(dir).IndexOf("openlunar", StringComparison.OrdinalIgnoreCase) >= 0)
                                candidates.Add(dir);

            List<string> tried = new List<string>();
            foreach (string c in candidates)
            {
                string game = ResolveGameDir(c);
                if (game == null) { tried.Add(c + " (no .openclient)"); continue; }
                try { Instance inst = TryBuild(game, log); if (inst != null) return inst; tried.Add(game + " (no runtime/bun)"); }
                catch (Exception e) { tried.Add(game + " (" + e.Message + ")"); }
            }

            // Nothing on disk: download OpenLunar ourselves (unless the user pinned a specific folder).
            if (s.OpenLunarAutoDownload && string.IsNullOrEmpty(s.OpenLunarInstanceDir))
                return Provision(s, log);

            throw new FileNotFoundException(
                "No usable OpenLunar instance was found. Turn on \"openLunarAutoDownload\" (the default) to have the " +
                "launcher fetch one, create one with OpenLunar and launch it once, or set \"openLunarInstanceDir\" in " +
                "launcher-settings.json to the instance folder." +
                (tried.Count > 0 ? "\nLooked at:\n  " + string.Join("\n  ", tried) : ""));
        }

        /// <summary>The game dir is &lt;x&gt;\minecraft or &lt;x&gt;\.minecraft, or x itself when it already is one.</summary>
        static string ResolveGameDir(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return null;
            if (Directory.Exists(Path.Combine(path, ".openclient"))) return path;
            foreach (string sub in new[] { "minecraft", ".minecraft" })
            {
                string g = Path.Combine(path, sub);
                if (Directory.Exists(Path.Combine(g, ".openclient")) || Directory.Exists(Path.Combine(g, "mods"))) return g;
            }
            return null;
        }

        static Instance TryBuild(string gameDir, Action<string> log)
        {
            string work = Path.Combine(gameDir, ".openclient");
            string modsDir = Path.Combine(gameDir, "mods");
            string jar = Directory.Exists(modsDir) ? Directory.GetFiles(modsDir, "*bootstrap*.jar").FirstOrDefault() : null;

            string release; JObj variant;
            string bundle = FindBundle(work, out release, out variant);
            if (bundle == null && jar != null) bundle = ExtractBundle(jar, work, out release, out variant);
            if (bundle == null) return null;

            string launchJs = Path.Combine(bundle, "runtime", "launch.js");
            string variantPath = Path.Combine(bundle, "variant.json");
            if (!File.Exists(launchJs) || !File.Exists(variantPath)) return null;

            // Reuse an already-installed Bun (e.g. from a Prism instance); otherwise install the pinned one.
            string bun = FindBun();
            if (bun == null) bun = EnsureBun(variant, log);
            if (bun == null) return null;

            return new Instance
            {
                GameDir = gameDir,
                WorkDir = work,
                BootstrapJar = jar ?? "",
                BundleDir = bundle,
                LaunchJs = launchJs,
                VariantPath = variantPath,
                Variant = variant,
                Bun = bun,
            };
        }

        /// <summary>An already-extracted bootstrap bundle (work\bootstrap\&lt;release&gt;) with its runtime and variant.</summary>
        static string FindBundle(string work, out string release, out JObj variant)
        {
            release = null; variant = null;
            string root = Path.Combine(work, "bootstrap");
            if (!Directory.Exists(root)) return null;
            string best = null; DateTime bestTime = DateTime.MinValue;
            foreach (string dir in Directory.GetDirectories(root))
            {
                string vp = Path.Combine(dir, "variant.json");
                string js = Path.Combine(dir, "runtime", "launch.js");
                if (!File.Exists(vp) || !File.Exists(js)) continue;
                DateTime t = File.GetLastWriteTimeUtc(js);
                if (t > bestTime) { bestTime = t; best = dir; }
            }
            if (best == null) return null;
            try { variant = (JObj)Json.Parse(Util.ReadText(Path.Combine(best, "variant.json"))); }
            catch { return null; }
            release = Path.GetFileName(best);
            return best;
        }

        /// <summary>Extracts the openclient/ bundle (runtime + variant.json) from the bootstrap jar, as the bootstrap does.</summary>
        static string ExtractBundle(string jar, string work, out string release, out JObj variant)
        {
            release = null; variant = null;
            using (ZipArchive z = ZipFile.OpenRead(jar))
            {
                ZipArchiveEntry ve = z.GetEntry("openclient/variant.json");
                if (ve == null) return null;
                using (StreamReader r = new StreamReader(ve.Open(), Encoding.UTF8))
                    variant = Json.Parse(r.ReadToEnd()) as JObj;
                if (variant == null) return null;
                release = variant.Str("releaseId");
                if (string.IsNullOrEmpty(release)) release = Path.GetFileNameWithoutExtension(jar);
                string bundle = Path.Combine(work, "bootstrap", release);
                Directory.CreateDirectory(bundle);
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    if (!e.FullName.StartsWith("openclient/", StringComparison.Ordinal)) continue;
                    string rel = e.FullName.Substring("openclient/".Length);
                    if (rel.Length == 0 || rel.EndsWith("/")) continue;
                    string dest = Path.GetFullPath(Path.Combine(bundle, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(Path.GetFullPath(bundle), StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                }
                File.WriteAllText(Path.Combine(bundle, ".complete"), release);
                return bundle;
            }
        }

        /// <summary>An already-installed checksum-pinned Bun in the shared openclients cache, or null.</summary>
        static string FindBun()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string root = Path.Combine(local, "openclients", "tools", "bun");
            if (Directory.Exists(root))
            {
                string[] hits = Directory.GetFiles(root, "bun.exe", SearchOption.AllDirectories);
                if (hits.Length > 0)
                {
                    Array.Sort(hits, (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
                    return hits[0];
                }
            }
            return null;
        }

        // --- Download OpenLunar ourselves (no Prism) ---------------------------------------------
        // OpenLunar publishes public, checksummed releases on Codeberg. Each release has an index.json
        // manifest and a per-variant "...-bootstrap.jar". The jar is all we need to fetch: its variant.json
        // carries the pinned Bun download URL + SHA-256, and launch.js downloads Lunar and the JRE itself.

        const string CodebergApi = "https://codeberg.org/api/v1/repos/openclient/OpenLunar";

        sealed class ResolvedVariant
        {
            public string JarUrl;      // Codeberg release download URL for the bootstrap jar
            public string JarName;     // its asset filename (…-bootstrap.jar)
            public string JarSha256;   // expected SHA-256 of the jar
            public string ReleaseId;   // the variant's content hash
            public string Name;        // human label, e.g. "OpenLunar 1.8.9 / Lunar + OptiFine"
        }

        static IEnumerable<JObj> Objs(JArr a)
        {
            if (a == null) yield break;
            foreach (object o in a) { JObj j = o as JObj; if (j != null) yield return j; }
        }

        static Dictionary<string, string> ApiHeaders()
        {
            // A generic client name with no user data, as required for anonymous API/download use.
            return new Dictionary<string, string> { { "User-Agent", "solar-tweaks-reborn-launcher" }, { "Accept", "application/json" } };
        }

        static string GetString(string url)
        {
            HttpResult r = Http.Send("GET", url, null, null, ApiHeaders(), 30000);
            if (r.Status != 200) throw new IOException("OpenLunar download server returned HTTP " + r.Status + " for " + url);
            return r.Body;
        }

        /// <summary>Finds the latest Codeberg release's bootstrap jar for the wanted 1.8.9 variant.</summary>
        static ResolvedVariant ResolveVariant(string variantId, Action<string> log)
        {
            log("Checking OpenLunar releases...");
            JArr releases = Json.Parse(GetString(CodebergApi + "/releases?limit=1&draft=false&pre-release=false")) as JArr;
            JObj rel = Objs(releases).FirstOrDefault();
            if (rel == null) throw new IOException("No OpenLunar releases were found on Codeberg.");

            JArr assets = rel.Arr("assets");
            string indexUrl = Objs(assets).Where(a => a.Str("name") == "index.json").Select(a => a.Str("browser_download_url")).FirstOrDefault();
            if (indexUrl == null) throw new IOException("The OpenLunar release has no index.json manifest.");

            JObj index = Json.Parse(GetString(indexUrl)) as JObj;
            List<JObj> variants = Objs(index == null ? null : index.Arr("variants")).ToList();
            JObj v = variants.FirstOrDefault(x => string.Equals(x.Str("id"), variantId, StringComparison.OrdinalIgnoreCase))
                  ?? variants.FirstOrDefault(x => x.Str("minecraft") == "1.8.9" && (x.Str("id") ?? "").IndexOf("lunar", StringComparison.OrdinalIgnoreCase) >= 0);
            if (v == null) throw new IOException("OpenLunar has no 1.8.9 variant \"" + variantId + "\" in this release.");

            string releaseId = v.Str("releaseId");
            JObj shas = v.Obj("sha256");
            string jarSha = shas == null ? null : shas.Str("bootstrap");
            if (string.IsNullOrEmpty(releaseId) || jarSha == null || !System.Text.RegularExpressions.Regex.IsMatch(jarSha, "^[a-f0-9]{64}$"))
                throw new IOException("OpenLunar's manifest is missing a checksum for the bootstrap jar.");

            string shortId = releaseId.Substring(0, 12);
            JObj jarAsset = Objs(assets).FirstOrDefault(a =>
            {
                string n = a.Str("name") ?? "";
                return n.EndsWith("-bootstrap.jar", StringComparison.OrdinalIgnoreCase) && n.IndexOf(shortId, StringComparison.OrdinalIgnoreCase) >= 0;
            });
            if (jarAsset == null) throw new IOException("The OpenLunar release has no bootstrap jar for release " + shortId + ".");

            return new ResolvedVariant
            {
                JarUrl = jarAsset.Str("browser_download_url"),
                JarName = jarAsset.Str("name"),
                JarSha256 = jarSha,
                ReleaseId = releaseId,
                Name = v.Str("name") ?? variantId,
            };
        }

        /// <summary>Downloads over HTTPS to a temp file, verifies its SHA-256, then moves it into place.</summary>
        static void DownloadSha256(string url, string dest, string expectedSha256, Action<string> log)
        {
            if (new Uri(url).Scheme != Uri.UriSchemeHttps) throw new IOException("OpenLunar downloads must use HTTPS.");
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            string tmp = dest + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";
            try
            {
                using (WebClient wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "solar-tweaks-reborn-launcher";
                    wc.DownloadFile(url, tmp);
                }
                string got = Util.Sha256File(tmp);
                if (!string.Equals(got, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("SHA-256 mismatch for " + url + " (got " + got + ", expected " + expectedSha256 + ")");
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(tmp, dest);
            }
            finally { if (File.Exists(tmp)) try { File.Delete(tmp); } catch { } }
        }

        /// <summary>Installs the checksum-pinned Bun from variant.json into the shared openclients cache.</summary>
        static string EnsureBun(JObj variant, Action<string> log)
        {
            JObj tools = variant == null ? null : variant.Obj("tools");
            JObj bun = tools == null ? null : tools.Obj("bun");
            JObj plat = bun == null ? null : bun.Obj("windows-x64");
            if (plat == null) return null;

            string url = plat.Str("url");
            string sha = plat.Str("sha256");
            string exeRel = plat.Str("executable");   // e.g. bun-windows-x64-baseline/bun.exe
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(exeRel) || sha == null || !System.Text.RegularExpressions.Regex.IsMatch(sha, "^[a-f0-9]{64}$"))
                return null;

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string cache = Path.Combine(local, "openclients", "tools", "bun", sha);
            string exe = Path.Combine(cache, exeRel.Replace('/', Path.DirectorySeparatorChar));
            string marker = Path.Combine(cache, "verified.sha256");
            if (File.Exists(exe) && File.Exists(marker) && File.ReadAllText(marker).Trim() == sha) return exe;

            log("Downloading the OpenLunar runtime (Bun)...");
            Directory.CreateDirectory(cache);
            string zip = Path.Combine(cache, "download-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");
            try
            {
                DownloadSha256(url, zip, sha, log);
                using (ZipArchive z = ZipFile.OpenRead(zip))
                    foreach (ZipArchiveEntry e in z.Entries)
                    {
                        if (e.FullName.Length == 0 || e.FullName.EndsWith("/")) continue;
                        string full = Path.GetFullPath(Path.Combine(cache, e.FullName.Replace('/', Path.DirectorySeparatorChar)));
                        if (!full.StartsWith(Path.GetFullPath(cache), StringComparison.OrdinalIgnoreCase)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(full));
                        e.ExtractToFile(full, true);
                    }
            }
            finally { if (File.Exists(zip)) try { File.Delete(zip); } catch { } }

            if (!File.Exists(exe)) throw new IOException("The Bun archive did not contain " + exeRel + ".");
            File.WriteAllText(marker, sha);
            return exe;
        }

        /// <summary>Downloads and sets up a self-managed OpenLunar instance, so no Prism/PolyMC is needed.</summary>
        static Instance Provision(LauncherSettings s, Action<string> log)
        {
            string variantId = string.IsNullOrEmpty(s.OpenLunarVariant) ? "lunar-1.8-lunar" : s.OpenLunarVariant;
            string gameDir = Path.Combine(AppPaths.CacheDir, "openlunar", variantId, "minecraft");
            string modsDir = Path.Combine(gameDir, "mods");
            Directory.CreateDirectory(modsDir);

            // Already set up (bundle or bootstrap jar on disk)? Reuse it.
            Instance ready = TryBuild(gameDir, log);
            if (ready != null) return ready;

            log("Setting up OpenLunar (" + variantId + ")...");
            ResolvedVariant rv = ResolveVariant(variantId, log);
            log("OpenLunar: " + rv.Name + " (" + rv.ReleaseId.Substring(0, 12) + ")");
            log("Downloading " + rv.JarName + "...");
            DownloadSha256(rv.JarUrl, Path.Combine(modsDir, rv.JarName), rv.JarSha256, log);

            Instance inst = TryBuild(gameDir, log);
            if (inst == null) throw new IOException("OpenLunar setup failed: the downloaded bootstrap jar had no runtime bundle.");
            return inst;
        }

        static string JavaExe()
        {
            try { List<string> jres = Lunar.InstalledJres(); if (jres != null && jres.Count > 0) return jres[0]; } catch { }
            return "javaw.exe";   // launch.js resolves the client's own JRE; this is only a placeholder
        }

        static JObj BuildInput(Instance inst, LauncherSettings s, Account acc)
        {
            JObj o = new JObj();
            o.Set("schemaVersion", new JNum("1"));
            o.Set("gameDirectory", inst.GameDir);
            o.Set("workDirectory", inst.WorkDir);
            o.Set("variantPath", inst.VariantPath);
            o.Set("bootstrapJar", inst.BootstrapJar);
            o.Set("javaExecutable", JavaExe());
            o.Set("maxMemoryMiB", new JNum(s.MemoryMb.ToString()));

            JArr args = new JArr();
            Action<string, string> add = (k, v) => { if (!string.IsNullOrEmpty(v)) { args.Add(k); args.Add(v); } };
            add("--accessToken", acc != null && acc.HasAccessToken ? acc.AccessToken : null);
            add("--uuid", acc == null ? null : acc.Uuid);
            add("--username", acc == null ? null : acc.Name);
            add("--xuid", acc == null ? null : acc.Xuid);
            add("--assetsDir", Path.Combine(Lunar.SharedDir, "assets"));
            add("--width", s.Width.ToString());
            add("--height", s.Height.ToString());
            if (!string.IsNullOrEmpty(s.Server)) add("--server", s.Server);
            if (s.Fullscreen) args.Add("--fullscreen");   // launch.js reads bare presence as true
            o.Set("gameArguments", args);
            return o;
        }

        static void HandleControl(string line, Action<string> log)
        {
            if (line == null) return;
            if (line.StartsWith("OPENCLIENT_STATUS ")) log(line.Substring(18));
            else if (line.StartsWith("OPENCLIENT_ERROR ")) log("OpenLunar error: " + line.Substring(17));
            else if (line == "OPENCLIENT_READY") log("Lunar window ready.");
            else if (line.StartsWith("OPENCLIENT_AUTH_CODE "))
            {
                string[] p = line.Substring(21).Split(new[] { ' ' }, 2);
                log("Microsoft sign-in needed: open " + p[0] + (p.Length > 1 ? " and enter code " + p[1] : ""));
            }
            else if (line == "OPENCLIENT_AUTH_DONE") log("Microsoft sign-in complete.");
            // OPENCLIENT_PROGRESS lines are download progress; left out of the log to avoid spam.
        }

        /// <summary>
        /// Runs the client to completion. We write one JSON line to the runtime's stdin and keep it open for
        /// the whole run (closing it tells OpenLunar the launcher is gone, which stops the client), read
        /// control messages from stderr, and relay game output to the log file. Bun's exit code is the game's.
        /// </summary>
        public static int Run(Instance inst, LauncherSettings s, Account acc, string agentJar, string configPath,
                              string logFile, Action<string> log, Action<int> onStarted)
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = inst.Bun,
                Arguments = Util.JoinCommandLine(new List<string> { inst.LaunchJs }),
                UseShellExecute = false,
                // Console-less: the production launcher has no console, so Bun must not open one. This
                // does not affect the game window (Bun hides that itself via its own spawn; RevealGameWindows
                // shows it again), so there is no reason to let a console flash here.
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = inst.GameDir,
            };
            if (s.SolarEnabled)
            {
                string jarS = ShortPath(agentJar).Replace('\\', '/');
                string cfgS = ShortPath(configPath).Replace('\\', '/');
                if (jarS.IndexOf(' ') >= 0)
                    throw new InvalidOperationException("The Solar Engine jar path has spaces and no 8.3 short name is available, " +
                        "so it cannot be passed to the game. Move Solar Tweaks Reborn to a path without spaces.");
                psi.EnvironmentVariables["JAVA_TOOL_OPTIONS"] = "-javaagent:" + jarS + "=" + cfgS;
            }

            using (FileStream logFs = new FileStream(logFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            using (StreamWriter logw = new StreamWriter(logFs, new UTF8Encoding(false)) { AutoFlush = true })
            using (Process p = new Process { StartInfo = psi })
            {
                object logLock = new object();
                p.OutputDataReceived += (o, e) => { if (e.Data != null) lock (logLock) logw.WriteLine(e.Data); };
                p.ErrorDataReceived += (o, e) => { if (e.Data != null) { lock (logLock) logw.WriteLine("[openlunar] " + e.Data); HandleControl(e.Data, log); } };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                p.StandardInput.NewLine = "\n";
                p.StandardInput.Write(Json.Compact(BuildInput(inst, s, acc)) + "\n");
                p.StandardInput.Flush();

                onStarted(p.Id);

                Process bun = p;
                System.Threading.Thread reveal = new System.Threading.Thread(() => { try { RevealGameWindows(bun, log); } catch { } })
                { IsBackground = true, Name = "reveal-lunar-window" };
                reveal.Start();

                p.WaitForExit();
                try { p.StandardInput.Close(); } catch { }
                return p.ExitCode;
            }
        }
    }
}
