package com.solartweaks.engine

import org.objectweb.asm.ClassReader
import org.objectweb.asm.tree.ClassNode
import org.objectweb.asm.tree.analysis.Analyzer
import org.objectweb.asm.tree.analysis.BasicVerifier
import java.io.File
import java.util.zip.ZipFile

/**
 * Offline verification: feeds every class of the given jars / Genesis bake caches through
 * exactly the same Engine the agent installs, then re-reads and bytecode-verifies (ASM
 * BasicVerifier, no class loading) every method that was changed. Never starts the game.
 *
 * usage: java -jar solar-engine-modern.jar <config.json> <jar-or-bake.zip>...
 */
object OfflineHarness {
    @JvmStatic
    fun main(args: Array<String>) {
        require(args.size >= 2) { "usage: <config.json> <jar-or-bake.zip>..." }
        val config = loadConfig(File(args[0]))
        val engine = Engine(config)
        val enabled = allTweaks.filter { it.enabled(config) }.map { it.id }
        println("Solar Engine modern v$version - offline harness")
        println("Enabled tweaks: $enabled")
        var failures = 0

        for (path in args.drop(1)) {
            val file = File(path)
            println()
            println("=== ${file.absolutePath}")
            val hits = linkedMapOf<String, MutableList<Applied>>()
            var classes = 0
            var verifyErrors = 0
            ZipFile(file).use { zip ->
                for (entry in zip.entries()) {
                    if (entry.isDirectory) continue
                    val n = entry.name
                    val internal = when {
                        n.endsWith(".class") -> n.removeSuffix(".class")
                        !n.contains('/') -> n.replace('.', '/') // Genesis bake.zip: dotted names, no extension
                        else -> continue
                    }
                    val bytes = zip.getInputStream(entry).readBytes()
                    if (bytes.size < 4 || bytes[0] != 0xCA.toByte() || bytes[1] != 0xFE.toByte()) continue
                    classes++
                    val result = try {
                        engine.transform(internal, bytes)
                    } catch (t: Throwable) {
                        println("  !! transform threw on $internal: $t"); verifyErrors++; null
                    } ?: continue
                    result.applied.forEach { hits.getOrPut(it.tweak) { mutableListOf() } += it }

                    // Re-read the produced bytes and verify every touched method.
                    val out = ClassNode().also { ClassReader(result.bytes).accept(it, 0) }
                    val touched = result.applied.map { it.method }.toSet()
                    for (m in out.methods.filter { (it.name + it.desc) in touched }) {
                        try {
                            Analyzer(BasicVerifier()).analyze(out.name, m)
                        } catch (t: Throwable) {
                            println("  !! verify failed ${out.name}.${m.name}${m.desc}: $t"); verifyErrors++
                        }
                    }
                }
            }
            println("  classes scanned: $classes, bytecode verify errors: $verifyErrors")
            for (id in allTweaks.map { it.id }) {
                val list = hits[id].orEmpty()
                val state = when {
                    id !in enabled -> "disabled in config"
                    list.isEmpty() -> "NO MATCH"
                    list.map { it.className }.distinct().size > 1 -> "MATCHED ${list.size} site(s) in MULTIPLE classes (check!)"
                    else -> "MATCHED"
                }
                println("  [$state] $id")
                list.forEach { println("      ${it.className}.${it.method}: ${it.detail}") }
            }
            failures += verifyErrors
        }
        if (failures > 0) {
            println(); println("FAILURES: $failures"); kotlin.system.exitProcess(1)
        }
    }
}
