package com.solartweaks.engine

import org.objectweb.asm.ClassReader
import org.objectweb.asm.ClassWriter
import org.objectweb.asm.tree.ClassNode
import org.objectweb.asm.tree.MethodNode

/** Package prefixes (internal names) of classes we are willing to touch. */
val targetPrefixes = listOf("com/moonsworth/", "com/lunarclient/", "lunar/")

/** Single Minecraft classes we touch (exact internal names): the cape lookups, for Clientmetics capes. */
val targetClasses = setOf(
    "net/minecraft/client/renderer/entity/layers/LayerCape",
    "net/minecraft/client/entity/AbstractClientPlayer"
)

data class Applied(val tweak: String, val className: String, val method: String, val detail: String)

class TransformResult(val bytes: ByteArray, val applied: List<Applied>, val node: ClassNode)

/**
 * Stateless, thread-safe transform entry point (Genesis bakes/defines classes on many threads).
 * Returns null when the class is not modified.
 */
class Engine(private val config: Configuration, tweaks: List<Tweak> = allTweaks) {
    private val active = tweaks.filter { it.enabled(config) }

    fun transform(className: String?, buffer: ByteArray): TransformResult? {
        if (className == null || active.isEmpty()) return null
        if (targetPrefixes.none { className.startsWith(it) } && className !in targetClasses) return null

        val candidates = active.filter { indexOf(buffer, it.needleBytes) >= 0 }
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
