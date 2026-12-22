# Solar Launcher

A small Windows launcher for Lunar Client with the Solar Engine agent. You do not need to open Lunar's own launcher.

- **Solar Engine page.** Every module in `config.json` gets a card with an on/off switch, its options, and the description from `Configuration.kt`. Lists such as `hideButtons` are edited as chips. You can pick known names or type new ones. Unknown keys are kept. Keys that `Configuration.kt` defines but the file lacks are added with their defaults. **Verify tweaks** runs `verify.ps1` without starting the game and shows every module's match state per archive.
- **Customize page.** Pick a logo image (and optional wordmark) and run `make-logo.ps1`; choose the engine jar and `config.json`; open the overrides folder or `menu.js`. **Menu accent** picks a colour (or Lunar's blue) and writes `ACCENT` at the top of `overrides/menu.js` (a `menu.js.bak` is kept). Config presets: Recommended, Minimal (privacy only), All tweaks and Reset to defaults, plus export/import. Presets and imports write through `config.json.bak`.
- **Settings page.** Recent Lunar profiles are picked from Lunar's own profile history (version, module, profile id); branch choices come from Lunar's settings. Game directory, memory, window size, fullscreen, Java runtime (auto = Lunar's own), extra JVM/game arguments, a server to join, the Solar switch and an Advanced section with minimum memory, `enableAttach`, launcher version, asset index, canary preference and profile id.
- **Mods page (Forge).** Lists the profile's `mods\forge-<version>` folder, imports `.jar`/`.zip` mods, and enables/disables each one by adding or removing `.disabled` (changes apply on the next Forge start). The page offers **Use Forge module** when the Game module is something else. The plain C# window has the same Mods tab.
- **Accounts.** Click the account pill to list the accounts in Lunar's `accounts.json`, make another one active, remove one, reload, or add/sign in again with Microsoft. Account changes back up `accounts.json` first.
- **Launch.** Starts the game detached and streams its output to the Logs page. "Show command (dry run)" shows the exact java command with tokens hidden. It starts nothing and writes nothing. Only one launcher window runs at a time. Closing and reopening the launcher while the game is running re-attaches to it (shows PLAYING and can still open its log). A non-zero game exit code is shown and the Logs page links to the newest crash report.
- **Updates.** Uses Lunar's launch API, the same one the official launcher uses. When files are outdated it asks before downloading. Every download is checked against Lunar's SHA-1.

## Start

Double-click **`Solar Launcher.cmd`**. The first run builds everything. The C# part uses the compiler that ships with Windows. The Rust UI is built only if `cargo` is installed. Otherwise the plain C# window opens instead.

1. Sign in once in Lunar's official launcher, or use the account button (top right) and pick **Sign in with Microsoft…**.
2. Change settings on the **Solar Engine** and **Settings** pages. Launching saves them, or press **Save**.
3. Press **LAUNCH GAME**. Keep the launcher running while you play (see "Game connection" below). You can close the window: a hidden helper keeps serving the game until it exits.

## Parts

| File | What it is |
|---|---|
| `solar-launcher.exe` | Classic-Lunar style UI (Rust, egui). It never reads tokens. It runs `solar-cli.exe` for every action. |
| `solar-cli.exe` | The engine: launch API, file check/update, account refresh, game IPC, building the command. It also has a command line (below). |
| `SolarLauncher.exe` | Plain WinForms window with the same features (fallback). |
| `launcher-settings.json` | Your launch options (created on first save). |
| `cache\`, `logs\` | Cached launch manifest, hash cache, and launcher/game logs (`last-command.txt` is masked). |

## How sign-in works

The launcher uses the account that is active in Lunar's launcher (`%USERPROFILE%\.lunarclient\settings\game\accounts.json`). It refreshes the session the same way Lunar does:

- If the Minecraft token expires within 12 hours, it is refreshed with the stored Microsoft refresh token.
- The refresh goes through Microsoft, then Xbox Live/XSTS, then Minecraft. The flow is picked the way Lunar picks it (SISU, OAuth or device-code).
- The new tokens are written back to the same file, so Lunar's launcher keeps working.

The game also reads that file itself and asks the launcher over a local websocket (127.0.0.1, port 28190 and up) when it needs a refresh. This launcher answers those requests like Lunar's launcher does. Tokens are never printed or logged.

"Sign in with Microsoft…" uses a Microsoft device code: you enter a code on microsoft.com. It then adds the account to the same file.

Switch or remove an account from the account pill. Both actions copy `accounts.json` to `accounts.json.bak-<date>` first. Removing the active account makes the first remaining one active; removing the last account leaves the file with no active account.

## Command line

```
solar-cli dry-run [--lines] [--anon-api] [--offline] [--no-account]   print the command, start nothing
solar-cli check-updates [--anon-api]                                   compare files with Lunar's API (no download)
solar-cli launch                                                       launch and serve the game until it exits
solar-cli schema | config-roundtrip IN OUT | ipc-selftest | spawn-selftest
solar-cli ui-switch UUID | ui-remove UUID --accounts FILE    (account management, used by the UI)
```

While a game started here is running, `launcher\running.json` records the helper and game PIDs
and the game log, so a reopened window can attach. It is removed when the game exits.

## Limits and risks

- **Lunar updates.** This replicates Lunar launcher 3.8.7/3.8.8. If Lunar changes how the game is started or how it authenticates, launches may break until this is updated. When that happens, use the official launcher. Solar still works there through the `jvmArgs` that `enable-solar.ps1` set.
- **Terms of service.** This launcher reports itself to Lunar's API as the official launcher (same User-Agent and version). Starting Lunar outside its launcher, and with a java agent, is not something Lunar supports.
- **Using both launchers.** Microsoft refresh tokens rotate. Avoid refreshing in both launchers at the same moment.
- **Versions.** Only Lunar's classic per-version profiles are supported (1.8.9 is the tested one). The Java runtime folder is not re-hashed. UI and texture files are checked by size.

## If the game exits at startup with a JFR error

`JFR repository directory (jfr) exists, but isn't writable` followed by
`Failure when starting JFR on_create_vm_2` means the launcher, helper or game is running with a
**Low integrity** token, or the folder is genuinely not writable by your user. A Low-integrity
process cannot write `.minecraft\jfr` (or saves/screenshots/options), so the JVM stops before
Minecraft starts. This happens when the launcher was built or started from a sandboxed folder that
carries a Low mandatory label.

Start it with **`Solar Launcher.cmd`**; it raises the three launcher executables to Medium
integrity before starting. If you start `solar-launcher.exe` directly, do that once yourself:

```powershell
icacls solar-launcher.exe /setintegritylevel M
icacls solar-cli.exe /setintegritylevel M
icacls SolarLauncher.exe /setintegritylevel M
```

Then close every running launcher window and start again. The existing `jfr` folder and its
recordings can be kept.
