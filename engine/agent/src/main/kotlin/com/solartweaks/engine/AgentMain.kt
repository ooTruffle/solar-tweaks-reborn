package com.solartweaks.engine

import java.io.File
import java.lang.instrument.ClassFileTransformer
import java.lang.instrument.Instrumentation
import java.security.ProtectionDomain
import java.util.concurrent.ConcurrentHashMap

object VersionDummy

val version: String by lazy {
    VersionDummy::class.java.classLoader?.getResourceAsStream("version.txt")?.readBytes()?.decodeToString()?.trim()
        ?: "unknown"
}

object AgentMain {
    @JvmStatic
    fun premain(arg: String?, inst: Instrumentation) {
        println("[SolarEngine] Solar Engine (modern Lunar port) v$version")
        val configFile = File(if (arg.isNullOrBlank()) "config.json" else arg)
        println("[SolarEngine] Using config file ${configFile.absolutePath} (exists: ${configFile.exists()})")
        val config = loadConfig(configFile)
        println("[SolarEngine] Configuration: $config")

        if (config.modules.assetOverrides.isEnabled) {
            LunarLogoSwap.overrides = config.modules.assetOverrides.directory
        }
        if (config.modules.clientTags.isEnabled) {
            ClientTags.configure(config.modules.clientTags.server, version)
        }

        val engine = Engine(config)
        val seen = ConcurrentHashMap.newKeySet<String>()

        inst.addTransformer(object : ClassFileTransformer {
            // All parameters nullable: the JVM passes null loader/protectionDomain for some
            // definitions, and a Kotlin non-null check there would silently skip the class.
            override fun transform(
                loader: ClassLoader?,
                className: String?,
                classBeingRedefined: Class<*>?,
                protectionDomain: ProtectionDomain?,
                classfileBuffer: ByteArray?
            ): ByteArray? {
                if (classfileBuffer == null) return null
                if (loader != null && className != null &&
                    (className.startsWith("net/minecraft/client/") || className.startsWith("com/moonsworth/lunar/"))) {
                    // Lets Clientmetics sync from the main-menu locker, before a player is rendered.
                    ClientmeticsCapes.noteGameLoader(loader)
                }
                return try {
                    val result = engine.transform(className, classfileBuffer) ?: return null
                    for (a in result.applied) {
                        val key = "${a.tweak}|${a.className}|${a.method}"
                        if (seen.add(key) || config.debug) {
                            println("[SolarEngine] ${a.tweak}: ${a.className}.${a.method}: ${a.detail}")
                        }
                    }
                    result.bytes
                } catch (t: Throwable) {
                    println("[SolarEngine] Failed to transform $className, leaving it untouched: $t")
                    null
                }
            }
        })
    }
}
