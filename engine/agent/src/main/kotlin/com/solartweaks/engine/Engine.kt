package com.solartweaks.engine

import org.objectweb.asm.ClassReader
import org.objectweb.asm.ClassWriter
import org.objectweb.asm.tree.ClassNode
import org.objectweb.asm.tree.MethodNode

/** Package prefixes (internal names) of classes we are willing to touch. */
val targetPrefixes = listOf(
    "com/moonsworth/", "com/lunarclient/", "lunar/",
    // anonymous inner classes for sarcioFixes (fixMinuteStatUnit, fixSkinDownloadTimeouts)
    "net/minecraft/stats/StatBase$", "net/minecraft/client/renderer/ThreadDownloadImageData$"
)

/** Single Minecraft classes we touch (exact internal names): the cape lookups, for Clientmetics capes. */
val targetClasses = setOf(
    // sarcioFixes
    "net/minecraft/client/renderer/entity/layers/LayerSpiderEyes",
    "net/minecraft/client/renderer/entity/layers/LayerWitherAura",
    "net/minecraft/client/renderer/entity/layers/LayerCreeperCharge",
    "net/minecraft/client/network/NetHandlerPlayClient",
    "net/minecraft/client/model/ModelVillager",
    "net/minecraft/client/multiplayer/GuiConnecting",
    "net/minecraft/client/renderer/entity/layers/LayerCape",
    "net/minecraft/client/entity/AbstractClientPlayer",
    "net/minecraft/client/gui/GuiPlayerTabOverlay", // clientTagsTab
    "net/minecraft/entity/EntityLivingBase",         // clientTagsNametag
    "net/minecraft/client/gui/FontRenderer",         // clientTagsFontDraw/Width
    "net/minecraft/client/renderer/entity/RendererLivingEntity", // solarNametagLogo
    "io/sentry/Sentry" // privacy.blockCrashReports
)

data class Applied(val tweak: String, val className: String, val method: String, val detail: String)

class TransformResult(val bytes: ByteArray, val applied: List<Applied>, val node: ClassNode)

/**
 * Stateless, thread-safe transform entry point (Genesis bakes/defines classes on many threads).
 * Returns null when the class is not modified.
 */
class Engine(private val config: Configuration, tweaks: List<Tweak> = allTweaks) {
    private val active = tweaks.filter { it.enabled(config) }

    /**
     * Needles indexed by their first two bytes: one pass over a class finds every tweak whose
     * needle it contains (rather than one full scan per tweak, which cost seconds at startup).
     */
    private val byBigram: Array<IntArray?> = arrayOfNulls<IntArray>(65536).also { table ->
        active.forEachIndexed { i, t ->
            require(t.needleBytes.size >= 2) { "needle of ${t.id} is too short" }
            val key = (t.needleBytes[0].toInt() and 0xff shl 8) or (t.needleBytes[1].toInt() and 0xff)
            table[key] = (table[key] ?: IntArray(0)) + i
        }
    }

    private fun candidates(className: String, buffer: ByteArray): List<Tweak> {
        val found = BooleanArray(active.size)
        var left = active.count { t -> t.classFilter?.invoke(className) != false }
        if (left == 0) return emptyList()
        active.forEachIndexed { i, t -> if (t.classFilter?.invoke(className) == false) found[i] = true } // skip these
        val skipped = found.copyOf()
        val table = byBigram
        val end = buffer.size - 1
        var p = 0
        while (p < end) {
            val list = table[(buffer[p].toInt() and 0xff shl 8) or (buffer[p + 1].toInt() and 0xff)]
            if (list != null) {
                for (i in list) {
                    if (found[i]) continue
                    val n = active[i].needleBytes
                    if (p + n.size > buffer.size) continue
                    var j = 2
                    while (j < n.size && buffer[p + j] == n[j]) j++
                    if (j == n.size) {
                        found[i] = true
                        if (--left == 0) break
                    }
                }
                if (left == 0) break
            }
            p++
        }
        return active.filterIndexed { i, _ -> found[i] && !skipped[i] }
    }

    fun transform(className: String?, buffer: ByteArray): TransformResult? {
        if (className == null || active.isEmpty()) return null
        if (targetPrefixes.none { className.startsWith(it) } && className !in targetClasses) return null

        val candidates = candidates(className, buffer)
        if (candidates.isEmpty()) return null

        val node = ClassNode()
        ClassReader(buffer).accept(node, 0) // keep frames: our edits are frame-neutral

        val applied = mutableListOf<Applied>()
        for (tweak in candidates) {
            if (!tweak.matchClass(node)) continue
            for (method in node.methods.toList()) {
                if (!tweak.matchMethod(node, method)) continue
                val detail = tweak.apply(node, method, config) ?: continue
                applied += Applied(tweak.id, node.name, method.name + method.desc, detail)
            }
        }
        if (applied.isEmpty()) return null

        val writer = ClassWriter(ClassWriter.COMPUTE_MAXS)
        node.accept(writer)
        return TransformResult(writer.toByteArray(), applied, node)
    }

    companion object {
        fun indexOf(haystack: ByteArray, needle: ByteArray): Int {
            if (needle.isEmpty()) return 0
            val first = needle[0]
            val last = haystack.size - needle.size
            var i = 0
            outer@ while (i <= last) {
                if (haystack[i] != first) { i++; continue }
                for (j in 1 until needle.size) if (haystack[i + j] != needle[j]) { i++; continue@outer }
                return i
            }
            return -1
        }
    }
}

fun MethodNode.signature() = name + desc
