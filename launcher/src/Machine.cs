// Line protocol between the Rust UI (solar-launcher.exe) and this engine (solar-cli.exe).
// Every stdout line is "@@TYPE payload" (payload JSON or text); answers come back on stdin.
// Tokens never appear in any of these messages.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SolarLauncher
{
    public static class Machine
    {
        static readonly object OutLock = new object();
        static bool outBroken;

        public static void Emit(string type, string payload)
        {
            lock (OutLock)
            {
                if (outBroken) return;   // the UI was closed; keep running (the game may still need IPC)
                try { Console.Out.WriteLine("@@" + type + " " + (payload ?? "").Replace("\r", "").Replace("\n", "\\n")); Console.Out.Flush(); }
                catch { outBroken = true; }
            }
        }

        public static void Log(string s)
        {
            Emit("LOG", s);
            try { File.AppendAllText(Path.Combine(AppPaths.LogsDir, "launcher.log"), "[" + DateTime.Now.ToString("s") + "] " + s + "\r\n"); } catch { }
        }

        static string Ask(string type, JObj payload)
        {
            Emit(type, Json.Compact(payload));
            try { return (Console.In.ReadLine() ?? "").Trim(); } catch { return ""; }
        }

        static UpdateChoice AskUpdate(FileReport r, bool usable)
        {
            JObj q = new JObj();
            q.Set("report", r.Describe().TrimEnd());
            q.Set("installedUsable", usable);
            string a = Ask("ASK_UPDATE", q).ToLowerInvariant();
            return a == "update" ? UpdateChoice.Update : a == "installed" && usable ? UpdateChoice.UseInstalled : UpdateChoice.Cancel;
        }

        static bool IsAlive(int pid)
        {
            if (pid <= 0) return false;
            try { using (Process p = Process.GetProcessById(pid)) return !p.HasExited; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        /// <summary>Lets a reopened launcher window find the game this helper started.</summary>
        public static void WriteRunning(LaunchPlan plan, string logFile, int gamePid)
        {
            try
            {
                JObj r = new JObj();
                r.Set("helperPid", new JNum(Process.GetCurrentProcess().Id.ToString()));
                r.Set("gamePid", new JNum(gamePid.ToString()));
                r.Set("log", logFile);
                r.Set("launchId", plan == null ? null : plan.LaunchId);
                r.Set("started", DateTime.UtcNow.ToString("o"));
                Util.WriteTextAtomic(AppPaths.RunningFile, Json.Write(r, "  "));
            }
            catch (Exception e) { Log("Could not write " + Path.GetFileName(AppPaths.RunningFile) + ": " + e.Message); }
        }

        public static void DeleteRunning()
        {
            try { if (File.Exists(AppPaths.RunningFile)) File.Delete(AppPaths.RunningFile); } catch { }
        }

        static JObj LiveRunning()
        {
            try
            {
                if (!File.Exists(AppPaths.RunningFile)) return null;
                JObj r = Json.Parse(Util.ReadText(AppPaths.RunningFile)) as JObj;
                if (r == null || !IsAlive(r.Int("gamePid", 0))) { DeleteRunning(); return null; }
                return r;
            }
            catch { return null; }
        }

        static string AccountState(Account a)
        {
            if (!a.HasRefreshToken) return "relogin";
            if (!a.ExpiresAtUtc.HasValue) return "unknown";
            if (a.ExpiresAtUtc.Value < DateTime.UtcNow) return "expired";
            if (a.ExpiresAtUtc.Value < DateTime.UtcNow.AddHours(12)) return "refresh";
            return "ok";
        }

        static JObj AccountJson(Account a, bool active)
        {
            JObj o = new JObj();
            o.Set("name", a.Name);
            o.Set("uuid", Util.Dashed(a.Uuid));
            o.Set("active", active);
            o.Set("state", AccountState(a));
            o.Set("flow", a.Flow);
            o.Set("expires", a.ExpiresAtUtc.HasValue ? a.ExpiresAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "unknown");
            return o;
        }

        /// <summary>The Engine's override folder: config's assetOverrides.directory, else "overrides" next to config.json.</summary>
        static string OverridesDir(LauncherSettings s)
        {
            string cfg = s.ConfigPath;
            try
            {
                JObj root = Json.Parse(Util.ReadText(cfg)) as JObj;
                JObj modules = root == null ? null : root.Obj("modules");
                JObj ao = modules == null ? null : modules.Obj("assetOverrides");
                string dir = ao == null ? null : ao.Str("directory");
                if (!string.IsNullOrWhiteSpace(dir)) return Path.GetFullPath(dir);
            }
            catch { }
            string parent;
            try { parent = Path.GetDirectoryName(Path.GetFullPath(cfg)); }
            catch { parent = AppPaths.SolarHome; }
            return Path.Combine(parent ?? AppPaths.SolarHome, "overrides");
        }

        /// <summary>The newest file in &lt;gameDir&gt;/crash-reports written since the game started, if any.</summary>
        static string NewestCrash(LauncherSettings s, DateTime sinceUtc)
        {
            try
            {
                string dir = Path.Combine(s.EffectiveGameDirectory, "crash-reports");
                if (!Directory.Exists(dir)) return null;
                FileInfo newest = null;
                foreach (string f in Directory.GetFiles(dir))
                {
                    FileInfo fi = new FileInfo(f);
                    if (fi.LastWriteTimeUtc < sinceUtc.AddSeconds(-3)) continue;
                    if (newest == null || fi.LastWriteTimeUtc > newest.LastWriteTimeUtc) newest = fi;
                }
                return newest == null ? null : newest.FullName;
            }
            catch { return null; }
        }

        public static int Run(string cmd, List<string> a)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.InputEncoding = new UTF8Encoding(false);
            try
            {
                switch (cmd)
                {
                    case "ui-status": return Status();
                    case "ui-schema": return SchemaJson();
                    case "ui-dryrun": return DryRun(a);
                    case "ui-check": return Check();
                    case "ui-launch": return Launch();
                    case "ui-signin": return SignIn();
                    case "ui-switch": return SwitchAccount(a);
                    case "ui-remove": return RemoveAccount(a);
                    case "ui-solar-update": return SolarUpdate.Check();
                    case "ui-solar-install": return SolarUpdate.Install(a);
                    case "ui-mods": return ModsJson();
                    case "ui-mod-import": return ModImport(a);
                    case "ui-mod-toggle": return ModToggle(a);
                }
                Emit("ERROR", "unknown command " + cmd);
                return 1;
            }
            catch (Exception e)
            {
                Emit("ERROR", e.Message);
                return 1;
            }
        }

        // ------------------------------------------------------------ status
        static int Status()
        {
            LauncherSettings s = LauncherSettings.Load();
            JObj o = new JObj();
            JObj acc = new JObj();
            JArr accounts = new JArr();
            string headUuid = null;
            try
            {
                Account a = Auth.Active();
                if (a == null) acc.Set("error", "No account in accounts.json. Sign in once in the official launcher, or use Microsoft sign-in here.");
                else
                {
                    acc.Set("name", a.Name);
                    acc.Set("uuid", Util.Dashed(a.Uuid));
                    headUuid = a.Uuid;
                    acc.Set("expires", a.ExpiresAtUtc.HasValue ? a.ExpiresAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "unknown");
                    acc.Set("state", AccountState(a));
                    acc.Set("flow", a.Flow);
                    List<Account> all = Auth.List();
                    acc.Set("count", new JNum(all.Count.ToString()));
                    foreach (Account x in all) accounts.Add(AccountJson(x, x.LocalId == a.LocalId));
                }
            }
            catch (Exception e) { acc.Set("error", "Could not read accounts.json: " + e.Message); }
            acc.Set("accounts", accounts);
            o.Set("account", acc);

            JObj eff = (JObj)ConfigSchema.DeepCopy(s.Data);
            eff.Set("version", s.Version); eff.Set("module", s.Module); eff.Set("branch", s.Branch);
            eff.Set("profileId", s.ProfileId); eff.Set("profileName", s.ProfileName); eff.Set("profileFolder", s.ProfileFolder);
            eff.Set("gameDirectory", s.EffectiveGameDirectory);
            eff.Set("memoryMb", new JNum(s.MemoryMb.ToString())); eff.Set("width", new JNum(s.Width.ToString())); eff.Set("height", new JNum(s.Height.ToString()));
            eff.Set("minMemoryMb", new JNum(s.MinMemoryMb.ToString()));
            eff.Set("fullscreen", s.Fullscreen); eff.Set("extraJvmArgs", s.ExtraJvmArgs); eff.Set("extraGameArgs", s.ExtraGameArgs);
            eff.Set("server", s.Server); eff.Set("jre", s.Jre); eff.Set("solarEnabled", s.SolarEnabled); eff.Set("agentJar", s.AgentJar);
            eff.Set("configPath", s.ConfigPath); eff.Set("schemaPath", s.SchemaPath); eff.Set("useLaunchApi", s.UseLaunchApi);
            eff.Set("launchMethod", s.LaunchMethod);
            eff.Set("badlionAutoDownload", s.BadlionAutoDownload);
            eff.Set("badlionInstanceDir", s.BadlionInstanceDir);
            eff.Set("badlionVariant", s.BadlionVariant);
            eff.Set("badlionAgentJar", s.BadlionAgentJar);
            eff.Set("badlionConfigPath", s.BadlionConfigPath);
            eff.Set("badlionSchemaPath", s.BadlionSchemaPath);
            eff.Set("enableAttach", s.EnableAttach); eff.Set("launcherVersion", s.LauncherVersion);
            eff.Set("assetIndex", s.AssetIndex); eff.Set("canaryPreference", s.CanaryPreference);
            o.Set("settings", eff);
            o.Set("settingsFile", AppPaths.Settings);
            JArr jres = new JArr(); foreach (string j in Lunar.InstalledJres()) jres.Add(j);
            o.Set("jres", jres);
            o.Set("launcherVersion", s.EffectiveLauncherVersion);
            JArr branches = new JArr();
            if (!string.IsNullOrEmpty(s.Branch)) branches.Add(s.Branch);
            JObj lunarSettings = Lunar.ReadLauncherSettings();
            string lunarBranch = lunarSettings == null ? null : lunarSettings.Str("gameBranch");
            if (!string.IsNullOrEmpty(lunarBranch) && !branches.Contains(lunarBranch)) branches.Add(lunarBranch);
            o.Set("branches", branches);
            o.Set("profiles", Lunar.RecentProfiles());
            o.Set("solarHome", AppPaths.SolarHome);
            o.Set("overridesDir", OverridesDir(s));
            o.Set("verifyScript", Path.Combine(AppPaths.SolarHome, "verify.ps1"));
            o.Set("makeLogoScript", Path.Combine(AppPaths.SolarHome, "make-logo.ps1"));
            o.Set("running", LiveRunning());
            o.Set("lunarDir", Lunar.Dir);
            o.Set("profileLogs", Path.Combine(s.ProfileDir, "logs"));
            o.Set("logsDir", AppPaths.LogsDir);
            o.Set("installationIdFound", Lunar.InstallationId() != null);
            o.Set("totalRamMb", new JNum(TotalRamMb().ToString()));
            Emit("STATUS", Json.Compact(o));

            // The head comes after the status so a slow network never holds up the window.
            if (headUuid != null)
            {
                int[] face = Heads.Face(headUuid, Log);
                if (face != null)
                {
                    JObj h = new JObj();
                    h.Set("uuid", Util.Dashed(headUuid));
                    h.Set("rgb", Heads.Hex(face));
                    Emit("HEAD", Json.Compact(h));
                }
            }
            return 0;
        }

        static long TotalRamMb()
        {
            try { return (long)(new Microsoft.VisualBasic.Devices.ComputerInfo().TotalPhysicalMemory / (1024 * 1024)); } catch { return 16384; }
        }

        // ------------------------------------------------------------ schema
        static JObj NodeJson(SchemaNode n)
        {
            JObj o = new JObj();
            o.Set("name", n.Name);
            o.Set("kind", n.Kind.ToString());
            o.Set("description", n.Description ?? "");
            o.Set("default", n.Default);
            JArr sug = new JArr(); foreach (string x in n.Suggestions) sug.Add(x);
            o.Set("suggestions", sug);
            JArr ch = new JArr(); foreach (SchemaNode c in n.Children) ch.Add(NodeJson(c));
            o.Set("children", ch);
            return o;
        }

        static int SchemaJson()
        {
            LauncherSettings s = LauncherSettings.Load();
            ConfigSchema sc = ConfigSchema.Load(s.ActiveSchemaPath);
            Emit("SCHEMA", Json.Compact(NodeJson(sc.Root)));
            return 0;
        }

        // ------------------------------------------------------------ Forge mods
        static int ModsJson()
        {
            LauncherSettings s = LauncherSettings.Load();
            Emit("MODS", Json.Compact(Mods.Json(s)));
            Emit("DONE", "{}");
            return 0;
        }

        static int ModImport(List<string> a)
        {
            LauncherSettings s = LauncherSettings.Load();
            if (a.Count < 2) throw new ArgumentException("Missing mod file.");
            string name = Mods.Import(s, a[1], Log);
            Emit("MODS", Json.Compact(Mods.Json(s)));
            JObj done = new JObj();
            done.Set("imported", name);
            Emit("DONE", Json.Compact(done));
            return 0;
        }

        static int ModToggle(List<string> a)
        {
            LauncherSettings s = LauncherSettings.Load();
            if (a.Count < 3) throw new ArgumentException("Missing mod file or state.");
            bool enable;
            if (!bool.TryParse(a[2], out enable)) throw new ArgumentException("Invalid mod state: " + a[2]);
            Mods.SetEnabled(s, a[1], enable, Log);
            Emit("MODS", Json.Compact(Mods.Json(s)));
            Emit("DONE", "{}");
            return 0;
        }

        // ------------------------------------------------------------ dry run / check / launch
        static int DryRun(List<string> a)
        {
            LauncherSettings s = LauncherSettings.Load();
            if (s.IsBadlionLaunch)
            {
                JObj badlion = new JObj();
                badlion.Set("lines",
                    "Badlion is launched through OpenBadlion's runtime (Bun + native host). " +
                    "The exact command is built at launch; account tokens are never printed.\n" +
                    "When the Solar Engine toggle is on, the Badlion engine is attached through openclient.properties.");
                badlion.Set("command", "Badlion via OpenBadlion (command generated at launch; tokens hidden)");
                Emit("COMMAND", Json.Compact(badlion));
                return 0;
            }
            PrepareOptions o = new PrepareOptions(); o.DryRun = true;
            o.AnonymousApi = a.Contains("--anon-api");
            Prepared p = Core.Prepare(s, o, (r, usable) =>
            {
                Log(usable ? "[dry-run] Showing the installed version (an update is available)." : "[dry-run] An update would be downloaded first.");
                return usable ? UpdateChoice.UseInstalled : UpdateChoice.Update;
            }, Log);
            LaunchPlan plan = GameLauncher.Build(s, p.Manifest, p.Account, p.InstallationId, IpcServer.BasePort);
            JObj res = new JObj();
            res.Set("lines", plan.MaskedLines());
            res.Set("command", plan.Masked());
            Emit("COMMAND", Json.Compact(res));
            return 0;
        }

        static int Check()
        {
            LauncherSettings s = LauncherSettings.Load();
            if (s.IsBadlionLaunch)
            {
                Log("Badlion is launched through OpenBadlion; its runtime and client files are checked and updated on launch.");
                Emit("DONE", "{}");
                return 0;
            }
            Lunar.LauncherVersion = s.EffectiveLauncherVersion;
            LaunchManifest m = Lunar.FetchLaunch(s, Lunar.InstallationId(), Log);
            FileReport r = Lunar.Verify(m, s.EffectiveAssetIndex);
            Log(r.Describe().TrimEnd());
            if (!r.UpToDate)
            {
                if (AskUpdate(r, false) != UpdateChoice.Update) { Log("Not updated."); Emit("DONE", "{}"); return 0; }
                Lunar.Update(m, r, Log);
                r = Lunar.Verify(m, s.EffectiveAssetIndex);
                Log(r.Describe().TrimEnd());
            }
            if (r.NativesMissing) Lunar.ExtractNatives(m, r.NativesDir, Log);
            if (r.UpToDate) Lunar.SaveManifest(s, m);
            Emit("DONE", "{}");
            return 0;
        }

        /// <summary>Launches, then stays alive as the game's IPC server until the game exits (even if the UI is closed).</summary>
        static int Launch()
        {
            LauncherSettings s = LauncherSettings.Load();
            if (s.IsBadlionLaunch) return LaunchOpenBadlion(s);
            if (s.SolarEnabled && !File.Exists(s.AgentJar)) throw new FileNotFoundException("Solar Engine jar not found: " + s.AgentJar);
            if (string.Equals(s.LaunchMethod, "openlunar", StringComparison.OrdinalIgnoreCase)) return LaunchOpenLunar(s);
            Prepared p = Core.Prepare(s, new PrepareOptions(), AskUpdate, Log);
            if (!p.Ready) { Log("Launch cancelled."); Emit("DONE", "{}"); return 0; }
            using (IpcServer ipc = new IpcServer(p.InstallationId ?? "not specified", Log))
            {
                ipc.Start();
                GameLauncher.EnsureLogConfig(s);
                LaunchPlan plan = GameLauncher.Build(s, p.Manifest, p.Account, p.InstallationId, ipc.Port);
                ipc.AllowLaunch(plan.LaunchId);
                if (!File.Exists(plan.Java)) throw new FileNotFoundException("Java runtime not found: " + plan.Java);
                string logFile = Path.Combine(AppPaths.LogsDir, "game-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                File.WriteAllText(Path.Combine(AppPaths.LogsDir, "last-command.txt"), plan.MaskedLines());
                Log("Starting Minecraft " + s.Version + " as " + p.Account.Name + (s.SolarEnabled ? " with Solar Engine" : "") + "...");
                DateTime startedUtc = DateTime.UtcNow;
                int pid = GameLauncher.Start(plan, logFile);
                WriteRunning(plan, logFile, pid);
                JObj st = new JObj();
                st.Set("pid", new JNum(pid.ToString()));
                st.Set("log", logFile);
                Emit("STARTED", Json.Compact(st));
                Log("Game started (PID " + pid + ").");
                int? code = null;
                try { code = GameLauncher.WaitForExitCode(pid); }
                finally { DeleteRunning(); }
                JObj ex = new JObj();
                if (code.HasValue) ex.Set("code", new JNum(code.Value.ToString()));   // left out when unknown
                string crash = NewestCrash(s, startedUtc);
                if (crash != null) ex.Set("crash", crash);
                Emit("EXITED", Json.Compact(ex));
                Log("Game exited" + (code.HasValue ? " (exit code " + code.Value + ")" : " (exit code unknown)") + ".");
                if (crash != null) Log("New crash report: " + crash);
            }
            return 0;
        }

        /// <summary>
        /// Launches Lunar through an OpenLunar instance instead of our direct Lunar launch. Our launcher acts as
        /// OpenLunar's bootstrap (runs its Bun runtime); the Solar Engine attaches via JAVA_TOOL_OPTIONS. No Prism.
        /// </summary>
        static int LaunchOpenLunar(LauncherSettings s)
        {
            GameLauncher.RequireSupportedVersion(s);   // 1.8 only
            Account acc = Auth.Active();
            if (acc == null) throw new AuthException("No account is signed in. Sign in first, then launch.");
            acc = Auth.EnsureFresh(acc, Log);
            OpenLunar.Instance inst = OpenLunar.Detect(s, Log);
            Log("OpenLunar instance: " + inst.GameDir);
            string logFile = Path.Combine(AppPaths.LogsDir, "game-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            Log("Starting Lunar " + s.Version + " via OpenLunar as " + acc.Name + (s.SolarEnabled ? " with Solar Engine" : "") + "...");
            int code = OpenLunar.Run(inst, s, acc, s.AgentJar, s.ConfigPath, logFile, Log, pid =>
            {
                JObj st = new JObj();
                st.Set("pid", new JNum(pid.ToString()));
                st.Set("log", logFile);
                Emit("STARTED", Json.Compact(st));
                Log("Game started (PID " + pid + ").");
            });
            JObj ex = new JObj();
            ex.Set("code", new JNum(code.ToString()));
            Emit("EXITED", Json.Compact(ex));
            Log("Game exited (exit code " + code + ").");
            return 0;
        }

        /// <summary>
        /// Launches Badlion through an OpenBadlion instance/runtime. The Badlion runtime strips JAVA_TOOL_OPTIONS,
        /// so the Badlion Solar Engine is attached from openclient.properties instead.
        /// </summary>
        static int LaunchOpenBadlion(LauncherSettings s)
        {
            GameLauncher.RequireSupportedVersion(s);   // 1.8 only
            if (s.SolarEnabled)
            {
                if (!File.Exists(s.BadlionAgentJar))
                    throw new FileNotFoundException("Badlion Solar Engine jar not found: " + s.BadlionAgentJar);
                if (!File.Exists(s.BadlionConfigPath))
                    throw new FileNotFoundException("Badlion Solar Engine config not found: " + s.BadlionConfigPath);
            }
            Account acc = Auth.Active();
            if (acc == null) throw new AuthException("No account is signed in. Sign in first, then launch.");
            acc = Auth.EnsureFresh(acc, Log);
            OpenBadlion.Instance inst = OpenBadlion.Detect(s, Log);
            Log("OpenBadlion instance: " + inst.GameDir);
            string logFile = Path.Combine(AppPaths.LogsDir, "game-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            Log("Starting Badlion " + s.Version + " via OpenBadlion as " + acc.Name + (s.SolarEnabled ? " with Solar Engine" : "") + "...");
            int code = OpenBadlion.Run(inst, s, acc, s.BadlionAgentJar, s.BadlionConfigPath, logFile, Log, pid =>
            {
                JObj st = new JObj();
                st.Set("pid", new JNum(pid.ToString()));
                st.Set("log", logFile);
                Emit("STARTED", Json.Compact(st));
                Log("Game started (PID " + pid + ").");
            });
            JObj ex = new JObj();
            ex.Set("code", new JNum(code.ToString()));
            Emit("EXITED", Json.Compact(ex));
            Log("Game exited (exit code " + code + ").");
            return 0;
        }

        // ------------------------------------------------------------ account switching / removal
        static Account RequireAccount(List<string> a)
        {
            if (a.Count < 2 || string.IsNullOrEmpty(a[1])) throw new ArgumentException("missing account id");
            Account acc = Auth.Find(a[1]);
            if (acc == null) throw new AuthException("Account not found in accounts.json.");
            return acc;
        }

        static int SwitchAccount(List<string> a)
        {
            Account acc = RequireAccount(a);
            string backup = Auth.BackupAccounts();
            Auth.SetActive(acc);
            Log("Active account: " + acc.Name + " [" + Util.Dashed(acc.Uuid) + "]" + (backup != null ? " (accounts.json backed up as " + Path.GetFileName(backup) + ")" : "") + ".");
            JObj done = new JObj();
            done.Set("switched", acc.Name);
            done.Set("uuid", Util.Dashed(acc.Uuid));
            Emit("DONE", Json.Compact(done));
            return 0;
        }

        static int RemoveAccount(List<string> a)
        {
            Account acc = RequireAccount(a);
            string backup = Auth.BackupAccounts();
            Account next = Auth.Remove(acc);
            Log("Removed account " + acc.Name + (next != null ? "; active account is now " + next.Name : "; no accounts left") + (backup != null ? " (accounts.json backed up as " + Path.GetFileName(backup) + ")" : "") + ".");
            JObj done = new JObj();
            done.Set("removed", acc.Name);
            if (next != null) done.Set("active", next.Name);
            Emit("DONE", Json.Compact(done));
            return 0;
        }

        // ------------------------------------------------------------ device-code sign-in
        static int SignIn()
        {
            LauncherSettings s = LauncherSettings.Load();
            Lunar.LauncherVersion = s.EffectiveLauncherVersion;
            Auth.DeviceCode d = Auth.StartDeviceCode();
            JObj o = new JObj();
            o.Set("code", d.UserCode);
            o.Set("uri", d.VerificationUri);
            o.Set("uriComplete", d.VerificationUriComplete);
            Emit("DEVICE", Json.Compact(o));
            Account a = Auth.CompleteDeviceCode(d, () => false, Log);   // the UI cancels by ending this process
            JObj r = new JObj(); r.Set("name", a.Name);
            Emit("DONE", Json.Compact(r));
            return 0;
        }
    }
}
