using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SolarLauncher
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
#if CLI
            return Cli(args);
#else
            List<string> a = args.ToList();
            if (Opt(a, "--settings") != null) AppPaths.SettingsFile = Path.GetFullPath(Opt(a, "--settings"));
            if (Opt(a, "--accounts") != null) AppPaths.AccountsFileOverride = Path.GetFullPath(Opt(a, "--accounts"));
            if (a.Count > 0 && !a[0].StartsWith("--")) return Cli(args);
            bool created;
            using (Mutex mutex = new Mutex(true, "Local\\SolarTweaksLauncherUI", out created))
            {
                if (!created)
                {
                    IntPtr hwnd = FindWindow(null, "Solar Tweaks Reborn");
                    if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
                return 0;
            }
#endif
        }

        static string Opt(List<string> a, string name)
        {
            int i = a.IndexOf(name);
            return i >= 0 && i + 1 < a.Count ? a[i + 1] : null;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        static int Cli(string[] argv)
        {
            List<string> a = argv.ToList();
            string cmd = a.Count > 0 ? a[0] : "help";
            if (Opt(a, "--settings") != null) AppPaths.SettingsFile = Path.GetFullPath(Opt(a, "--settings"));
            if (Opt(a, "--accounts") != null) AppPaths.AccountsFileOverride = Path.GetFullPath(Opt(a, "--accounts"));
            Action<string> log = s => Console.Error.WriteLine("  " + s);
            if (cmd.StartsWith("ui-")) return Machine.Run(cmd, a);
            try
            {
                switch (cmd)
                {
                    case "dry-run": return DryRun(a, log);
                    case "check-updates": return CheckUpdates(a, log);
                    case "schema": return Schema(a);
                    case "config-roundtrip": return Roundtrip(a);
                    case "ipc-selftest": return IpcSelfTest(log);
                    case "ipc-listen": return IpcListen(a.ToArray(), log);
                    case "launch": return LaunchCli(a, log);
                    case "spawn-selftest": return SpawnSelfTest();
                    case "sisu-device-selftest": return Auth.SisuDeviceSelfTest() ? 0 : 1;
                    default:
                        Console.WriteLine(
@"Solar Launcher command line
  dry-run         Print the exact java command (tokens hidden). Starts, downloads, refreshes and writes nothing.
                  --anon-api    send a random installation id to Lunar's launch API
                  --offline     do not call the launch API (use the cached manifest)
                  --no-account  do not read accounts.json (placeholder account)
                  --accounts F  read accounts from file F instead of Lunar's
                  --lines       one argument per line
  check-updates   Compare installed Lunar files with the launch API (no download).
  schema          Show what was read from Configuration.kt.
  config-roundtrip IN OUT   Load IN, add missing keys from the schema, write OUT.
  ipc-selftest    Start the IPC server and talk to it like the game does.
  ipc-listen      ipc-listen <installationId> <launchId> <seconds>: run only the IPC server.
  launch          Launch the game and keep serving IPC until it exits.
  ui-switch UUID  Make that account active in accounts.json (a backup is saved).
  ui-remove UUID  Remove that account from accounts.json (a backup is saved).
  --settings F    use F instead of launcher-settings.json");
                        return 0;
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("ERROR: " + e.Message);
                return 1;
            }
        }

        static PrepareOptions Options(List<string> a)
        {
            PrepareOptions o = new PrepareOptions();
            o.DryRun = true;
            o.AnonymousApi = a.Contains("--anon-api");
            o.Offline = a.Contains("--offline");
            o.NoAccount = a.Contains("--no-account");
            return o;
        }

        static int DryRun(List<string> a, Action<string> log)
        {
            LauncherSettings s = LauncherSettings.Load();
            PrepareOptions o = Options(a);
            Prepared p = Core.Prepare(s, o, (r, usable) => { log(usable ? "[dry-run] Installed version is usable; showing that." : "[dry-run] An update would be needed first."); return usable ? UpdateChoice.UseInstalled : UpdateChoice.Update; }, log);
            LaunchPlan plan = GameLauncher.Build(s, p.Manifest, p.Account, p.InstallationId, IpcServer.BasePort);
            Console.WriteLine(a.Contains("--lines") ? plan.MaskedLines() : plan.Masked());
            return 0;
        }

        static int CheckUpdates(List<string> a, Action<string> log)
        {
            LauncherSettings s = LauncherSettings.Load();
            Lunar.LauncherVersion = s.EffectiveLauncherVersion;
            string id = a.Contains("--anon-api") ? Guid.NewGuid().ToString() : Lunar.InstallationId();
            LaunchManifest m = Lunar.FetchLaunch(s, id, log);
            FileReport r = Lunar.Verify(m, s.EffectiveAssetIndex);
            Console.WriteLine(r.Describe());
            Console.WriteLine("Natives folder: " + r.NativesDir + (r.NativesMissing ? " (missing)" : ""));
            Console.WriteLine("UI folder: " + r.UiDir + (r.UiMissing ? " (missing)" : ""));
            Console.WriteLine("Java: " + r.JavaPath + (r.JreMissing ? " (missing)" : ""));
            return r.UpToDate ? 0 : 2;
        }

        static void PrintNode(SchemaNode n, string indent)
        {
            Console.WriteLine(indent + n.Name + " : " + n.Kind + (n.Kind == SchemaKind.Object ? "" : " = " + Json.Compact(n.Default)));
            if (!string.IsNullOrEmpty(n.Description)) Console.WriteLine(indent + "    # " + n.Description);
            if (n.Suggestions.Count > 0) Console.WriteLine(indent + "    suggestions: " + string.Join(", ", n.Suggestions));
            foreach (SchemaNode c in n.Children) PrintNode(c, indent + "  ");
        }

        static int Schema(List<string> a)
        {
            LauncherSettings s = LauncherSettings.Load();
            ConfigSchema sc = ConfigSchema.Load(Opt(a, "--file") ?? s.ActiveSchemaPath);
            PrintNode(sc.Root, "");
            Console.WriteLine();
            Console.WriteLine("Defaults as JSON:");
            Console.WriteLine(Json.Write(sc.Root.Default, "  "));
            return 0;
        }

        static int Roundtrip(List<string> a)
        {
            LauncherSettings s = LauncherSettings.Load();
            string inp = a[1], outp = a[2];
            string text = File.ReadAllText(inp);
            JObj root = (JObj)Json.Parse(text);
            ConfigSchema sc = ConfigSchema.Load(Opt(a, "--file") ?? s.ActiveSchemaPath);
            int added = ConfigSchema.AddMissing(root, sc.Root);
            string trailing = text.EndsWith("\n") ? "\n" : "";
            File.WriteAllText(outp, Json.Write(root, Json.DetectIndent(text)) + trailing, new UTF8Encoding(false));
            Console.WriteLine("added " + added + " key(s)");
            return 0;
        }

        // ------------------------------------------------------------------ IPC test server
        // ipc-listen <installationId> <launchId> <seconds>: runs only the IPC server (for testing
        // it with a real game-side WebSocket client); prints the port it listens on.
        static int IpcListen(string[] a, Action<string> log)
        {
            if (a.Length < 4) { Console.WriteLine("usage: ipc-listen <installationId> <launchId> <seconds>"); return 2; }
            using (IpcServer srv = new IpcServer(a[1], log))
            {
                srv.Start();
                srv.AllowLaunch(a[2]);
                Console.WriteLine("PORT " + srv.Port);
                Console.Out.Flush();
                Thread.Sleep(int.Parse(a[3]) * 1000);
            }
            return 0;
        }

        // ------------------------------------------------------------------ IPC self test
        static int IpcSelfTest(Action<string> log)
        {
            string inst = Guid.NewGuid().ToString();
            string launchId = Guid.NewGuid().ToString();
            using (IpcServer srv = new IpcServer(inst, log))
            {
                srv.Start();
                srv.AllowLaunch(launchId);
                bool ok = true;

                // 1) wrong installation id -> 4401
                using (TcpClient c = new TcpClient("127.0.0.1", srv.Port))
                {
                    NetworkStream ns = c.GetStream();
                    Handshake(ns, launchId, Guid.NewGuid().ToString());
                    int op; byte[] pl;
                    ReadServerFrame(ns, out op, out pl);
                    int code = pl.Length >= 2 ? (pl[0] << 8) | pl[1] : 0;
                    Console.WriteLine("wrong installation id -> opcode " + op + ", close code " + code + " : " + (op == 8 && code == 4401 ? "OK" : "FAIL"));
                    ok &= op == 8 && code == 4401;
                }

                // 2) good handshake, unknown service (ignored), RefreshAccount for an unknown account, ping, close
                using (TcpClient c = new TcpClient("127.0.0.1", srv.Port))
                {
                    NetworkStream ns = c.GetStream();
                    Handshake(ns, launchId, inst);
                    SendClientFrame(ns, 2, Rpc(new byte[] { 1 }, "lunarclient.gameipc.promotion.v1.PromotionService", "GetPromotions", new byte[0]));
                    MemoryStream uuid = new MemoryStream();
                    Proto.WriteFixed64(uuid, 1, 0x0123456789abcdefUL);
                    Proto.WriteFixed64(uuid, 2, 0x0fedcba987654321UL);
                    MemoryStream req = new MemoryStream();
                    Proto.WriteBytes(req, 1, uuid.ToArray());
                    SendClientFrame(ns, 2, Rpc(new byte[] { 7, 7 }, "lunarclient.gameipc.auth.v1.AuthService", "RefreshAccount", req.ToArray()));
                    int op; byte[] pl;
                    ReadServerFrame(ns, out op, out pl);
                    Dictionary<int, object> msg = Proto.Decode(pl);
                    Dictionary<int, object> rpc = Proto.Decode(Proto.Bytes(msg, 1));
                    byte[] rid = Proto.Bytes(rpc, 1);
                    byte[] output = Proto.Bytes(rpc, 2) ?? new byte[0];
                    bool success = output.Length >= 2 && output[0] == 8 && output[1] == 1;
                    bool good = op == 2 && rid != null && rid.Length == 2 && rid[0] == 7 && !success;
                    Console.WriteLine("RefreshAccount(unknown uuid) -> response for request 0x0707, success=" + success + " : " + (good ? "OK" : "FAIL"));
                    ok &= good;
                    SendClientFrame(ns, 9, Encoding.ASCII.GetBytes("hi"));
                    ReadServerFrame(ns, out op, out pl);
                    Console.WriteLine("ping -> opcode " + op + " '" + Encoding.ASCII.GetString(pl) + "' : " + (op == 10 ? "OK" : "FAIL"));
                    ok &= op == 10;
                    SendClientFrame(ns, 8, new byte[] { 0x03, 0xE8 });
                    ReadServerFrame(ns, out op, out pl);
                    Console.WriteLine("close -> opcode " + op + " : " + (op == 8 ? "OK" : "FAIL"));
                    ok &= op == 8;
                }
                Thread.Sleep(200);
                Console.WriteLine(ok ? "IPC self-test passed" : "IPC self-test FAILED");
                return ok ? 0 : 1;
            }
        }

        static byte[] Rpc(byte[] requestId, string service, string method, byte[] input)
        {
            MemoryStream m = new MemoryStream();
            Proto.WriteBytes(m, 1, requestId);
            Proto.WriteString(m, 2, service);
            Proto.WriteString(m, 3, method);
            if (input.Length > 0) Proto.WriteBytes(m, 4, input);
            return m.ToArray();
        }

        static void Handshake(NetworkStream ns, string launchId, string inst)
        {
            MemoryStream hs = new MemoryStream();
            Proto.WriteString(hs, 1, launchId);
            Proto.WriteString(hs, 2, "1234");
            Proto.WriteString(hs, 3, inst);
            // The worked example from RFC 6455 section 1.3, so a wrong GUID constant cannot pass.
            string key = "dGhlIHNhbXBsZSBub25jZQ==";
            string req = "GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: " + key +
                         "\r\nSec-WebSocket-Version: 13\r\nlc-handshake: " + Convert.ToBase64String(hs.ToArray()) + "\r\n\r\n";
            byte[] b = Encoding.ASCII.GetBytes(req);
            ns.Write(b, 0, b.Length);
            // read the 101 response
            StringBuilder sb = new StringBuilder();
            while (!sb.ToString().EndsWith("\r\n\r\n")) { int x = ns.ReadByte(); if (x < 0) break; sb.Append((char)x); }
            const string expect = "s3pPLMBiTxaQ9kYGzzhZRbK+xOo=";
            if (!sb.ToString().StartsWith("HTTP/1.1 101") || !sb.ToString().Contains(expect)) throw new IOException("bad upgrade response");
        }

        static void SendClientFrame(Stream s, int opcode, byte[] data)
        {
            MemoryStream f = new MemoryStream();
            f.WriteByte((byte)(0x80 | opcode));
            byte[] mask = { 1, 2, 3, 4 };
            if (data.Length < 126) f.WriteByte((byte)(0x80 | data.Length));
            else { f.WriteByte(0x80 | 126); f.WriteByte((byte)(data.Length >> 8)); f.WriteByte((byte)data.Length); }
            f.Write(mask, 0, 4);
            for (int i = 0; i < data.Length; i++) f.WriteByte((byte)(data[i] ^ mask[i & 3]));
            byte[] b = f.ToArray();
            s.Write(b, 0, b.Length);
        }

        static void ReadServerFrame(Stream s, out int opcode, out byte[] payload)
        {
            int b0 = s.ReadByte(), b1 = s.ReadByte();
            opcode = b0 & 0xF;
            int len = b1 & 0x7F;
            if (len == 126) len = (s.ReadByte() << 8) | s.ReadByte();
            payload = new byte[len];
            int off = 0;
            while (off < len) off += s.Read(payload, off, len - off);
        }

        // ------------------------------------------------------------------ spawn / GUI self tests
        /// <summary>Starts Lunar's java with tricky arguments through the real spawner and checks the log file.</summary>
        static int SpawnSelfTest()
        {
            string java = Lunar.InstalledJres().FirstOrDefault();
            if (java == null) { Console.WriteLine("no Lunar JRE found"); return 1; }
            LaunchPlan p = new LaunchPlan();
            p.Java = Path.Combine(Path.GetDirectoryName(java), "java.exe");
            p.WorkingDirectory = Path.GetTempPath();
            p.ExtraEnv["JAVA_TOOL_OPTIONS"] = "-XX:+DisableAttachMechanism";
            p.Args.Add("-Dsolar.flags={\"enabled\":[],\"disabled\":[]}");
            p.Args.Add("-Dsolar.regex=.*lcqt.*|.*Some of your mods are incompatible.*");
            p.Args.Add("-Dsolar.path=C:\\dir with space\\");
            p.Args.Add("-XshowSettings:properties");
            p.Args.Add("-version");
            string log = Path.Combine(AppPaths.LogsDir, "spawn-selftest.log");
            int pid = GameLauncher.Start(p, log);
            try { System.Diagnostics.Process.GetProcessById(pid).WaitForExit(20000); } catch (ArgumentException) { }
            Thread.Sleep(300);
            string text = File.ReadAllText(log);
            bool env = text.Contains("Picked up JAVA_TOOL_OPTIONS: -XX:+DisableAttachMechanism");
            bool q1 = text.Contains("solar.flags = {\"enabled\":[],\"disabled\":[]}");
            bool q2 = text.Contains("solar.regex = .*lcqt.*|.*Some of your mods are incompatible.*");
            bool q3 = text.Contains("solar.path = C:\\dir with space\\");
            bool ver = text.Contains("version \"");
            Console.WriteLine("env var passed: " + env + ", JSON arg intact: " + q1 + ", regex arg intact: " + q2 + ", trailing-backslash path intact: " + q3 + ", stdout+stderr captured: " + ver);
            return env && q1 && q2 && q3 && ver ? 0 : 1;
        }

        /// <summary>Renders every tab of the real window offscreen into PNG files (no window is shown on screen).</summary>
        static int GuiSnapshot(string dir)
        {
            Directory.CreateDirectory(dir);
            Application.EnableVisualStyles();
            MainForm f = new MainForm();
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new System.Drawing.Point(-20000, -20000);
            f.ShowInTaskbar = false;
            f.Shown += (s, e) =>
            {
                TabControl tabs = f.Controls.OfType<TabControl>().First();
                for (int i = 0; i < tabs.TabPages.Count; i++)
                {
                    tabs.SelectedIndex = i;
                    Application.DoEvents();
                    using (System.Drawing.Bitmap b = new System.Drawing.Bitmap(f.Width, f.Height))
                    {
                        f.DrawToBitmap(b, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                        b.Save(Path.Combine(dir, "tab" + i + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                f.Close();
            };
            Application.Run(f);
            return 0;
        }

        // ------------------------------------------------------------------ CLI launch
        static int LaunchCli(List<string> a, Action<string> log)
        {
            LauncherSettings s = LauncherSettings.Load();
            PrepareOptions o = new PrepareOptions();
            Prepared p = Core.Prepare(s, o, (r, usable) =>
            {
                Console.Write("Game files are out of date. [U]pdate now" + (usable ? ", use [I]nstalled version" : "") + " or [C]ancel? ");
                string k = (Console.ReadLine() ?? "").Trim().ToLowerInvariant();
                return k.StartsWith("u") ? UpdateChoice.Update : k.StartsWith("i") && usable ? UpdateChoice.UseInstalled : UpdateChoice.Cancel;
            }, log);
            if (!p.Ready) return 1;
            using (IpcServer ipc = new IpcServer(p.InstallationId ?? "not specified", log))
            {
                ipc.Start();
                GameLauncher.EnsureLogConfig(s);
                LaunchPlan plan = GameLauncher.Build(s, p.Manifest, p.Account, p.InstallationId, ipc.Port);
                ipc.AllowLaunch(plan.LaunchId);
                string logFile = Path.Combine(AppPaths.LogsDir, "game-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                File.WriteAllText(Path.Combine(AppPaths.LogsDir, "last-command.txt"), plan.MaskedLines());
                int pid = GameLauncher.Start(plan, logFile);
                Machine.WriteRunning(plan, logFile, pid);
                Console.WriteLine("Game started, PID " + pid + ", log " + logFile + ". Keep this window open while playing.");
                try { System.Diagnostics.Process.GetProcessById(pid).WaitForExit(); } catch (ArgumentException) { }
                Machine.DeleteRunning();
                Console.WriteLine("Game exited.");
            }
            return 0;
        }
    }
}
