package com.solartweaks.engine

import org.objectweb.asm.Opcodes.*
import org.objectweb.asm.Type
import org.objectweb.asm.tree.*

/**
 * One cosmetic/QoL patch.
 *
 * Matching is done purely on things that survive Lunar's per-build obfuscation:
 * string constants, invokedynamic concat recipes, method descriptors, super types.
 * Every transform is frame-neutral (constant swaps) or replaces a whole method body
 * with straight-line code, so the class can be written with COMPUTE_MAXS only and the
 * agent never has to load game classes while transforming.
 */
class Tweak(
    val id: String,
    /** Cheap pre-filter: this string must occur in the raw class bytes (constant pool). */
    val needle: String,
    val enabled: (Configuration) -> Boolean,
    val matchClass: (ClassNode) -> Boolean,
    val matchMethod: (ClassNode, MethodNode) -> Boolean,
    /** Returns a short description of what was changed, or null if nothing could be changed. */
    val apply: (ClassNode, MethodNode, Configuration) -> String?,
    /** Optional cheaper pre-filter on the class's internal name, checked before any scanning. */
    val classFilter: ((String) -> Boolean)? = null
) {
    val needleBytes: ByteArray = needle.toByteArray(Charsets.UTF_8)
}

private const val CONCAT_FACTORY = "java/lang/invoke/StringConcatFactory"
private const val DISABLED_PREFIX = "solar\$disabled\$"

private fun MethodNode.ldcStrings(): List<String> =
    instructions.filterIsInstance<LdcInsnNode>().mapNotNull { it.cst as? String }

private fun MethodNode.concatRecipes(): List<Pair<InvokeDynamicInsnNode, String>> =
    instructions.filterIsInstance<InvokeDynamicInsnNode>()
        .filter { it.bsm.owner == CONCAT_FACTORY && it.bsm.name == "makeConcatWithConstants" }
        .mapNotNull { indy -> (indy.bsmArgs.firstOrNull() as? String)?.let { indy to it } }

private fun ClassNode.hasString(s: String) = methods.any { s in it.ldcStrings() } ||
        fields.any { it.value == s }

private val MethodNode.isStatic get() = access and ACC_STATIC != 0

/** Replace the whole body with `return <value>` (or plain `return` for void). */
private fun MethodNode.overwrite(load: InsnList.() -> Unit) {
    instructions.clear()
    tryCatchBlocks?.clear()
    localVariables?.clear()
    visibleLocalVariableAnnotations = null
    invisibleLocalVariableAnnotations = null
    instructions.load()
    instructions.add(InsnNode(Type.getReturnType(desc).getOpcode(IRETURN)))
    maxLocals = Type.getArgumentsAndReturnSizes(desc).shr(2) // recomputed by COMPUTE_MAXS anyway
}

internal fun MethodNode.stubVoid() = overwrite { }

/** Strip StringConcatFactory control characters so user text can't break a recipe. */
private fun String.recipeSafe() = replace("\u0001", "").replace("\u0002", "")

val allTweaks: List<Tweak> = listOf(
    // ---------------------------------------------------------------- window title
    // Lunar's main class has a static ()String method whose concat recipe is
    // "Lunar Client \u0001" (the arg is "<mc version> (<branch>)"). Lunar moved its
    // "Starting Lunar Client" log line to another class in v2.23.39, so match on the recipe only.
    Tweak(
        id = "windowTitle",
        needle = "Lunar Client \u0001",
        enabled = { it.modules.windowTitle.isEnabled },
        matchClass = { true },
        matchMethod = { _, m ->
            m.isStatic && m.desc == "()Ljava/lang/String;" &&
                    m.concatRecipes().any { (_, r) -> r == "Lunar Client \u0001" }
        },
        apply = { _, m, cfg ->
            val wt = cfg.modules.windowTitle
            val suffix = if (wt.showEngineVersion) " (Solar Engine v$version)" else ""
            if (wt.keepMinecraftVersion) {
                val (indy, _) = m.concatRecipes().first { (_, r) -> r == "Lunar Client \u0001" }
                val recipe = "${wt.title.recipeSafe()} \u0001${suffix.recipeSafe()}"
                indy.bsmArgs = (listOf<Any>(recipe) + indy.bsmArgs.drop(1)).toTypedArray()
                "concat recipe -> \"${recipe.replace("\u0001", "<mc version>")}\""
            } else {
                val title = wt.title + suffix
                m.overwrite { add(LdcInsnNode(title)) }
                "body -> return \"$title\""
            }
        }
    ),

    // ---------------------------------------------------------------- metadata banners
    // The metadata manager registers one handler per JSON key ("blogPosts", "pinnedServers", ...).
    // Renaming the key in the registration means that part of Lunar's remote metadata is ignored.
    // modSettings / clientSettings / serverIntegration are deliberately NOT touched: those are
    // server-requested mod restrictions (e.g. Freelook bans) and removing them is out of scope.
    Tweak(
        id = "metadata",
        needle = "metadata_fallback.json",
        enabled = { it.modules.metadata.isEnabled },
        matchClass = { it.hasString("metadata_fallback.json") },
        matchMethod = { _, m -> m.ldcStrings().let { "blogPosts" in it && "pinnedServers" in it } },
        apply = { _, m, cfg ->
            val md = cfg.modules.metadata
            val keys = buildList {
                if (md.removeBlogPosts) add("blogPosts")
                if (md.removePinnedServers) add("pinnedServers")
                if (md.removeFeaturedServers) add("starServers")
                if (md.removeStoreBadge) add("storeBadge")
                if (md.removeAlerts) add("alert")
            }
            val done = mutableListOf<String>()
            m.instructions.filterIsInstance<LdcInsnNode>().forEach { ldc ->
                val s = ldc.cst as? String ?: return@forEach
                if (s in keys) {
                    ldc.cst = DISABLED_PREFIX + s; done += s
                }
            }
            val missing = keys - done.toSet()
            if (done.isEmpty() && keys.isNotEmpty()) null
            else "disabled metadata keys $done" + if (missing.isNotEmpty()) " (not found: $missing)" else ""
        }
    ),

    // ---------------------------------------------------------------- mouse polling popup
    Tweak(
        id = "removeMousePopup",
        needle = "PollingRateDetectionThread",
        enabled = { it.modules.removeMousePopup.isEnabled },
        matchClass = { it.hasString("PollingRateDetectionThread") },
        matchMethod = { _, m -> m.desc == "()V" && "PollingRateDetectionThread" in m.ldcStrings() },
        apply = { _, m, _ -> m.stubVoid(); "polling-rate detection thread no longer started" }
    ),

    // ---------------------------------------------------------------- profiles cap
    // Mod-menu profile screen: `profiles.size() < 8` (create) and `< 7`/`< 8` (button states).
    Tweak(
        id = "removeProfilesCap",
        needle = "saveNewProfile",
        enabled = { it.modules.removeProfilesCap.isEnabled },
        matchClass = { it.hasString("saveNewProfile") },
        matchMethod = { _, m -> profileCapSites(m).isNotEmpty() },
        apply = { _, m, _ ->
            val sites = profileCapSites(m)
            sites.forEach { m.instructions.set(it, LdcInsnNode(Int.MAX_VALUE)) }
            "replaced ${sites.size} profile-count limit(s) ${sites.map { it.operand }} with Integer.MAX_VALUE"
        }
    ),

    // ---------------------------------------------------------------- resource-pack overlays
    // static boolean check(String path): resource packs may only override "assets/lunar/..."
    // paths on an allow-list. Returning true lets packs re-texture Lunar's own UI/cosmetic assets
    // (purely client-side visuals).
    Tweak(
        id = "lunarOverlays",
        needle = "assets/lunar-jit/",
        enabled = { it.modules.lunarOverlays.isEnabled },
        matchClass = { true },
        matchMethod = { _, m ->
            m.isStatic && m.desc == "(Ljava/lang/String;)Z" &&
                    m.ldcStrings().let { "assets/lunar/" in it && "assets/lunar-jit/" in it }
        },
        apply = { _, m, _ -> m.overwrite { add(InsnNode(ICONST_1)) }; "texture override check -> always true" }
    ),

    // ---------------------------------------------------------------- cloth cloak option
    // The wardrobe's per-cloak "Cloth Cloak" option is Lunar+ gated by a local check in the
    // cosmetics screen backend:
    //   Optional.map(<isLunarPlus>).orElse(false).booleanValue()
    // The same check appears in three places of that class (the option's toggle handler, the
    // option list and the auto-enable when equipping a second cloth cloak). Replacing the
    // unboxed result with true lets the option behave as it does for a Lunar+ account, so the
    // game's own cloth-cloak physics can be enabled. The class is identified by the option id;
    // the Lunar+ method name and its obfuscated owner are deliberately not matched.
    Tweak(
        id = "clothCloaks",
        needle = "showClothCloaksForOthers",
        enabled = { it.modules.clothCloaks.isEnabled },
        matchClass = { it.hasString("showClothCloaksForOthers") },
        matchMethod = { _, m -> lunarPlusChecks(m).isNotEmpty() },
        apply = { _, m, _ ->
            val sites = lunarPlusChecks(m)
            for (site in sites) {
                m.instructions.insertBefore(site, InsnNode(POP))
                m.instructions.set(site, InsnNode(ICONST_1))
            }
            "the Cloth Cloak option's Lunar+ check always succeeds (${sites.size} site(s))"
        }
    ),

    // ---------------------------------------------------------------- launcher promotions
    // Game<->launcher IPC client: handler for PendingPromotionUpdatePush becomes a no-op.
    Tweak(
        id = "removePromotions",
        needle = "com/lunarclient/gameipc/promotion/v1/PendingPromotionUpdatePush",
        enabled = { it.modules.removePromotions.isEnabled },
        matchClass = { it.superName == "org/java_websocket/client/WebSocketClient" && it.hasString("lc-handshake") },
        matchMethod = { _, m -> m.desc == "(Lcom/lunarclient/gameipc/promotion/v1/PendingPromotionUpdatePush;)V" },
        apply = { _, m, _ -> m.stubVoid(); "pending-promotion push handler -> no-op" }
    ),
) + assetTweaks + privacyTweaks + lunarLogoTweaks + sarcioFixes + lunarFixes

private fun profileCapSites(m: MethodNode): List<IntInsnNode> =
    m.instructions.filterIsInstance<IntInsnNode>().filter { insn ->
        if (insn.opcode != BIPUSH || (insn.operand != 7 && insn.operand != 8)) return@filter false
        var prev = insn.previous
        while (prev != null && prev.opcode == -1) prev = prev.previous // skip labels/line numbers/frames
        val next = generateSequence(insn.next) { it.next }.firstOrNull { it.opcode != -1 }
        prev is MethodInsnNode && prev.owner == "java/util/List" && prev.name == "size" &&
                next is JumpInsnNode && next.opcode in setOf(IF_ICMPLT, IF_ICMPGE)
    }

/**
 * The `Boolean.booleanValue()` calls that unbox `Optional.map(...).orElse(false)` — the
 * client-side Lunar+ checks around a cloth-cloak option. A preceding Optional.map is required
 * so ordinary boolean unboxing in the same class is never touched.
 */
private fun lunarPlusChecks(m: MethodNode): List<MethodInsnNode> {
    val real = m.instructions.filter { it.opcode >= 0 }
    val checks = mutableListOf<MethodInsnNode>()
    for (i in real.indices) {
        val insn = real[i] as? MethodInsnNode ?: continue
        if (insn.owner != "java/lang/Boolean" || insn.name != "booleanValue" || insn.desc != "()Z") continue
        var j = i - 1
        if (j >= 0 && real[j] is TypeInsnNode && real[j].opcode == CHECKCAST) j--
        val orElse = real.getOrNull(j) as? MethodInsnNode ?: continue
        if (orElse.owner != "java/util/Optional" || orElse.name != "orElse") continue
        var mapped = false
        for (k in maxOf(0, i - 8) until i) {
            val call = real[k] as? MethodInsnNode ?: continue
            if (call.owner == "java/util/Optional" && call.name == "map") { mapped = true; break }
        }
        if (mapped) checks += insn
    }
    return checks
}
