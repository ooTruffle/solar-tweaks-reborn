package com.solartweaks.engine

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.io.File

/*
 * Solar Engine (modern Lunar port).
 *
 * Only cosmetic / quality-of-life modules are present in this build. Modules from the
 * original engine that gave a gameplay advantage, misreported anything to servers or
 * anticheat, bypassed authentication, or phoned home to the (now dead) solartweaks.com
 * server were removed on purpose and are NOT configurable here.
 */

val json = Json {
    ignoreUnknownKeys = true
    encodeDefaults = true
    prettyPrint = true
}

fun loadConfig(file: File): Configuration =
    runCatching { json.decodeFromString(Configuration.serializer(), file.readText()) }
        .onFailure {
            println("[SolarEngine] Failed to load configuration from $file, using defaults: $it")
        }
        .getOrElse { Configuration() }
        .resolvePaths(file)

/** A blank asset-override directory means "overrides" next to the config file. */
private fun Configuration.resolvePaths(configFile: File): Configuration {
    val ao = modules.assetOverrides
    val dir = ao.directory.ifBlank { File(configFile.absoluteFile.parentFile, "overrides").path }
    return copy(modules = modules.copy(assetOverrides = ao.copy(directory = File(dir).absolutePath.replace('\\', '/'))))
}

@Serializable
data class Configuration(
    val modules: Modules = Modules(),
    /** Print every class a tweak touches to stdout (ends up in the game log). */
    val debug: Boolean = false
)

@Serializable
data class Modules(
    val windowTitle: WindowTitle = WindowTitle(),
    val metadata: Metadata = Metadata(),
    val removeMousePopup: Toggle = Toggle(true),
    val removeProfilesCap: Toggle = Toggle(true),
    val lunarOverlays: Toggle = Toggle(false),
    val removePromotions: Toggle = Toggle(true),
    val assetOverrides: AssetOverrides = AssetOverrides(),
    val mainMenu: MainMenu = MainMenu(),
    val clientmeticsCapes: ClientmeticsCapesModule = ClientmeticsCapesModule(),
    val clientTags: ClientTagsModule = ClientTagsModule(),
    /**
     * The wardrobe's "Cloth Cloak" option is normally Lunar+ only. This treats the account as
     * Lunar+ for that option, so it can be toggled and Lunar's own cloth-cloak physics is used.
     * The check is in the client's cosmetics UI; enabling the option sends the same cloak
     * metadata Lunar's client sends for a Lunar+ account.
     */
    val clothCloaks: Toggle = Toggle(false),
    val privacy: Privacy = Privacy(),
    val bugfixes: Bugfixes = Bugfixes()
)

/**
 * Vanilla 1.8.9 bugfixes ported from Sarcio (github.com/QuicksilverMC/Sarcio, LGPL-3.0), plus
 * [teamRemoveNull] for one Lunar handler.
 */
@Serializable
data class Bugfixes(
    /** Invisible spiders' eyes no longer leave depth writes off (things drawn through walls). */
    val spiderEyesDepth: Boolean = true,
    /** Charged creepers and withers no longer leave depth writes off. */
    val chargedMobDepth: Boolean = true,
    /** Skin and cape downloads give up after 10 seconds instead of hanging. */
    val skinDownloadTimeouts: Boolean = true,
    /** Time statistics say "min" for minutes instead of "m". */
    val minuteStatUnit: Boolean = true,
    /** No "Unable to locate sign at ..." messages in chat. */
    val hideSignDebug: Boolean = true,
    /** Villager robes are the right length. */
    val villagerRobeHeight: Boolean = true,
    /** The "Connecting to the server..." text stays above the Cancel button on tall screens (1440p). */
    val connectTextPosition: Boolean = true,
    /**
     * A team-remove packet for a team the client does not have makes Lunar's removeTeam handler
     * dereference a null team before the null check runs. Return early for a null team instead.
     */
    val teamRemoveNull: Boolean = true,
    val isEnabled: Boolean = true
)

@Serializable
data class Privacy(
    /** Never start Lunar's Sentry crash reporter, so crashes, breadcrumbs and logs are not sent. */
    val blockCrashReports: Boolean = true,
    /** Send Lunar's analytics events (analytics.lunarclientprod.com) nowhere: a closed local port. */
    val blockAnalytics: Boolean = true,
    val isEnabled: Boolean = true
)

@Serializable
data class ClientmeticsCapesModule(
    /**
     * Shows the capes uploaded to a Clientmetics server on the players it says wear them (only that
     * server's own capes). Signs in to it with the game's own Mojang session, as the Clientmetics
     * mod does, and looks up the players around you every 10 seconds. A Clientmetics cape is shown
     * instead of a Lunar cloak, as in the mod.
     */
    val server: String = "https://clientmetics.fluffykiwi.net",
    val isEnabled: Boolean = true
)

@Serializable
data class ClientTagsModule(
    /**
     * Reports this client to the ClientTag server (the one the ClientTag mod uses) and looks up
     * the players around you there, so other Solar Tweaks users and ClientTag users see a Solar
     * Tweaks tag. Signs in with the game's own Mojang session join, like the ClientTag mod does,
     * and only looks up players already on your screen.
     */
    val server: String = "https://clienttags.fluffykiwi.net",
    val isEnabled: Boolean = true
)

@Serializable
data class AssetOverrides(
    /**
     * Folder whose "assets/..." files replace Lunar's own (same relative path), e.g.
     * assets/lunar/logo/logo-32x32.png. Also holds optional menu.css / menu.js, which are
     * added to the main menu page. Blank = "overrides" next to config.json.
     */
    val directory: String = "",
    val isEnabled: Boolean = true
)

@Serializable
data class MainMenu(
    /**
     * Buttons to remove from the main menu (they stay registered inside Lunar; they are only
     * left out of what the menu page receives). Icon buttons: btnMenu, btnLocker, btnSatellite,
     * btnXboxFriends, btnOptions, btnLanguage, btnRealms, btnRewindEditor, btnReplayViewer,
     * btnFlashback, btnModMenu. Home buttons: singleplayer, multiplayer, discover, store.
     */
    val hideButtons: List<String> = listOf(
        "btnSatellite", "btnXboxFriends", "btnLanguage", "btnRealms",
        "btnRewindEditor", "btnReplayViewer", "btnFlashback", "store", "discover"
    ),
    /**
     * Home-screen cards/extras Lunar switches on through its theme "additions" list:
     * advent (Advent Calendar), discordCta (Join/Link our Discord), wrapped (year Wrapped),
     * countdown, radio, blog, santaHat.
     */
    val hideCards: List<String> = listOf("advent", "discordCta", "wrapped"),
    val isEnabled: Boolean = true
)

@Serializable
data class Toggle(val isEnabled: Boolean = false)

@Serializable
data class WindowTitle(
    /** The new window title. */
    val title: String = "Solar Tweaks Reborn",
    /** Keep Lunar's " <minecraft version> (<branch>)" suffix after the custom title. */
    val keepMinecraftVersion: Boolean = true,
    /** Append " (Solar Engine v...)" to the title. */
    val showEngineVersion: Boolean = true,
    val isEnabled: Boolean = true
)

@Serializable
data class Metadata(
    /** Blog post / news tiles on the main menu. */
    val removeBlogPosts: Boolean = true,
    /** Advertised ("pinned") servers on the multiplayer screen. */
    val removePinnedServers: Boolean = true,
    /** Featured ("star") servers pushed through metadata. */
    val removeFeaturedServers: Boolean = true,
    /** The store badge / store nag pushed through metadata. */
    val removeStoreBadge: Boolean = true,
    /** Metadata alert pop-ups (announcements). Off by default: these are sometimes real outage notices. */
    val removeAlerts: Boolean = false,
    val isEnabled: Boolean = true
)
