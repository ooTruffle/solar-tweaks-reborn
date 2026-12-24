# Solar Tweaks Reborn

Cosmetic and quality-of-life tweaks for the current Lunar Client 1.8.9: a Java agent (the Solar
Engine, ported to modern Lunar) plus a standalone launcher.

![Main menu with Solar Tweaks Reborn](docs/main-menu.webp)

- Solar branding: window title, logo and title on the main menu, a red accent, cleaned-up menu,
  and a loading-screen background made from the overlay pack's panorama.
- Clientmetics capes next to your Lunar cloaks in the locker.
- Vanilla 1.8.9 bugfixes from [Sarcio](https://github.com/QuicksilverMC/Sarcio): no see-through
  rendering after spider eyes or charged creepers and withers, skin downloads that time out instead
  of hanging, "min" for minutes in statistics, no "Unable to locate sign" chat spam, villager
  robes the right length, and connecting text that no longer hides behind Cancel on 1440p screens.
- A guard for Lunar's `Scoreboard.removeTeam` crash: Hypixel's team-removal packets for teams the
  client does not have no longer throw a null-pointer exception.
- Solar Tweaks players are tagged through the ClientTag server: the Solar logo on their nametag and
  in the tab list, Lunar's logo for everyone else.
- No crash reports or analytics sent to Lunar; no blog posts, promotions or store badges, and no
  Shop button or Lunar+ prompt in the wardrobe.
- The wardrobe's **Cloth Cloak** option, Lunar's own cloak physics, can be enabled without Lunar+:
  the `clothCloaks` tweak (off by default) removes the client-side Lunar+ check for that option.
  When the option is on, the client sends the same cloak metadata a Lunar+ account sends.
- The launcher is for Minecraft 1.8 only, lets you pick its accent colour, and checks GitHub for a
  new release each time it opens (Settings → Launcher → Updates, or the banner on the home page, updates in
  one click).
- Forge profiles get a **Mods** page: import `.jar`/`.zip` mods, and enable or disable each one
  (`.jar` ↔ `.jar.disabled`) in the profile's Forge mods folder.
- Optional **OpenLunar** launch mode (Settings → Lunar → Client): the launcher runs an
  [OpenLunar](https://codeberg.org/openclient/OpenLunar) instance directly, with the Solar Engine
  attached, as a separate option to the normal Lunar launch — no Prism or other launcher involved.
  The launcher downloads OpenLunar itself from its checksum-verified Codeberg releases (or reuses an
  existing Prism/PolyMC instance); Lunar and its Java runtime download on first run.
- Optional **Badlion** launch mode (Settings → Lunar → Client): the launcher runs
  [OpenBadlion](https://codeberg.org/openclient/OpenBadlion) with the Badlion Solar Engine attached,
  as a separate option to the normal Lunar launch. The launcher downloads OpenBadlion itself from
  its checksum-verified Codeberg releases (or reuses an existing OpenBadlion instance).

It is cosmetic and QoL only: no gameplay advantages. Not affiliated with Lunar Client, Mojang or Microsoft.

## Install

1. Install [Lunar Client](https://www.lunarclient.com) and sign in once.
2. Download `SolarTweaksRebornSetup-<version>.exe` from
   [Releases](https://github.com/ooTruffle/solar-tweaks-reborn/releases) and run it. It installs for
   your Windows user only (no admin) into `%LOCALAPPDATA%\Programs\Solar Tweaks Reborn`, with Start
   menu and desktop shortcuts.
3. Open **Solar Tweaks Reborn**, pick your account and press Play.

<img src="docs/installer.png" alt="The installer" width="450">

Uninstall from Windows' *Installed apps*. Your Lunar install and accounts are not touched.
Installing a newer version over an older one keeps your `config.json`, launcher settings, and files
you changed (for example `overrides/menu.js`, `overrides/menu.css` or a custom logo); unedited files
are refreshed. From 1.1.0 on, the launcher offers new releases itself.

### Using the Lunar launcher instead

The agent also runs from Lunar's own launcher. `enable-solar.ps1` adds it to
`%USERPROFILE%\.lunarclient\settings\launcher.json` (`settings.jvmArgs`), which some launcher builds
only show in advanced mode:

1. Fully quit the Lunar launcher, including from the system tray.
2. Run `powershell -ExecutionPolicy Bypass -File .\enable-solar.ps1` from the install folder
   (it backs up `launcher.json` first and keeps any other JVM arguments you have).
3. Launch normally from the launcher.
4. Check the game log for `[SolarEngine]` lines.

To undo it, run the same script with `-Remove`.

### Forge mods

When the launcher's Game module is `forge`, the **Mods** tab manages the profile's Forge mods folder
(for 1.8.9: `%USERPROFILE%\.lunarclient\profiles\1.8\mods\forge-1.8.9`):

- **Import** copies a `.jar`/`.zip` into that folder and leaves it enabled. Importing the same file
  name again replaces it and removes a disabled copy, so Forge never sees two copies of a mod.
- **Enable / disable** renames the file to or from `name.jar.disabled` / `name.zip.disabled`; Forge
  ignores the `.disabled` files. The launcher's **Use Forge module** button switches the Game module
  when it is not forge yet.
- Changes apply the next time Forge starts. The plain C# launcher window has the same **Mods** tab.

### Badlion (OpenBadlion)

In **Settings → Lunar → Client**, pick **Badlion** and press **LAUNCH GAME**. On the first launch the
launcher fetches the latest OpenBadlion bootstrap from its Codeberg release (checksum-verified), sets
up a managed instance under `launcher\cache\openbadlion\...`, and lets Badlion download its own
backend and client files on first run. Set an OpenBadlion instance folder to reuse an existing
OpenBadlion instance instead, or turn off automatic download. The default `badlionVariant` is
`badlion-1.8-badlion`; `badlion-1.8-badlion-optifine` is also available.

The Badlion engine files are `solar-engine-badlion.jar` and `config-badlion.json`. The launcher
writes the agent selection into the instance's `openclient.properties` (`solarTweaks=on`), because
OpenBadlion's runtime reads the agent from there rather than from `JAVA_TOOL_OPTIONS`. It bundles an
updated `openbadlion-runtime` and overlays it into the extracted OpenBadlion runtime when needed;
this supplies the Solar Engine hook and the Windows backend's required `Badlion Client.exe`. The
Badlion engine source is in `badlion-engine/` (GPLv3).

The active account from the account pill is used for Badlion; it must have a usable Microsoft
refresh token. The Solar Engine page follows the selected client: with Badlion chosen it edits
`config-badlion.json` using the Badlion engine's schema, while the Lunar modes edit `config.json`.
The engine jar/config paths stay under Settings → Lunar → Client. Badlion's
native launcher currently ignores the join-server and fullscreen options. With Badlion selected,
the Solar Engine page can enable **Local Cosmetic Unlock** (the full local cosmetic/emote catalog
and local equip overlay; off by default in the bundled config) and **Badlion Ads & Upsells**
(main-menu ad panels plus the Cosmetics Store/Premium UI; Cosmetics opens on Your Cosmetics).
Local selections are saved next to the engine config in `cosmetic-selections.properties` and
reapplied on the next launch. These are local-only: the server remains authoritative and other
players do not see local items or equips. Badlion's own client is not designed for third-party Java
agents; use at your own risk and follow server rules.

## What's in this repo

| Path | What it is |
|---|---|
| `engine/` | The Solar Engine agent (Kotlin + ASM), with its history from the `modern-lunar` branch. |
| `badlion-engine/` | The Badlion-compatible Solar Engine fork (Kotlin + ASM, GPLv3) used by Badlion mode. |
| `openbadlion-runtime/` | OpenBadlion's runtime (MIT), overlaid into its extracted bootstrap for Solar Engine and Windows backend support. |
| `solar-engine-badlion.jar` / `config-badlion.json` | Badlion engine build and its default configuration. |
| `launcher/` | The launcher: `solar-cli.exe` / `SolarLauncher.exe` (C#) and the `solar-launcher.exe` window (Rust, `launcher/ui`). |
| `installer/` | The Windows installer and `build-installer.ps1`, which builds everything into one setup exe. |
| `overrides/` | Menu script and styles (`menu.js`, `menu.css`) and the asset overrides (logos, icons, backgrounds). |
| `config.json` | Default engine config. |
| `verify.ps1` | Offline check of your *current* Lunar install. It never starts the game. Run it after Lunar updates. |
| `make-logo.ps1` / `import-overlay.ps1` | Write a logo pack / an overlay pack's assets into `overrides/`. |
| `test/` | The JVM link/verify smoke tests and a test config with everything on. |
| `deploy-test.ps1` | Builds the engine and launcher and copies them into the separate test runtime (keeping its settings). |

## Credits

- Solar Engine and Solar Tweaks: the original projects this is built on
  ([Solar-Engine](https://github.com/FreeWaY006/Solar-Engine), GPL-3.0).
- Red menu backgrounds and icons: the *Solar_Tweaks_Overlay* pack (`Overlay For ST [Icons]`) by
  redefault, used with permission.
- Bugfixes (`bugfixes.*`): ported from [Sarcio](https://github.com/QuicksilverMC/Sarcio) by
  QuicksilverMC (LGPL-3.0), rewritten as Solar Engine bytecode edits in `SarcioFixes.kt`;
  `bugfixes.teamRemoveNull` is a Solar Engine guard for Lunar's own `Scoreboard.removeTeam` handler.
- OpenLunar launch mode: runs an [OpenLunar](https://codeberg.org/openclient/OpenLunar) instance
  (MIT) directly; the launcher acts as OpenLunar's bootstrap and attaches the Solar Engine.
- Badlion launch mode: runs an [OpenBadlion](https://codeberg.org/openclient/OpenBadlion) runtime
  (MIT) directly, with a Badlion-compatible Solar Engine fork (GPLv3, source in `badlion-engine/`).

## Tweaks (config keys)

| Key | Default | What it does | Status on your install |
|---|---|---|---|
| `windowTitle` | on | Custom window title (`title`). `keepMinecraftVersion` keeps Lunar's " 1.8.9 (branch)" suffix. `showEngineVersion` appends the engine version. | matched |
| `metadata.removeBlogPosts` | on | Removes the blog/news tiles on the main menu | matched |
| `metadata.removePinnedServers` | on | Removes advertised (pinned) servers in Multiplayer | matched |
| `metadata.removeFeaturedServers` | on | Removes featured ("star") servers pushed via metadata | matched |
| `metadata.removeStoreBadge` | on | Removes the store badge nag pushed via metadata | matched |
| `metadata.removeAlerts` | **off** | Removes metadata alert pop-ups. These are sometimes real outage notices. | matched |
| `removeMousePopup` | on | Stops the mouse polling-rate detection thread and its popup | matched |
| `removeProfilesCap` | on | Removes the 8-profile limit in the mod-menu profile screen | matched (3 sites) |
| `lunarOverlays` | off | Lets resource packs re-texture Lunar's own `assets/lunar/...` (client-side visuals only) | matched |
| `removePromotions` | on | Ignores launcher-pushed "pending promotion" popups in-game | matched |
| `assetOverrides` | on | Files in `overrides/assets/...` replace Lunar's own file at the same path (logo, icons, textures, sounds, and the menu page's own `assets/...`). Also adds `overrides/menu.css` / `menu.js` to the main-menu page. `directory` blank = `overrides` next to `config.json`. | matched (Genesis loader + menu UI handler) |
| `mainMenu.hideButtons` | Satellite, XboxFriends, Language, Realms, RewindEditor, ReplayViewer, Flashback, store, discover | Leaves these buttons out of what the menu page receives. They stay registered inside Lunar, because removing them there crashes Lunar's menu code. Other keys: `btnMenu`, `btnLocker`, `btnOptions`, `btnModMenu`, `singleplayer`, `multiplayer`. | matched (3 menu models; `MULTIPLE classes` is expected) |
| `mainMenu.hideCards` | advent, discordCta, wrapped | Removes home-screen extras Lunar enables through its theme `additions` list. Other values: `countdown`, `radio`, `blog`, `santaHat`. | matched |
| `clientTags` | on | Reports Solar Tweaks to the ClientTag server (`server`, default `https://clienttags.fluffykiwi.net`) and puts the Solar Tweaks logo beside the nametag and in the tab list for players around you who report it; Lunar's own logo is kept for everyone else. | matched (tab list + nametag) |
| `clothCloaks` | off | Lets the wardrobe's per-cloak "Cloth Cloak" option be toggled without Lunar+. The check is in the client's cosmetics UI; this uses Lunar's own cloth-cloak physics rather than a custom renderer. | matched (3 sites) |
| `privacy.blockCrashReports` | on | Lunar's Sentry crash reporter never starts, so crashes, breadcrumbs and log attachments are not sent. | matched (Genesis jar, bakes) |
| `privacy.blockAnalytics` | on | Lunar's analytics client (`analytics.lunarclientprod.com`) is pointed at a closed local port, so its events never leave the PC. | matched (`lunar.jar`, bakes) |
| `debug` | off | Logs every transform, not just the first one | – |
| `bugfixes.spiderEyesDepth` | on | Invisible spiders' eyes no longer leave depth writes off (Sarcio) | matched (bakes) |
| `bugfixes.chargedMobDepth` | on | Charged creepers and withers no longer leave depth writes off (Sarcio) | matched (bakes) |
| `bugfixes.skinDownloadTimeouts` | on | Skin and cape downloads give up after 10 s (Sarcio) | matched (bakes) |
| `bugfixes.minuteStatUnit` | on | Statistics say "min" for minutes (Sarcio) | matched (bakes) |
| `bugfixes.hideSignDebug` | on | No "Unable to locate sign at ..." chat messages (Sarcio) | matched (bakes) |
| `bugfixes.villagerRobeHeight` | on | Villager robes are the right length (Sarcio) | matched (bakes) |
| `bugfixes.connectTextPosition` | on | "Connecting to the server..." stays above the Cancel button on 1440p and other tall screens (Sarcio) | matched (bakes) |
| `bugfixes.teamRemoveNull` | on | A team-removal packet for an unknown team no longer throws in Lunar's `Scoreboard.removeTeam` handler (Hypixel) | matched (bakes) |

"Matched" means the offline harness found the tweak's target in the archive that holds its class (the
1.8.9 Genesis bakes and/or `lunar.jar`); `NO MATCH` in an archive that does not hold that class is
normal, and a tweak is broken only if it matches nowhere. Every changed method passed the ASM verifier.
`test/Link.java` can additionally load changed classes into an isolated JVM loader and force
HotSpot's link-time bytecode verification without running `<clinit>` or game code.


### Custom logo

`make-logo.ps1` writes a logo pack into `overrides/` from one image:

```
powershell -ExecutionPolicy Bypass -File .\make-logo.ps1 -Image C:\path\my-logo.png
powershell -ExecutionPolicy Bypass -File .\make-logo.ps1 -Image my-logo.png -Wordmark my-banner.png
powershell -ExecutionPolicy Bypass -File .\make-logo.ps1 -Remove
```

It writes every size Lunar uses, without stretching: `logo/logo-*.png`, the animated main-menu logo
and its holiday variants, the 22px icon, and the two SVGs (your image embedded). Lunar's star
animation frames are blanked unless you pass `-KeepStars`. The wide "logo + Lunar Client" banners
are only replaced if you pass `-Wordmark`. Any other file can be replaced by hand: put it at
`overrides/assets/<same path as inside lunar.jar>`.

### In-game overlay assets

`overrides/assets/lunar` now also carries the changed visual assets from the
`Solar_Tweaks_Overlay` pack (`Overlay For ST [Icons]`, by redefault#4883): red-tinted menu
backgrounds, the re-coloured icon sheet and red/white icon and logo variants. The pack's
`assets/lunar/lang/lunar/en_US.json` was deliberately **not** imported: it renames several Lunar
features to cheat names, which is outside this project's cosmetic scope. The pack has no licence
file; it is included here with the author's permission. The pack only covers
Lunar's `assets/lunar/...` files; the modern web menu's own `/assets/bg.png` background and the
`menu.js` logo (`/assets/solar/logo.png`) are separate and were not replaced (the main-menu logo
is still the white Solar logo).

`import-overlay.ps1` repeats that import for this or another pack:

```powershell
powershell -ExecutionPolicy Bypass -File .\import-overlay.ps1 -Zip "C:\path\pack.zip"
powershell -ExecutionPolicy Bypass -File .\import-overlay.ps1 -Zip "C:\path\pack.zip" -ListOnly
```

It writes only files that are under `assets/`, exist in the current `lunar.jar`, differ
(pixel-wise for PNGs) from Lunar's own copy, and are not under `assets/lunar/lang/` (unless you pass
`-IncludeLanguage`). Existing files at those paths are replaced. PNGs whose dimensions differ from
Lunar's are fitted to Lunar's dimensions: this pack had 480×480 backgrounds, one 128×128 animated
logo, a 32×32 24px logo, a 52×52 50px icon and one empty/wrong-size cart image; the empty cart
image is skipped. Nothing outside `overrides/` is changed.

Some of the logo files are now the pack's versions. Running `make-logo.ps1` again restores the
generated logo set; `make-logo.ps1 -Remove` removes the logo files it manages (including the
overwritten ones). `overrides/menu.js` now uses the pack's red, `#e74c3c`, as `ACCENT`; change it
in the launcher's **Customize → Menu accent** if you prefer another colour or Lunar's blue.

### Clientmetics capes

`clientmeticsCapes` (on by default) shows the capes uploaded to the Clientmetics server
(`server`, default `https://clientmetics.fluffykiwi.net`) on the players it says wear them, your
own included. It shows only that server's own capes, no other client's.
- **Sign-in:** Solar signs in the way the Clientmetics mod does, with a Mojang session join made
  through the game's own session service. The access token goes only to Mojang; the Clientmetics
  server gets your name and a random server id.
- **Lookups:** players are looked up every 10 seconds while they're rendered (and a few seconds
  after a new one appears). PNGs are checked against the SHA-256 the server gives.
- **Drawing:** animated capes play at their fps, and recolourable capes show in their uploaded
  colours. A Clientmetics cape is shown instead of a Lunar cloak, as in the mod. A Lunar cloak that
  Lunar draws with its own renderer may still win.
- **Engine scope:** cape lookups also touch Minecraft's `LayerCape` and `AbstractClientPlayer`.
- **Log:** problems are logged once each as `[SolarEngine] clientmeticsCapes: ...`.
- **Picking a cape:** in Lunar's locker, the **Cloaks** list ends with a card for each cape the
  server lets you wear, marked with the Clientmetics icon, with a preview (animated ones play). Click one to
  wear it and click it again to take it off. A cape's variants share its card, as in the mod's
  wardrobe: the dots at its top right pick which one the card shows (and you wear, if you wear
  that cape). A pick goes to the server with the next sync, within
  about 3 seconds, the same way the mod's wardrobe sets it, and it is drawn instead of any Lunar
  cloak. The engine gives the list component in Lunar's UI script a small hook as the file is
  served (`SolarHooks.solar$script`). If that hook can't be placed after a Lunar update, a
  **Clientmetics capes** button (bottom left) appears instead. The cards live in `overrides/menu.js` and talks to the engine through
  `/solar/clientmetics/...` paths in Lunar's web UI, so it needs both `clientmeticsCapes` and
  `assetOverrides` on. Recolours and 3D items aren't in it.

### Solar Tweaks client tag

`clientTags` (on by default) tells the ClientTag server (`server`, default
`https://clienttags.fluffykiwi.net`) that you're on Solar Tweaks, and looks up the players around
you there, so other Solar Tweaks users and ClientTag users see the Solar Tweaks tag.
- **Sign-in:** same as the ClientTag mod: a Mojang session join made through the game's own session
  service, then `POST /v1/login`. The access token goes only to Mojang; the server gets your name
  and a random server id.
- **Reporting:** `POST /v1/sync` every 30 seconds and a few seconds after a new player appears,
  with `clients: ["solartweaks"]`; ClientTag then shows our Solar Tweaks icon in place of the
  Lunar one. It stays present while the tab list or a nametag is on
  screen, and leaves the server after a minute without either (the server also expires it after
  90 seconds).
- **Lookups:** only players already in the tab list or near you are sent, and their answers are
  replaced whenever the player list changes. `/v1/leave` is sent when the game closes.
- **Drawing:** players the server says run Solar Tweaks get the Solar Tweaks logo where Lunar would
  draw its own logo, next to the nametag and in the tab list. Lunar players keep Lunar's logo. The
  logo comes from `branding/solar-logo-red.png` (compiled into the agent as `solar-tweaks-red.png`)
  and is drawn white by `LunarLogoSwap`, which swaps Lunar's logo texture and tint only while it
  draws one of those players' labels. When `assetOverrides` replaces Lunar's logo files, Lunar
  players still get Lunar's original logo from `lunar.jar`. The hooks are in `RendererLivingEntity`
  (the nametag addition and the label method that calls it) and the tab-list helper in `lunar.jar`.
- **Log:** problems are logged once each as `[SolarEngine] clientTags: ...`.

The ClientTag server and mod need the matching `solartweaks` client id (the ClientTag repo's side
of this change); until that server is redeployed it drops the id, so other users won't see the tag.

### Solar Tweaks logo (installed)

`branding/` holds the Solar Tweaks logo rendered from the launcher's `logo.svg` (GPL-3, same
project): `solar-logo-white.png` (used for the generated in-game logo pack and the main-menu logo)
and `solar-logo-red.png` (used for the logo next to tagged players' names, drawn white).
- In-game textures: `make-logo.ps1 -Image branding/solar-logo-white.png` (already run).
- Main-menu logo: Lunar's page builds it into its own code as an inline SVG, so `menu.js` swaps
  it for `overrides/assets/solar/logo.png` (setting `LOGO`) and hides the star layers. If that
  file is missing, Lunar's logo comes back.
- To go back to the red version, copy `solar-logo-red.png` over `overrides/assets/solar/logo.png`
  and re-run `make-logo.ps1` with it.

### Main menu cleanup

- `mainMenu.hideButtons` / `hideCards` (above) remove the Store and Discover buttons, the icon
  buttons, and the Join Discord / Advent Calendar / Wrapped cards.
- `metadata` removes blog/news tiles, advertised servers and the store badge. `removePromotions`
  stops promotion pop-ups.
- `overrides/menu.js` hides the coins pill, the gifts pill and the Gift Gauntlet (with its podium).
  No Java switch controls these, so the script finds them by their text (the coins pill by its gold
  colour). Each one can be switched off at the top of the file.
- The same file has optional cosmetic settings at the top: `HIDE.promoBadges` hides small
  NEW/SALE/% OFF tags, `HIDE.lunarPlus` hides "Get/Upgrade to Lunar+" upsells, `ACCENT` recolours
  Lunar's sky-blue accent palette (default Solar red `#e74c3c`; set it to `null` for Lunar's blue), and
  `BACKGROUND` swaps the main-menu background for an image served from `overrides/assets/...`
  (set it to `null` for Lunar's own background; a missing image falls back automatically).
  The launcher's **Customize → Menu accent** colour picker edits `ACCENT` for you (or sets it to
  `null` for Lunar blue).
- The launcher's **Customize** page runs `make-logo.ps1` for you, stores the engine jar and config
  paths, and can apply config presets or import/export `config.json`.
- `menu.js` also re-centres the logo and buttons (`STACK_CENTER`, where the middle of the
  group sits as a fraction of the window height; 0.5 is dead centre). Lunar positions them as if
  the removed cards were still underneath. Set it to `null` to keep Lunar's position.
- `menu.js` shows "Solar Tweaks Reborn" wherever Lunar's web UI says "Lunar Client" (the menu
  footer, pause and settings screens). Change `BRAND` at the top of the file, or set it to `""`
  to keep Lunar's name.
- `overrides/menu.css` is for any extra CSS you want.

In `verify.ps1` output, each tweak only appears in the archive that holds its class: `assetOverrides`
matches in the Genesis jar, while `assetOverridesUi` and `menuCss` match in `lunar.jar`. A `NO MATCH`
next to an archive that doesn't hold the class is normal. A tweak is broken only if it has
`MATCHED` nowhere.

## Not carried over from the original engine

Dropped on purpose (out of scope: these give an advantage, mislead servers or anticheat, bypass
authentication, or phone home):

- **FPS Spoof**: misreports FPS.
- **Allow Cracked Accounts**: bypasses authentication.
- **Privacy** (blocked Lunar's process-list / hosts-file reports): this disables part of Lunar's
  anti-cheat telemetry.
- **Metadata "Remove Mod Bans (Freelook)" / Remove Forced Mod Settings / Remove Forced Client Settings**:
  these evade restrictions that servers request (for example Freelook bans).
- **Remove Fake Level Head**: exposes nicked players on Hypixel, which is an information advantage.
- **Client brand rewrite** (`ClientBrandRetriever` → "solartweaks..."): changes what servers are told.
- **Launch telemetry** to `server.solartweaks.com`. That domain is dead and now serves a parking/ad page.
- Websocket URL override and Cape System (redirect Lunar's asset/cosmetic traffic to third-party servers),
  server-notification hook, custom commands, packet debug: not cosmetic, or relied on game→agent callbacks.

Not ported because modern Lunar changed:

- **Discord Rich Presence**: modern Lunar no longer runs Discord IPC in the game JVM; the launcher
  handles it (launcher setting `discordRichPresence`).
- **Change Mod Text (FPS/CPS/Reach/AutoGG/LevelHead)** and **Toggle Sprint text**: these are now localisation
  keys resolved through `lunar-lang.jar`. Swapping the keys would break the lookup, so they were not ported.
- **Nick hider text**: Lunar now has its own "ownName" setting for this.
- **Hurt camera multiplier**: Lunar now has its own hurt-shake intensity setting.
- No dedicated Lunar+ upsell nag was found beyond the metadata `storeBadge` and promotion pushes.

## Risks and caveats

- **Lunar updates can break matchers.** The matchers use strings, concat recipes and method descriptors,
  not obfuscated names, so they already work across several builds. After an update, run
  `verify.ps1`. Any `NO MATCH` means that tweak silently does nothing. The game still runs, because a
  tweak that doesn't match is simply skipped and transform errors leave the class untouched.
- **Not tested in a live game.** No game was launched, so the visible effect of each tweak has not been
  confirmed in-game. In particular, it is unconfirmed that hiding blog posts, pinned servers or star
  servers leaves an empty space rather than a placeholder, and that the profile-cap change also covers
  importing profiles.
- **Lunar ToS / integrity.** Lunar's terms prohibit modifying the client. Using any agent is at your
  own risk and could in principle get your Lunar account (cosmetics) actioned. No integrity or
  `-javaagent` detection was found in the current jars. One class reads JVM input arguments, but only to
  build its GC diagnostic log. However, Lunar can add detection at any time, and your JVM arguments,
  including the `-javaagent` path, may appear in crash reports or diagnostics sent to Lunar. The
  `clothCloaks` tweak itself only changes a client-side check, but the option it unlocks is Lunar's
  own per-cloak cosmetic option: once you turn it on, the client sends that cloak metadata the same
  way a Lunar+ account does. None of the other tweaks change what servers see.
- The agent only rewrites constants or replaces small method bodies. It never loads game classes while
  transforming and never calls back into its own code from game code. Its bundled ASM, Kotlin and
  kotlinx libraries are relocated, so they cannot clash with Genesis's ASM or a Fabric mod's Kotlin.

## Re-checking / rebuilding

```powershell
# offline check against your current install (latest bake cache + lunar.jar)
powershell -ExecutionPolicy Bypass -File .\verify.ps1            # add -AllCaches for every cache
# rebuild from source
cd engine; $env:JAVA_HOME='<path to a JDK 17>'; .\gradlew.bat :agent:shadowJar
# the installer (engine + launcher + setup exe) into dist\
powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -Version 1.0.0 -JavaHome <path to a JDK 17>
```

License: GPL-3.0 (see `engine/LICENSE.md`). This is a modified version of Solar Engine.
The changes are listed in the git history of branch `modern-lunar`.
