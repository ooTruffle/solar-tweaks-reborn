package com.solartweaks.engine

import org.objectweb.asm.Opcodes.*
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
            // The first texture read is the logo (the second is its small dot), and the first
            // (FFFF)I helper call packs the logo's tint.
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
    )
)
