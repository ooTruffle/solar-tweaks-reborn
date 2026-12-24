# Solar Launcher

A small Windows launcher for Lunar Client and Badlion Client with the Solar Engine agent. You do not need to open Lunar's own launcher, and Badlion is launched through OpenBadlion.

- **Solar Engine page.** Every module in the selected engine's config (`config.json` for Lunar, `config-badlion.json` for Badlion) gets a card with an on/off switch, its options, and the description from the active `Configuration.kt`. The page follows the launch mode selected under Settings → Lunar → Client. Lists such as `hideButtons` are edited as chips. You can pick known names or type new ones. Unknown keys are kept. Keys that `Configuration.kt` defines but the file lacks are added with their defaults. In Lunar modes, **Verify tweaks** runs `verify.ps1` without starting the game and shows every module's match state per archive; Badlion mode hides it.
- **Customize page.** Pick a logo image (and optional wordmark) and run `make-logo.ps1`; choose the engine jar and `config.json`; open the overrides folder or `menu.js`. **Menu accent** picks a colour (or Lunar's blue) and writes `ACCENT` at the top of `overrides/menu.js` (a `menu.js.bak` is kept). Config presets: Recommended, Minimal (privacy only), All tweaks and Reset to defaults, plus export/import. Presets and imports write through `config.json.bak`.
- **Settings page.** Recent Lunar profiles are picked from Lunar's own profile history (version, module, profile id); branch choices come from Lunar's settings. Game directory, memory, window size, fullscreen, Java runtime (auto = Lunar's own), extra JVM/game arguments, a server to join, the Solar switch and an Advanced section with minimum memory, `enableAttach`, launcher version, asset index, canary preference and profile id. The Client card also chooses **Normal Lunar**, **OpenLunar** or **Badlion**; the Badlion block has the OpenBadlion instance/variant and the Badlion engine jar/config.
- **Mods page (Forge).** Lists the profile's `mods\forge-<version>` folder, imports `.jar`/`.zip` mods, and enables/disables each one by adding or removing `.disabled` (changes apply on the next Forge start). The page offers **Use Forge module** when the Game module is something else. The plain C# window has the same Mods tab.
- **Accounts.** Click the account pill to list the accounts in Lunar's `accounts.json`, make another one active, remove one, reload, or add/sign in again with Microsoft. Account changes back up `accounts.json` first.
- **Launch.** Starts the game detached and streams its output to the Logs page. "Show command (dry run)" shows the exact java command with tokens hidden. It starts nothing and writes nothing. Only one launcher window runs at a time. Closing and reopening the launcher while the game is running re-attaches to it (shows PLAYING and can still open its log). A non-zero game exit code is shown and the Logs page links to the newest crash report.
- **Updates.** Uses Lunar's launch API, the same one the official launcher uses. When files are outdated it asks before downloading. Every download is checked against Lunar's SHA-1.

## Start

Double-click **`Solar Launcher.cmd`**. The first run builds everything. The C# part uses the compiler that ships with Windows. The Rust UI is built only if `cargo` is installed. Otherwise the plain C# window opens instead.

1. Sign in once in Lunar's official launcher, or use the account button (top right) and pick **Sign in with Microsoft…**.
2. Change settings on the **Solar Engine** and **Settings** pages. Launching saves them, or press **Save**.
3. Press **LAUNCH GAME**. Keep the launcher running while you play (see "Game connection" below). You can close the window: a hidden helper keeps serving the game until it exits.

For Badlion, choose **Badlion** under **Settings → Lunar → Client** first. The first launch downloads an OpenBadlion bootstrap into `launcher\cache\openbadlion`, then lets Badlion fetch its own backend/client; the active account in the account pill is used for Badlion too.

## Parts

| File | What it is |
|---|---|
| `solar-launcher.exe` | Classic-Lunar style UI (Rust, egui). It never reads tokens. It runs `solar-cli.exe` for every action. |
| `solar-cli.exe` | The engine: launch API, file check/update, account refresh, game IPC, building the command. It also has a command line (below). |
| `SolarLauncher.exe` | Plain WinForms window with the Solar Engine and Mods pages (fallback; the Badlion/OpenLunar launch modes are in the Rust UI). |
| `src\OpenBadlion.cs` | Detects/downloads OpenBadlion, bridges the active account, overlays the runtime and attaches the Badlion engine. |
| `..\openbadlion-runtime\` | A current copy of OpenBadlion's runtime (MIT), overlaid over older downloaded bootstrap runtimes. |
| `..\solar-engine-badlion.jar` / `..\config-badlion.json` | The Badlion Solar Engine build and its default config. |
| `..\badlion-engine\` | Source of the Badlion Solar Engine fork (GPLv3). |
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

## Badlion (OpenBadlion)

Choose **Badlion** under **Settings → Lunar → Client**. `OpenBadlion.cs` detects an existing OpenBadlion Prism/PolyMC instance or downloads the latest published bootstrap jar from `openclient/OpenBadlion` on Codeberg into the launcher cache, then extracts and runs its `runtime/launch.js` — the same role OpenLunar mode plays for Lunar. The active launcher account is passed as `input.credentials` (with its refresh token); keep it usable in the account pill.

The published bootstrap can carry an older runtime. After extraction, the launcher overlays `openbadlion-runtime\` when the bundle lacks `solar-tweaks.js` or the Windows backend's `vendor-executable-v1` marker. This supplies the Solar Engine hook and the Windows backend's required `Badlion Client.exe`. Keep `openbadlion-runtime\` in sync with the OpenBadlion checkout.

OpenBadlion's `launch.js` strips `JAVA_TOOL_OPTIONS` from the game environment and attaches the agent itself from `openclient.properties`. The launcher writes `solarTweaks=on`, `solarTweaksJar=...` and `solarTweaksConfig=...` there using 8.3 paths (the runtime rejects spaces, `=` and `,`). The Badlion engine jar/config are separate from the Lunar engine files. The Solar Engine page follows the selected launch mode: with Badlion selected it loads the Badlion schema and `config-badlion.json`, while the Lunar modes load the Lunar schema and `config.json`. Switching modes saves the current config, reloads the other schema/config, and updates the engine-file fields and the Customize page.

On Badlion the page exposes the Badlion port's modules. `Badlion Ads & Upsells` clears the main-menu image panels, hides the Cosmetics Store/Premium UI and redirects Cosmetics to Your Cosmetics. `Local Cosmetic Unlock` synthesizes the bundled cosmetic and emote catalog into the local wardrobe and applies local equip selections through log capture even when the server refuses them. The selected type/id map is saved next to the engine config in `cosmetic-selections.properties` and restored on the next launch. The overlay is applied only after catalog refreshes or new selections, not on every tick, because repeated wardrobe rebuilds trigger the client's preset consistency logic and make a selected set flip on and off. Both are local-only; the server still adjudicates equips and other players see nothing.

Build the Badlion engine with `badlion-engine\gradlew.bat :agent:shadowJar`; `build-installer.ps1` and `deploy-test.ps1` do that automatically. Badlion mode is 1.8.9-only. Badlion's native launcher currently ignores the launcher's join-server and fullscreen options.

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
- **Badlion.** Badlion mode runs OpenBadlion's runtime and lets Badlion download its own backend/client. OpenBadlion or Badlion updates can break it. It is 1.8.9-only and relies on the active account's Microsoft refresh token. It attaches a third-party agent, which Badlion does not support; servers may treat modified clients as cheating. The Solar Engine page follows the selected launch mode (Badlion modules and config-badlion.json when Badlion is chosen). Badlion's native launcher ignores join-server and fullscreen.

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
