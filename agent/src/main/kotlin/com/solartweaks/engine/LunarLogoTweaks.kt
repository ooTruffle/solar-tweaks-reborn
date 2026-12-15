package com.solartweaks.engine

import org.objectweb.asm.Opcodes.*
import org.objectweb.asm.Type
import org.objectweb.asm.tree.*

/*
 * The Solar Tweaks logo in place of Lunar's on the nametags of Solar Tweaks players (who the
 * ClientTag server says report it; see ClientTags and LunarLogoSwap). Lunar draws its nametag
 * logo in RendererLivingEntity.lunar$renderNametagAdditions from one fixed texture, tinted with
 * the player's Lunar colour, and that method isn't told whose label it is. So:
 *   - the label method that calls it reports its entity first (solar$tagLabel);
 *   - in it, the logo texture and its tint go through solar$tagLogo / solar$tagTint, which change
 *     them only while the label belongs to a Solar Tweaks player.
 */
private const val RENDERER_LIVING = "net/minecraft/client/renderer/entity/RendererLivingEntity"
private const val ADDITIONS = "lunar\$renderNametagAdditions"

val lunarLogoTweaks: List<Tweak> = listOf(
    Tweak(
        id = "solarNametagLogoLabel",
        needle = ADDITIONS,
        classFilter = { it == RENDERER_LIVING },
        enabled = { it.modules.clientTags.isEnabled },
        matchClass = { c -> c.name == RENDERER_LIVING },
        matchMethod = { _, m ->
            m.access and ACC_STATIC == 0 && m.desc.startsWith("(Lnet/minecraft/entity/EntityLivingBase;") &&
                m.instructions.any { it is MethodInsnNode && it.name == ADDITIONS }
        },
        apply = { c, m, _ ->
            HookTemplate.installInto(c)
            m.instructions.insert(InsnList().apply {
                add(VarInsnNode(ALOAD, 1))
                add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagLabel", "(Ljava/lang/Object;)V", false))
            })
            "tells the nametag logo whose label it is"
        }
    ),
    Tweak(
        id = "solarNametagLogo",
        needle = ADDITIONS,
        classFilter = { it == RENDERER_LIVING },
        enabled = { it.modules.clientTags.isEnabled },
        matchClass = { c -> c.name == RENDERER_LIVING },
        matchMethod = { _, m -> m.name == ADDITIONS },
        apply = { c, m, _ ->
            // Texture reads: the logo, then its small dot (left alone: solar$tagLogo only swaps
            // Lunar's logo, and the dot isn't drawn for Solar players' white tint either way, so
            // only the first is passed through). The first (FFFF)I helper packs the logo's tint.
            val logo = m.instructions.firstOrNull {
                it is FieldInsnNode && it.opcode == GETSTATIC && it.desc.startsWith("L") && it.desc.endsWith(";")
            } as FieldInsnNode?
            val tint = m.instructions.firstOrNull {
                it is MethodInsnNode && it.opcode == INVOKESTATIC && it.desc == "(FFFF)I"
            }
            if (logo == null || tint == null) {
                null
            } else {
                HookTemplate.installInto(c)
                m.instructions.insert(logo, InsnList().apply {
                    add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagLogo", "(Ljava/lang/Object;)Ljava/lang/Object;", false))
                    add(TypeInsnNode(CHECKCAST, logo.desc.substring(1, logo.desc.length - 1)))
                })
                m.instructions.insert(tint, MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagTint", "(I)I", false))
                "draws the Solar Tweaks logo for Solar Tweaks players"
            }
        }
    ),
    // The tab list draws each Lunar player's logo in one static helper given the player's UUID:
    // (renderer, x, y, size, UUID)Z. It picks one of Lunar's logo textures by GUI scale, tints it
    // with a ()I colour getter, then draws a small dot from another texture.
    Tweak(
        id = "solarTabLogo",
        needle = "bridge\$getGuiScale",
        classFilter = { it.startsWith("com/moonsworth/lunar/client/") },
        enabled = { it.modules.clientTags.isEnabled },
        matchClass = { c -> c.name.startsWith("com/moonsworth/lunar/client/") },
        matchMethod = { _, m ->
            m.access and ACC_STATIC != 0 && m.desc.endsWith("FFFLjava/util/UUID;)Z") &&
                m.instructions.count {
                    it is FieldInsnNode && it.opcode == GETSTATIC && it.desc.startsWith("Lcom/moonsworth/")
                } >= 5 &&
                m.instructions.any { it is MethodInsnNode && it.name == "bridge\$getGuiScale" }
        },
        apply = { c, m, _ ->
            val statics = m.instructions.filter {
                it is FieldInsnNode && it.opcode == GETSTATIC && it.desc.startsWith("Lcom/moonsworth/")
            }.map { it as FieldInsnNode }
            val tint = m.instructions.firstOrNull { it is MethodInsnNode && it.opcode == INVOKEVIRTUAL && it.desc == "()I" }
            // The logo textures all come before the tint; the dot's comes after it.
            val tintIndex = tint?.let { m.instructions.indexOf(it) } ?: -1
            val logos = statics.filter { m.instructions.indexOf(it) < tintIndex }
            val uuidSlot = Type.getArgumentTypes(m.desc).let { args ->
                args.take(args.size - 1).sumOf { it.size }
            }
            if (tint == null || logos.size < 2) {
                null
            } else {
                HookTemplate.installInto(c)
                m.instructions.insert(InsnList().apply {
                    add(VarInsnNode(ALOAD, uuidSlot))
                    add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagTabPlayer", "(Ljava/lang/Object;)V", false))
                })
                for (logo in logos) {
                    m.instructions.insert(logo, InsnList().apply {
                        add(MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagLogo", "(Ljava/lang/Object;)Ljava/lang/Object;", false))
                        add(TypeInsnNode(CHECKCAST, logo.desc.substring(1, logo.desc.length - 1)))
                    })
                }
                m.instructions.insert(tint, MethodInsnNode(INVOKESTATIC, c.name, "solar\$tagTint", "(I)I", false))
                "draws the Solar Tweaks logo in the tab list for Solar Tweaks players"
            }
        }
    )
)
