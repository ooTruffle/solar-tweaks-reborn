package com.solartweaks.engine

import org.objectweb.asm.Opcodes.*
import org.objectweb.asm.tree.LdcInsnNode

private const val SENTRY = "io/sentry/Sentry"
private val ANALYTICS_HOSTS = setOf("https://analytics.lunarclientprod.com", "https://analytics.lunarclientdev.com")

/** Port 9 ("discard") is closed on Windows, so each request fails at once without leaving the PC. */
private const val NOWHERE = "http://127.0.0.1:9"

val privacyTweaks: List<Tweak> = listOf(
    // Sentry stays in its built-in no-op mode until init() runs: with every init() emptied,
    // captureException, breadcrumbs and attachments all go nowhere.
    Tweak(
        id = "blockCrashReports",
        needle = "OptionsConfiguration",
        enabled = { it.modules.privacy.isEnabled && it.modules.privacy.blockCrashReports },
        classFilter = { it == SENTRY },
        matchClass = { c -> c.name == SENTRY },
        matchMethod = { _, m -> m.name == "init" && m.access and ACC_STATIC != 0 && m.desc.endsWith(")V") },
        apply = { _, m, _ -> m.stubVoid(); "Sentry.init${m.desc} does nothing" }
    ),
    // Lunar's generated analytics API client keeps its base URL as a string constant.
    Tweak(
        id = "blockAnalytics",
        needle = "https://analytics.lunarclient",
        enabled = { it.modules.privacy.isEnabled && it.modules.privacy.blockAnalytics },
        matchClass = { true },
        matchMethod = { _, m -> m.instructions.any { it is LdcInsnNode && it.cst in ANALYTICS_HOSTS } },
        apply = { _, m, _ ->
            var n = 0
            m.instructions.filterIsInstance<LdcInsnNode>().filter { it.cst in ANALYTICS_HOSTS }.forEach { it.cst = NOWHERE; n++ }
            "$n analytics URL(s) -> $NOWHERE"
        }
    )
)
