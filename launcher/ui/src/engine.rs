//! Talks to solar-cli.exe (the C# engine that does the Lunar launch, auth refresh, updates and
//! game IPC). Each job is a child process; its stdout is the "@@TYPE payload" line protocol.
use std::io::{BufRead, BufReader, Write};
use std::path::PathBuf;
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::mpsc::Sender;
use std::sync::{Arc, Mutex};

#[derive(Clone, Copy, PartialEq, Eq, Debug, Hash)]
pub enum JobKind {
    Status,
    Schema,
    DryRun,
    Check,
    Launch,
    SignIn,
    SwitchAccount,
    RemoveAccount,
    /// Asks GitHub for the latest Solar Tweaks Reborn release.
    SolarUpdate,
    /// Downloads that release's installer and starts it.
    SolarInstall,
    /// Lists the Forge mods folder.
    Mods,
    /// Imports a mod into the Forge mods folder.
    ModImport,
    /// Enables or disables a Forge mod.
    ModToggle,
    /// Local background work (PowerShell), not a solar-cli command.
    Verify,
    /// Local logo/script work (PowerShell), not a solar-cli command.
    Customize,
}

pub enum Msg {
    Line(JobKind, String, String),
    Ended(JobKind, Option<i32>),
    GameOutput(String),
}

pub struct Job {
    child: Arc<Mutex<Option<Child>>>,
    stdin: Arc<Mutex<Option<ChildStdin>>>,
}

impl Job {
    pub fn answer(&self, text: &str) {
        if let Ok(mut g) = self.stdin.lock() {
            if let Some(s) = g.as_mut() {
                let _ = writeln!(s, "{text}");
                let _ = s.flush();
            }
        }
    }

    pub fn kill(&self) {
        if let Ok(mut g) = self.child.lock() {
            if let Some(c) = g.as_mut() {
                let _ = c.kill();
            }
        }
    }
}

#[derive(Clone)]
pub struct Engine {
    pub cli: PathBuf,
    pub extra_args: Vec<String>,
}

impl Engine {
    pub fn new(extra_args: Vec<String>) -> Self {
        let dir = std::env::current_exe()
            .ok()
            .and_then(|p| p.parent().map(|p| p.to_path_buf()))
            .unwrap_or_else(|| PathBuf::from("."));
        // ui\target\release\solar-launcher.exe during development, launcher\solar-launcher.exe when installed
        let mut cli = dir.join("solar-cli.exe");
        for up in ["..", "..\\..", "..\\..\\.."] {
            if cli.exists() {
                break;
            }
            cli = dir.join(up).join("solar-cli.exe");
        }
        Engine { cli, extra_args }
    }

    pub fn available(&self) -> bool {
        self.cli.exists()
    }

    pub fn start(&self, kind: JobKind, tx: Sender<Msg>, ctx: egui::Context) -> Result<Job, String> {
        self.start_with_args(kind, &[], tx, ctx)
    }

    pub fn start_with_args(
        &self,
        kind: JobKind,
        args: &[String],
        tx: Sender<Msg>,
        ctx: egui::Context,
    ) -> Result<Job, String> {
        let cmd = match kind {
            JobKind::Status => "ui-status",
            JobKind::Schema => "ui-schema",
            JobKind::DryRun => "ui-dryrun",
            JobKind::Check => "ui-check",
            JobKind::Launch => "ui-launch",
            JobKind::SignIn => "ui-signin",
            JobKind::SwitchAccount => "ui-switch",
            JobKind::RemoveAccount => "ui-remove",
            JobKind::SolarUpdate => "ui-solar-update",
            JobKind::SolarInstall => "ui-solar-install",
            JobKind::Mods => "ui-mods",
            JobKind::ModImport => "ui-mod-import",
            JobKind::ModToggle => "ui-mod-toggle",
            JobKind::Verify | JobKind::Customize => return Err("local job".into()),
        };
        let mut c = Command::new(&self.cli);
        c.arg(cmd).args(args).args(&self.extra_args).stdin(Stdio::piped()).stdout(Stdio::piped()).stderr(Stdio::null());
        if let Some(dir) = self.cli.parent() {
            c.current_dir(dir);
        }
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            // CREATE_NO_WINDOW; not killed when the UI closes, so the game keeps its IPC server.
            c.creation_flags(0x0800_0000);
        }
        let mut child = c.spawn().map_err(|e| format!("could not start {}: {e}", self.cli.display()))?;
        let stdout = child.stdout.take().ok_or("no stdout")?;
        let stdin = Arc::new(Mutex::new(child.stdin.take()));
        let child = Arc::new(Mutex::new(Some(child)));
        let child2 = child.clone();
        std::thread::spawn(move || {
            let reader = BufReader::new(stdout);
            for line in reader.lines() {
                let Ok(line) = line else { break };
                if let Some(rest) = line.strip_prefix("@@") {
                    let (t, p) = rest.split_once(' ').unwrap_or((rest, ""));
                    let _ = tx.send(Msg::Line(kind, t.to_string(), p.replace("\\n", "\n")));
                } else if !line.trim().is_empty() {
                    let _ = tx.send(Msg::Line(kind, "TEXT".into(), line));
                }
                ctx.request_repaint();
            }
            let code = child2.lock().ok().and_then(|mut g| g.as_mut().and_then(|c| c.wait().ok())).and_then(|s| s.code());
            let _ = tx.send(Msg::Ended(kind, code));
            ctx.request_repaint();
        });
        Ok(Job { child, stdin })
    }
}

/// Follows the game's output file (written by the detached game process) and forwards new lines.
pub fn tail_file(path: PathBuf, tx: Sender<Msg>, ctx: egui::Context, stop: Arc<std::sync::atomic::AtomicBool>) {
    std::thread::spawn(move || {
        use std::io::{Read, Seek, SeekFrom};
        let mut pos = 0u64;
        let mut pending = String::new();
        loop {
            if stop.load(std::sync::atomic::Ordering::Relaxed) {
                return;
            }
            if let Ok(mut f) = std::fs::OpenOptions::new().read(true).open(&path) {
                if let Ok(len) = f.metadata().map(|m| m.len()) {
                    if len > pos && f.seek(SeekFrom::Start(pos)).is_ok() {
                        let mut buf = Vec::new();
                        if let Ok(n) = f.take(1 << 20).read_to_end(&mut buf) {
                            pos += n as u64;
                            pending.push_str(&String::from_utf8_lossy(&buf));
                            while let Some(i) = pending.find('\n') {
                                let line: String = pending.drain(..=i).collect();
                                let _ = tx.send(Msg::GameOutput(line.trim_end().to_string()));
                            }
                            ctx.request_repaint();
                        }
                    }
                }
            }
            std::thread::sleep(std::time::Duration::from_millis(400));
        }
    });
}
