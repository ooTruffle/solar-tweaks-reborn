using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SolarLauncher
{
    public sealed class MainForm : Form
    {
        LauncherSettings settings;
        readonly ConfigEditor editor;
        readonly TextBox logBox = new TextBox();
        readonly Label accountLabel = new Label();
        readonly ComboBox version = new ComboBox(), jre = new ComboBox();
        readonly TextBox module = new TextBox(), profileId = new TextBox(), profileName = new TextBox(), profileFolder = new TextBox(), gameDir = new TextBox(),
            jvmArgs = new TextBox(), gameArgs = new TextBox(), server = new TextBox(), agentJar = new TextBox(), branch = new TextBox();
        readonly NumericUpDown memory = new NumericUpDown(), width = new NumericUpDown(), height = new NumericUpDown();
        readonly CheckBox fullscreen = new CheckBox(), solar = new CheckBox(), useApi = new CheckBox();
        readonly Button launchBtn = new Button(), checkBtn = new Button(), cmdBtn = new Button(), signInBtn = new Button();
        readonly ListView modList = new ListView();
        readonly Label modsNote = new Label();
        readonly Button importModsBtn = new Button(), refreshModsBtn = new Button(), openModsBtn = new Button();
        readonly TabControl tabs = new TabControl();
        readonly System.Windows.Forms.Timer tail = new System.Windows.Forms.Timer();
        IpcServer ipc;
        string tailFile;
        long tailPos;
        volatile bool busy;
        volatile bool cancelSignIn;
        int gamePid;
        bool loadingMods;

        public MainForm()
        {
            Text = "Solar Tweaks Reborn"; try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Width = 900; Height = 760; StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);
            settings = LauncherSettings.Load();

            editor = new ConfigEditor(() => settings, Log);
            TabPage solarTab = new TabPage("Solar Engine settings");
            solarTab.Controls.Add(editor);
            TabPage launchTab = new TabPage("Launch");
            launchTab.Controls.Add(BuildLaunchTab());
            TabPage logTab = new TabPage("Log");
            logTab.Controls.Add(BuildLogTab());
            TabPage modsTab = new TabPage("Mods");
            modsTab.Controls.Add(BuildModsTab());
            tabs.Dock = DockStyle.Fill;
            tabs.TabPages.Add(launchTab); tabs.TabPages.Add(solarTab); tabs.TabPages.Add(logTab); tabs.TabPages.Add(modsTab);
            tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab == modsTab) RefreshMods(); };
            Controls.Add(tabs);

            tail.Interval = 500;
            tail.Tick += (s, e) => TailTick();
            tail.Start();

            Load += (s, e) => { editor.LoadConfig(); LoadSettingsToUi(); RefreshAccountLabel(); RefreshMods(); };
            FormClosing += OnClosing;
        }

        // ---------------------------------------------------------------- UI construction
        Control BuildLaunchTab()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill; t.ColumnCount = 2; t.Padding = new Padding(10); t.AutoScroll = true;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            accountLabel.AutoSize = true; accountLabel.MaximumSize = new Size(640, 0);
            Button reloadAcc = new Button(); reloadAcc.Text = "Reload"; reloadAcc.AutoSize = true; reloadAcc.Click += (s, e) => RefreshAccountLabel();
            signInBtn.Text = "Sign in with Microsoft (device code)..."; signInBtn.AutoSize = true; signInBtn.Click += (s, e) => DeviceCodeSignIn();
            Row(t, "Account", Flow(accountLabel, reloadAcc, signInBtn));

            version.DropDownStyle = ComboBoxStyle.DropDown; version.Width = 110; version.Items.AddRange(new object[] { "1.8.9" });
            module.Width = 90; branch.Width = 90;
            Row(t, "Minecraft version", Flow(version, Lbl("module"), module, Lbl("branch"), branch, Lbl("1.8.9 / forge is your Lunar profile")));
            profileName.Width = 140; profileFolder.Width = 70; profileId.Width = 260;
            Row(t, "Lunar profile", Flow(Lbl("name"), profileName, Lbl("folder"), profileFolder, Lbl("id"), profileId));
            gameDir.Width = 520;
            Button browseDir = new Button(); browseDir.Text = "..."; browseDir.Width = 30;
            browseDir.Click += (s, e) => { using (FolderBrowserDialog d = new FolderBrowserDialog()) { d.SelectedPath = gameDir.Text; if (d.ShowDialog(this) == DialogResult.OK) gameDir.Text = d.SelectedPath; } };
            Row(t, "Game directory", Flow(gameDir, browseDir));
            memory.Minimum = 512; memory.Maximum = 65536; memory.Increment = 256; memory.Width = 90;
            Row(t, "Memory (MB)", Flow(memory, Lbl("-Xmx; Lunar's profile uses 3072")));
            width.Minimum = 320; width.Maximum = 16384; height.Minimum = 240; height.Maximum = 16384; width.Width = 80; height.Width = 80;
            fullscreen.Text = "Fullscreen"; fullscreen.AutoSize = true;
            Row(t, "Resolution", Flow(width, Lbl("x"), height, fullscreen));
            jre.DropDownStyle = ComboBoxStyle.DropDownList; jre.Width = 560;
            Button browseJre = new Button(); browseJre.Text = "..."; browseJre.Width = 30;
            browseJre.Click += (s, e) => { using (OpenFileDialog d = new OpenFileDialog()) { d.Filter = "Java|javaw.exe;java.exe"; if (d.ShowDialog(this) == DialogResult.OK) { jre.Items.Add(d.FileName); jre.SelectedItem = d.FileName; } } };
            Row(t, "Java runtime", Flow(jre, browseJre));
            jvmArgs.Width = 600;
            Row(t, "Extra JVM arguments", jvmArgs);
            gameArgs.Width = 600;
            Row(t, "Extra game arguments", gameArgs);
            server.Width = 250;
            Row(t, "Join server on start", Flow(server, Lbl("optional, e.g. mc.hypixel.net")));
            solar.Text = "Load the Solar Engine agent"; solar.AutoSize = true; agentJar.Width = 430;
            Row(t, "Solar Engine", Flow(solar, agentJar));
            useApi.Text = "Ask the launch API each time (like the official launcher; needed for updates)"; useApi.AutoSize = true;
            Row(t, "Updates", useApi);

            checkBtn.Text = "Check for game updates"; checkBtn.AutoSize = true; checkBtn.Click += (s, e) => CheckUpdates();
            cmdBtn.Text = "Show command (dry run)"; cmdBtn.AutoSize = true; cmdBtn.Click += (s, e) => ShowCommand();
            launchBtn.Text = "Launch"; launchBtn.Width = 140; launchBtn.Height = 34; launchBtn.Font = new Font(Font, FontStyle.Bold);
            launchBtn.Click += (s, e) => Launch();
            Button saveBtn = new Button(); saveBtn.Text = "Save options"; saveBtn.AutoSize = true; saveBtn.Click += (s, e) => { UiToSettings(); settings.Save(); Log("Saved launcher options."); RefreshMods(); };
            Row(t, "", Flow(launchBtn, cmdBtn, checkBtn, saveBtn));

            Label note = new Label();
            note.AutoSize = true; note.MaximumSize = new Size(680, 0); note.ForeColor = SystemColors.GrayText;
            note.Text = "Keep this window open while you play: it is the game's launcher connection (in-game account refresh). " +
                        "The game itself runs detached and keeps running if you close it.";
            Row(t, "", note);
            return t;
        }

        static Label Lbl(string text) { Label l = new Label(); l.Text = text; l.AutoSize = true; l.Padding = new Padding(0, 6, 0, 0); return l; }

        static FlowLayoutPanel Flow(params Control[] cs)
        {
            FlowLayoutPanel f = new FlowLayoutPanel(); f.AutoSize = true; f.WrapContents = false; f.Margin = new Padding(0);
            f.Controls.AddRange(cs);
            return f;
        }

        static void Row(TableLayoutPanel t, string label, Control c)
        {
            Label l = new Label(); l.Text = label; l.AutoSize = true; l.Padding = new Padding(0, 7, 0, 0);
            t.RowCount++;
            t.Controls.Add(l, 0, t.RowCount - 1);
            t.Controls.Add(c, 1, t.RowCount - 1);
        }

        Control BuildLogTab()
        {
            Panel p = new Panel(); p.Dock = DockStyle.Fill;
            logBox.Multiline = true; logBox.ReadOnly = true; logBox.ScrollBars = ScrollBars.Both; logBox.WordWrap = false;
            logBox.Dock = DockStyle.Fill; logBox.Font = new Font("Consolas", 9f); logBox.BackColor = Color.White;
            FlowLayoutPanel top = new FlowLayoutPanel(); top.Dock = DockStyle.Top; top.Height = 34;
            Button open = new Button(); open.Text = "Open logs folder"; open.AutoSize = true;
            open.Click += (s, e) => Process.Start("explorer.exe", AppPaths.LogsDir);
            Button gameLogs = new Button(); gameLogs.Text = "Open game logs (latest.log)"; gameLogs.AutoSize = true;
            gameLogs.Click += (s, e) => Process.Start("explorer.exe", Path.Combine(settings.ProfileDir, "logs"));
            Button clear = new Button(); clear.Text = "Clear"; clear.AutoSize = true; clear.Click += (s, e) => logBox.Clear();
            top.Controls.Add(open); top.Controls.Add(gameLogs); top.Controls.Add(clear);
            p.Controls.Add(logBox); p.Controls.Add(top);
            return p;
        }

        Control BuildModsTab()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill; t.ColumnCount = 1; t.RowCount = 3; t.Padding = new Padding(10);
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            FlowLayoutPanel top = new FlowLayoutPanel(); top.AutoSize = true; top.WrapContents = true; top.Margin = new Padding(0);
            importModsBtn.Text = "Import mod(s)..."; importModsBtn.AutoSize = true;
            importModsBtn.Click += (s, e) => ImportMods();
            refreshModsBtn.Text = "Refresh"; refreshModsBtn.AutoSize = true;
            refreshModsBtn.Click += (s, e) => RefreshMods();
            openModsBtn.Text = "Open mods folder"; openModsBtn.AutoSize = true;
            openModsBtn.Click += (s, e) => OpenModsFolder();
            top.Controls.Add(importModsBtn); top.Controls.Add(refreshModsBtn); top.Controls.Add(openModsBtn);

            modsNote.AutoSize = true; modsNote.MaximumSize = new Size(760, 0); modsNote.ForeColor = SystemColors.GrayText;
            modsNote.Margin = new Padding(0, 6, 0, 6);

            modList.Dock = DockStyle.Fill; modList.View = View.Details; modList.CheckBoxes = true;
            modList.FullRowSelect = true; modList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            modList.Columns.Add("Mod", 430); modList.Columns.Add("State", 80); modList.Columns.Add("Size", 80);
            modList.ItemChecked += (s, e) => ModItemChecked(e);

            t.Controls.Add(top, 0, 0);
            t.Controls.Add(modsNote, 0, 1);
            t.Controls.Add(modList, 0, 2);
            return t;
        }

        void RefreshMods()
        {
            if (loadingMods) return;
            loadingMods = true;
            try
            {
                UiToSettings();
                modList.BeginUpdate();
                modList.Items.Clear();
                JObj info = Mods.Json(settings);
                bool supported = info.Bool("supported", false);
                string module = info.Str("module") ?? "";
                if (!supported)
                {
                    modsNote.Text = "Mods are loaded only with the Forge game module (current module: " + module +
                        "). Set Game module to forge on the Launch tab, save options, then refresh.";
                    importModsBtn.Enabled = refreshModsBtn.Enabled = openModsBtn.Enabled = false;
                }
                else
                {
                    modsNote.Text = "Forge mods folder: " + (info.Str("directory") ?? Mods.ModsDir(settings)) +
                        ". Enabled mods end in .jar/.zip; disabled ones end in .disabled. Changes apply the next time Forge starts.";
                    importModsBtn.Enabled = refreshModsBtn.Enabled = openModsBtn.Enabled = true;
                    JArr arr = info.Arr("mods");
                    if (arr != null)
                    {
                        foreach (object o in arr)
                        {
                            JObj m = o as JObj;
                            if (m == null) continue;
                            ListViewItem it = new ListViewItem(m.Str("name") ?? "");
                            it.Tag = m.Str("file");
                            bool on = m.Bool("enabled", false);
                            it.Checked = on;
                            it.SubItems.Add(on ? "enabled" : "disabled");
                            it.SubItems.Add(FormatSize(m.Int("size", 0)));
                            modList.Items.Add(it);
                        }
                    }
                }
            }
            catch (Exception e) { Log("Could not read mods: " + e.Message); }
            finally
            {
                modList.EndUpdate();
                loadingMods = false;
            }
        }

        void ModItemChecked(ItemCheckedEventArgs e)
        {
            if (loadingMods) return;
            string file = e.Item.Tag as string;
            if (file == null) return;
            bool enable = e.Item.Checked;
            try
            {
                UiToSettings();
                Mods.SetEnabled(settings, file, enable, Log);
            }
            catch (Exception ex)
            {
                Log("Could not toggle " + file + ": " + ex.Message);
                MessageBox.Show(this, ex.Message, "Solar Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            BeginInvoke(new Action(RefreshMods));
        }

        void ImportMods()
        {
            UiToSettings();
            if (!Mods.IsForge(settings))
            {
                MessageBox.Show(this, "Mods are imported only for the Forge game module. Set Game module to forge and save options first.",
                    "Solar Launcher", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Choose Forge mod(s)";
                d.Filter = "Forge mods (*.jar;*.zip)|*.jar;*.zip|All files|*.*";
                d.Multiselect = true;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                int ok = 0;
                foreach (string f in d.FileNames)
                {
                    try { Mods.Import(settings, f, Log); ok++; }
                    catch (Exception ex)
                    {
                        Log("Could not import " + Path.GetFileName(f) + ": " + ex.Message);
                        MessageBox.Show(this, ex.Message, "Solar Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
                Log("Imported " + ok + " mod(s).");
                RefreshMods();
            }
        }

        void OpenModsFolder()
        {
            UiToSettings();
            if (!Mods.IsForge(settings))
            {
                MessageBox.Show(this, "Mods are managed only for the Forge game module. Set Game module to forge and save options first.",
                    "Solar Launcher", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string dir = Mods.ModsDir(settings);
            Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", dir);
        }

        static string FormatSize(long n)
        {
            if (n >= 1048576) return (n / 1048576.0).ToString("0.0") + " MB";
            if (n >= 1024) return (n / 1024.0).ToString("0") + " KB";
            return n + " B";
        }

        // ---------------------------------------------------------------- settings <-> UI
        void LoadSettingsToUi()
        {
            version.Text = settings.Version; module.Text = settings.Module; branch.Text = settings.Branch;
            profileName.Text = settings.ProfileName; profileFolder.Text = settings.ProfileFolder; profileId.Text = settings.ProfileId;
            gameDir.Text = settings.EffectiveGameDirectory;
            memory.Value = Math.Max(memory.Minimum, Math.Min(memory.Maximum, settings.MemoryMb));
            width.Value = Math.Max(width.Minimum, Math.Min(width.Maximum, settings.Width));
            height.Value = Math.Max(height.Minimum, Math.Min(height.Maximum, settings.Height));
            fullscreen.Checked = settings.Fullscreen;
            jvmArgs.Text = settings.ExtraJvmArgs; gameArgs.Text = settings.ExtraGameArgs; server.Text = settings.Server;
            solar.Checked = settings.SolarEnabled; agentJar.Text = settings.AgentJar; useApi.Checked = settings.UseLaunchApi;
            jre.Items.Clear();
            jre.Items.Add("auto (the runtime Lunar's launch API names)");
            foreach (string j in Lunar.InstalledJres()) jre.Items.Add(j);
            if (settings.Jre != "auto" && !jre.Items.Contains(settings.Jre)) jre.Items.Add(settings.Jre);
            jre.SelectedIndex = settings.Jre == "auto" ? 0 : jre.Items.IndexOf(settings.Jre);
        }

        void UiToSettings()
        {
            settings.Version = version.Text.Trim(); settings.Module = module.Text.Trim(); settings.Branch = branch.Text.Trim();
            settings.ProfileName = profileName.Text.Trim(); settings.ProfileFolder = profileFolder.Text.Trim(); settings.ProfileId = profileId.Text.Trim();
            settings.GameDirectory = gameDir.Text.Trim();
            settings.MemoryMb = (int)memory.Value; settings.Width = (int)width.Value; settings.Height = (int)height.Value;
            settings.Fullscreen = fullscreen.Checked;
            settings.ExtraJvmArgs = jvmArgs.Text; settings.ExtraGameArgs = gameArgs.Text; settings.Server = server.Text.Trim();
            settings.SolarEnabled = solar.Checked; settings.AgentJar = agentJar.Text.Trim(); settings.UseLaunchApi = useApi.Checked;
            settings.Jre = jre.SelectedIndex <= 0 ? "auto" : (string)jre.SelectedItem;
        }

        // ---------------------------------------------------------------- logging
        public void Log(string line)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), line); return; }
            logBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line.Replace("\n", "\r\n") + "\r\n");
            try { File.AppendAllText(Path.Combine(AppPaths.LogsDir, "launcher.log"), "[" + DateTime.Now.ToString("s") + "] " + line + "\r\n"); } catch { }
        }

        void TailTick()
        {
            if (tailFile == null || !File.Exists(tailFile)) return;
            try
            {
                using (FileStream fs = new FileStream(tailFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length <= tailPos) return;
                    fs.Seek(tailPos, SeekOrigin.Begin);
                    byte[] b = new byte[Math.Min(fs.Length - tailPos, 1 << 20)];
                    int n = fs.Read(b, 0, b.Length);
                    tailPos += n;
                    string text = Encoding.UTF8.GetString(b, 0, n).Replace("\r\n", "\n").Replace("\n", "\r\n");
                    logBox.AppendText(text);
                }
            }
            catch { }
            if (gamePid != 0)
            {
                try { Process.GetProcessById(gamePid); }
                catch (ArgumentException) { Log("Game process " + gamePid + " has exited."); gamePid = 0; Machine.DeleteRunning(); }
            }
        }

        void RefreshAccountLabel()
        {
            try
            {
                Account a = Auth.Active();
                accountLabel.Text = a == null ? "No account in accounts.json. Sign in once in the official launcher, or use the button." : a.Describe();
            }
            catch (Exception e) { accountLabel.Text = "Could not read accounts.json: " + e.Message; }
        }

        // ---------------------------------------------------------------- actions
        void RunBusy(string what, Action work)
        {
            if (busy) { Log("Busy, please wait..."); return; }
            busy = true;
            launchBtn.Enabled = checkBtn.Enabled = cmdBtn.Enabled = false;
            UiToSettings();
            tabs.SelectedIndex = 2;
            Log("---- " + what);
            Thread th = new Thread(() =>
            {
                try { work(); }
                catch (Exception e) { Log("ERROR: " + e.Message); Invoke(new Action(() => MessageBox.Show(this, e.Message, "Solar Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error))); }
                finally
                {
                    busy = false;
                    BeginInvoke(new Action(() => { launchBtn.Enabled = checkBtn.Enabled = cmdBtn.Enabled = true; RefreshAccountLabel(); }));
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        UpdateChoice AskUpdate(FileReport r, bool installedUsable)
        {
            UpdateChoice choice = UpdateChoice.Cancel;
            Invoke(new Action(() =>
            {
                string msg = "Lunar has an update (or some files are missing):\n\n" + r.Describe() +
                             "\nYes = download them now from Lunar's CDN (same files and checks as the official launcher)." +
                             (installedUsable ? "\nNo = launch the version you have installed (last known good)." : "") +
                             "\nCancel = do nothing (you can also open the official launcher once to update).";
                DialogResult d = MessageBox.Show(this, msg, "Game update", installedUsable ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (d == DialogResult.Yes || d == DialogResult.OK) choice = UpdateChoice.Update;
                else if (d == DialogResult.No) choice = UpdateChoice.UseInstalled;
            }));
            return choice;
        }

        void CheckUpdates()
        {
            RunBusy("Check for game updates", () =>
            {
                Lunar.LauncherVersion = settings.EffectiveLauncherVersion;
                LaunchManifest m = Lunar.FetchLaunch(settings, Lunar.InstallationId(), Log);
                FileReport r = Lunar.Verify(m, settings.EffectiveAssetIndex);
                Log(r.Describe().TrimEnd());
                if (!r.UpToDate)
                {
                    if (AskUpdate(r, false) != UpdateChoice.Update) { Log("Not updated."); return; }
                    Lunar.Update(m, r, Log);
                    r = Lunar.Verify(m, settings.EffectiveAssetIndex);
                    Log(r.Describe().TrimEnd());
                }
                if (r.NativesMissing) Lunar.ExtractNatives(m, r.NativesDir, Log);
                if (r.UpToDate) Lunar.SaveManifest(settings, m);
            });
        }

        void ShowCommand()
        {
            RunBusy("Dry run (nothing is started, refreshed or downloaded)", () =>
            {
                PrepareOptions o = new PrepareOptions(); o.DryRun = true;
                Prepared p = Core.Prepare(settings, o, (r, ok) => ok ? UpdateChoice.UseInstalled : UpdateChoice.Update, Log);
                LaunchPlan plan = GameLauncher.Build(settings, p.Manifest, p.Account, p.InstallationId, ipc != null ? ipc.Port : IpcServer.BasePort);
                string text = "One argument per line (tokens hidden):\r\n\r\n" + plan.MaskedLines().Replace("\n", "\r\n") +
                              "\r\n\r\nAs one command line (tokens hidden):\r\n\r\n" + plan.Masked();
                Invoke(new Action(() => ShowText("Command that would run", text)));
            });
        }

        void ShowText(string title, string text)
        {
            Form f = new Form(); f.Text = title; f.Width = 1000; f.Height = 650; f.StartPosition = FormStartPosition.CenterParent;
            TextBox tb = new TextBox(); tb.Multiline = true; tb.ReadOnly = true; tb.ScrollBars = ScrollBars.Both; tb.WordWrap = false;
            tb.Dock = DockStyle.Fill; tb.Font = new Font("Consolas", 9f); tb.Text = text;
            Button copy = new Button(); copy.Text = "Copy"; copy.Dock = DockStyle.Bottom; copy.Click += (s, e) => Clipboard.SetText(text);
            f.Controls.Add(tb); f.Controls.Add(copy);
            f.ShowDialog(this);
        }

        void Launch()
        {
            // Pending edits on the settings tab must reach config.json before the agent reads it.
            if (!editor.SaveIfChanged()) return;
            RunBusy("Launch", () =>
            {
                if (solar.Checked && !File.Exists(agentJar.Text.Trim())) throw new FileNotFoundException("Solar Engine jar not found: " + agentJar.Text.Trim());
                settings.Save();
                Prepared p = Core.Prepare(settings, new PrepareOptions(), AskUpdate, Log);
                if (!p.Ready) { Log("Launch cancelled."); return; }
                if (ipc == null)
                {
                    ipc = new IpcServer(p.InstallationId ?? "not specified", Log);
                    ipc.Start();
                }
                GameLauncher.EnsureLogConfig(settings);
                LaunchPlan plan = GameLauncher.Build(settings, p.Manifest, p.Account, p.InstallationId, ipc.Port);
                ipc.AllowLaunch(plan.LaunchId);
                if (!File.Exists(plan.Java)) throw new FileNotFoundException("Java runtime not found: " + plan.Java);
                string logFile = Path.Combine(AppPaths.LogsDir, "game-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                File.WriteAllText(Path.Combine(AppPaths.LogsDir, "last-command.txt"), plan.MaskedLines());
                Log("Starting Minecraft " + settings.Version + " as " + p.Account.Name + (settings.SolarEnabled ? " with Solar Engine" : "") + "...");
                int pid = GameLauncher.Start(plan, logFile);
                gamePid = pid;
                Machine.WriteRunning(plan, logFile, pid);
                Log("Game started (PID " + pid + "). Output: " + logFile);
                BeginInvoke(new Action(() => { tailFile = logFile; tailPos = 0; }));
            });
        }

        void DeviceCodeSignIn()
        {
            if (busy) return;
            busy = true;
            cancelSignIn = false;
            signInBtn.Enabled = false;
            tabs.SelectedIndex = 2;
            Thread th = new Thread(() =>
            {
                try
                {
                    Lunar.LauncherVersion = settings.EffectiveLauncherVersion;
                    Auth.DeviceCode d = Auth.StartDeviceCode();
                    Log("Open " + d.VerificationUri + " and enter the code " + d.UserCode + " (opening your browser).");
                    try { Process.Start(d.VerificationUriComplete); } catch { }
                    Invoke(new Action(() =>
                    {
                        if (MessageBox.Show(this, "Sign in with your Microsoft account in the browser.\n\nCode: " + d.UserCode + "\nPage: " + d.VerificationUri +
                            "\n\nPress OK, then finish signing in. Press Cancel to stop.", "Microsoft sign-in", MessageBoxButtons.OKCancel) == DialogResult.Cancel) cancelSignIn = true;
                    }));
                    Account a = Auth.CompleteDeviceCode(d, () => cancelSignIn, Log);
                    Log("Signed in as " + a.Name + ".");
                }
                catch (Exception e) { Log("Sign-in failed: " + e.Message); }
                finally
                {
                    busy = false;
                    BeginInvoke(new Action(() => { signInBtn.Enabled = true; RefreshAccountLabel(); }));
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (ipc != null && ipc.ActiveConnections > 0)
            {
                if (MessageBox.Show(this, "The game is still connected to this launcher. If you close it the game keeps running, " +
                    "but in-game account switching/refresh will not work until you restart the game.\n\nClose anyway?",
                    "Solar Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
            }
            try { UiToSettings(); settings.Save(); } catch { }
            Machine.DeleteRunning();
            if (ipc != null) ipc.Dispose();
        }
    }
}
