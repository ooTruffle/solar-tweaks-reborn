package com.solartweaks.engine

import org.objectweb.asm.Opcodes.*
import org.objectweb.asm.tree.*

/*
 * Vanilla 1.8.9 bugfixes ported from Sarcio (https://github.com/QuicksilverMC/Sarcio, LGPL-3.0,
 * by the QuicksilverMC authors), as plain bytecode edits instead of Mixins. Only fixes Lunar does
 * not already make itself, and only cosmetic / stability ones (nothing that changes gameplay).
 * Each one names the Sarcio feature it comes from. None adds a branch, so frames stay valid.
 */
private const val GL = "net/minecraft/client/renderer/GlStateManager"
private const val LAYERS = "net/minecraft/client/renderer/entity/layers/"

/** Puts `GlStateManager.depthMask(true)` before every return of the method. */
private fun MethodNode.restoreDepthMaskOnReturn(): Int {
    val returns = instructions.filter { it.opcode == RETURN }
    returns.forEach {
        instructions.insertBefore(it, InsnList().apply {
            add(InsnNode(ICONST_1))
            add(MethodInsnNode(INVOKESTATIC, GL, "depthMask", "(Z)V", false))
        })
    }
    return returns.size
}

private fun layerRender(layer: String, entity: String, enabled: (Bugfixes) -> Boolean, id: String) = Tweak(
    id = id,
    needle = "doRenderLayer",
    classFilter = { it == LAYERS + layer },
    enabled = { it.modules.bugfixes.isEnabled && enabled(it.modules.bugfixes) },
    matchClass = { c -> c.name == LAYERS + layer },
    matchMethod = { _, m -> m.name == "doRenderLayer" && m.desc == "(L$entity;FFFFFFF)V" },
    apply = { _, m, _ -> "depth writes turned back on at ${m.restoreDepthMaskOnReturn()} return(s)" }
)

val sarcioFixes: List<Tweak> = listOf(
    // Sarcio bugfix.render.spider_eyes_depth: an invisible spider's eyes leave depth writes off,
    // so whatever is drawn next goes through walls.
    layerRender("LayerSpiderEyes", "net/minecraft/entity/monster/EntitySpider", { it.spiderEyesDepth }, "fixSpiderEyesDepth"),
    // Sarcio bugfix.render.wither_charge_depth: same for an invisible wither's armour glow.
    layerRender("LayerWitherAura", "net/minecraft/entity/boss/EntityWither", { it.chargedMobDepth }, "fixWitherChargeDepth"),

    // Sarcio bugfix.render.creeper_charge_depth: the charge layer ends with depthMask(isInvisible()),
    // which leaves depth writes OFF after every visible charged creeper. Its second depthMask call
    // gets true instead.
    Tweak(
        id = "fixCreeperChargeDepth",
        needle = "doRenderLayer",
        classFilter = { it == LAYERS + "LayerCreeperCharge" },
        enabled = { it.modules.bugfixes.isEnabled && it.modules.bugfixes.chargedMobDepth },
        matchClass = { c -> c.name == LAYERS + "LayerCreeperCharge" },
        matchMethod = { _, m -> m.name == "doRenderLayer" && m.desc == "(Lnet/minecraft/entity/monster/EntityCreeper;FFFFFFF)V" },
        apply = { _, m, _ ->
            val calls = m.instructions.filter { it is MethodInsnNode && it.owner == GL && it.name == "depthMask" }
            if (calls.size != 2) null else {
                m.instructions.insertBefore(calls[1], InsnList().apply {
                    add(InsnNode(POP))
                    add(InsnNode(ICONST_1))
                })
                "the closing depthMask(isInvisible()) -> depthMask(true)"
            }
        }
    ),

    // Sarcio bugfix.render.texture_download_timeouts: skin and cape downloads had no timeouts, so
    // a stalled server kept the download thread (and the default skin) forever. 10 s each.
    Tweak(
        id = "fixSkinDownloadTimeouts",
        needle = "openConnection",
        classFilter = { it.startsWith("net/minecraft/client/renderer/ThreadDownloadImageData$") },
        enabled = { it.modules.bugfixes.isEnabled && it.modules.bugfixes.skinDownloadTimeouts },
        matchClass = { c -> c.name.startsWith("net/minecraft/client/renderer/ThreadDownloadImageData$") },
        matchMethod = { _, m ->
            m.name == "run" && m.desc == "()V" &&
                m.instructions.any { it is MethodInsnNode && it.owner == "java/net/URL" && it.name == "openConnection" }
        },
        apply = { _, m, _ ->
            val opens = m.instructions.filter { it is MethodInsnNode && it.owner == "java/net/URL" && it.name == "openConnection" }
            opens.forEach { open ->
                m.instructions.insert(open, InsnList().apply {
                    for (setter in listOf("setConnectTimeout", "setReadTimeout")) {
                        add(InsnNode(DUP))
                        add(IntInsnNode(SIPUSH, 10_000))
                        add(MethodInsnNode(INVOKEVIRTUAL, "java/net/URLConnection", setter, "(I)V", false))
                    }
                })
            }
            "10 s connect/read timeouts on ${opens.size} connection(s)"
        }
    ),

    // Sarcio bugfix.gui.minute_stat_unit: time statistics said "m" for minutes (and "m" also means
    // metres in the distance statistics next to them). Only the time formatter, which also has
    // " s", " h", " d" and " y", is changed.
    Tweak(
        id = "fixMinuteStatUnit",
        needle = " m",
        classFilter = { it.startsWith("net/minecraft/stats/StatBase$") },
        enabled = { it.modules.bugfixes.isEnabled && it.modules.bugfixes.minuteStatUnit },
        matchClass = { c ->
            val s = c.methods.flatMap { m -> m.instructions.filterIsInstance<LdcInsnNode>().map { it.cst } }
            c.name.startsWith("net/minecraft/stats/StatBase$") && listOf(" s", " m", " h", " d", " y").all { it in s }
        },
        matchMethod = { _, m -> m.instructions.any { it is LdcInsnNode && it.cst == " m" } },
        apply = { _, m, _ ->
            m.instructions.filter { it is LdcInsnNode && it.cst == " m" }.forEach { (it as LdcInsnNode).cst = " min" }
            "\" m\" -> \" min\""
        }
    ),

    // Sarcio bugfix.network.hide_sign_debug: servers that send sign text for signs the client
    // hasn't loaded printed "Unable to locate sign at x, y, z" into chat. The message is dropped
    // (pop the player and the text instead of calling addChatMessage).
    Tweak(
        id = "hideSignDebug",
        needle = "Unable to locate sign at ",
        classFilter = { it == "net/minecraft/client/network/NetHandlerPlayClient" },
        enabled = { it.modules.bugfixes.isEnabled && it.modules.bugfixes.hideSignDebug },
        matchClass = { c -> c.name == "net/minecraft/client/network/NetHandlerPlayClient" },
        matchMethod = { _, m -> m.instructions.any { it is LdcInsnNode && it.cst == "Unable to locate sign at " } },
        apply = { _, m, _ ->
            val ldc = m.instructions.first { it is LdcInsnNode && it.cst == "Unable to locate sign at " }
            var n = ldc.next
            while (n != null && !(n is MethodInsnNode && n.name == "addChatMessage" && n.desc == "(Lnet/minecraft/util/IChatComponent;)V")) n = n.next
            if (n == null || n.opcode != INVOKEVIRTUAL) null else {
                m.instructions.set(n, InsnNode(POP2))
                "\"Unable to locate sign\" chat message dropped"
            }
        }
    ),

    // Sarcio bugfix.gui.connect_text_position (Sarcio issue #34, "Text breaking on 1440p screens"):
    // the "Connecting to the server..." text is drawn at height/2 - 50 and the Cancel button at
    // height/4 + 132, so on tall GUIs (1440p at GUI scale 2 and similar) the text lands on the
    // button. Its y goes through Math.min(y, height/4 + 112), keeping it 20 px above the button.
    Tweak(
        id = "fixConnectTextPosition",
        needle = "connect.connecting",
        classFilter = { it == "net/minecraft/client/multiplayer/GuiConnecting" },
        enabled = { it.modules.bugfixes.isEnabled && it.modules.bugfixes.connectTextPosition },
        matchClass = { c -> c.name == "net/minecraft/client/multiplayer/GuiConnecting" },
        matchMethod = { _, m -> m.name == "drawScreen" && m.desc == "(IIF)V" },
        apply = { c, m, _ ->
            val draws = m.instructions.filter {
                it is MethodInsnNode && it.name == "drawCenteredString" && it.desc == "(Lnet/minecraft/client/gui/FontRenderer;Ljava/lang/String;III)V"
            }
            var done = 0
            for (draw in draws) {
                // the colour is pushed right before the call; the y value is just under it
                var colour = draw.previous
                while (colour != null && colour.opcode < 0) colour = colour.previous
                if (colour == null || !(colour is LdcInsnNode || colour is IntInsnNode || colour.opcode in ICONST_M1..ICONST_5)) continue
                m.instructions.insertBefore(colour, InsnList().apply {
                    add(VarInsnNode(ALOAD, 0))
                    add(FieldInsnNode(GETFIELD, c.name, "height", "I"))
                    add(InsnNode(ICONST_4))
                    add(InsnNode(IDIV))
                    add(IntInsnNode(BIPUSH, 112))
                    add(InsnNode(IADD))
                    add(MethodInsnNode(INVOKESTATIC, "java/lang/Math", "min", "(II)I", false))
                })
                done++
            }
            if (done == 0) null else "status text kept above the Cancel button ($done text line(s))"
        }
    ),

    // Sarcio bugfix.model.villager_robe_height: the robe box was 18 pixels tall instead of 20,
    // leaving a gap above the legs.
    Tweak(
        id = "fixVillagerRobeHeight",
        needle = "ModelVillager",
        classFilter = { it == "net/minecraft/client/model/ModelVillager" },
        enabled = { it.modules.bugfixes.isEnabled && it.modules.bugfixes.villagerRobeHeight },
        matchClass = { c -> c.name == "net/minecraft/client/model/ModelVillager" },
        matchMethod = { _, m -> m.name == "<init>" && m.desc == "(FFII)V" },
        apply = { _, m, _ ->
            val eighteens = m.instructions.filter { it is IntInsnNode && it.opcode == BIPUSH && it.operand == 18 }
            if (eighteens.size != 1) null else {
                (eighteens[0] as IntInsnNode).operand = 20
                "robe height 18 -> 20"
            }
        }
    ),
)
