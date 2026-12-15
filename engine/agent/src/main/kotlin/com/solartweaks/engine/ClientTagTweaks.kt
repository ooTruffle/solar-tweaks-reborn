package com.solartweaks.engine

import org.objectweb.asm.Opcodes.*
import org.objectweb.asm.Type
import org.objectweb.asm.tree.*

/*
 * Solar Tweaks client tag. The reporting/lookup logic lives in ClientTags.java; these two hooks
 * only add the tag to names the game is about to draw:
 *   - the tab list asks GuiPlayerTabOverlay.getPlayerName(NetworkPlayerInfo) for each name;
 *   - Lunar renders nametags from EntityLivingBase.bridge$getDisplayNameComponent().
 * Both return the original value unchanged unless ClientTags knows the player runs Solar Tweaks.
 */

private const val TAB_OVERLAY = "net/minecraft/client/gui/GuiPlayerTabOverlay"
private const val ENTITY_LIVING = "net/minecraft/entity/EntityLivingBase"
private const val FONT_RENDERER = "net/minecraft/client/gui/FontRenderer"
private const val ADVENTURE_COMPONENT = "com/moonsworth/lunar/lib/adventure/text/Component"

val clientTagTweaks: List<Tweak> = listOf(
    Tweak(
        id = "clientTagsTab",
        needle = "onGetPlayerName",
        classFilter = { it == TAB_OVERLAY },
        enabled = { it.modules.clientTags.isEnabled },
        matchClass = { c -> c.name == TAB_OVERLAY },
        matchMethod = { _, m ->
            m.name == "getPlayerName" &&
                    m.desc == "(Lnet/minecraft/client/network/NetworkPlayerInfo;)Ljava/lang/String;"
        },
        apply = { c, m, _ ->
            HookTemplate.installInto(c)
            val returns = m.instructions.filter { it.opcode == ARETURN }
            returns.forEach { ret ->
                m.instructions.insertBefore(ret, InsnList().apply {
                    add(VarInsnNode(ALOAD, 1))
                    add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagName",
                            "(Ljava/lang/String;Ljava/lang/Object;)Ljava/lang/String;", false))
                })
            }
            if (returns.isEmpty()) null else "adds the Solar Tweaks tag to tab-list names"
        }
    ),
    Tweak(
        id = "clientTagsFontDraw",
        needle = "renderChar",
        classFilter = { it == FONT_RENDERER },
        enabled = { it.modules.clientTags.isEnabled },
        matchClass = { c -> c.name == FONT_RENDERER },
        matchMethod = { _, m -> m.name == "renderChar" && m.desc == "(CZ)F" },
        apply = { c, m, _ ->
            HookTemplate.installInto(c)
            injectFloatGate(c, m, InsnList().apply {
                add(VarInsnNode(ALOAD, 0))
                add(VarInsnNode(ILOAD, 1))
                add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagDrawChar",
                        "(Ljava/lang/Object;C)F", false))
            })
            "draws the Solar Tweaks logo glyph"
        }
    ),
    Tweak(
        id = "clientTagsFontWidth",
        needle = "getCharWidthFloat",
        classFilter = { it == FONT_RENDERER },
        enabled = { it.modules.clientTags.isEnabled },
        matchClass = { c -> c.name == FONT_RENDERER },
        matchMethod = { _, m -> m.name == "getCharWidthFloat" && m.desc == "(C)F" },
        apply = { c, m, _ ->
            HookTemplate.installInto(c)
            injectFloatGate(c, m, InsnList().apply {
                add(VarInsnNode(ILOAD, 1))
                add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagCharWidth", "(C)F", false))
            })
            "gives the Solar Tweaks logo glyph its width"
        }
    ),
    Tweak(
        id = "clientTagsNametag",
        needle = "bridge\$getDisplayNameComponent",
        classFilter = { it == ENTITY_LIVING },
        enabled = { it.modules.clientTags.isEnabled },
        matchClass = { c -> c.name == ENTITY_LIVING },
        matchMethod = { _, m ->
            m.name == "bridge\$getDisplayNameComponent" && m.desc == "()L$ADVENTURE_COMPONENT;"
        },
        apply = { c, m, _ ->
            HookTemplate.installInto(c)
            val returns = m.instructions.filter { it.opcode == ARETURN }
            returns.forEach { ret ->
                m.instructions.insertBefore(ret, InsnList().apply {
                    add(VarInsnNode(ALOAD, 0))
                    add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagComponent",
                            "(Ljava/lang/Object;Ljava/lang/Object;)Ljava/lang/Object;", false))
                    add(TypeInsnNode(CHECKCAST, ADVENTURE_COMPONENT))
                })
            }
            if (returns.isEmpty()) null else "adds the Solar Tweaks tag to Lunar nametags"
        }
    )
)

/**
 * `float v = helper(); if (v >= 0) return v;` at the start of [m], leaving the helper's value on
 * the stack for the original code's frame and popping it there. No local is added, so the
 * original method's later stack-map frames keep their local slots.
 */
private fun injectFloatGate(c: ClassNode, m: MethodNode, call: InsnList) {
    // Only the argument slots, like the original entry frame; padding with TOP would make the
    // method's own later append frames append at the wrong local slots.
    val locals = entryLocals(c, m)
    val proceed = LabelNode()
    val code = InsnList()
    code.add(call)
    code.add(InsnNode(DUP))
    code.add(InsnNode(FCONST_0))
    code.add(InsnNode(FCMPL))
    code.add(JumpInsnNode(IFLT, proceed))
    code.add(InsnNode(FRETURN))
    code.add(proceed)
    code.add(FrameNode(F_FULL, locals.size, locals, 1, arrayOf(FLOAT)))
    code.add(InsnNode(POP))
    m.instructions.insert(code)
}

/** The locals a stack-map frame has at method entry: just its argument slots. */
private fun entryLocals(c: ClassNode, m: MethodNode): Array<Any> {
    val locals = mutableListOf<Any>()
    if (m.access and ACC_STATIC == 0) locals.add(c.name)
    for (t in Type.getArgumentTypes(m.desc)) {
        locals.add(frameType(t))
        if (t.size == 2) locals.add(TOP)
    }
    return locals.toTypedArray()
}

private fun frameType(t: Type): Any = when (t.sort) {
    Type.BOOLEAN, Type.BYTE, Type.CHAR, Type.SHORT, Type.INT -> INTEGER
    Type.FLOAT -> FLOAT
    Type.LONG -> LONG
    Type.DOUBLE -> DOUBLE
    Type.ARRAY -> t.descriptor
    Type.OBJECT -> t.internalName
    else -> TOP
}
