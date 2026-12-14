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
    val removePromotions: Toggle = Toggle(false)
)

@Serializable
data class Toggle(val isEnabled: Boolean = false)

@Serializable
data class WindowTitle(
    /** The new window title. */
    val title: String = "Lunar Client",
    /** Keep Lunar's " <minecraft version> (<branch>)" suffix after the custom title. */
    val keepMinecraftVersion: Boolean = true,
    /** Append " (Solar Engine v...)" to the title. */
    val showEngineVersion: Boolean = false,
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
