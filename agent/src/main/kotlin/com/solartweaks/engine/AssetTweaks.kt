package com.solartweaks.engine

import org.objectweb.asm.ClassReader
import org.objectweb.asm.MethodVisitor
import org.objectweb.asm.Opcodes.*
import org.objectweb.asm.tree.*

/*
 * Asset overrides (custom logo etc.), menu CSS/JS injection, and main-menu button cleanup.
 * All client-side visuals only.
 *
 * The real logic lives in SolarHooks.java. Its compiled methods (with their own stack map
 * frames) are copied into the patched Lunar class, so game code never references agent
 * classes. The call sites we add are either straight-line or carry one explicit full frame.
 */

private const val HOOKS = "com/solartweaks/engine/SolarHooks"
private const val STR = "java/lang/String"

private object HookTemplate {
    private val methods: List<MethodNode> by lazy {
        val bytes = HookTemplate::class.java.classLoader
            .getResourceAsStream("$HOOKS.class")!!.use { it.readBytes() }
        ClassNode().also { ClassReader(bytes).accept(it, 0) }.methods.filter { it.name.startsWith("solar\$") }
    }

    /** Copy every solar$ helper into [target] once, rewriting calls between helpers to the new owner. */
    @Synchronized
    fun installInto(target: ClassNode) {
        if (target.methods.any { it.name == "solar\$file" }) return
        for (m in methods) {
            val copy = MethodNode(
                ACC_PRIVATE or ACC_STATIC or ACC_SYNTHETIC, m.name, m.desc, null,
                m.exceptions?.toTypedArray()
            )
            m.accept(object : MethodVisitor(ASM9, copy) {
                override fun visitMethodInsn(op: Int, owner: String?, name: String?, desc: String?, itf: Boolean) =
                    super.visitMethodInsn(op, if (owner == HOOKS) target.name else owner, name, desc, itf)
            })
            target.methods.add(copy)
        }
    }
}

/** Insert [code] at the very start of the method, but inside a try-block that starts at offset 0. */
private fun MethodNode.prepend(code: InsnList) {
    val first = instructions.first
    if (first is LabelNode) instructions.insert(first, code) else instructions.insert(code)
}

private fun Configuration.overridesDir() = modules.assetOverrides.directory

private val MethodNode.isStaticMethod get() = access and ACC_STATIC != 0
private val MethodNode.isAbstractMethod get() = access and (ACC_ABSTRACT or ACC_NATIVE) != 0

private fun ClassNode.instanceMethod(name: String, desc: String) =
    methods.firstOrNull { it.name == name && it.desc == desc && !it.isStaticMethod && !it.isAbstractMethod }

/** The Web UI file system handler's "build payload from (path, stream)" method. */
private fun payloadBuilder(node: ClassNode, onRequest: MethodNode): MethodNode? {
    val payload = onRequest.desc.substringAfter(')')
    return node.methods.firstOrNull {
        it.desc == "(Ljava/lang/String;Ljava/io/InputStream;)$payload" && !it.isStaticMethod && !it.isAbstractMethod
    }
}

private fun ClassNode.onRequest() = methods.firstOrNull {
    it.name == "onRequest" && it.desc.startsWith("(Ljava/lang/String;)L") && !it.isStaticMethod && !it.isAbstractMethod
}

private fun ClassNode.isWebFileSystem() = "com/moonsworth/webosr/handler/FileSystem" in interfaces

val assetTweaks: List<Tweak> = listOf(
    // ------------------------------------------------ Genesis class loader resource lookups
    // Everything Lunar loads with getResource*/the vanilla resource manager from lunar.jar
    // (textures, logos, svgs, sounds, json) goes through this URLClassLoader. A file at
    // <overrides>/assets/<same path> wins over the packaged one.
    Tweak(
        id = "assetOverrides",
        needle = "java/net/URLClassLoader",
        enabled = { it.modules.assetOverrides.isEnabled },
        matchClass = { c ->
            c.superName == "java/net/URLClassLoader" && c.name.startsWith("com/moonsworth/lunar/genesis/") &&
                    c.instanceMethod("findResource", "(Ljava/lang/String;)Ljava/net/URL;") != null &&
                    c.instanceMethod("getResourceAsStream", "(Ljava/lang/String;)Ljava/io/InputStream;") != null
        },
        matchMethod = { c, m ->
            m === c.instanceMethod("findResource", "(Ljava/lang/String;)Ljava/net/URL;") ||
                    m === c.instanceMethod("getResourceAsStream", "(Ljava/lang/String;)Ljava/io/InputStream;")
        },
        apply = { c, m, cfg ->
            HookTemplate.installInto(c)
            val (helper, type) = if (m.name == "findResource")
                "solar\$url" to "java/net/URL" else "solar\$stream" to "java/io/InputStream"
            val skip = LabelNode()
            m.prepend(InsnList().apply {
                add(LdcInsnNode(cfg.overridesDir()))
                add(VarInsnNode(ALOAD, 1))
                add(MethodInsnNode(INVOKESTATIC, c.name, helper, "(L$STR;L$STR;)L$type;", false))
                add(InsnNode(DUP))
                add(JumpInsnNode(IFNULL, skip))
                add(InsnNode(ARETURN))
                add(skip)
                add(FrameNode(F_FULL, 2, arrayOf(c.name, STR), 1, arrayOf(type)))
                add(InsnNode(POP))
            })
            "checks ${cfg.overridesDir()}/assets/... first"
        }
    ),

    // ------------------------------------------------ Web UI (main menu etc.) file requests
    Tweak(
        id = "assetOverridesUi",
        needle = "com/moonsworth/webosr/handler/FileSystem",
        enabled = { it.modules.assetOverrides.isEnabled },
        matchClass = { c -> c.isWebFileSystem() && c.onRequest()?.let { payloadBuilder(c, it) } != null },
        matchMethod = { c, m -> m === c.onRequest() },
        apply = { c, m, cfg ->
            val builder = payloadBuilder(c, m)!!
            HookTemplate.installInto(c)
            val skip = LabelNode()
            m.prepend(InsnList().apply {
                add(VarInsnNode(ALOAD, 0))
                add(VarInsnNode(ALOAD, 1))
                add(LdcInsnNode(cfg.overridesDir()))
                add(VarInsnNode(ALOAD, 1))
                add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$stream", "(L$STR;L$STR;)Ljava/io/InputStream;", false))
                add(InsnNode(DUP))
                add(JumpInsnNode(IFNULL, skip))
                add(MethodInsnNode(INVOKEVIRTUAL, c.name, builder.name, builder.desc, false))
                add(InsnNode(ARETURN))
                add(skip)
                add(FrameNode(F_FULL, 2, arrayOf(c.name, STR), 3, arrayOf(c.name, STR, "java/io/InputStream")))
                add(InsnNode(POP)); add(InsnNode(POP)); add(InsnNode(POP))
            })
            "menu UI requests check ${cfg.overridesDir()}/assets/... first"
        }
    ),

    // ------------------------------------------------ menu.css / menu.js injection
    Tweak(
        id = "menuCss",
        needle = "com/moonsworth/webosr/handler/FileSystem",
        enabled = { it.modules.assetOverrides.isEnabled },
        matchClass = { c -> c.isWebFileSystem() && c.onRequest()?.let { payloadBuilder(c, it) } != null },
        matchMethod = { c, m -> m === c.onRequest()?.let { payloadBuilder(c, it) } },
        apply = { c, m, cfg ->
            HookTemplate.installInto(c)
            m.prepend(InsnList().apply {
                add(LdcInsnNode(cfg.overridesDir()))
                add(VarInsnNode(ALOAD, 1))
                add(VarInsnNode(ALOAD, 2))
                add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$page", "(L$STR;L$STR;Ljava/io/InputStream;)Ljava/io/InputStream;", false))
                add(VarInsnNode(ASTORE, 2))
            })
            "index.html gets ${cfg.overridesDir()}/menu.css and menu.js"
        }
    ),

    // ------------------------------------------------ main menu icon buttons
    // The menu model adds each icon button with `this.add(builder...build())`, right after
    // `ldc "gui.components.btnX"`. Turning that add call into POP2 drops the button.
    Tweak(
        id = "mainMenu",
        needle = "gui.components.btnLocker",
        enabled = { it.modules.mainMenu.isEnabled && it.modules.mainMenu.hideButtons.isNotEmpty() },
        matchClass = { true },
        matchMethod = { c, m -> m.name == "<init>" && menuAddCall(c, m) != null },
        apply = { c, m, cfg ->
            val add = menuAddCall(c, m)!!
            val wanted = cfg.modules.mainMenu.hideButtons.flatMap {
                if (it == "btnModMenu") listOf("btnFabricModMenu", "btnForgeModMenu") else listOf(it)
            }.map { "gui.components.$it" }.toSet()
            val removed = linkedSetOf<String>()
            val sites = linkedSetOf<MethodInsnNode>()
            for (ldc in m.instructions.filterIsInstance<LdcInsnNode>()) {
                val key = ldc.cst as? String ?: continue
                if (key !in wanted) continue
                var n: AbstractInsnNode? = ldc.next
                while (n != null && !(n is MethodInsnNode && n.opcode == INVOKEVIRTUAL &&
                            n.owner == c.name && n.name == add.name && n.desc == add.desc)) n = n.next
                if (n is MethodInsnNode) { sites += n; removed += key.removePrefix("gui.components.") }
            }
            sites.forEach { m.instructions.set(it, InsnNode(POP2)) }
            if (sites.isEmpty()) null else "hid buttons $removed"
        }
    ),
)

/** The `void add(Button)` call used for every menu button, or null if this isn't the menu model. */
private fun menuAddCall(c: ClassNode, m: MethodNode): MethodInsnNode? {
    val strings = m.instructions.filterIsInstance<LdcInsnNode>().mapNotNull { it.cst as? String }
    if ("gui.components.btnMenu" !in strings || "gui.components.btnLocker" !in strings) return null
    return m.instructions.filterIsInstance<MethodInsnNode>()
        .filter { it.opcode == INVOKEVIRTUAL && it.owner == c.name && it.desc.matches(Regex("\\(L[^;]+;\\)V")) }
        .groupBy { it.name + it.desc }.maxByOrNull { it.value.size }?.value?.firstOrNull()
}
