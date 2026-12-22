#![windows_subsystem = "windows"]
//! Solar Launcher UI: a classic-Lunar style front end. All real work (Lunar launch API, files,
//! account refresh, game IPC) is done by solar-cli.exe; this process never sees tokens.
mod config;
mod engine;
mod menu;
mod theme;
mod win;

use config::ConfigDoc;
use egui::{Align, Align2, Color32, CornerRadius, FontId, Layout, Margin, Pos2, Rect, RichText, Sense, Stroke, Vec2};
use engine::{Engine, Job, JobKind, Msg};
use serde_json::{Map, Value};
use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::atomic::AtomicBool;
use std::sync::mpsc::{channel, Receiver, Sender};
use std::sync::Arc;
use theme::*;

/// Solar Tweaks Reborn (and its engine) is for Minecraft 1.8 only.
const VERSIONS: &[&str] = &["1.8.9"];

fn is_supported_version(v: &str) -> bool {
    v == "1.8" || v.starts_with("1.8.")
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum SettingsSection {
    Lunar,
    Launcher,
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum Tab {
    Home,
    Solar,
    Mods,
    Customize,
    Settings,
    Logs,
}

#[derive(Clone)]
struct VerifyArchive {
    label: String,
    path: String,
    modules: Vec<(String, String)>,
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum After {
    Launch,
    DryRun,
    Save,
    Verify(bool),
}

struct Snapshot {
    dir: PathBuf,
    step: usize,
    frames: u32,
    waiting: bool,
}

struct App {
    engine: Engine,
    tx: Sender<Msg>,
    rx: Receiver<Msg>,
    tab: Tab,
    status: Option<Value>,
    settings: Map<String, Value>,
    settings_baseline: Map<String, Value>,
    schema: Option<Value>,
    cfg: Option<ConfigDoc>,
    pending_schema_reload: bool,
    jobs: HashMap<JobKind, Job>,
    log: Vec<(Color32, String)>,
    game_log: Vec<String>,
    command: Option<String>,
    show_command: bool,
    ask_update: Option<(String, bool)>,
    device: Option<(String, String)>,
    conflict: Option<After>,
    game_running: bool,
    tail_stop: Option<Arc<AtomicBool>>,
    toast: Option<(String, Color32, f64)>,
    filter: String,
    error: Option<String>,
    snapshot: Option<Snapshot>,
    /// The account's face (uuid, 8x8 texture), from the engine's HEAD message.
    head: Option<(String, egui::TextureHandle)>,
    accounts: Vec<Value>,
    profiles: Vec<Value>,
    branches: Vec<String>,
    game_pid: Option<u32>,
    game_log_path: Option<String>,
    last_crash: Option<String>,
    verifying: bool,
    verify_all: bool,
    verify_output: Vec<String>,
    verify_archives: Vec<VerifyArchive>,
    verify_summary: Vec<String>,
    verify_code: Option<i32>,
    show_verify: bool,
    logo_running: bool,
    logo_image: String,
    logo_wordmark: String,
    logo_keep_stars: bool,
    customize_what: String,
    remove_account: Option<(String, String)>,
    accent_loaded: bool,
    accent_enabled: bool,
    accent_color: [u8; 3],
    accent_saved_enabled: bool,
    accent_saved_color: [u8; 3],
    accent_issue: Option<String>,
    /// The last answer from the GitHub release check (installed, latest, newer, page, asset, notes).
    solar_update: Option<Value>,
    /// Set when the user (not the startup check) asked, so "up to date" gets a toast.
    solar_update_manual: bool,
    solar_update_progress: Option<u32>,
    settings_section: SettingsSection,
    /// The last answer from ui-mods (supported, module, directory, mods).
    mods: Option<Value>,
    /// True once a mods request was started; stops a failed request being retried every frame.
    mods_requested: bool,
}

impl App {
    fn new(cc: &eframe::CreationContext<'_>, extra: Vec<String>, snapshot: Option<PathBuf>) -> Self {
        theme::setup(&cc.egui_ctx);
        let (tx, rx) = channel();
        let mut app = App {
            engine: Engine::new(extra),
            tx,
            rx,
            tab: Tab::Home,
            status: None,
            settings: Map::new(),
            settings_baseline: Map::new(),
            schema: None,
            cfg: None,
            pending_schema_reload: false,
            jobs: HashMap::new(),
            log: Vec::new(),
            game_log: Vec::new(),
            command: None,
            show_command: false,
            ask_update: None,
            device: None,
            conflict: None,
            game_running: false,
            tail_stop: None,
            toast: None,
            filter: String::new(),
            error: None,
            snapshot: snapshot.map(|dir| Snapshot { dir, step: 0, frames: 0, waiting: false }),
            head: None,
            accounts: Vec::new(),
            profiles: Vec::new(),
            branches: Vec::new(),
            game_pid: None,
            game_log_path: None,
            last_crash: None,
            verifying: false,
            verify_all: false,
            verify_output: Vec::new(),
            verify_archives: Vec::new(),
            verify_summary: Vec::new(),
            verify_code: None,
            show_verify: false,
            logo_running: false,
            logo_image: String::new(),
            logo_wordmark: String::new(),
            logo_keep_stars: false,
            customize_what: String::new(),
            remove_account: None,
            accent_loaded: false,
            accent_enabled: true,
            accent_color: [255, 162, 43],
            accent_saved_enabled: true,
            accent_saved_color: [255, 162, 43],
            accent_issue: None,
            solar_update: None,
            solar_update_manual: false,
            solar_update_progress: None,
            settings_section: SettingsSection::Lunar,
            mods: None,
            mods_requested: false,
        };
        if !app.engine.available() {
            app.error = Some(format!(
                "solar-cli.exe was not found next to this program ({}). Run build.cmd in the launcher folder.",
                app.engine.cli.display()
            ));
        } else {
            app.run(JobKind::Status, &cc.egui_ctx);
            app.run(JobKind::Schema, &cc.egui_ctx);
            app.run(JobKind::SolarUpdate, &cc.egui_ctx);
        }
        app
    }

    fn run(&mut self, kind: JobKind, ctx: &egui::Context) {
        if self.jobs.contains_key(&kind) {
            return;
        }
        match self.engine.start(kind, self.tx.clone(), ctx.clone()) {
            Ok(j) => {
                self.jobs.insert(kind, j);
            }
            Err(e) => self.push_log(BAD, e),
        }
    }

    fn busy(&self) -> bool {
        self.verifying
            || self.logo_running
            || self.jobs.keys().any(|k| {
                matches!(
                    k,
                    JobKind::Launch
                        | JobKind::Check
                        | JobKind::DryRun
                        | JobKind::SignIn
                        | JobKind::SwitchAccount
                        | JobKind::RemoveAccount
                        | JobKind::Mods
                        | JobKind::ModImport
                        | JobKind::ModToggle
                )
            })
    }

    fn push_log(&mut self, c: Color32, s: String) {
        self.log.push((c, s));
        if self.log.len() > 4000 {
            self.log.drain(..1000);
        }
    }

    fn toast(&mut self, ctx: &egui::Context, s: &str, c: Color32) {
        self.toast = Some((s.to_string(), c, ctx.input(|i| i.time) + 3.5));
    }

    // ----------------------------------------------------------------- messages from the engine
    fn pump(&mut self, ctx: &egui::Context) {
        while let Ok(m) = self.rx.try_recv() {
            match m {
                Msg::Line(kind, t, p) => self.on_line(ctx, kind, &t, p),
                Msg::Ended(kind, code) => {
                    self.jobs.remove(&kind);
                    if kind == JobKind::Launch {
                        self.game_running = false;
                        self.game_pid = None;
                        self.ask_update = None;
                        if let Some(s) = self.tail_stop.take() {
                            // let the tail thread read the final lines first
                            std::thread::spawn(move || {
                                std::thread::sleep(std::time::Duration::from_secs(2));
                                s.store(true, std::sync::atomic::Ordering::Relaxed);
                            });
                        }
                    }
                    if kind == JobKind::SignIn {
                        self.device = None;
                    }
                    if kind == JobKind::SolarUpdate {
                        self.solar_update_manual = false;
                    }
                    if kind == JobKind::Schema && self.pending_schema_reload {
                        self.pending_schema_reload = false;
                        self.run(JobKind::Schema, ctx);
                    }
                    if kind == JobKind::SolarInstall {
                        self.solar_update_progress = None;
                        if code.unwrap_or(-1) != 0 {
                            self.toast(ctx, "The update download failed. See Logs.", BAD);
                        }
                    }
                    if kind == JobKind::Verify {
                        self.finish_verify(code);
                    }
                    if kind == JobKind::Customize {
                        self.logo_running = false;
                        let ok = code.unwrap_or(-1) == 0;
                        let what = if self.customize_what.is_empty() {
                            "Customize action finished.".to_string()
                        } else {
                            self.customize_what.clone()
                        };
                        if ok {
                            self.toast(ctx, &what, OK);
                        } else {
                            self.toast(ctx, &format!("{what}: failed (exit code {}). See Logs.", code.unwrap_or(-1)), BAD);
                        }
                    }
                    if code.unwrap_or(0) != 0 && !matches!(kind, JobKind::SignIn | JobKind::Verify | JobKind::Customize) {
                        self.push_log(BAD, format!("{kind:?} ended with code {}", code.unwrap_or(-1)));
                    }
                }
                Msg::GameOutput(l) => {
                    self.game_log.push(l);
                    if self.game_log.len() > 20000 {
                        self.game_log.drain(..5000);
                    }
                }
            }
        }
    }

    fn on_line(&mut self, ctx: &egui::Context, kind: JobKind, t: &str, p: String) {
        match t {
            "LOG" | "TEXT" => {
                let low = p.to_lowercase();
                let c = if low.contains("error") || low.contains("failed") { WARN } else { TEXT };
                self.push_log(c, p);
            }
            "ERROR" => {
                self.push_log(BAD, format!("Error: {p}"));
                // the quiet startup update check only logs its errors
                if kind != JobKind::SolarUpdate || self.solar_update_manual {
                    self.toast(ctx, &p, BAD);
                }
            }
            "SOLARUPDATE" => {
                if let Ok(v) = serde_json::from_str::<Value>(&p) {
                    let newer = v.get("newer").and_then(|x| x.as_bool()).unwrap_or(false);
                    let latest = v.get("latest").and_then(|x| x.as_str()).unwrap_or("").to_string();
                    if newer {
                        self.push_log(SOLAR, format!("Solar Tweaks Reborn {latest} is available."));
                    }
                    if self.solar_update_manual {
                        if newer {
                            self.toast(ctx, &format!("Solar Tweaks Reborn {latest} is available."), OK);
                        } else if latest.is_empty() {
                            self.toast(ctx, "No releases found on GitHub.", WARN);
                        } else {
                            self.toast(ctx, "Solar Tweaks Reborn is up to date.", OK);
                        }
                    }
                    self.solar_update = Some(v);
                }
            }
            "PROGRESS" => {
                if kind == JobKind::SolarInstall {
                    self.solar_update_progress = p.trim().parse().ok();
                }
            }
            "STATUS" => {
                if let Ok(v) = serde_json::from_str::<Value>(&p) {
                    if let Some(Value::Object(s)) = v.get("settings") {
                        self.settings = s.clone();
                        self.settings_baseline = s.clone();
                        let c = s.get("launcherAccent").and_then(|v| v.as_str()).and_then(menu::parse_hex);
                        set_accent(ctx, c.map(|c| Color32::from_rgb(c[0], c[1], c[2])).unwrap_or(DEFAULT_ACCENT));
                    }
                    self.accounts = v
                        .get("account")
                        .and_then(|a| a.get("accounts"))
                        .and_then(|a| a.as_array())
                        .cloned()
                        .unwrap_or_default();
                    self.profiles = v.get("profiles").and_then(|x| x.as_array()).cloned().unwrap_or_default();
                    self.branches = v
                        .get("branches")
                        .and_then(|x| x.as_array())
                        .map(|a| a.iter().filter_map(|x| x.as_str().map(String::from)).collect())
                        .unwrap_or_default();
                    let running = v.get("running").filter(|r| r.is_object()).cloned();
                    self.status = Some(v);
                    self.load_config();
                    if !self.accent_loaded && self.accent_issue.is_none() {
                        self.load_menu_accent();
                    }
                    if let Some(r) = running {
                        if !self.game_running && !self.jobs.contains_key(&JobKind::Launch) {
                            self.attach_game(ctx, &r);
                        }
                    }
                }
            }
            "VERIFY" => self.verify_output.push(p),
            "HEAD" => {
                if let Ok(v) = serde_json::from_str::<Value>(&p) {
                    let uuid = v.get("uuid").and_then(|x| x.as_str()).unwrap_or("").to_string();
                    let hex = v.get("rgb").and_then(|x| x.as_str()).unwrap_or("");
                    if hex.len() == 64 * 6 && hex.is_ascii() {
                        let mut rgba = Vec::with_capacity(64 * 4);
                        for i in 0..64 {
                            let c = u32::from_str_radix(&hex[i * 6..i * 6 + 6], 16).unwrap_or(0);
                            rgba.extend_from_slice(&[(c >> 16) as u8, (c >> 8) as u8, c as u8, 255]);
                        }
                        let img = egui::ColorImage::from_rgba_unmultiplied([8, 8], &rgba);
                        let tex = ctx.load_texture(format!("head-{uuid}"), img, egui::TextureOptions::NEAREST);
                        self.head = Some((uuid, tex));
                    }
                }
            }
            "SCHEMA" => {
                if !self.pending_schema_reload {
                    if let Ok(v) = serde_json::from_str::<Value>(&p) {
                        self.schema = Some(v);
                        self.load_config();
                    }
                }
            }
            "MODS" => {
                if let Ok(v) = serde_json::from_str::<Value>(&p) {
                    self.mods = Some(v);
                    self.mods_requested = false;
                }
            }
            "COMMAND" => {
                if let Ok(v) = serde_json::from_str::<Value>(&p) {
                    self.command = v.get("lines").and_then(|l| l.as_str()).map(String::from);
                    self.show_command = true;
                }
            }
            "ASK_UPDATE" => {
                if let Ok(v) = serde_json::from_str::<Value>(&p) {
                    let r = v.get("report").and_then(|x| x.as_str()).unwrap_or("").to_string();
                    let usable = v.get("installedUsable").and_then(|x| x.as_bool()).unwrap_or(false);
                    self.ask_update = Some((r, usable));
                }
            }
            "STARTED" => {
                if let Ok(v) = serde_json::from_str::<Value>(&p) {
                    self.game_running = true;
                    self.last_crash = None;
                    self.game_pid = v.get("pid").and_then(|x| x.as_u64()).map(|x| x as u32);
                    self.game_log.clear();
                    if let Some(f) = v.get("log").and_then(|x| x.as_str()) {
                        self.game_log_path = Some(f.to_string());
                        if let Some(s) = self.tail_stop.take() {
                            s.store(true, std::sync::atomic::Ordering::Relaxed);
                        }
                        let stop = Arc::new(AtomicBool::new(false));
                        engine::tail_file(PathBuf::from(f), self.tx.clone(), ctx.clone(), stop.clone());
                        self.tail_stop = Some(stop);
                    }
                    self.toast(ctx, "Minecraft is starting…", OK);
                }
            }
            "EXITED" => {
                if let Ok(v) = serde_json::from_str::<Value>(&p) {
                    // no "code" = the launcher could not read it; that is not a failure
                    let code = v.get("code").and_then(|x| x.as_i64()).unwrap_or(0);
                    if let Some(c) = v.get("crash").and_then(|x| x.as_str()) {
                        self.last_crash = Some(c.to_string());
                        self.push_log(BAD, format!("Crash report: {c}"));
                    }
                    if code != 0 {
                        self.push_log(BAD, format!("Minecraft exited with code {code}."));
                        self.toast(ctx, &format!("Minecraft exited with code {code} — open Logs."), BAD);
                        self.tab = Tab::Logs;
                    } else {
                        self.push_log(MUTED, "Game closed.".into());
                    }
                } else {
                    self.push_log(MUTED, "Game closed.".into());
                }
            }
            "DEVICE" => {
                if let Ok(v) = serde_json::from_str::<Value>(&p) {
                    let code = v.get("code").and_then(|x| x.as_str()).unwrap_or("").to_string();
                    let uri = v.get("uri").and_then(|x| x.as_str()).unwrap_or("").to_string();
                    self.device = Some((code, uri));
                }
            }
            "DONE" => {
                if kind == JobKind::SignIn {
                    self.device = None;
                    self.toast(ctx, "Signed in.", OK);
                    self.run(JobKind::Status, ctx);
                }
                if kind == JobKind::Check {
                    self.toast(ctx, "Update check finished.", OK);
                }
                if kind == JobKind::SwitchAccount {
                    self.toast(ctx, "Active account switched.", OK);
                    self.run(JobKind::Status, ctx);
                }
                if kind == JobKind::RemoveAccount {
                    self.toast(ctx, "Account removed.", OK);
                    self.run(JobKind::Status, ctx);
                }
                if kind == JobKind::SolarInstall {
                    // the installer replaces this program's files, so get out of its way
                    self.push_log(OK, "The Solar Tweaks Reborn installer is open. Closing the launcher so it can update.".into());
                    ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                }
                if kind == JobKind::ModImport {
                    self.toast(ctx, "Mod imported.", OK);
                }
                if kind == JobKind::ModToggle {
                    self.toast(ctx, "Mod updated.", OK);
                }
            }
            _ => {}
        }
    }

    fn load_config(&mut self) {
        if self.cfg.is_some() || self.status.is_none() || self.schema.is_none() {
            return;
        }
        if let Some(p) = self.engine_config_path() {
            self.cfg = Some(ConfigDoc::load(PathBuf::from(p), self.schema.as_ref()));
        }
    }

    fn is_badlion_launch(&self) -> bool {
        self.setting_str("launchMethod")
            .map(|m| m.eq_ignore_ascii_case("openbadlion"))
            .unwrap_or(false)
    }

    fn engine_config_key(&self) -> &'static str {
        if self.is_badlion_launch() { "badlionConfigPath" } else { "configPath" }
    }

    fn engine_config_path(&self) -> Option<String> {
        self.setting_str(self.engine_config_key())
    }

    fn setting_str(&self, k: &str) -> Option<String> {
        self.settings.get(k).and_then(|v| v.as_str()).map(String::from)
    }

    fn status_str(&self, k: &str) -> Option<String> {
        self.status.as_ref().and_then(|s| s.get(k)).and_then(|v| v.as_str()).map(String::from)
    }

    fn solar_home(&self) -> Option<PathBuf> {
        self.status_str("solarHome").map(PathBuf::from)
    }

    fn overrides_dir(&self) -> Option<PathBuf> {
        if let Some(d) = self.status_str("overridesDir") {
            return Some(PathBuf::from(d));
        }
        self.solar_home().map(|h| h.join("overrides"))
    }

    fn game_dir(&self) -> Option<PathBuf> {
        self.setting_str("gameDirectory").filter(|s| !s.trim().is_empty()).map(PathBuf::from)
    }

    fn open_path(&mut self, ctx: &egui::Context, path: &std::path::Path) {
        if !path.exists() {
            self.toast(ctx, &format!("Not found: {}", path.display()), BAD);
            return;
        }
        if !win::open_path(path) {
            self.push_log(BAD, format!("Could not open {}", path.display()));
            self.toast(ctx, &format!("Could not open {}", path.display()), BAD);
        }
    }

    /// A reopened launcher re-attaches to a game that a helper is still serving.
    fn attach_game(&mut self, ctx: &egui::Context, r: &Value) {
        self.game_running = true;
        self.game_pid = r.get("gamePid").and_then(|x| x.as_u64()).map(|x| x as u32);
        self.game_log_path = r.get("log").and_then(|x| x.as_str()).map(String::from);
        self.last_crash = None;
        self.game_log.clear();
        if let Some(log) = self.game_log_path.clone() {
            if let Some(s) = self.tail_stop.take() {
                s.store(true, std::sync::atomic::Ordering::Relaxed);
            }
            let stop = Arc::new(AtomicBool::new(false));
            engine::tail_file(PathBuf::from(&log), self.tx.clone(), ctx.clone(), stop.clone());
            self.tail_stop = Some(stop);
            self.push_log(MUTED, format!("Attached to the running game (PID {}).", self.game_pid.unwrap_or(0)));
        }
    }

    fn run_account_job(&mut self, kind: JobKind, id: &str, ctx: &egui::Context) {
        if self.jobs.contains_key(&kind) {
            return;
        }
        match self.engine.start_with_args(kind, &[id.to_string()], self.tx.clone(), ctx.clone()) {
            Ok(j) => {
                self.jobs.insert(kind, j);
            }
            Err(e) => self.push_log(BAD, e),
        }
    }

    /// Runs a PowerShell script in the background; its output and exit code arrive as messages.
    fn run_powershell(&mut self, kind: JobKind, script: PathBuf, args: Vec<String>, line_type: &'static str, ctx: &egui::Context) {
        let tx = self.tx.clone();
        let ctx2 = ctx.clone();
        std::thread::spawn(move || {
            let out = std::process::Command::new("powershell.exe")
                .args(["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File"])
                .arg(&script)
                .args(&args)
                .stdin(std::process::Stdio::null())
                .output();
            match out {
                Ok(o) => {
                    for line in String::from_utf8_lossy(&o.stdout).lines() {
                        let _ = tx.send(Msg::Line(kind, line_type.into(), line.to_string()));
                    }
                    for line in String::from_utf8_lossy(&o.stderr).lines() {
                        let _ = tx.send(Msg::Line(kind, line_type.into(), line.to_string()));
                    }
                    let _ = tx.send(Msg::Ended(kind, o.status.code()));
                }
                Err(e) => {
                    let _ = tx.send(Msg::Line(kind, "ERROR".into(), format!("Could not start powershell.exe: {e}")));
                    let _ = tx.send(Msg::Ended(kind, Some(-1)));
                }
            }
            ctx2.request_repaint();
        });
    }

    // ----------------------------------------------------------------- verify tweaks
    fn run_verify(&mut self, ctx: &egui::Context, all: bool) {
        if self.is_badlion_launch() {
            self.toast(ctx, "Verify tweaks is only available for the Lunar engine.", BAD);
            return;
        }
        let Some(script) = self.status_str("verifyScript").map(PathBuf::from) else {
            self.toast(ctx, "verify.ps1 was not found (wait for the status to load).", BAD);
            return;
        };
        if !script.exists() {
            self.toast(ctx, &format!("Not found: {}", script.display()), BAD);
            return;
        }
        self.verify_output.clear();
        self.verify_archives.clear();
        self.verify_summary.clear();
        self.verify_code = None;
        self.verify_all = all;
        self.verifying = true;
        self.show_verify = true;
        let mut args: Vec<String> = Vec::new();
        if let Some(cfg) = self.engine_config_path() {
            if !cfg.trim().is_empty() {
                args.push("-Config".into());
                args.push(cfg);
            }
        }
        if all {
            args.push("-AllCaches".into());
        }
        self.run_powershell(JobKind::Verify, script, args, "VERIFY", ctx);
    }

    fn finish_verify(&mut self, code: Option<i32>) {
        self.verifying = false;
        self.verify_code = code;
        let mut archives: Vec<VerifyArchive> = Vec::new();
        let mut cur: Option<VerifyArchive> = None;
        let mut matched_any: HashMap<String, bool> = HashMap::new();
        let mut disabled: HashMap<String, bool> = HashMap::new();
        for line in &self.verify_output {
            let t = line.trim();
            if let Some(rest) = t.strip_prefix("=== ") {
                if let Some(a) = cur.take() {
                    archives.push(a);
                }
                cur = Some(VerifyArchive { label: archive_label(rest), path: rest.to_string(), modules: Vec::new() });
            } else if let Some(close) = t.strip_prefix('[').and_then(|x| x.find(']').map(|i| i + 1)) {
                let state = t[1..close].to_string();
                let id = t[close + 1..].trim().to_string();
                if id.is_empty() {
                    continue;
                }
                if let Some(a) = cur.as_mut() {
                    a.modules.push((id.clone(), state.clone()));
                }
                if state.starts_with("MATCHED") {
                    matched_any.insert(id, true);
                } else if state == "NO MATCH" {
                    matched_any.entry(id).or_insert(false);
                } else if state == "disabled in config" {
                    disabled.insert(id, true);
                }
            }
        }
        if let Some(a) = cur.take() {
            archives.push(a);
        }
        self.verify_archives = archives;
        let mut missing: Vec<String> = matched_any
            .into_iter()
            .filter(|(id, matched)| !*matched && !disabled.get(id).copied().unwrap_or(false))
            .map(|(id, _)| id)
            .collect();
        missing.sort();
        self.verify_summary = missing;
    }

    // ----------------------------------------------------------------- customize
    fn run_logo_script(&mut self, ctx: &egui::Context, remove: bool) {
        let Some(script) = self.status_str("makeLogoScript").map(PathBuf::from) else {
            self.toast(ctx, "make-logo.ps1 was not found (wait for the status to load).", BAD);
            return;
        };
        if !script.exists() {
            self.toast(ctx, &format!("Not found: {}", script.display()), BAD);
            return;
        }
        let Some(overrides) = self.overrides_dir() else {
            self.toast(ctx, "The overrides folder is unknown.", BAD);
            return;
        };
        let mut args: Vec<String> = Vec::new();
        if remove {
            args.push("-Remove".into());
        } else {
            let image = self.logo_image.trim().to_string();
            if image.is_empty() {
                self.toast(ctx, "Choose a logo image first.", BAD);
                return;
            }
            args.push("-Image".into());
            args.push(image);
            let wordmark = self.logo_wordmark.trim().to_string();
            if !wordmark.is_empty() {
                args.push("-Wordmark".into());
                args.push(wordmark);
            }
        }
        args.push("-Overrides".into());
        args.push(overrides.to_string_lossy().to_string());
        if !remove && self.logo_keep_stars {
            args.push("-KeepStars".into());
        }
        self.logo_running = true;
        self.customize_what = if remove {
            "Logo pack removed.".to_string()
        } else {
            "Logo pack applied. Re-launch the game to see it.".to_string()
        };
        self.run_powershell(JobKind::Customize, script, args, "LOG", ctx);
    }

    fn menu_js_path(&self) -> Option<PathBuf> {
        self.overrides_dir().map(|d| d.join("menu.js"))
    }

    fn load_menu_accent(&mut self) {
        let Some(path) = self.menu_js_path() else {
            self.accent_loaded = false;
            self.accent_issue = Some("overrides/menu.js is unknown (wait for the status to load).".into());
            return;
        };
        let text = match std::fs::read_to_string(&path) {
            Ok(t) => t,
            Err(e) => {
                self.accent_loaded = false;
                self.accent_issue = Some(format!("Could not read {}: {e}", path.display()));
                return;
            }
        };
        match menu::parse_accent(&text) {
            Ok(value) => {
                self.accent_loaded = true;
                self.accent_issue = None;
                match value {
                    Some(c) => {
                        self.accent_enabled = true;
                        self.accent_color = c;
                    }
                    None => self.accent_enabled = false,
                }
                self.accent_saved_enabled = self.accent_enabled;
                self.accent_saved_color = self.accent_color;
            }
            Err(e) => {
                self.accent_loaded = false;
                self.accent_issue = Some(format!("{}: {e}", path.display()));
            }
        }
    }

    fn apply_menu_accent(&mut self, ctx: &egui::Context) {
        let Some(path) = self.menu_js_path() else {
            self.toast(ctx, "overrides/menu.js was not found.", BAD);
            return;
        };
        let text = match std::fs::read_to_string(&path) {
            Ok(t) => t,
            Err(e) => {
                self.toast(ctx, &format!("Could not read {}: {e}", path.display()), BAD);
                return;
            }
        };
        let rgb = if self.accent_enabled { Some(self.accent_color) } else { None };
        let updated = match menu::set_accent(&text, rgb) {
            Ok(t) => t,
            Err(e) => {
                self.toast(ctx, &format!("Could not update menu.js: {e}"), BAD);
                return;
            }
        };
        let _ = std::fs::copy(&path, path.with_extension("js.bak"));
        let tmp = path.with_extension("js.tmp");
        if let Err(e) = std::fs::write(&tmp, &updated) {
            self.toast(ctx, &format!("Could not write menu.js: {e}"), BAD);
            return;
        }
        if let Err(e) = std::fs::rename(&tmp, &path) {
            self.toast(ctx, &format!("Could not replace menu.js: {e}"), BAD);
            return;
        }
        self.accent_loaded = true;
        self.accent_issue = None;
        self.accent_saved_enabled = self.accent_enabled;
        self.accent_saved_color = self.accent_color;
        self.toast(ctx, "Accent saved to menu.js. It shows the next time Lunar's menu loads (or next launch).", OK);
    }

    fn apply_config_preset(&mut self, ctx: &egui::Context, which: &str) {
        let schema = self.schema.clone();
        let result = match self.cfg.as_mut() {
            Some(c) => c.apply_preset(schema.as_ref(), which).map(|_| c.mark_for_save()),
            None => Err("config.json is not loaded yet.".to_string()),
        };
        match result {
            Ok(()) => self.save_then(ctx, After::Save, false),
            Err(e) => self.toast(ctx, &format!("Could not apply the preset: {e}"), BAD),
        }
    }

    fn export_config(&mut self, ctx: &egui::Context) {
        let Some(c) = &self.cfg else {
            self.toast(ctx, "config.json is not loaded yet.", BAD);
            return;
        };
        let Some(path) = win::save_file_dialog("Export Solar Engine config", "config.json", "JSON files|*.json|All files|*.*", "json") else {
            return;
        };
        let text = c.serialize();
        match std::fs::write(&path, text) {
            Ok(()) => self.toast(ctx, &format!("Config exported to {}", path.display()), OK),
            Err(e) => self.toast(ctx, &format!("Could not export: {e}"), BAD),
        }
    }

    fn import_config(&mut self, ctx: &egui::Context) {
        let Some(path) = win::open_file_dialog("Import Solar Engine config", "JSON files|*.json|All files|*.*") else {
            return;
        };
        let text = match std::fs::read_to_string(&path) {
            Ok(t) => t,
            Err(e) => {
                self.toast(ctx, &format!("Could not read {}: {e}", path.display()), BAD);
                return;
            }
        };
        let schema = self.schema.clone();
        let result = match self.cfg.as_mut() {
            Some(c) => c.import(&text, schema.as_ref()).map(|_| c.mark_for_save()),
            None => Err("config.json is not loaded yet.".to_string()),
        };
        match result {
            Ok(()) => self.save_then(ctx, After::Save, false),
            Err(e) => self.toast(ctx, &format!("Could not import {}: {e}", path.display()), BAD),
        }
    }

    fn choose_version(&mut self, version: &str) {
        self.settings.insert("version".into(), Value::String(version.to_string()));
        if let Some(p) = self.profiles.iter().find(|p| p.get("version").and_then(|x| x.as_str()) == Some(version)) {
            if let Some(m) = p.get("module").and_then(|x| x.as_str()) {
                self.settings.insert("module".into(), Value::String(m.to_string()));
            }
            if let Some(id) = p.get("profileId").and_then(|x| x.as_str()) {
                self.settings.insert("profileId".into(), Value::String(id.to_string()));
            }
        }
    }

    /// The latest release's version when it is newer than the installed one.
    fn newer_release(&self) -> Option<String> {
        let v = self.solar_update.as_ref()?;
        if !v.get("newer").and_then(|x| x.as_bool()).unwrap_or(false) {
            return None;
        }
        v.get("latest").and_then(|x| x.as_str()).map(|s| s.to_string())
    }

    /// "Update" (download and run the installer), or the download progress, or the release page.
    fn update_button(&mut self, ui: &mut egui::Ui) {
        if let Some(pc) = self.solar_update_progress {
            ui.label(RichText::new(format!("Downloading… {pc}%")).color(MUTED));
            return;
        }
        if self.jobs.contains_key(&JobKind::SolarInstall) {
            ui.label(RichText::new("Downloading…").color(MUTED));
            return;
        }
        let asset = self.solar_update.as_ref().and_then(|v| v.get("asset")).and_then(|x| x.as_str()).map(|s| s.to_string());
        match asset {
            Some(url) => {
                let ok = !self.game_running;
                let b = ui.add_enabled(ok, primary_button("Update"));
                let b = if ok { b.on_hover_text("Download the installer and update; the launcher closes while it runs") } else { b.on_disabled_hover_text("Close the game first") };
                if b.clicked() {
                    let ctx = ui.ctx().clone();
                    match self.engine.start_with_args(JobKind::SolarInstall, &[url], self.tx.clone(), ctx) {
                        Ok(j) => {
                            self.jobs.insert(JobKind::SolarInstall, j);
                        }
                        Err(e) => self.push_log(BAD, e),
                    }
                }
            }
            None => {
                if let Some(page) = self.solar_update.as_ref().and_then(|v| v.get("page")).and_then(|x| x.as_str()).map(|s| s.to_string()) {
                    if ui.add(primary_button("Open release")).clicked() {
                        ui.ctx().open_url(egui::OpenUrl::new_tab(page));
                    }
                }
            }
        }
    }

    fn version_choices(&self) -> Vec<String> {
        let mut out: Vec<String> = Vec::new();
        for p in &self.profiles {
            if let Some(v) = p.get("version").and_then(|x| x.as_str()) {
                if is_supported_version(v) && !out.iter().any(|x| x == v) {
                    out.push(v.to_string());
                }
            }
        }
        if out.is_empty() {
            out.extend(VERSIONS.iter().map(|s| s.to_string()));
        }
        out
    }

    // ----------------------------------------------------------------- saving
    fn save_settings(&mut self) -> Result<(), String> {
        if self.settings == self.settings_baseline {
            return Ok(());
        }
        let path = self
            .status
            .as_ref()
            .and_then(|s| s.get("settingsFile"))
            .and_then(|v| v.as_str())
            .map(PathBuf::from)
            .ok_or("settings file unknown")?;
        let mut on_disk: Map<String, Value> = std::fs::read_to_string(&path)
            .ok()
            .and_then(|t| serde_json::from_str(t.trim_start_matches('\u{feff}')).ok())
            .unwrap_or_default();
        for (k, v) in &self.settings {
            if self.settings_baseline.get(k) != Some(v) {
                on_disk.insert(k.clone(), v.clone());
            }
        }
        let text = serde_json::to_string_pretty(&Value::Object(on_disk)).map_err(|e| e.to_string())? + "\n";
        let tmp = path.with_extension("json.tmp");
        std::fs::write(&tmp, text).map_err(|e| e.to_string())?;
        std::fs::rename(&tmp, &path).map_err(|e| e.to_string())?;
        self.settings_baseline = self.settings.clone();
        Ok(())
    }

    /// Saves the current engine config, then reloads the schema/config for the newly selected engine.
    fn switch_engine(&mut self, ctx: &egui::Context) {
        let mut conflict = false;
        let mut error: Option<String> = None;
        if let Some(c) = &mut self.cfg {
            if c.dirty() {
                if c.changed_on_disk() {
                    conflict = true;
                } else if let Err(e) = c.write() {
                    error = Some(e);
                }
            }
        }
        if conflict {
            self.conflict = Some(After::Save);
            self.toast(ctx, "Save or resolve the engine config before switching engines.", BAD);
            return;
        }
        if let Some(e) = error {
            self.toast(ctx, &format!("Could not save the engine config: {e}"), BAD);
            return;
        }
        if let Err(e) = self.save_settings() {
            self.toast(ctx, &format!("Could not save options: {e}"), BAD);
            return;
        }
        self.cfg = None;
        self.schema = None;
        if self.jobs.contains_key(&JobKind::Schema) {
            self.pending_schema_reload = true;
        } else {
            self.pending_schema_reload = false;
            self.run(JobKind::Schema, ctx);
        }
        self.toast(ctx, "Switched the engine configuration.", OK);
    }

    /// Saves options and (if edited) config.json, then performs `after`. Asks when config.json was changed elsewhere.
    fn save_then(&mut self, ctx: &egui::Context, after: After, force: bool) {
        if let Err(e) = self.save_settings() {
            self.toast(ctx, &format!("Could not save options: {e}"), BAD);
            return;
        }
        let mut saved_cfg = false;
        if let Some(c) = &mut self.cfg {
            if c.dirty() {
                if c.changed_on_disk() && !force {
                    self.conflict = Some(after);
                    return;
                }
                if let Err(e) = c.write() {
                    let msg = format!("Could not save config.json: {e}");
                    self.toast(ctx, &msg, BAD);
                    return;
                }
                saved_cfg = true;
            }
        }
        if saved_cfg {
            self.push_log(MUTED, "Saved Solar Engine config.json".into());
        }
        match after {
            After::Launch => {
                self.log.clear();
                self.tab = Tab::Home;
                self.run(JobKind::Launch, ctx);
            }
            After::DryRun => {
                self.command = None;
                self.show_command = true;
                self.run(JobKind::DryRun, ctx);
            }
            After::Save => self.toast(ctx, "Saved.", OK),
            After::Verify(all) => self.run_verify(ctx, all),
        }
    }

    fn reload_config(&mut self) {
        if let Some(c) = &self.cfg {
            let p = c.path.clone();
            self.cfg = Some(ConfigDoc::load(p, self.schema.as_ref()));
        }
    }

    // ----------------------------------------------------------------- top bar
    fn top_bar(&mut self, ctx: &egui::Context) {
        egui::TopBottomPanel::top("top")
            .exact_height(56.0)
            .show_separator_line(false)
            .frame(egui::Frame::new().fill(TOPBAR).inner_margin(Margin { left: 18, right: 18, top: 0, bottom: 0 }))
            .show(ctx, |ui| {
                ui.horizontal_centered(|ui| {
                    logo(ui);
                    ui.add_space(18.0);
                    for (t, name) in [
                        (Tab::Home, "HOME"),
                        (Tab::Solar, "SOLAR ENGINE"),
                        (Tab::Mods, "MODS"),
                        (Tab::Customize, "CUSTOMIZE"),
                        (Tab::Settings, "SETTINGS"),
                        (Tab::Logs, "LOGS"),
                    ] {
                        if nav_tab(ui, name, self.tab == t).clicked() {
                            self.tab = t;
                            if t == Tab::Mods {
                                self.mods = None;
                                self.mods_requested = true;
                                self.run(JobKind::Mods, ui.ctx());
                            }
                        }
                    }
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| self.account_pill(ui));
                });
            });
    }

    fn account_pill(&mut self, ui: &mut egui::Ui) {
        let acc = self.status.as_ref().and_then(|s| s.get("account")).cloned().unwrap_or(Value::Null);
        let name = acc.get("name").and_then(|v| v.as_str()).map(String::from);
        let state = acc.get("state").and_then(|v| v.as_str()).unwrap_or("").to_string();
        let (dot, tip) = match (&name, state.as_str()) {
            (None, _) => (BAD, acc.get("error").and_then(|v| v.as_str()).unwrap_or("Loading…").to_string()),
            (_, "ok") => (OK, format!("Session valid until {}. Click for options.", acc.get("expires").and_then(|v| v.as_str()).unwrap_or("?"))),
            (_, "refresh") | (_, "expired") => (WARN, "The session will be refreshed at launch, the same way the official launcher does it.".into()),
            (_, "relogin") => (BAD, "This account needs a new sign-in.".into()),
            _ => (MUTED, String::new()),
        };
        let resp = ui
            .allocate_ui_with_layout(Vec2::new(200.0, 40.0), Layout::left_to_right(Align::Center), |ui| {
                egui::Frame::new()
            .fill(CARD)
            .stroke(Stroke::new(1.0_f32, BORDER))
            .corner_radius(CornerRadius::same(18))
            .inner_margin(Margin { left: 6, right: 12, top: 4, bottom: 4 })
            .show(ui, |ui| {
                ui.horizontal(|ui| {
                    let uuid = acc.get("uuid").and_then(|v| v.as_str()).unwrap_or("");
                    let face = self.head.as_ref().filter(|(u, _)| u == uuid).map(|(_, t)| t.id());
                    avatar(ui, name.as_deref().unwrap_or("?"), uuid, face);
                    ui.vertical(|ui| {
                        ui.spacing_mut().item_spacing.y = 0.0;
                        ui.label(RichText::new(name.as_deref().unwrap_or("No account")).font(bold(13.5)));
                        ui.horizontal(|ui| {
                            status_dot(ui, dot);
                            let label = match state.as_str() {
                                "ok" => "Signed in",
                                "refresh" | "expired" => "Refresh at launch",
                                "relogin" => "Sign in again",
                                _ if name.is_none() => "Not signed in",
                                _ => "Unknown",
                            };
                            ui.label(RichText::new(label).size(11.5).color(MUTED));
                        });
                    });
                });
            })
            .response
            })
            .inner
            .interact(Sense::click())
            .on_hover_cursor(egui::CursorIcon::PointingHand)
            .on_hover_text(tip);
        let accounts = self.accounts.clone();
        egui::Popup::menu(&resp).width(300.0).show(|ui| {
            let mut switch: Option<String> = None;
            let mut remove: Option<(String, String)> = None;
            if accounts.is_empty() {
                ui.label(RichText::new("No accounts in accounts.json.").size(12.0).color(MUTED));
            } else {
                ui.label(RichText::new("Accounts (click to make active)").size(11.5).color(MUTED));
                for a in &accounts {
                    let aname = a.get("name").and_then(|v| v.as_str()).unwrap_or("?");
                    let uuid = a.get("uuid").and_then(|v| v.as_str()).unwrap_or("").to_string();
                    let active = a.get("active").and_then(|v| v.as_bool()).unwrap_or(false);
                    let astate = a.get("state").and_then(|v| v.as_str()).unwrap_or("");
                    ui.horizontal(|ui| {
                        let label = format!("{} {}", if active { "●" } else { "○" }, aname);
                        if ui
                            .add_enabled(!active, egui::Button::new(label).frame(false))
                            .on_hover_text(format!("{} — click to make active", astate))
                            .clicked()
                            && !uuid.is_empty()
                        {
                            switch = Some(uuid.clone());
                        }
                        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                            if ui
                                .add(egui::Button::new(RichText::new("Remove").size(11.0).color(MUTED)).frame(false))
                                .on_hover_text("Remove this account (asks first)")
                                .clicked()
                            {
                                remove = Some((uuid.clone(), aname.to_string()));
                            }
                        });
                    });
                }
            }
            if let Some(id) = switch {
                self.run_account_job(JobKind::SwitchAccount, &id, ui.ctx());
            }
            if let Some(r) = remove {
                self.remove_account = Some(r);
            }
            ui.separator();
            if ui.button("Reload account").clicked() {
                self.run(JobKind::Status, ui.ctx());
            }
            if ui.button("Sign in with Microsoft (add or sign in again)…").clicked() {
                self.run(JobKind::SignIn, ui.ctx());
            }
        });
    }

    // ----------------------------------------------------------------- home
    fn home(&mut self, ui: &mut egui::Ui) {
        let ctx = ui.ctx().clone();
        let full = ui.max_rect();
        let hero_h = (full.height() * 0.64).max(330.0);
        let hero = Rect::from_min_size(full.min, Vec2::new(full.width(), hero_h));
        paint_hero(ui, hero, ctx.input(|i| i.time));
        let solar_on = self.settings.get("solarEnabled").and_then(|v| v.as_bool()).unwrap_or(true);

        let p = ui.painter();
        p.text(hero.center() - Vec2::new(0.0, 122.0), Align2::CENTER_CENTER, "SOLAR TWEAKS", bold(46.0), Color32::WHITE);
        p.text(
            hero.center() - Vec2::new(0.0, 84.0),
            Align2::CENTER_CENTER,
            if solar_on { "REBORN  ·  Solar Engine on" } else { "REBORN  ·  Solar Engine off" },
            FontId::proportional(16.0),
            if solar_on { SOLAR } else { MUTED },
        );

        // version picker: Lunar's real recent profiles, falling back to the built-in list
        let ver_rect = Rect::from_center_size(hero.center() - Vec2::new(0.0, 42.0), Vec2::new(210.0, 30.0));
        let versions = self.version_choices();
        let mut picked: Option<String> = None;
        ui.scope_builder(egui::UiBuilder::new().max_rect(ver_rect), |ui| {
            ui.with_layout(Layout::top_down(Align::Center), |ui| {
                let mut v = self.setting_str("version").filter(|v| is_supported_version(v)).unwrap_or_else(|| "1.8.9".into());
                let before = self.setting_str("version").unwrap_or_default();
                egui::ComboBox::from_id_salt("version")
                    .selected_text(RichText::new(format!("Minecraft {v}")).font(bold(13.0)))
                    .width(200.0)
                    .show_ui(ui, |ui| {
                        for x in &versions {
                            ui.selectable_value(&mut v, x.clone(), x);
                        }
                    });
                if v != before {
                    picked = Some(v);
                }
            });
        });
        if let Some(v) = picked {
            self.choose_version(&v);
        }

        // new Solar Tweaks Reborn release on GitHub
        if let Some(latest) = self.newer_release() {
            let r = Rect::from_center_size(hero.center_top() + Vec2::new(0.0, 30.0), Vec2::new(460.0, 32.0));
            ui.scope_builder(egui::UiBuilder::new().max_rect(r), |ui| {
                egui::Frame::new()
                    .fill(Color32::from_rgba_unmultiplied(0, 0, 0, 150))
                    .stroke(egui::Stroke::new(1.0_f32, accent()))
                    .corner_radius(CornerRadius::same(16))
                    .inner_margin(egui::Margin::symmetric(12, 4))
                    .show(ui, |ui| {
                        ui.horizontal(|ui| {
                            ui.label(RichText::new(format!("Solar Tweaks Reborn {latest} is out")).color(Color32::WHITE).strong());
                            self.update_button(ui);
                        });
                    });
            });
        }

        // the big button
        let launch_rect = Rect::from_center_size(hero.center() + Vec2::new(0.0, 12.0), Vec2::new(340.0, 64.0));
        let launching = self.jobs.contains_key(&JobKind::Launch);
        let (label, enabled) = if self.game_running {
            ("PLAYING", false)
        } else if launching {
            ("LAUNCHING…", false)
        } else {
            ("LAUNCH GAME", self.status.is_some() && !self.busy())
        };
        let resp = ui.interact(launch_rect, egui::Id::new("launch"), if enabled { Sense::click() } else { Sense::hover() });
        let hover = ctx.animate_bool_responsive(egui::Id::new("launch_hover"), resp.hovered() && enabled);
        let fill = if enabled {
            lerp_color(accent(), accent_hi(), hover)
        } else if self.game_running {
            Color32::from_rgb(30, 120, 76)
        } else {
            Color32::from_rgb(45, 60, 90)
        };
        let p = ui.painter();
        p.rect_filled(launch_rect.translate(Vec2::new(0.0, 4.0)), CornerRadius::same(10), Color32::from_black_alpha(90));
        p.rect_filled(launch_rect.expand(hover * 2.0), CornerRadius::same(10), fill);
        p.text(launch_rect.center(), Align2::CENTER_CENTER, label, bold(22.0), Color32::WHITE);
        if enabled {
            resp.clone().on_hover_cursor(egui::CursorIcon::PointingHand);
        }
        if resp.clicked() {
            self.save_then(&ctx, After::Launch, false);
        }

        // progress line under the button
        if launching || self.game_running {
            if let Some((c, s)) = self.log.last() {
                ui.painter().text(launch_rect.center_bottom() + Vec2::new(0.0, 24.0), Align2::CENTER_CENTER, s, FontId::proportional(13.0), *c);
            }
        }
        let link_rect = Rect::from_center_size(launch_rect.center_bottom() + Vec2::new(0.0, 54.0), Vec2::new(380.0, 24.0));
        ui.scope_builder(egui::UiBuilder::new().max_rect(link_rect), |ui| {
            ui.with_layout(Layout::left_to_right(Align::Center), |ui| {
                ui.add_space(20.0);
                ui.add_enabled_ui(!self.busy() && self.status.is_some(), |ui| {
                    if ui.add(egui::Button::new(RichText::new("Show command (dry run)").size(12.5).color(MUTED)).frame(false)).clicked() {
                        self.save_then(&ctx, After::DryRun, false);
                    }
                    ui.label(RichText::new("·").color(MUTED));
                    if ui.add(egui::Button::new(RichText::new("Check for game updates").size(12.5).color(MUTED)).frame(false)).clicked() {
                        self.run(JobKind::Check, &ctx);
                        self.tab = Tab::Logs;
                    }
                });
            });
        });

        // info cards
        let cards = Rect::from_min_max(Pos2::new(full.left() + 24.0, hero.bottom() + 16.0), Pos2::new(full.right() - 24.0, full.bottom() - 16.0));
        let enabled_mods = self
            .cfg
            .as_ref()
            .and_then(|c| c.root.get("modules"))
            .and_then(|m| m.as_object())
            .map(|m| (m.values().filter(|v| v.get("isEnabled").and_then(|b| b.as_bool()).unwrap_or(false)).count(), m.len()))
            .unwrap_or((0, 0));
        let s = &self.settings;
        ui.scope_builder(egui::UiBuilder::new().max_rect(cards), |ui| {
            ui.columns(3, |cols| {
                let gs = |k: &str| s.get(k).map(|v| v.as_str().map(String::from).unwrap_or_else(|| v.to_string())).unwrap_or_default();
                let open_lunar = gs("launchMethod").eq_ignore_ascii_case("openlunar");
                let badlion = gs("launchMethod").eq_ignore_ascii_case("openbadlion");
                info_card(
                    &mut cols[0],
                    "Profile",
                    &gs("profileName"),
                    &if open_lunar { "OpenLunar · direct".to_string() }
                     else if badlion { "Badlion · OpenBadlion".to_string() }
                     else { format!("{} · {} branch", gs("module"), gs("branch")) },
                );
                info_card(
                    &mut cols[1],
                    "Performance",
                    &format!("{:.1} GB memory", s.get("memoryMb").and_then(|v| v.as_f64()).unwrap_or(3072.0) / 1024.0),
                    &format!("{} × {}{}", gs("width"), gs("height"), if s.get("fullscreen").and_then(|v| v.as_bool()) == Some(true) { " · fullscreen" } else { " window" }),
                );
                info_card(
                    &mut cols[2],
                    "Solar Engine",
                    if solar_on { "Enabled" } else { "Disabled" },
                    &if badlion {
                        if solar_on { "Badlion engine attached".to_string() } else { "Badlion engine off".to_string() }
                    } else if solar_on {
                        format!("{} of {} modules on", enabled_mods.0, enabled_mods.1)
                    } else {
                        "Solar Engine off".into()
                    },
                );
            });
        });
    }

    // ----------------------------------------------------------------- solar config
    fn solar(&mut self, ui: &mut egui::Ui) {
        let ctx = ui.ctx().clone();
        let badlion = self.is_badlion_launch();
        ui.add_space(16.0);
        ui.horizontal(|ui| {
            ui.add_space(24.0);
            ui.label(RichText::new("Solar Engine").font(bold(24.0)));
            ui.label(RichText::new(if badlion { "Badlion engine" } else { "Lunar engine" }).size(12.5).color(MUTED));
            ui.add_space(8.0);
            let on = self.settings.get("solarEnabled").and_then(|v| v.as_bool()).unwrap_or(true);
            let mut b = on;
            toggle(ui, &mut b).on_hover_text("Load the Solar Engine agent when launching");
            ui.label(RichText::new(if b { "loaded at launch" } else { "not loaded" }).color(MUTED));
            if b != on {
                self.settings.insert("solarEnabled".into(), Value::Bool(b));
            }
            let mut verify_choice: Option<bool> = None;
            ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                ui.add_space(24.0);
                let dirty = self.cfg.as_ref().map(|c| c.dirty()).unwrap_or(false) || self.settings != self.settings_baseline;
                if ui.add_enabled(dirty, primary_button("Save")).clicked() {
                    self.save_then(&ctx, After::Save, false);
                }
                if ui.add(ghost_button("Reload from disk")).clicked() {
                    self.reload_config();
                }
                if !badlion {
                    ui.add_enabled_ui(!self.verifying, |ui| {
                        ui.menu_button(RichText::new("Verify tweaks").size(13.5), |ui| {
                            if ui.button("This install (lunar.jar + latest bake)").clicked() {
                                verify_choice = Some(false);
                                ui.close();
                            }
                            if ui.button("This install + every bake cache").clicked() {
                                verify_choice = Some(true);
                                ui.close();
                            }
                        });
                    });
                }
                ui.add(egui::TextEdit::singleline(&mut self.filter).hint_text("Search modules…").desired_width(200.0));
                if dirty {
                    ui.label(RichText::new("unsaved changes").color(WARN));
                }
            });
            if let Some(all) = verify_choice {
                // verify.ps1 reads config.json from disk, so save pending edits first.
                self.save_then(&ctx, After::Verify(all), false);
            }
        });
        if let Some(c) = &self.cfg {
            ui.horizontal(|ui| {
                ui.add_space(24.0);
                let mut t = format!("{}", c.path.display());
                if c.added > 0 {
                    t += &format!("   ·   {} new key(s) from Configuration.kt are shown and will be added on save", c.added);
                }
                ui.label(RichText::new(t).size(12.0).color(MUTED));
            });
        }
        ui.add_space(8.0);
        let filter = self.filter.trim().to_lowercase();
        let schema = self.schema.clone();
        egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
            egui::Frame::new().inner_margin(Margin { left: 24, right: 24, top: 0, bottom: 24 }).show(ui, |ui| {
                let Some(c) = &mut self.cfg else {
                    ui.spinner();
                    return;
                };
                if filter.is_empty() {
                    c.ui(ui, schema.as_ref());
                    return;
                }
                // Temporarily take non-matching modules out, draw, then restore the original order.
                let Some(Value::Object(m)) = c.root.get_mut("modules") else {
                    c.ui(ui, schema.as_ref());
                    return;
                };
                let order: Vec<String> = m.keys().cloned().collect();
                let mut hidden = Map::new();
                for k in &order {
                    let desc = schema
                        .as_ref()
                        .and_then(|s| config::child(s, "modules"))
                        .and_then(|s| config::child(s, k))
                        .and_then(|n| n.get("description"))
                        .and_then(|d| d.as_str())
                        .unwrap_or("")
                        .to_lowercase();
                    if !k.to_lowercase().contains(&filter) && !pretty(k).to_lowercase().contains(&filter) && !desc.contains(&filter) {
                        if let Some(v) = m.remove(k) {
                            hidden.insert(k.clone(), v);
                        }
                    }
                }
                c.ui(ui, schema.as_ref());
                if let Some(Value::Object(m)) = c.root.get_mut("modules") {
                    let mut rebuilt = Map::new();
                    for k in order {
                        if let Some(v) = hidden.remove(&k).or_else(|| m.remove(&k)) {
                            rebuilt.insert(k, v);
                        }
                    }
                    *m = rebuilt;
                }
            });
        });
    }

    // ----------------------------------------------------------------- launcher settings
    fn settings_page(&mut self, ui: &mut egui::Ui) {
        let ctx = ui.ctx().clone();
        let jres: Vec<String> = self
            .status
            .as_ref()
            .and_then(|s| s.get("jres"))
            .and_then(|j| j.as_array())
            .map(|a| a.iter().filter_map(|x| x.as_str().map(String::from)).collect())
            .unwrap_or_default();
        let total_ram = self.status.as_ref().and_then(|s| s.get("totalRamMb")).and_then(|v| v.as_u64()).unwrap_or(16384);
        let mut profiles: Vec<(String, String, String)> = Vec::new();
        for p in &self.profiles {
            let v = p.get("version").and_then(|x| x.as_str()).unwrap_or("");
            let m = p.get("module").and_then(|x| x.as_str()).unwrap_or("");
            let id = p.get("profileId").and_then(|x| x.as_str()).unwrap_or("");
            if v.is_empty() || id.is_empty() || !is_supported_version(v) {
                continue;
            }
            if !profiles.iter().any(|(a, b, c)| a == v && b == m && c == id) {
                profiles.push((v.to_string(), m.to_string(), id.to_string()));
            }
        }
        let branches = self.branches.clone();
        let dirty = self.settings != self.settings_baseline;
        let mut save = false;
        let mut engine_changed = false;
        egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
            egui::Frame::new().inner_margin(Margin::same(24)).show(ui, |ui| {
                ui.horizontal(|ui| {
                    ui.label(RichText::new("Settings").font(bold(24.0)));
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if ui.add_enabled(dirty, primary_button("Save")).clicked() {
                            save = true;
                        }
                        if dirty {
                            ui.label(RichText::new("unsaved changes").color(WARN));
                        }
                    });
                });
                ui.add_space(4.0);
                ui.horizontal(|ui| {
                    for (sec, label) in [(SettingsSection::Lunar, "Lunar"), (SettingsSection::Launcher, "Launcher")] {
                        if nav_tab(ui, label, self.settings_section == sec).clicked() {
                            self.settings_section = sec;
                        }
                    }
                });
                ui.add_space(10.0);
                if self.settings_section == SettingsSection::Launcher {
                    self.launcher_settings(ui);
                    return;
                }
                let s = &mut self.settings;
                card(ui, "Client", |ui| {
                    let method = s.get("launchMethod").and_then(|v| v.as_str()).unwrap_or("lunar").to_string();
                    let is_open = method.eq_ignore_ascii_case("openlunar");
                    let is_badlion = method.eq_ignore_ascii_case("openbadlion");
                    ui.horizontal(|ui| {
                        if ui.selectable_label(!is_open && !is_badlion, RichText::new("  Normal Lunar  ").font(bold(15.0))).clicked() {
                            s.insert("launchMethod".into(), Value::String("lunar".into()));
                            engine_changed = true;
                        }
                        if ui.selectable_label(is_open, RichText::new("  OpenLunar  ").font(bold(15.0))).clicked() {
                            s.insert("launchMethod".into(), Value::String("openlunar".into()));
                            engine_changed = true;
                        }
                        if ui.selectable_label(is_badlion, RichText::new("  Badlion  ").font(bold(15.0))).clicked() {
                            s.insert("launchMethod".into(), Value::String("openbadlion".into()));
                            engine_changed = true;
                        }
                    });
                    ui.add_space(4.0);
                    if is_open {
                        ui.label(
                            RichText::new(
                                "Launches an OpenLunar instance directly (no Prism), with the Solar Engine attached. \
                                 Memory, window size, fullscreen and the join-server option below still apply. \
                                 (Profile, branch and JRE do not.)",
                            )
                            .size(12.0)
                            .color(MUTED),
                        );
                        ui.add_space(4.0);
                        bool_row(ui, s, "openLunarAutoDownload", "Download OpenLunar automatically (no Prism needed)");
                        ui.label(
                            RichText::new(
                                "On first launch the launcher fetches OpenLunar from its Codeberg releases (checksum-verified) \
                                 and installs its runtime. Lunar itself and the Java runtime download on first run.",
                            )
                            .size(12.0)
                            .color(MUTED),
                        );
                        ui.add_space(4.0);
                        text_row(ui, s, "openLunarInstanceDir", "OpenLunar instance folder", "blank = download / auto-detect");
                    } else if is_badlion {
                        ui.label(
                            RichText::new(
                                "Launches Badlion through OpenBadlion's runtime, with the Badlion Solar Engine attached. \
                                 Memory and window size still apply; the join-server and fullscreen options are not used by \
                                 Badlion's native launcher. (Profile, branch and JRE do not apply.)",
                            )
                            .size(12.0)
                            .color(MUTED),
                        );
                        ui.add_space(4.0);
                        bool_row(ui, s, "badlionAutoDownload", "Download OpenBadlion automatically (no Prism needed)");
                        ui.label(
                            RichText::new(
                                "On first launch the launcher fetches OpenBadlion from its Codeberg releases (checksum-verified) \
                                 and sets up its runtime. Badlion's own backend and client files download on first run.",
                            )
                            .size(12.0)
                            .color(MUTED),
                        );
                        ui.add_space(4.0);
                        text_row(ui, s, "badlionVariant", "OpenBadlion variant", "badlion-1.8-badlion");
                        text_row(ui, s, "badlionInstanceDir", "OpenBadlion instance folder", "blank = download / auto-detect");
                        ui.add_space(4.0);
                        path_row(ui, s, "badlionAgentJar", "Badlion engine jar", "solar-engine-badlion.jar", "JAR files|*.jar|All files|*.*");
                        path_row(ui, s, "badlionConfigPath", "Badlion engine config.json", "config-badlion.json", "JSON files|*.json|All files|*.*");
                        ui.label(
                            RichText::new(
                                "The Solar Engine page edits the active engine config (Badlion when this mode is selected). \
                                 The launcher attaches the Badlion engine through OpenBadlion's openclient.properties setting.",
                            )
                            .size(12.0)
                            .color(MUTED),
                        );
                    } else {
                        ui.label(
                            RichText::new("The normal launch: Solar Tweaks Reborn launches Lunar directly from your installed Lunar files.")
                                .size(12.0)
                                .color(MUTED),
                        );
                    }
                });
                ui.add_space(8.0);
                ui.columns(2, |cols| {
                    card(&mut cols[0], "Game", |ui| {
                        if profiles.is_empty() {
                            ui.label("Minecraft version");
                            ui.label(RichText::new("1.8.9 (Solar Tweaks Reborn is for 1.8 only)").color(MUTED));
                            if !s.get("version").and_then(|v| v.as_str()).map(is_supported_version).unwrap_or(false) {
                                s.insert("version".into(), Value::String("1.8.9".into()));
                            }
                            text_row(ui, s, "module", "Game module", "lunar / forge / fabric");
                        } else {
                            ui.label("Lunar profile (recent)");
                            let cv = s.get("version").and_then(|v| v.as_str()).unwrap_or("").to_string();
                            let cm = s.get("module").and_then(|v| v.as_str()).unwrap_or("").to_string();
                            let cid = s.get("profileId").and_then(|v| v.as_str()).unwrap_or("").to_string();
                            let current = profiles
                                .iter()
                                .find(|(v, m, id)| v == &cv && m == &cm && id == &cid)
                                .map(|(v, m, _)| format!("{v} · {m}"))
                                .unwrap_or_else(|| format!("{cv} · {cm} (current)"));
                            egui::ComboBox::from_id_salt("lunar-profile")
                                .width(ui.available_width())
                                .selected_text(current)
                                .show_ui(ui, |ui| {
                                    for (v, m, id) in &profiles {
                                        let selected = v == &cv && m == &cm && id == &cid;
                                        if ui
                                            .selectable_label(selected, format!("{v} · {m}"))
                                            .on_hover_text(format!("Profile id {id}"))
                                            .clicked()
                                        {
                                            s.insert("version".into(), Value::String(v.clone()));
                                            s.insert("module".into(), Value::String(m.clone()));
                                            s.insert("profileId".into(), Value::String(id.clone()));
                                        }
                                    }
                                });
                            ui.label(RichText::new(format!("Profile id: {cid}")).size(12.0).color(MUTED));
                        }
                        ui.label("Branch");
                        let cb = s.get("branch").and_then(|v| v.as_str()).unwrap_or("master").to_string();
                        let mut branch_choices = branches.clone();
                        if !branch_choices.iter().any(|b| b == &cb) {
                            branch_choices.insert(0, cb.clone());
                        }
                        egui::ComboBox::from_id_salt("branch")
                            .width(ui.available_width())
                            .selected_text(cb.clone())
                            .show_ui(ui, |ui| {
                                for b in &branch_choices {
                                    if ui.selectable_label(*b == cb, b).clicked() {
                                        s.insert("branch".into(), Value::String(b.clone()));
                                    }
                                }
                            });
                        text_row(ui, s, "profileName", "Profile name", "");
                        text_row(ui, s, "profileFolder", "Profile folder", "folder under .lunarclient\\profiles\\lunar");
                        text_row(ui, s, "gameDirectory", "Game directory", ".minecraft");
                        text_row(ui, s, "server", "Join a server on start", "optional, host[:port]");
                    });
                    card(&mut cols[1], "Performance", |ui| {
                        ui.label("Memory");
                        let mut mem = s.get("memoryMb").and_then(|v| v.as_u64()).unwrap_or(3072) as u32;
                        let max = (total_ram as u32).max(4096);
                        ui.spacing_mut().slider_width = (ui.available_width() - 110.0).max(120.0);
                        if ui
                            .add(egui::Slider::new(&mut mem, 1024..=max).step_by(256.0).custom_formatter(|v, _| format!("{:.2} GB", v / 1024.0)))
                            .changed()
                        {
                            s.insert("memoryMb".into(), Value::from(mem));
                        }
                        ui.add_space(6.0);
                        ui.label("Window size");
                        ui.horizontal(|ui| {
                            for k in ["width", "height"] {
                                let mut n = s.get(k).and_then(|v| v.as_u64()).unwrap_or(if k == "width" { 1280 } else { 720 }) as u32;
                                if ui.add(egui::DragValue::new(&mut n).range(320..=7680).speed(4)).changed() {
                                    s.insert(k.into(), Value::from(n));
                                }
                                if k == "width" {
                                    ui.label("×");
                                }
                            }
                        });
                        bool_row(ui, s, "fullscreen", "Start in fullscreen");
                        ui.add_space(6.0);
                        ui.label("Java runtime");
                        let cur = s.get("jre").and_then(|v| v.as_str()).unwrap_or("auto").to_string();
                        let mut sel = cur.clone();
                        let auto = "Automatic (bundled Java runtime for this version)";
                        egui::ComboBox::from_id_salt("jre")
                            .width(ui.available_width())
                            .selected_text(if cur == "auto" { auto.to_string() } else { short_path(&cur) })
                            .show_ui(ui, |ui| {
                                ui.selectable_value(&mut sel, "auto".into(), auto);
                                for j in &jres {
                                    ui.selectable_value(&mut sel, j.clone(), short_path(j)).on_hover_text(j);
                                }
                            });
                        if sel != cur {
                            s.insert("jre".into(), Value::String(sel));
                        }
                    });
                });
                ui.add_space(8.0);
                ui.columns(2, |cols| {
                    card(&mut cols[0], "Arguments", |ui| {
                        text_row(ui, s, "extraJvmArgs", "Extra JVM arguments", "-XX:+UseG1GC …");
                        text_row(ui, s, "extraGameArgs", "Extra game arguments", "");
                    });
                    card(&mut cols[1], "Solar Engine", |ui| {
                        bool_row(ui, s, "solarEnabled", "Load Solar Engine");
                        bool_row(ui, s, "useLaunchApi", "Ask the launch API for the current files");
                        ui.label(RichText::new("The engine jar and config.json are chosen on the Customize page.").size(12.0).color(MUTED));
                    });
                });
                ui.add_space(8.0);
                card(ui, "Advanced", |ui| {
                    ui.columns(2, |cols| {
                        number_row(&mut cols[0], s, "minMemoryMb", "Minimum memory (MB, 0 = Java default)", 0, 65536);
                        bool_row(&mut cols[0], s, "enableAttach", "Allow debuggers to attach (enableAttach)");
                        text_row(&mut cols[0], s, "launcherVersion", "Launcher version sent to Lunar", "auto");
                        text_row(&mut cols[0], s, "assetIndex", "Asset index override", "blank = from version");
                        text_row(&mut cols[1], s, "canaryPreference", "Canary preference", "blank = default");
                        text_row(&mut cols[1], s, "profileId", "Profile id", "used by the launch API");
                        text_row(&mut cols[1], s, "branch", "Custom branch value", "master");
                    });
                });
                ui.add_space(8.0);
                if let Some(st) = &self.status {
                    let g = |k: &str| st.get(k).map(|v| v.as_str().map(String::from).unwrap_or_else(|| v.to_string())).unwrap_or_default();
                    ui.label(
                        RichText::new(format!(
                            "Game files: {}   ·   identifies as launcher v{}   ·   options file: {}",
                            g("lunarDir"),
                            g("launcherVersion"),
                            g("settingsFile")
                        ))
                        .size(12.0)
                        .color(MUTED),
                    );
                }
            });
        });
        if engine_changed {
            self.switch_engine(&ctx);
        } else if save {
            self.save_then(&ctx, After::Save, false);
        }
    }

    /// Settings → Launcher: options for this window rather than for the game.
    fn launcher_settings(&mut self, ui: &mut egui::Ui) {
        card(ui, "Updates", |ui| {
            let installed = self
                .solar_update
                .as_ref()
                .and_then(|v| v.get("installed"))
                .and_then(|x| x.as_str())
                .map(|s| s.to_string());
            let latest = self.solar_update.as_ref().and_then(|v| v.get("latest")).and_then(|x| x.as_str()).map(|s| s.to_string());
            ui.label(
                RichText::new(
                    "Checks GitHub for a new Solar Tweaks Reborn release (engine, launcher and menu files ship together) each time the launcher opens.",
                )
                .size(12.5)
                .color(MUTED),
            );
            ui.label(format!(
                "Installed: {}    Latest: {}",
                installed.as_deref().unwrap_or("not installed by the installer"),
                latest.as_deref().unwrap_or(if self.jobs.contains_key(&JobKind::SolarUpdate) { "checking…" } else { "unknown" })
            ));
            ui.horizontal(|ui| {
                let checking = self.jobs.contains_key(&JobKind::SolarUpdate);
                if ui.add_enabled(!checking, ghost_button("Check now")).clicked() {
                    self.solar_update_manual = true;
                    self.run(JobKind::SolarUpdate, ui.ctx());
                }
                if self.newer_release().is_some() {
                    self.update_button(ui);
                }
                if let Some(page) = self.solar_update.as_ref().and_then(|v| v.get("page")).and_then(|x| x.as_str()) {
                    if ui.add(ghost_button("Release notes")).clicked() {
                        ui.ctx().open_url(egui::OpenUrl::new_tab(page));
                    }
                }
            });
        });
        ui.add_space(8.0);
        card(ui, "Launcher accent", |ui| {
            ui.label(
                RichText::new("The colour of the Play button, toggles, tabs and highlights in this window. Saved with the other options.")
                    .size(12.5)
                    .color(MUTED),
            );
            ui.add_space(4.0);
            let now = accent();
            let mut pick = [now.r(), now.g(), now.b()];
            let mut chosen: Option<Option<[u8; 3]>> = None;
            ui.horizontal(|ui| {
                if ui.color_edit_button_srgb(&mut pick).changed() {
                    chosen = Some(Some(pick));
                }
                ui.label(RichText::new(format!("#{:02x}{:02x}{:02x}", pick[0], pick[1], pick[2])).monospace());
            });
            ui.horizontal(|ui| {
                let menu = if self.accent_loaded && self.accent_saved_enabled { Some(self.accent_saved_color) } else { None };
                if ui
                    .add_enabled(menu.is_some(), ghost_button("Match the menu accent"))
                    .on_disabled_hover_text("menu.js uses Lunar's blue")
                    .clicked()
                {
                    chosen = Some(menu);
                }
                if ui.add_enabled(now != DEFAULT_ACCENT, ghost_button("Default blue")).clicked() {
                    chosen = Some(None);
                }
            });
            if let Some(c) = chosen {
                match c {
                    Some(c) => {
                        self.settings.insert("launcherAccent".into(), Value::String(format!("#{:02x}{:02x}{:02x}", c[0], c[1], c[2])));
                        set_accent(ui.ctx(), Color32::from_rgb(c[0], c[1], c[2]));
                    }
                    None => {
                        self.settings.insert("launcherAccent".into(), Value::Null);
                        set_accent(ui.ctx(), DEFAULT_ACCENT);
                    }
                }
            }
        });
    }

    // ----------------------------------------------------------------- customize
    fn customize(&mut self, ui: &mut egui::Ui) {
        let ctx = ui.ctx().clone();
        let badlion = self.is_badlion_launch();
        let agent_key = if badlion { "badlionAgentJar" } else { "agentJar" };
        let config_key = if badlion { "badlionConfigPath" } else { "configPath" };
        let agent_label = if badlion { "Badlion engine jar" } else { "Engine jar" };
        let config_label = if badlion { "Badlion engine config.json" } else { "Engine config.json" };
        let agent_hint = if badlion { "solar-engine-badlion.jar" } else { "solar-engine-modern.jar" };
        let config_hint = if badlion { "config-badlion.json" } else { "config.json" };
        let engine_card_title = if badlion { "Badlion engine files" } else { "Engine files" };
        let overrides = self.overrides_dir();
        let solar_home = self.solar_home();
        let config_dir = self
            .engine_config_path()
            .map(PathBuf::from)
            .and_then(|p| p.parent().map(|d| d.to_path_buf()));
        let logo_installed = overrides.as_ref().map(|d| d.join("logo-files.txt").exists()).unwrap_or(false);
        let cfg_error = self.cfg.as_ref().and_then(|c| c.error.clone());
        let dirty = self.settings != self.settings_baseline;
        let mut save = false;
        let mut browse_logo = false;
        let mut browse_wordmark = false;
        let mut apply_logo = false;
        let mut remove_logo = false;
        let mut open_overrides = false;
        let mut open_menu_js = false;
        let mut open_engine_folder = false;
        let mut open_config_folder = false;
        let mut preset: Option<String> = None;
        let mut export = false;
        let mut import = false;
        let mut apply_accent = false;
        let mut reload_accent = false;

        egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
            egui::Frame::new().inner_margin(Margin::same(24)).show(ui, |ui| {
                ui.horizontal(|ui| {
                    ui.label(RichText::new("Customize").font(bold(24.0)));
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if ui.add_enabled(dirty, primary_button("Save")).clicked() {
                            save = true;
                        }
                        if dirty {
                            ui.label(RichText::new("unsaved changes").color(WARN));
                        }
                    });
                });
                ui.add_space(8.0);
                ui.columns(2, |cols| {
                    card(&mut cols[0], "Logo & branding", |ui| {
                        ui.label(
                            RichText::new(
                                "Writes every logo size Lunar uses into the overrides folder. The new logo shows on the next launch.",
                            )
                            .size(12.5)
                            .color(MUTED),
                        );
                        ui.add_space(6.0);
                        ui.label("Logo image");
                        ui.horizontal(|ui| {
                            ui.add(
                                egui::TextEdit::singleline(&mut self.logo_image)
                                    .hint_text("PNG / JPG / BMP")
                                    .desired_width((ui.available_width() - 90.0).max(120.0)),
                            );
                            if ui.add(ghost_button("Browse…")).clicked() {
                                browse_logo = true;
                            }
                        });
                        ui.add_space(4.0);
                        ui.label("Wordmark (optional)");
                        ui.horizontal(|ui| {
                            ui.add(
                                egui::TextEdit::singleline(&mut self.logo_wordmark)
                                    .hint_text("wide logo + name banner")
                                    .desired_width((ui.available_width() - 90.0).max(120.0)),
                            );
                            if ui.add(ghost_button("Browse…")).clicked() {
                                browse_wordmark = true;
                            }
                        });
                        ui.add_space(4.0);
                        ui.checkbox(&mut self.logo_keep_stars, "Keep Lunar's twinkling stars");
                        ui.add_space(6.0);
                        ui.horizontal(|ui| {
                            if ui
                                .add_enabled(!self.logo_running && !self.logo_image.trim().is_empty(), primary_button("Apply logo"))
                                .clicked()
                            {
                                apply_logo = true;
                            }
                            if ui.add_enabled(!self.logo_running, ghost_button("Remove custom logo")).clicked() {
                                remove_logo = true;
                            }
                            if self.logo_running {
                                ui.spinner();
                            }
                        });
                        ui.label(
                            RichText::new(if logo_installed {
                                "A logo pack is installed."
                            } else {
                                "No logo pack is installed; Lunar's logo is used."
                            })
                            .size(12.0)
                            .color(if logo_installed { OK } else { MUTED }),
                        );
                        ui.add_space(6.0);
                        ui.label(
                            RichText::new(
                                "The main-menu background is set at the top of overrides/menu.js (BACKGROUND). A background image goes under overrides/assets/solar/; the accent colour is set in Menu accent below.",
                            )
                            .size(12.0)
                            .color(MUTED),
                        );
                        ui.add_space(4.0);
                        ui.horizontal(|ui| {
                            if ui.add(ghost_button("Open overrides folder")).clicked() {
                                open_overrides = true;
                            }
                            if ui.add(ghost_button("Open menu.js")).clicked() {
                                open_menu_js = true;
                            }
                        });
                    });
                    card(&mut cols[1], engine_card_title, |ui| {
                        let s = &mut self.settings;
                        ui.label(RichText::new("Used every time the game starts. Save (or launching) writes them to launcher-settings.json.").size(12.5).color(MUTED));
                        ui.add_space(4.0);
                        path_row(ui, s, agent_key, agent_label, agent_hint, "JAR files|*.jar|All files|*.*");
                        path_row(ui, s, config_key, config_label, config_hint, "JSON files|*.json|All files|*.*");
                        ui.add_space(4.0);
                        ui.horizontal(|ui| {
                            if ui.add(ghost_button("Open engine folder")).clicked() {
                                open_engine_folder = true;
                            }
                            if ui.add_enabled(config_dir.is_some(), ghost_button("Open config folder")).clicked() {
                                open_config_folder = true;
                            }
                        });
                    });
                });
                ui.add_space(8.0);
                card(ui, "Menu accent", |ui| {
                    ui.label(
                        RichText::new(
                            "Writes the ACCENT line at the top of overrides/menu.js (a menu.js.bak backup is kept). The colour shows the next time Lunar's menu loads, or after the next launch.",
                        )
                        .size(12.5)
                        .color(MUTED),
                    );
                    if let Some(issue) = &self.accent_issue {
                        ui.add_space(4.0);
                        ui.label(RichText::new(issue).size(12.0).color(WARN));
                    }
                    ui.add_space(4.0);
                    ui.add_enabled_ui(self.accent_loaded, |ui| {
                        ui.checkbox(&mut self.accent_enabled, "Use a custom accent colour");
                        if self.accent_enabled {
                            ui.horizontal(|ui| {
                                ui.color_edit_button_srgb(&mut self.accent_color);
                                ui.label(
                                    RichText::new(format!(
                                        "#{:02x}{:02x}{:02x}",
                                        self.accent_color[0], self.accent_color[1], self.accent_color[2]
                                    ))
                                    .monospace(),
                                );
                            });
                        } else if self.accent_loaded {
                            ui.label(RichText::new("Lunar's blue accent is used.").size(12.5).color(MUTED));
                        }
                        let dirty = self.accent_loaded
                            && (self.accent_enabled != self.accent_saved_enabled
                                || (self.accent_enabled && self.accent_color != self.accent_saved_color));
                        ui.horizontal(|ui| {
                            if ui.add_enabled(dirty, primary_button("Apply accent")).clicked() {
                                apply_accent = true;
                            }
                            if self.accent_loaded {
                                let current = if self.accent_saved_enabled {
                                    format!(
                                        "menu.js currently: #{:02x}{:02x}{:02x}",
                                        self.accent_saved_color[0],
                                        self.accent_saved_color[1],
                                        self.accent_saved_color[2]
                                    )
                                } else {
                                    "menu.js currently: Lunar blue".to_string()
                                };
                                ui.label(RichText::new(current).size(12.0).color(MUTED));
                            }
                        });
                    });
                    ui.horizontal(|ui| {
                        if ui.add(ghost_button("Reload from menu.js")).clicked() {
                            reload_accent = true;
                        }
                        if !self.accent_loaded {
                            ui.label(RichText::new("Fix menu.js, then reload.").size(12.0).color(MUTED));
                        }
                    });
                });
                ui.add_space(8.0);
                card(ui, "Config presets", |ui| {
                    ui.label(
                        RichText::new(
                            if badlion {
                                "Applies to config-badlion.json and saves it right away (config-badlion.json.bak is kept). All tweaks turns every module and option on, including the experimental local cosmetic override."
                            } else {
                                "Applies to config.json and saves it right away (config.json.bak is kept). Minimal leaves only the privacy module on; All tweaks turns every module and option on, including alerts and overlays."
                            },
                        )
                        .size(12.5)
                        .color(MUTED),
                    );
                    ui.add_space(6.0);
                    ui.horizontal_wrapped(|ui| {
                        if ui.add(ghost_button("Recommended")).on_hover_text("The shipped defaults.").clicked() {
                            preset = Some("recommended".into());
                        }
                        if !badlion {
                            if ui.add(ghost_button("Minimal")).on_hover_text("Privacy only.").clicked() {
                                preset = Some("minimal".into());
                            }
                        }
                        if ui.add(ghost_button("All tweaks")).on_hover_text("Every module and option on.").clicked() {
                            preset = Some("all".into());
                        }
                        if ui.add(ghost_button("Reset to defaults")).on_hover_text("Defaults from Configuration.kt.").clicked() {
                            preset = Some("reset".into());
                        }
                        if ui.add(ghost_button("Export…")).clicked() {
                            export = true;
                        }
                        if ui.add(ghost_button("Import…")).clicked() {
                            import = true;
                        }
                    });
                    if let Some(e) = &cfg_error {
                        ui.add_space(4.0);
                        ui.colored_label(BAD, format!("Current {}: {e}", if badlion { "config-badlion.json" } else { "config.json" }));
                    }
                });
            });
        });

        if browse_logo {
            if let Some(p) = win::open_file_dialog("Choose a logo image", "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*") {
                self.logo_image = p.to_string_lossy().to_string();
            }
        }
        if browse_wordmark {
            if let Some(p) = win::open_file_dialog("Choose a wordmark image", "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*") {
                self.logo_wordmark = p.to_string_lossy().to_string();
            }
        }
        if apply_logo {
            self.run_logo_script(&ctx, false);
        }
        if remove_logo {
            self.run_logo_script(&ctx, true);
        }
        if open_overrides {
            if let Some(d) = overrides.as_ref() {
                self.open_path(&ctx, d);
            }
        }
        if open_menu_js {
            if let Some(d) = overrides.as_ref() {
                let js = d.join("menu.js");
                if js.exists() {
                    self.open_path(&ctx, &js);
                } else {
                    self.open_path(&ctx, d);
                }
            }
        }
        if open_engine_folder {
            if let Some(d) = solar_home.as_ref() {
                self.open_path(&ctx, d);
            }
        }
        if open_config_folder {
            if let Some(d) = config_dir.as_ref() {
                self.open_path(&ctx, d);
            }
        }
        if let Some(which) = preset {
            self.apply_config_preset(&ctx, &which);
        }
        if export {
            self.export_config(&ctx);
        }
        if import {
            self.import_config(&ctx);
        }
        if reload_accent {
            self.accent_issue = None;
            self.load_menu_accent();
        }
        if apply_accent {
            self.apply_menu_accent(&ctx);
        }
        if save {
            self.save_then(&ctx, After::Save, false);
        }
    }

    // ----------------------------------------------------------------- mods
    fn run_mod_import(&mut self, path: &str, ctx: &egui::Context) {
        if self.jobs.contains_key(&JobKind::ModImport) {
            return;
        }
        match self.engine.start_with_args(JobKind::ModImport, &[path.to_string()], self.tx.clone(), ctx.clone()) {
            Ok(j) => {
                self.jobs.insert(JobKind::ModImport, j);
            }
            Err(e) => self.push_log(BAD, e),
        }
    }

    fn run_mod_toggle(&mut self, file: &str, enable: bool, ctx: &egui::Context) {
        if self.jobs.contains_key(&JobKind::ModToggle) {
            return;
        }
        let args = [file.to_string(), enable.to_string()];
        match self.engine.start_with_args(JobKind::ModToggle, &args, self.tx.clone(), ctx.clone()) {
            Ok(j) => {
                self.jobs.insert(JobKind::ModToggle, j);
            }
            Err(e) => self.push_log(BAD, e),
        }
    }

    fn mods_page(&mut self, ui: &mut egui::Ui) {
        let ctx = ui.ctx().clone();
        if self.mods.is_none() && !self.mods_requested && !self.jobs.contains_key(&JobKind::Mods) {
            self.mods_requested = true;
            self.run(JobKind::Mods, &ctx);
        }
        ui.label(RichText::new("Mods").font(bold(24.0)));
        ui.add_space(6.0);
        let mod_job = self.jobs.contains_key(&JobKind::Mods)
            || self.jobs.contains_key(&JobKind::ModImport)
            || self.jobs.contains_key(&JobKind::ModToggle);
        let game_busy = self.game_running || self.jobs.contains_key(&JobKind::Launch);
        let current_module = self.settings.get("module").and_then(|v| v.as_str()).unwrap_or("").to_string();

        let Some(mods) = self.mods.clone() else {
            ui.add_space(20.0);
            let text = if self.mods_requested && !self.jobs.contains_key(&JobKind::Mods) {
                "Could not read mods. See Logs, then Refresh."
            } else {
                "Loading mods…"
            };
            ui.label(RichText::new(text).color(MUTED));
            return;
        };
        let supported = mods.get("supported").and_then(Value::as_bool).unwrap_or(false);
        let module = mods.get("module").and_then(Value::as_str).unwrap_or("").to_string();
        let directory = mods.get("directory").and_then(Value::as_str).unwrap_or("").to_string();
        let list = mods.get("mods").and_then(Value::as_array).cloned().unwrap_or_default();

        if !current_module.is_empty() && !current_module.eq_ignore_ascii_case(&module) {
            ui.colored_label(
                WARN,
                "The game module changed in this window. Save Settings, then Refresh to see the right mods folder.",
            );
            ui.add_space(6.0);
        }

        let mut refresh = false;
        let mut import = false;
        let mut open_dir: Option<String> = None;
        let mut open_settings = false;
        let mut switch_forge = false;
        let mut toggles: Vec<(String, bool)> = Vec::new();
        card(ui, "Forge mods", |ui| {
            if !supported {
                ui.label(
                    RichText::new(format!(
                        "Mods are loaded only with the Forge game module; the current module is \"{module}\"."
                    ))
                    .size(13.0)
                    .color(MUTED),
                );
                ui.add_space(4.0);
                ui.label(
                    RichText::new("Switch Game module to forge on Settings → Lunar, save, then refresh.")
                        .size(12.5)
                        .color(MUTED),
                );
                ui.add_space(6.0);
                ui.horizontal(|ui| {
                    if ui
                        .add(primary_button("Use Forge module"))
                        .on_hover_text("Sets Game module to forge and saves the launcher settings.")
                        .clicked()
                    {
                        switch_forge = true;
                    }
                    if ui.add(ghost_button("Open Settings")).clicked() {
                        open_settings = true;
                    }
                });
            } else {
                ui.label(
                    RichText::new(format!("{} mod(s) in {}", list.len(), short_path(&directory)))
                        .size(12.5)
                        .color(MUTED),
                );
                ui.add_space(6.0);
                ui.horizontal(|ui| {
                    if ui
                        .add_enabled(!mod_job && !game_busy, primary_button("Import mod…"))
                        .on_disabled_hover_text(if game_busy { "Close the game first." } else { "Working…" })
                        .clicked()
                    {
                        import = true;
                    }
                    if ui.add_enabled(!mod_job, ghost_button("Refresh")).clicked() {
                        refresh = true;
                    }
                    if ui.add_enabled(!mod_job, ghost_button("Open mods folder")).clicked() {
                        open_dir = Some(directory.clone());
                    }
                });
                if game_busy {
                    ui.add_space(4.0);
                    ui.label(RichText::new("Close the game before importing or toggling mods.").size(12.5).color(WARN));
                }
                ui.add_space(8.0);
                if list.is_empty() {
                    ui.label(
                        RichText::new("No mods in this folder yet. Import a .jar/.zip, or put files in the folder.")
                            .size(13.0)
                            .color(MUTED),
                    );
                } else {
                    for m in &list {
                        let file = m.get("file").and_then(Value::as_str).unwrap_or("").to_string();
                        let name = m.get("name").and_then(Value::as_str).unwrap_or(&file).to_string();
                        let on = m.get("enabled").and_then(Value::as_bool).unwrap_or(false);
                        let size = m.get("size").and_then(Value::as_u64).unwrap_or(0);
                        ui.add_enabled_ui(!mod_job && !game_busy, |ui| {
                            ui.horizontal(|ui| {
                                let mut b = on;
                                if toggle(ui, &mut b).changed() {
                                    toggles.push((file.clone(), b));
                                }
                                ui.vertical(|ui| {
                                    ui.spacing_mut().item_spacing.y = 0.0;
                                    ui.label(RichText::new(&name).size(14.0));
                                    ui.label(
                                        RichText::new(format!(
                                            "{} · {}",
                                            if on { "enabled" } else { "disabled" },
                                            human_size(size)
                                        ))
                                        .size(11.5)
                                        .color(MUTED),
                                    );
                                });
                            });
                        });
                    }
                }
                ui.add_space(6.0);
                ui.label(
                    RichText::new("A mod toggled here loads (or stops loading) the next time Forge starts.")
                        .size(12.0)
                        .color(MUTED),
                );
            }
        });

        if refresh {
            self.mods = None;
            self.mods_requested = true;
            self.run(JobKind::Mods, &ctx);
        }
        if import {
            if let Some(p) = win::open_file_dialog(
                "Choose a Forge mod",
                "Forge mods (*.jar;*.zip)|*.jar;*.zip|All files|*.*",
            ) {
                self.run_mod_import(&p.to_string_lossy(), &ctx);
            }
        }
        if let Some(dir) = open_dir {
            let path = PathBuf::from(dir);
            let _ = std::fs::create_dir_all(&path);
            self.open_path(&ctx, &path);
        }
        if open_settings {
            self.tab = Tab::Settings;
            self.settings_section = SettingsSection::Lunar;
        }
        if switch_forge {
            self.settings.insert("module".into(), Value::String("forge".into()));
            match self.save_settings() {
                Ok(()) => {
                    self.push_log(OK, "Game module set to forge.".into());
                    self.mods = None;
                    self.mods_requested = true;
                    self.run(JobKind::Mods, &ctx);
                }
                Err(e) => self.toast(&ctx, &format!("Could not save options: {e}"), BAD),
            }
        }
        for (file, enable) in toggles {
            self.run_mod_toggle(&file, enable, &ctx);
        }
    }

    // ----------------------------------------------------------------- logs
    fn logs(&mut self, ui: &mut egui::Ui) {
        let ctx = ui.ctx().clone();
        let game_log_exists = self.game_log_path.as_ref().map(|p| PathBuf::from(p).exists()).unwrap_or(false);
        let mut open_dir: Option<PathBuf> = None;
        let mut open_file: Option<PathBuf> = None;
        egui::Frame::new().inner_margin(Margin::same(24)).show(ui, |ui| {
            ui.horizontal(|ui| {
                ui.label(RichText::new("Logs").font(bold(24.0)));
                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                    if ui.add(ghost_button("Open logs folder")).clicked() {
                        if let Some(d) = self.status_str("logsDir") {
                            open_dir = Some(PathBuf::from(d));
                        }
                    }
                    if ui.add(ghost_button("Game folder")).clicked() {
                        open_dir = self.game_dir();
                    }
                    if ui.add(ghost_button("Crash report")).clicked() {
                        if let Some(c) = self.last_crash.clone() {
                            open_file = Some(PathBuf::from(c));
                        } else if let Some(g) = self.game_dir() {
                            open_dir = Some(g.join("crash-reports"));
                        }
                    }
                    if ui.add_enabled(game_log_exists, ghost_button("Open game log")).clicked() {
                        open_file = self.game_log_path.as_ref().map(PathBuf::from);
                    }
                    if ui.add(ghost_button("Clear")).clicked() {
                        self.log.clear();
                        self.game_log.clear();
                    }
                });
            });
            ui.add_space(6.0);
            let h = ui.available_height();
            card(ui, "Launcher", |ui| {
                egui::ScrollArea::vertical().id_salt("l1").max_height(h * 0.3).stick_to_bottom(true).auto_shrink([false, true]).show(ui, |ui| {
                    if self.log.is_empty() {
                        ui.label(RichText::new("Launch steps, update checks and account refreshes appear here.").color(MUTED));
                    }
                    for (c, l) in &self.log {
                        ui.label(RichText::new(l).monospace().color(*c));
                    }
                });
            });
            ui.add_space(8.0);
            card(ui, "Game output", |ui| {
                egui::ScrollArea::vertical().id_salt("l2").stick_to_bottom(true).auto_shrink([false, false]).show(ui, |ui| {
                    if self.game_log.is_empty() {
                        ui.label(RichText::new("The game's output appears here after launch.").color(MUTED));
                    }
                    for l in &self.game_log {
                        let c = if l.contains("ERROR") || l.contains("Exception") {
                            BAD
                        } else if l.contains("WARN") {
                            WARN
                        } else {
                            Color32::from_rgb(190, 196, 208)
                        };
                        ui.label(RichText::new(l).monospace().color(c));
                    }
                });
            });
        });
        if let Some(f) = open_file {
            self.open_path(&ctx, &f);
        } else if let Some(d) = open_dir {
            self.open_path(&ctx, &d);
        }
    }

    // ----------------------------------------------------------------- modals
    fn modals(&mut self, ctx: &egui::Context) {
        let modal_frame = egui::Frame::new().fill(CARD).stroke(Stroke::new(1.0_f32, BORDER)).corner_radius(12).inner_margin(22);
        if let Some((report, usable)) = self.ask_update.clone() {
            egui::Modal::new(egui::Id::new("upd")).frame(modal_frame).show(ctx, |ui| {
                ui.set_width(460.0);
                ui.label(RichText::new("Game update available").font(bold(18.0)));
                ui.add_space(6.0);
                ui.label(RichText::new(report).size(12.5).color(MUTED));
                ui.add_space(10.0);
                ui.label("Download it now? Every file is checked against its SHA-1.");
                ui.add_space(12.0);
                ui.horizontal(|ui| {
                    if ui.add(primary_button("Update")).clicked() {
                        self.answer(JobKind::Launch, "update");
                        self.answer(JobKind::Check, "update");
                        self.ask_update = None;
                    }
                    if usable && ui.add(ghost_button("Play installed version")).clicked() {
                        self.answer(JobKind::Launch, "installed");
                        self.ask_update = None;
                    }
                    if ui.add(ghost_button("Cancel")).clicked() {
                        self.answer(JobKind::Launch, "cancel");
                        self.answer(JobKind::Check, "cancel");
                        self.ask_update = None;
                    }
                });
            });
        }
        if let Some(after) = self.conflict {
            egui::Modal::new(egui::Id::new("conf")).frame(modal_frame).show(ctx, |ui| {
                ui.set_width(440.0);
                ui.label(RichText::new("config.json changed on disk").font(bold(18.0)));
                ui.add_space(6.0);
                ui.label("Another program changed Solar Engine's config.json after it was loaded here.");
                ui.add_space(12.0);
                ui.horizontal(|ui| {
                    if ui.add(primary_button("Overwrite with my changes")).clicked() {
                        self.conflict = None;
                        self.save_then(ctx, after, true);
                    }
                    if ui.add(ghost_button("Reload theirs")).clicked() {
                        self.conflict = None;
                        self.reload_config();
                    }
                    if ui.add(ghost_button("Cancel")).clicked() {
                        self.conflict = None;
                    }
                });
            });
        }
        if let Some((uuid, name)) = self.remove_account.clone() {
            egui::Modal::new(egui::Id::new("rmacc")).frame(modal_frame).show(ctx, |ui| {
                ui.set_width(430.0);
                ui.label(RichText::new("Remove account?").font(bold(18.0)));
                ui.add_space(6.0);
                ui.label(format!(
                    "This removes {name} from Lunar's accounts.json. A backup is saved next to it first."
                ));
                ui.add_space(12.0);
                ui.horizontal(|ui| {
                    if ui
                        .add(
                            egui::Button::new(RichText::new("Remove account").font(bold(13.5)).color(Color32::WHITE))
                                .fill(BAD)
                                .corner_radius(CornerRadius::same(6)),
                        )
                        .clicked()
                    {
                        self.remove_account = None;
                        self.run_account_job(JobKind::RemoveAccount, &uuid, ctx);
                    }
                    if ui.add(ghost_button("Cancel")).clicked() {
                        self.remove_account = None;
                    }
                });
            });
        }
        if let Some((code, uri)) = self.device.clone() {
            egui::Modal::new(egui::Id::new("dev")).frame(modal_frame).show(ctx, |ui| {
                ui.set_width(420.0);
                ui.label(RichText::new("Sign in with Microsoft").font(bold(18.0)));
                ui.add_space(8.0);
                ui.label(format!("Open {uri} and enter this code:"));
                ui.add_space(6.0);
                ui.label(RichText::new(&code).font(bold(30.0)).color(accent_hi()));
                ui.add_space(10.0);
                ui.horizontal(|ui| {
                    if ui.add(primary_button("Copy code & open page")).clicked() {
                        ui.ctx().copy_text(code.clone());
                        let _ = std::process::Command::new("explorer").arg(&uri).spawn();
                    }
                    if ui.add(ghost_button("Cancel")).clicked() {
                        if let Some(j) = self.jobs.get(&JobKind::SignIn) {
                            j.kill();
                        }
                        self.device = None;
                    }
                });
                ui.add_space(4.0);
                ui.horizontal(|ui| {
                    ui.spinner();
                    ui.label(RichText::new("Waiting for you to finish signing in…").color(MUTED));
                });
            });
        }
        if self.show_command {
            let mut open = true;
            egui::Window::new("Launch command")
                .open(&mut open)
                .default_size([860.0, 520.0])
                .collapsible(false)
                .frame(modal_frame)
                .show(ctx, |ui| match &self.command {
                    None => {
                        ui.horizontal(|ui| {
                            ui.spinner();
                            ui.label("Building the command (dry run)…");
                        });
                    }
                    Some(c) => {
                        ui.horizontal(|ui| {
                            ui.label(RichText::new("Dry run: nothing was started or written. Tokens are shown as <hidden>.").color(MUTED));
                            if ui.add(ghost_button("Copy")).clicked() {
                                ui.ctx().copy_text(c.clone());
                            }
                        });
                        egui::ScrollArea::both().auto_shrink([false, false]).show(ui, |ui| {
                            let mut t = c.as_str();
                            ui.add(egui::TextEdit::multiline(&mut t).code_editor().desired_width(f32::INFINITY));
                        });
                    }
                });
            if !open {
                self.show_command = false;
            }
        }
        if self.show_verify {
            let mut open = true;
            let archives = self.verify_archives.clone();
            let verifying = self.verifying;
            let verify_all = self.verify_all;
            let verify_code = self.verify_code;
            let summary = self.verify_summary.clone();
            let output = self.verify_output.clone();
            egui::Window::new("Tweak verification")
                .open(&mut open)
                .default_size([920.0, 640.0])
                .collapsible(false)
                .frame(modal_frame)
                .show(ctx, |ui| {
                    ui.set_width(880.0);
                    if verifying {
                        ui.horizontal(|ui| {
                            ui.spinner();
                            ui.label(format!(
                                "Running verify.ps1{}…",
                                if verify_all { " -AllCaches" } else { "" }
                            ));
                        });
                        return;
                    }
                    if let Some(c) = verify_code {
                        ui.label(
                            RichText::new(format!("verify.ps1 finished with exit code {c}."))
                                .color(if c == 0 { OK } else { BAD }),
                        );
                    }
                    if !summary.is_empty() {
                        ui.colored_label(BAD, format!("Not MATCHED in any archive: {}", summary.join(", ")));
                        ui.label(RichText::new("A tweak is only broken if it is MATCHED nowhere. [disabled in config] means it is switched off.").size(12.0).color(MUTED));
                    } else if !archives.is_empty() {
                        ui.colored_label(OK, "Every enabled tweak matched in at least one archive.");
                    }
                    ui.add_space(4.0);
                    egui::ScrollArea::vertical().auto_shrink([false, false]).max_height(340.0).show(ui, |ui| {
                        for a in &archives {
                            egui::CollapsingHeader::new(RichText::new(&a.label).monospace())
                                .id_salt(format!("arch-{}", a.path))
                                .default_open(true)
                                .show(ui, |ui| {
                                    for (id, state) in &a.modules {
                                        let col = if state.starts_with("MATCHED") {
                                            OK
                                        } else if state == "NO MATCH" {
                                            BAD
                                        } else if state == "disabled in config" {
                                            MUTED
                                        } else {
                                            TEXT
                                        };
                                        ui.horizontal(|ui| {
                                            ui.label(RichText::new(id).monospace().color(col));
                                            ui.label(RichText::new(state).size(11.5).color(MUTED));
                                        });
                                    }
                                });
                        }
                    });
                    ui.separator();
                    ui.collapsing("Raw output", |ui| {
                        ui.horizontal(|ui| {
                            if ui.add(ghost_button("Copy output")).clicked() {
                                ui.ctx().copy_text(output.join("\n"));
                            }
                        });
                        egui::ScrollArea::vertical().id_salt("verify-raw").max_height(180.0).auto_shrink([false, false]).show(ui, |ui| {
                            for line in &output {
                                ui.label(RichText::new(line).monospace().size(11.5));
                            }
                        });
                    });
                });
            if !open {
                self.show_verify = false;
            }
        }
        if let Some((t, c, until)) = self.toast.clone() {
            if ctx.input(|i| i.time) > until {
                self.toast = None;
            } else {
                egui::Area::new(egui::Id::new("toast")).anchor(Align2::CENTER_BOTTOM, [0.0, -24.0]).show(ctx, |ui| {
                    egui::Frame::new().fill(CARD_HI).stroke(Stroke::new(1.0_f32, c)).corner_radius(8).inner_margin(Margin::symmetric(16, 10)).show(ui, |ui| {
                        ui.horizontal(|ui| {
                            status_dot(ui, c);
                            ui.label(t);
                        });
                    });
                });
                ctx.request_repaint_after(std::time::Duration::from_millis(250));
            }
        }
    }

    fn answer(&self, k: JobKind, s: &str) {
        if let Some(j) = self.jobs.get(&k) {
            j.answer(s);
        }
    }

    // ----------------------------------------------------------------- snapshot (used to check the look)
    fn snapshot_step(&mut self, ctx: &egui::Context) {
        let Some(snap) = &mut self.snapshot else { return };
        let tabs = [Tab::Home, Tab::Solar, Tab::Customize, Tab::Settings, Tab::Logs];
        let shot = ctx.input(|i| {
            i.raw.events.iter().find_map(|e| if let egui::Event::Screenshot { image, .. } = e { Some(image.clone()) } else { None })
        });
        if let Some(img) = shot {
            let _ = std::fs::create_dir_all(&snap.dir);
            let _ = write_bmp(&snap.dir.join(format!("tab{}.bmp", snap.step)), &img);
            snap.step += 1;
            snap.frames = 0;
            snap.waiting = false;
        }
        if snap.step >= tabs.len() {
            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
            return;
        }
        self.tab = tabs[snap.step];
        snap.frames += 1;
        let ready = self.status.is_some() && self.cfg.is_some();
        if !snap.waiting && ready && snap.frames > 20 {
            snap.waiting = true;
            ctx.send_viewport_cmd(egui::ViewportCommand::Screenshot(Default::default()));
        }
        ctx.request_repaint();
    }
}

impl eframe::App for App {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        self.pump(ctx);
        self.snapshot_step(ctx);
        // A window reopened while the game is running attached to it through status; watch the
        // game process so PLAYING goes back to normal when it exits.
        if self.game_running && !self.jobs.contains_key(&JobKind::Launch) {
            if let Some(pid) = self.game_pid {
                if !win::process_alive(pid) {
                    self.game_running = false;
                    self.game_pid = None;
                    self.push_log(MUTED, "Game closed.".into());
                    if let Some(s) = self.tail_stop.take() {
                        std::thread::spawn(move || {
                            std::thread::sleep(std::time::Duration::from_secs(2));
                            s.store(true, std::sync::atomic::Ordering::Relaxed);
                        });
                    }
                }
            }
        }
        self.top_bar(ctx);
        egui::CentralPanel::default().frame(egui::Frame::new().fill(BG)).show(ctx, |ui| {
            if let Some(e) = &self.error {
                ui.add_space(40.0);
                ui.vertical_centered(|ui| ui.colored_label(BAD, e));
                return;
            }
            match self.tab {
                Tab::Home => self.home(ui),
                Tab::Solar => self.solar(ui),
                Tab::Mods => self.mods_page(ui),
                Tab::Customize => self.customize(ui),
                Tab::Settings => self.settings_page(ui),
                Tab::Logs => self.logs(ui),
            }
        });
        self.modals(ctx);
        if self.busy() || self.game_running || self.verifying || self.logo_running {
            ctx.request_repaint_after(std::time::Duration::from_millis(500));
        }
    }

    fn on_exit(&mut self, _gl: Option<&eframe::glow::Context>) {
        // The launch job keeps running hidden as the game's IPC server until the game exits.
        if let Some(s) = &self.tail_stop {
            s.store(true, std::sync::atomic::Ordering::Relaxed);
        }
    }
}

// --------------------------------------------------------------------- drawing helpers
/// The white Solar Tweaks logo, 64x64 RGBA (made from branding/solar-logo-white.png).
const LOGO_RGBA: &[u8] = include_bytes!("../assets/solar-logo-64.rgba");

fn logo_texture(ctx: &egui::Context) -> egui::TextureHandle {
    ctx.load_texture("solar-logo", egui::ColorImage::from_rgba_unmultiplied([64, 64], LOGO_RGBA), egui::TextureOptions::LINEAR)
}

fn logo(ui: &mut egui::Ui) {
    let tex = ui.ctx().memory_mut(|m| m.data.get_temp::<egui::TextureHandle>(egui::Id::new("solar-logo")));
    let tex = tex.unwrap_or_else(|| {
        let t = logo_texture(ui.ctx());
        ui.ctx().memory_mut(|m| m.data.insert_temp(egui::Id::new("solar-logo"), t.clone()));
        t
    });
    ui.add(egui::Image::new((tex.id(), Vec2::splat(30.0))));
    ui.label(RichText::new("SOLAR TWEAKS").font(bold(18.0)));
    ui.label(RichText::new("REBORN").font(bold(12.0)).color(SOLAR));
}

fn avatar(ui: &mut egui::Ui, name: &str, uuid: &str, face: Option<egui::TextureId>) {
    let (rect, _) = ui.allocate_exact_size(Vec2::splat(30.0), Sense::hover());
    if let Some(id) = face {
        // Square corners: rounding would blur the pixel-art edge.
        ui.painter().image(id, rect, Rect::from_min_max(Pos2::ZERO, Pos2::new(1.0, 1.0)), Color32::WHITE);
        return;
    }
    let h = uuid.bytes().fold(7u32, |a, b| a.wrapping_mul(31).wrapping_add(b as u32));
    let col = Color32::from_rgb(60 + (h % 120) as u8, 70 + ((h >> 8) % 110) as u8, 110 + ((h >> 16) % 120) as u8);
    ui.painter().rect_filled(rect, CornerRadius::same(6), col);
    let ch = name.chars().next().unwrap_or('?').to_uppercase().to_string();
    ui.painter().text(rect.center(), Align2::CENTER_CENTER, ch, bold(15.0), Color32::WHITE);
}

/// Night-sky hero: vertical gradient, deterministic twinkling stars, a soft glow behind the title.
fn paint_hero(ui: &egui::Ui, rect: Rect, time: f64) {
    let p = ui.painter_at(rect);
    let top = Color32::from_rgb(16, 24, 46);
    let steps = 48;
    for i in 0..steps {
        let t0 = i as f32 / steps as f32;
        let t1 = (i + 1) as f32 / steps as f32;
        let r = Rect::from_min_max(
            Pos2::new(rect.left(), rect.top() + rect.height() * t0),
            Pos2::new(rect.right(), rect.top() + rect.height() * t1 + 1.0),
        );
        p.rect_filled(r, CornerRadius::ZERO, lerp_color(top, BG, t0.powf(1.3)));
    }
    let glow = rect.center() - Vec2::new(0.0, 60.0);
    for (rad, a) in [(300.0, 4u8), (260.0, 4), (225.0, 5), (190.0, 5), (160.0, 6), (130.0, 6), (100.0, 6)] {
        p.circle_filled(glow, rad, Color32::from_rgba_unmultiplied(70, 120, 230, a));
    }
    let mut seed = 0x2545_F491u32;
    let mut rnd = || {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        seed ^= seed << 5;
        (seed % 10000) as f32 / 10000.0
    };
    for i in 0..140 {
        let x = rect.left() + rnd() * rect.width();
        let y = rect.top() + rnd() * rect.height() * 0.9;
        let s = 0.5 + rnd() * 1.3;
        let tw = ((time * (0.6 + (i % 5) as f64 * 0.25) + i as f64).sin() * 0.5 + 0.5) as f32;
        let a = (40.0 + 170.0 * tw * (1.0 - (y - rect.top()) / rect.height())) as u8;
        p.circle_filled(Pos2::new(x, y), s, Color32::from_white_alpha(a));
    }
    ui.ctx().request_repaint_after(std::time::Duration::from_millis(80));
}

fn info_card(ui: &mut egui::Ui, title: &str, big: &str, small: &str) {
    card(ui, title, |ui| {
        ui.label(RichText::new(big).font(bold(18.0)));
        ui.label(RichText::new(small).size(12.5).color(MUTED));
    });
}

fn text_row(ui: &mut egui::Ui, s: &mut Map<String, Value>, key: &str, label: &str, hint: &str) {
    ui.label(label);
    let mut v = s.get(key).map(|v| v.as_str().map(String::from).unwrap_or_else(|| v.to_string())).unwrap_or_default();
    if ui.add(egui::TextEdit::singleline(&mut v).hint_text(hint).desired_width(f32::INFINITY)).changed() {
        s.insert(key.into(), Value::String(v));
    }
    ui.add_space(4.0);
}

/// A path field with a "Browse…" button that opens the native file picker.
fn path_row(ui: &mut egui::Ui, s: &mut Map<String, Value>, key: &str, label: &str, hint: &str, filter: &str) {
    ui.label(label);
    let mut v = s.get(key).map(|v| v.as_str().map(String::from).unwrap_or_else(|| v.to_string())).unwrap_or_default();
    let mut browse = false;
    ui.horizontal(|ui| {
        if ui
            .add(
                egui::TextEdit::singleline(&mut v)
                    .hint_text(hint)
                    .desired_width((ui.available_width() - 90.0).max(120.0)),
            )
            .changed()
        {
            s.insert(key.into(), Value::String(v.clone()));
        }
        if ui.add(ghost_button("Browse…")).clicked() {
            browse = true;
        }
    });
    if browse {
        if let Some(p) = win::open_file_dialog(&format!("Choose {label}"), filter) {
            s.insert(key.into(), Value::String(p.to_string_lossy().to_string()));
        }
    }
    ui.add_space(4.0);
}

fn number_row(ui: &mut egui::Ui, s: &mut Map<String, Value>, key: &str, label: &str, min: u64, max: u64) {
    ui.label(label);
    let mut n = s.get(key).and_then(|v| v.as_u64()).unwrap_or(0);
    if ui.add(egui::DragValue::new(&mut n).range(min..=max).speed(64).max_decimals(0)).changed() {
        s.insert(key.into(), Value::from(n));
    }
    ui.add_space(4.0);
}

fn bool_row(ui: &mut egui::Ui, s: &mut Map<String, Value>, key: &str, label: &str) {
    let mut b = s.get(key).and_then(|v| v.as_bool()).unwrap_or(false);
    ui.horizontal(|ui| {
        ui.label(label);
        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
            if toggle(ui, &mut b).changed() {
                s.insert(key.into(), Value::Bool(b));
            }
        });
    });
}

fn short_path(p: &str) -> String {
    let parts: Vec<&str> = p.split(['\\', '/']).collect();
    if parts.len() > 4 {
        format!("…\\{}", parts[parts.len() - 4..].join("\\"))
    } else {
        p.to_string()
    }
}

fn human_size(n: u64) -> String {
    if n >= 1_048_576 {
        format!("{:.1} MB", n as f64 / 1_048_576.0)
    } else if n >= 1024 {
        format!("{:.0} KB", n as f64 / 1024.0)
    } else {
        format!("{n} B")
    }
}

fn write_bmp(path: &std::path::Path, img: &egui::ColorImage) -> std::io::Result<()> {
    let (w, h) = (img.size[0] as u32, img.size[1] as u32);
    let mut out = Vec::with_capacity(54 + (w * h * 4) as usize);
    out.extend(b"BM");
    out.extend((54 + w * h * 4).to_le_bytes());
    out.extend([0u8; 4]);
    out.extend(54u32.to_le_bytes());
    out.extend(40u32.to_le_bytes());
    out.extend((w as i32).to_le_bytes());
    out.extend((-(h as i32)).to_le_bytes());
    out.extend(1u16.to_le_bytes());
    out.extend(32u16.to_le_bytes());
    out.extend([0u8; 24]);
    for px in &img.pixels {
        out.extend([px.b(), px.g(), px.r(), 255]);
    }
    std::fs::write(path, out)
}

fn archive_label(path: &str) -> String {
    let parts: Vec<&str> = path.split(['\\', '/']).filter(|p| !p.is_empty()).collect();
    let n = parts.len();
    if n == 0 {
        return path.to_string();
    }
    if n >= 3 && parts[n - 1] == "bake.zip" {
        return format!("{}\\{}\\{}", parts[n - 3], parts[n - 2], parts[n - 1]);
    }
    parts[n - 1].to_string()
}

fn main() -> eframe::Result {
    let mut args: Vec<String> = std::env::args().skip(1).collect();
    let mut snapshot = None;
    if let Some(i) = args.iter().position(|a| a == "--snapshot") {
        snapshot = args.get(i + 1).map(PathBuf::from);
        let end = (i + 2).min(args.len());
        args.drain(i..end);
    }
    // One UI at a time; the same mutex name is used by the C# fallback window. Snapshot mode
    // (used to render screenshots) is allowed alongside a running window.
    let _single = if snapshot.is_none() {
        match win::acquire_single_instance("Local\\SolarTweaksLauncherUI") {
            Some(g) => Some(g),
            None => {
                win::focus_window("Solar Tweaks Reborn");
                return Ok(());
            }
        }
    } else {
        None
    };
    let vp = egui::ViewportBuilder::default()
        .with_title("Solar Tweaks Reborn")
        .with_inner_size([1180.0, 760.0])
        .with_min_inner_size([1000.0, 600.0])
        .with_icon(egui::IconData { rgba: include_bytes!("../assets/icon-64.rgba").to_vec(), width: 64, height: 64 });
    let options = eframe::NativeOptions { viewport: vp, ..Default::default() };
    eframe::run_native("solar-launcher", options, Box::new(move |cc| Ok(Box::new(App::new(cc, args, snapshot)))))
}
