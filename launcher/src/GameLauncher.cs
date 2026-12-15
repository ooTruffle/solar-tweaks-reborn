// Builds the java command line exactly like launcher 3.8.7's K6e()/HQe()/VQe() for Lunar
// "multiver" versions (1.8.9 etc.), then starts it detached with stdout/stderr in a log file.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SolarLauncher
{
    public sealed class LaunchPlan
    {
        public string Java;
        public List<string> Args = new List<string>();
        public string WorkingDirectory;
        public Dictionary<string, string> ExtraEnv = new Dictionary<string, string>();
        public string LaunchId;
        public HashSet<int> SecretIndexes = new HashSet<int>();
        public HashSet<int> IdIndexes = new HashSet<int>();

        /// <summary>The command with access/canary tokens hidden and ids shortened. Safe to show or copy.</summary>
        public string Masked()
        {
            List<string> a = new List<string>();
            a.Add(Java);
            for (int i = 0; i < Args.Count; i++)
                a.Add(SecretIndexes.Contains(i) ? "<hidden>" : IdIndexes.Contains(i) ? Util.MaskId(Args[i]) : Args[i]);
            return Util.JoinCommandLine(a);
        }

        /// <summary>One argument per line (masked), easier to read and to diff.</summary>
        public string MaskedLines()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("cwd:  " + WorkingDirectory);
            sb.AppendLine("java: " + Java);
            foreach (KeyValuePair<string, string> kv in ExtraEnv) sb.AppendLine("env:  " + kv.Key + "=" + kv.Value);
            for (int i = 0; i < Args.Count; i++)
                sb.AppendLine("  " + (SecretIndexes.Contains(i) ? "<hidden>" : IdIndexes.Contains(i) ? Util.MaskId(Args[i]) : Args[i]));
            return sb.ToString();
        }
    }

    public static class GameLauncher
    {
        /// <summary>Solar Tweaks Reborn (and the Solar Engine in it) is for Minecraft 1.8 only.</summary>
        public static void RequireSupportedVersion(LauncherSettings s)
        {
            if (!(s.Version == "1.8" || s.Version.StartsWith("1.8.")))
                throw new InvalidOperationException("Solar Tweaks Reborn only launches Minecraft 1.8 (the version is set to " + s.Version + "). Pick 1.8.9 in the launcher.");
        }

        public static LaunchPlan Build(LauncherSettings s, LaunchManifest m, Account acc, string installationId, int ipcPort)
        {
            RequireSupportedVersion(s);
            LaunchPlan p = new LaunchPlan();
            p.LaunchId = Guid.NewGuid().ToString();
            string multiver = Lunar.Multiver;
            string nativesDir = Path.Combine(Lunar.NativesRoot, m.NativesHash());
            string profileLogs = Path.Combine(s.ProfileDir, "logs");
            string modsDir = Path.Combine(s.ProfileDir, "mods");
            string gameDir = s.EffectiveGameDirectory;
            p.WorkingDirectory = gameDir;

            // JRE: "auto" = the runtime the launch API names (what Lunar picks), else a fixed path.
            p.Java = s.Jre == "auto" || string.IsNullOrEmpty(s.Jre) ? Lunar.JavaFor(m) : s.Jre;

            // ---- program arguments (VQe), same keys and order; undefined values are skipped
            List<KeyValuePair<string, string>> prog = new List<KeyValuePair<string, string>>();
            Action<string, string> add = (k, v) => { if (v != null) prog.Add(new KeyValuePair<string, string>(k, v)); };
            add("--version", s.Version);
            add("--launcherVersion", Lunar.LauncherVersion);
            add("--launcherFeatureFlags", "{\"enabled\":[],\"disabled\":[]}");
            add("--installationId", installationId ?? "not specified");
            add("--overwolfMuid", "not specified");
            add("--sentryTraceId", "not specified");
            add("--launchId", p.LaunchId);
            add("--canaryToken", m.CanaryToken);
            add("--username", acc == null ? null : acc.Name);
            add("--uuid", acc == null ? null : acc.Uuid);
            add("--xuid", acc == null ? null : acc.Xuid);
            add("--accessToken", acc != null && acc.HasAccessToken ? acc.AccessToken : "0");
            add("--userProperties", "{}");
            add("--assetIndex", s.EffectiveAssetIndex);
            add("--gameDir", gameDir);
            add("--assetsDir", Path.Combine(Lunar.SharedDir, "assets"));
            add("--texturesDir", Lunar.TexturesDir);
            add("--uiDir", Lunar.UiDirFor(m));
            add("--webosrDir", nativesDir);
            add("--workingDirectory", ".");
            add("--classpathDir", multiver);
            add("--width", s.Width.ToString());
            add("--height", s.Height.ToString());
            add("--fullscreen", s.Fullscreen ? "true" : null);
            add("--server", string.IsNullOrEmpty(s.Server) ? null : s.Server);
            add("--ipcPort", ipcPort.ToString());

            List<string> programArgs = new List<string>();
            foreach (KeyValuePair<string, string> kv in prog) { programArgs.Add(kv.Key); programArgs.Add(kv.Value); }
            List<string> cp = m.OfType("CLASS_PATH").Select(a => a.Name).ToList();
            List<string> ext = m.OfType("EXTERNAL_FILE").Select(a => a.Name).ToList();
            if (cp.Count > 0) { programArgs.Add("--ichorClassPath"); programArgs.Add(string.Join(",", cp)); }
            if (ext.Count > 0) { programArgs.Add("--ichorExternalFiles"); programArgs.Add(string.Join(",", ext)); }

            // INST_* variables: exported to the game's environment and usable as ${INST_...} in JVM args.
            p.ExtraEnv["INST_NAME"] = s.ProfileName;
            p.ExtraEnv["INST_ID"] = s.ProfileId;
            p.ExtraEnv["INST_DIR"] = s.ProfileDir;
            p.ExtraEnv["INST_MC_DIR"] = gameDir;
            p.ExtraEnv["INST_JAVA"] = p.Java;
            p.ExtraEnv["INST_MC_VERSION"] = s.Version;
            p.ExtraEnv["INST_LOADER"] = s.Module == "fabric" || s.Module == "forge" || s.Module == "neoforge" || s.Module == "quilt" ? s.Module : "vanilla";
            if (!s.EnableAttach)
            {
                // Ja(): the launcher blocks the attach mechanism through these variables too.
                p.ExtraEnv["_JAVA_OPTIONS"] = "-XX:+DisableAttachMechanism";
                p.ExtraEnv["JAVA_TOOL_OPTIONS"] = "-XX:+DisableAttachMechanism";
                p.ExtraEnv["JDK_JAVA_OPTIONS"] = "-XX:+DisableAttachMechanism";
            }

            List<string> custom = new List<string>();
            foreach (string a in Util.SplitArgs(s.ExtraJvmArgs)) custom.Add(Substitute(a, p.ExtraEnv));
            if (s.SolarEnabled)
            {
                custom.RemoveAll(a => a.StartsWith("-javaagent:", StringComparison.OrdinalIgnoreCase) && a.IndexOf("solar-engine", StringComparison.OrdinalIgnoreCase) >= 0);
                custom.Add("-javaagent:" + s.AgentJar.Replace('\\', '/') + "=" + s.ConfigPath.Replace('\\', '/'));
            }

            // ---- JVM arguments (HQe): metadata args first, then the launcher's own, then custom
            List<string> jvm = new List<string>();
            jvm.AddRange(m.JreExtraArguments);
            jvm.Add("-Xmx" + s.MemoryMb + "m");
            if (s.MinMemoryMb > 0) jvm.Add("-Xms" + Math.Min(s.MinMemoryMb, s.MemoryMb) + "m");
            jvm.Add("-Dlunar.dataDir=" + Lunar.Dir);
            if (Directory.Exists(modsDir)) jvm.Add("-Dichor.fabric.localModPath=" + modsDir);
            jvm.Add("-Djava.library.path=" + nativesDir);
            jvm.Add("-Dlog4j.configurationFile=" + Path.Combine(profileLogs, "config.xml"));
            jvm.Add("-Dichor.logsFile=" + Path.Combine(profileLogs, "ichor-boot.log"));
            jvm.Add("-Dichor.usingIsolatedProfiles=true");
            if (!s.EnableAttach) jvm.Add("-XX:+DisableAttachMechanism");
            jvm.Add("-XX:-CreateCoredumpOnCrash");
            jvm.Add("-XX:-CreateMinidumpOnCrash");
            jvm.AddRange(custom.Where(a => a.Length > 0));
            jvm.Add("-cp");
            jvm.Add(string.Join(";", cp.Select(n => Path.Combine(multiver, n))));
            jvm.Add(m.MainClass);

            p.Args.AddRange(jvm);
            int baseIdx = p.Args.Count;
            p.Args.AddRange(programArgs);
            p.Args.AddRange(Util.SplitArgs(s.ExtraGameArgs));
            for (int i = baseIdx; i < p.Args.Count - 1; i++)
            {
                string k = p.Args[i];
                if (k == "--accessToken" || k == "--canaryToken") p.SecretIndexes.Add(i + 1);
                if (k == "--installationId" || k == "--xuid" || k == "--uuid" || k == "--launchId") p.IdIndexes.Add(i + 1);
            }
            return p;
        }

        static string Substitute(string arg, Dictionary<string, string> vars)
        {
            foreach (KeyValuePair<string, string> kv in vars)
                arg = arg.Replace("${" + kv.Key + "}", kv.Value ?? "").Replace("$" + kv.Key, kv.Value ?? "");
            return arg;
        }

        /// <summary>The launcher writes this log4j config when it creates a profile; recreate it if missing.</summary>
        public static void EnsureLogConfig(LauncherSettings s)
        {
            string logs = Path.Combine(s.ProfileDir, "logs");
            string cfg = Path.Combine(logs, "config.xml");
            if (File.Exists(cfg)) return;
            Directory.CreateDirectory(logs);
            File.WriteAllText(cfg, Lunar.Log4jTemplate.Replace("gz-absolute-path-here", Path.Combine(logs, "%d{yyyy-MM-dd}-%i.log.gz")).Replace("absolute-path-here", Path.Combine(logs, "latest.log")), new UTF8Encoding(false));
        }

        // ------------------------------------------------------------ spawning
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb; public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetHandleInformation(SafeHandle h, uint mask, uint flags);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        const uint CREATE_NO_WINDOW = 0x08000000, CREATE_NEW_PROCESS_GROUP = 0x200, CREATE_UNICODE_ENVIRONMENT = 0x400;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(IntPtr h, out uint code);
        const uint SYNCHRONIZE = 0x00100000, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, INFINITE = 0xFFFFFFFF;

        /// <summary>
        /// Waits for a running process and returns its exit code, or null if it could not be opened
        /// (already gone). Process.GetProcessById cannot do this: it only asks Windows for the exit
        /// code after the process has ended, when Windows no longer hands out a handle to it.
        /// </summary>
        public static int? WaitForExitCode(int pid)
        {
            IntPtr h = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                WaitForSingleObject(h, INFINITE);
                uint code;
                return GetExitCodeProcess(h, out code) ? (int?)unchecked((int)code) : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>
        /// Starts the game detached from this launcher (closing the launcher does not stop the game).
        /// stdout and stderr go straight into logFile through inherited file handles, not pipes.
        /// </summary>
        public static int Start(LaunchPlan p, string logFile)
        {
            Directory.CreateDirectory(p.WorkingDirectory);
            using (FileStream log = new FileStream(logFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            using (SafeFileHandle nul = CreateFileW("NUL", 0x80000000 /*GENERIC_READ*/, 3, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0, IntPtr.Zero))
            {
                SetHandleInformation(log.SafeFileHandle, 1, 1);
                SetHandleInformation(nul, 1, 1);

                SortedDictionary<string, string> env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables()) env[(string)e.Key] = (string)e.Value;
                foreach (KeyValuePair<string, string> kv in p.ExtraEnv) env[kv.Key] = kv.Value ?? "";
                StringBuilder block = new StringBuilder();
                foreach (KeyValuePair<string, string> kv in env) block.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
                block.Append('\0');
                IntPtr envPtr = Marshal.StringToHGlobalUni(block.ToString());

                List<string> all = new List<string>();
                all.Add(p.Java);
                all.AddRange(p.Args);
                StringBuilder cmd = new StringBuilder(Util.JoinCommandLine(all));
                if (cmd.Length >= 32766) throw new InvalidOperationException("Command line is too long (" + cmd.Length + " chars)");

                STARTUPINFO si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                si.dwFlags = 0x100;   // STARTF_USESTDHANDLES
                si.hStdInput = nul.DangerousGetHandle();
                si.hStdOutput = log.SafeFileHandle.DangerousGetHandle();
                si.hStdError = log.SafeFileHandle.DangerousGetHandle();
                PROCESS_INFORMATION pi;
                try
                {
                    if (!CreateProcessW(p.Java, cmd, IntPtr.Zero, IntPtr.Zero, true, CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP | CREATE_UNICODE_ENVIRONMENT, envPtr, p.WorkingDirectory, ref si, out pi))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                finally { Marshal.FreeHGlobal(envPtr); }
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                return pi.dwProcessId;
            }
        }
    }
}
