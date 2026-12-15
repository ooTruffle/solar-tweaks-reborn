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

internal object HookTemplate {
    private val template: ClassNode by lazy {
        val bytes = HookTemplate::class.java.classLoader
            .getResourceAsStream("$HOOKS.class")!!.use { it.readBytes() }
        ClassNode().also { ClassReader(bytes).accept(it, 0) }
    }
    private val methods: List<MethodNode> by lazy { template.methods.filter { it.name.startsWith("solar\$") } }
    private val fields: List<FieldNode> by lazy {
        template.fields.filter { it.name.startsWith("solar\$") && it.access and ACC_STATIC != 0 }
    }

    /**
     * Copy every solar$ helper (and solar$ static field) into [target] once, rewriting calls and
     * field accesses between helpers to the new owner.
     */
    @Synchronized
    fun installInto(target: ClassNode) {
        if (target.methods.any { it.name == "solar\$file" }) return
        for (f in fields) {
            target.fields.add(FieldNode(ACC_PRIVATE or ACC_STATIC or ACC_SYNTHETIC or (f.access and ACC_VOLATILE),
                f.name, f.desc, null, null))
        }
        for (m in methods) {
            val copy = MethodNode(
                ACC_PRIVATE or ACC_STATIC or ACC_SYNTHETIC, m.name, m.desc, null,
                m.exceptions?.toTypedArray()
            )
            m.accept(object : MethodVisitor(ASM9, copy) {
                override fun visitMethodInsn(op: Int, owner: String?, name: String?, desc: String?, itf: Boolean) =
                    super.visitMethodInsn(op, if (owner == HOOKS) target.name else owner, name, desc, itf)

                override fun visitFieldInsn(op: Int, owner: String?, name: String?, desc: String?) =
                    super.visitFieldInsn(op, if (owner == HOOKS) target.name else owner, name, desc)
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

    // The page engine asks doesResourceExist(path) before onRequest(path), so files that exist
    // only in overrides/assets (not in Lunar's bundle) must be reported as existing too.
    Tweak(
        id = "assetOverridesUiExists",
        needle = "com/moonsworth/webosr/handler/FileSystem",
        enabled = { it.modules.assetOverrides.isEnabled },
        // only where onRequest is hooked too (assetOverridesUi), so a reported file can be served
        matchClass = { c ->
            c.isWebFileSystem() && c.instanceMethod("doesResourceExist", "(L$STR;)Z") != null &&
                    c.onRequest()?.let { payloadBuilder(c, it) } != null
        },
        matchMethod = { c, m -> m === c.instanceMethod("doesResourceExist", "(L$STR;)Z") },
        apply = { c, m, cfg ->
            HookTemplate.installInto(c)
            val skip = LabelNode()
            m.prepend(InsnList().apply {
                add(LdcInsnNode(cfg.overridesDir()))
                add(VarInsnNode(ALOAD, 1))
                add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$exists", "(L$STR;L$STR;)Z", false))
                add(JumpInsnNode(IFEQ, skip))
                add(InsnNode(ICONST_1))
                add(InsnNode(IRETURN))
                add(skip)
                add(FrameNode(F_FULL, 2, arrayOf(c.name, STR), 0, arrayOf()))
            })
            "menu UI reports files in ${cfg.overridesDir()}/assets/... as existing"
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

    // ------------------------------------------------ main menu background
    // Lunar's menu theme manager (saved as main_menu_theme_manager.json) starts from its default
    // "lunar" theme, the backgrounds/panorama_0..5 the overlay pack replaces, then switches to the
    // first seasonal theme whose dates match today (christmas in December, and so on). Its static
    // (LocalDateTime, Month) picker reads the default theme first (GETSTATIC); every value it
    // returns is swapped for that one. No new branches, so the method's frames stay valid.
    Tweak(
        id = "noSeasonalBackgrounds",
        needle = "main_menu_theme_manager.json",
        classFilter = { it.startsWith("com/moonsworth/lunar/client/") },
        enabled = { it.modules.mainMenu.isEnabled && it.modules.mainMenu.noSeasonalBackgrounds },
        matchClass = { c -> c.methods.any { m -> m.instructions.any { it is LdcInsnNode && it.cst == "main_menu_theme_manager.json" } } },
        matchMethod = { _, m ->
            m.isStaticMethod && m.desc.startsWith("(Ljava/time/LocalDateTime;Ljava/time/Month;)L") &&
                    (m.instructions.firstOrNull { it.opcode == GETSTATIC } as FieldInsnNode?)?.desc?.startsWith("Lcom/moonsworth/") == true
        },
        apply = { _, m, _ ->
            val def = m.instructions.first { it.opcode == GETSTATIC } as FieldInsnNode
            val returns = m.instructions.filter { it.opcode == ARETURN }
            returns.forEach { ret ->
                m.instructions.insertBefore(ret, InsnList().apply {
                    add(InsnNode(POP))
                    add(FieldInsnNode(GETSTATIC, def.owner, def.name, def.desc))
                })
            }
            "menu background -> always ${def.owner.substringAfterLast('/')}.${def.name} (${returns.size} returns)"
        }
    ),

    // ------------------------------------------------ main menu buttons and home cards
    // Menu models build their state with `JsonElement provide()`, which the page reads. Every
    // button stays registered on the Java side (Lunar looks some of them up by key later, so
    // removing them there crashes), and the hidden ones are filtered out of the JSON instead:
    // array entries whose "id" is a hidden key, and hidden strings in the home "additions" list
    // (advent, discordCta, wrapped, ...).
    Tweak(
        id = "mainMenu",
        needle = "provide",
        classFilter = { it.startsWith("com/moonsworth/lunar/client/ui/osr/") },
        enabled = { it.modules.mainMenu.isEnabled && menuFilterKeys(it).isNotEmpty() },
        matchClass = { c ->
            c.instanceMethod("provide", "()Lcom/google/gson/JsonElement;") != null &&
                    c.name.startsWith("com/moonsworth/lunar/client/ui/osr/") &&
                    c.methods.any { m -> m.instructions.any { it is LdcInsnNode && it.cst in menuMatchStrings } }
        },
        // provide() and the model's other ()JsonElement method: the home model's provide() just
        // calls it, and Lunar also pushes updates through it directly. Filtering twice is harmless.
        matchMethod = { _, m ->
            m.desc == "()Lcom/google/gson/JsonElement;" && m.access and (ACC_STATIC or ACC_ABSTRACT) == 0 &&
                    !m.name.startsWith("solar\$")
        },
        apply = { c, m, cfg ->
            val keys = menuFilterKeys(cfg)
            HookTemplate.installInto(c)
            val returns = m.instructions.filter { it.opcode == ARETURN }
            returns.forEach { ret ->
                m.instructions.insertBefore(ret, InsnList().apply {
                    add(LdcInsnNode(keys.joinToString(",")))
                    add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$filter", "(Ljava/lang/Object;Ljava/lang/String;)Ljava/lang/Object;", false))
                    add(TypeInsnNode(CHECKCAST, "com/google/gson/JsonElement"))
                })
            }
            val found = m.let { _ -> c.methods.flatMap { mm -> mm.instructions.filterIsInstance<LdcInsnNode>().mapNotNull { it.cst as? String } } }
                .filter { it in keys || it == "additions" }.distinct()
            if (returns.isEmpty()) null else "filters ${found} out of the menu JSON"
        }
    ),

    // ------------------------------------------------ Clientmetics server capes
    // Lunar's cape layer looks the texture up through its own redirect (a Lunar cloak if the player
    // has one, else AbstractClientPlayer.getLocationCape()). A Clientmetics cape goes first in both,
    // as in the Clientmetics mod, where the server's cape beats every client's.
    Tweak(
        id = "clientmeticsCapes",
        needle = "lunar\$getLocationCape",
        enabled = { it.modules.clientmeticsCapes.isEnabled },
        matchClass = { c -> c.name == "net/minecraft/client/renderer/entity/layers/LayerCape" },
        matchMethod = { _, m ->
            m.desc == "(L$ACP;)L$RL;" && !m.isStaticMethod && !m.isAbstractMethod && "getLocationCape" in m.name
        },
        apply = { c, m, cfg -> capeHook(c, m, cfg, playerSlot = 1) }
    ),
    // With a Lunar cloak equipped, Lunar's conditions in the cape layer skip the vanilla texture
    // bind and cape draw and render the cloak instead. For a player with a Clientmetics cape, both
    // say yes, so the cape (already returned by the lookup above) is drawn in place of the cloak.
    Tweak(
        id = "clientmeticsCapesOverCloaks",
        needle = "lunar\$doRenderLayer",
        enabled = { it.modules.clientmeticsCapes.isEnabled },
        matchClass = { c -> c.name == "net/minecraft/client/renderer/entity/layers/LayerCape" },
        matchMethod = { _, m ->
            !m.isStaticMethod && m.name.startsWith("wrapWithCondition\$") && (
                (m.name.endsWith("lunar\$doRenderLayer") && m.desc == "(Lnet/minecraft/client/model/ModelPlayer;FL$ACP;)Z") ||
                (m.name.endsWith("lunar\$bindTexture") && m.desc == "(Lnet/minecraft/client/renderer/entity/RenderPlayer;L$RL;)Z"))
        },
        apply = { c, m, _ ->
            HookTemplate.installInto(c)
            val skip = LabelNode()
            val draw = m.name.endsWith("doRenderLayer")
            m.prepend(InsnList().apply {
                if (draw) {
                    add(VarInsnNode(ALOAD, 3))
                    add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$cmcape", "(Ljava/lang/Object;)Ljava/lang/Object;", false))
                    add(JumpInsnNode(IFNULL, skip))
                } else {
                    add(VarInsnNode(ALOAD, 2))
                    add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$cmours", "(Ljava/lang/Object;)Z", false))
                    add(JumpInsnNode(IFEQ, skip))
                }
                add(InsnNode(ICONST_1))
                add(InsnNode(IRETURN))
                add(skip)
                val locals: Array<Any> = if (draw) arrayOf(c.name, "net/minecraft/client/model/ModelPlayer", FLOAT, ACP)
                else arrayOf(c.name, "net/minecraft/client/renderer/entity/RenderPlayer", RL)
                add(FrameNode(F_FULL, locals.size, locals, 0, arrayOf()))
            })
            if (draw) "a Clientmetics cape is drawn instead of a Lunar cloak" else "binds the Clientmetics cape texture"
        }
    ),
    Tweak(
        id = "clientmeticsCapesVanilla",
        needle = "getLocationCape",
        enabled = { it.modules.clientmeticsCapes.isEnabled },
        matchClass = { c -> c.name == ACP },
        matchMethod = { c, m -> m === c.instanceMethod("getLocationCape", "()L$RL;") },
        apply = { c, m, cfg -> capeHook(c, m, cfg, playerSlot = 0) }
    ),
)

private const val ACP = "net/minecraft/client/entity/AbstractClientPlayer"
private const val RL = "net/minecraft/util/ResourceLocation"

/** if ((r = solar$cmcape(player)) != null) return (ResourceLocation) r; — then the original code. */
private fun capeHook(c: ClassNode, m: MethodNode, cfg: Configuration, playerSlot: Int): String {
    ClientmeticsCapes.configure(cfg.modules.clientmeticsCapes.server, version)
    HookTemplate.installInto(c)
    val skip = LabelNode()
    val locals: Array<Any> = if (playerSlot == 0) arrayOf(c.name) else arrayOf(c.name, ACP)
    m.prepend(InsnList().apply {
        add(VarInsnNode(ALOAD, playerSlot))
        add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$cmcape", "(Ljava/lang/Object;)Ljava/lang/Object;", false))
        add(InsnNode(DUP))
        add(JumpInsnNode(IFNULL, skip))
        add(TypeInsnNode(CHECKCAST, RL))
        add(InsnNode(ARETURN))
        add(skip)
        add(FrameNode(F_FULL, locals.size, locals, 1, arrayOf("java/lang/Object")))
        add(InsnNode(POP))
    })
    return "Clientmetics capes from ${cfg.modules.clientmeticsCapes.server} go first"
}

/** Lang keys / home additions to filter out of menu JSON, from the config. */
private fun menuFilterKeys(cfg: Configuration): List<String> {
    val mm = cfg.modules.mainMenu
    val buttons = mm.hideButtons.flatMap { k ->
        when {
            k == "btnModMenu" -> listOf("gui.components.btnFabricModMenu", "gui.components.btnForgeModMenu")
            '.' in k -> listOf(k)
            else -> listOf("gui.components.$k", "settings.labels.$k")
        }
    }
    return (buttons + mm.hideCards).filter { it.isNotBlank() }.distinct()
}

/** Strings that mark a class as a menu model worth patching (any possible button key, or "additions"). */
private val menuMatchStrings: Set<String> by lazy {
    val known = listOf("btnMenu", "btnLocker", "btnSatellite", "btnXboxFriends", "btnOptions", "btnLanguage",
        "btnRealms", "btnRewindEditor", "btnReplayViewer", "btnFlashback", "btnFabricModMenu", "btnForgeModMenu",
        "singleplayer", "multiplayer", "discover")
    (known.map { "gui.components.$it" } + "settings.labels.store" + "additions").toSet()
}
