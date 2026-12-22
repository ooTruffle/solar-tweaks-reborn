package com.solartweaks.engine

import org.objectweb.asm.Opcodes.*
import org.objectweb.asm.tree.*

/*
 * Fixes for Lunar's own injected code.
 *
 * fixTeamRemoveNull: Scoreboard.removeTeam has a mixin handler injected at its head that reads
 * ScorePlayerTeam.membershipSet. Lunar's handler runs before the mixin that cancels a null team,
 * so a server removing a team the client has no record of (Hypixel does this) throws an NPE and
 * the packet task fails. Returning early for a null team is what the cancelled removal would have
 * done anyway. Non-null teams are untouched.
 */
private const val SCOREBOARD = "net/minecraft/scoreboard/Scoreboard"
private const val SCORE_PLAYER_TEAM = "net/minecraft/scoreboard/ScorePlayerTeam"

val lunarFixes: List<Tweak> = listOf(
    Tweak(
        id = "fixTeamRemoveNull",
        needle = "removeTeam",
        classFilter = { it == SCOREBOARD },
        enabled = { it.modules.bugfixes.isEnabled && it.modules.bugfixes.teamRemoveNull },
        matchClass = { c -> c.name == SCOREBOARD },
        matchMethod = { _, m ->
            m.access and ACC_STATIC == 0 && m.name == "removeTeam" && m.desc == "(L$SCORE_PLAYER_TEAM;)V" &&
                m.instructions.any {
                    it is MethodInsnNode && it.name.startsWith("handler\$") && it.name.endsWith("removeTeam")
                }
        },
        apply = { c, m, _ ->
            val proceed = LabelNode()
            m.instructions.insert(InsnList().apply {
                add(VarInsnNode(ALOAD, 1))
                add(JumpInsnNode(IFNONNULL, proceed))
                add(InsnNode(RETURN))
                add(proceed)
                add(FrameNode(F_FULL, 2, arrayOf(c.name, SCORE_PLAYER_TEAM), 0, emptyArray()))
            })
            "a null team returns before Lunar's removeTeam handler"
        }
    )
)
