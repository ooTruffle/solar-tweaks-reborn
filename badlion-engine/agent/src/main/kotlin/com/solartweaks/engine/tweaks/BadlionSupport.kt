package com.solartweaks.engine.tweaks

import com.solartweaks.engine.*
import com.solartweaks.engine.util.*
import org.objectweb.asm.Opcodes.*
import java.lang.reflect.Field
import java.lang.reflect.Method

/**
 * Badlion port of the Solar Engine tweaks whose Lunar targets do not exist in Badlion.
 * Window title, hurt camera and FPS-derived counters are patched in clear Minecraft/LWJGL classes.
 * Badlion's own mod classes are decrypted by its native agent, so their on-screen labels are changed
 * reflectively from the client thread (see [onClientTick]) once the active mod profile exists.
 */
fun initBadlionTweaks() {
    withModule<WindowTitle> {
        findNamedClass("org.lwjgl.opengl.Display") {
            methods {
                namedTransform("setTitle") {
                    methodEnter {
                        loadConstant(title + if (showVersion) " (Solar Engine v$version)" else "")
                        store(0)
                    }
                }
            }
        }
    }

    if (isModuleEnabled<FPSSpoof>() || isModuleEnabled<ChangeModStrings>() || isModuleEnabled<ToggleSprintText>() ||
        isModuleEnabled<BadlionAds>() || isModuleEnabled<BadlionLocalCosmetics>()) {
        findNamedClass("org.lwjgl.opengl.Display") {
            methods {
                namedTransform("update") {
                    methodEnter {
                        invokeMethod(
                            InvocationType.STATIC,
                            "com/solartweaks/engine/tweaks/BadlionSupportKt",
                            "onClientTick",
                            "()V"
                        )
                    }
                }
            }
        }
    }

}

private var lastTick = 0L
private var lastApply = 0L
private var adClass: Class<*>? = null
private var adHolderField: Field? = null
private var adListFields: List<Field>? = null
private var adScanAt = 0L
private var initialized = false
private var announced = false
private var getInstance: Method? = null
private var getActiveProfile: Method? = null
private var activeProfile: Any? = null
private var fpsField: Field? = null

/** Called from Display.update on the client thread; never loads Badlion classes from a foreign thread. */
fun onClientTick() {
    clearBadlionAdPanels()
    runCatching { applyBadlionUpsellCleanup() }
    val now = System.currentTimeMillis()
    if (now - lastTick < 250L) return
    lastTick = now
    if (isModuleEnabled<FPSSpoof>()) applyFpsSpoof()
    applyLocalCosmeticOverrides()
    if (!isModuleEnabled<ChangeModStrings>() && !isModuleEnabled<ToggleSprintText>()) return
    if (!initialized && !initializeFromLoadedClasses()) return
    if (now - lastApply < 1000L) return
    lastApply = now
    val instanceMethod = getInstance ?: return
    val profileMethod = getActiveProfile ?: return
    val profile = try {
        profileMethod.invoke(instanceMethod.invoke(null)) ?: activeProfile
    } catch (_: Throwable) {
        activeProfile
    }
    if (profile == null) return
    activeProfile = profile
    applyText(profile)
    if (!announced) {
        println("Solar Engine: applied Badlion on-screen text settings.")
        announced = true
    }
}

private fun applyFpsSpoof() {
    val multiplier = getModule<FPSSpoof>().multiplier
    if (multiplier == 1.0f) return
    if (fpsField == null) {
        val minecraft = globalInstrumentation.allLoadedClasses.firstOrNull { it.name == "ave" } ?: return
        fpsField = try {
            minecraft.getDeclaredField("ao").also { it.isAccessible = true }
        } catch (_: Throwable) {
            return
        }
    }
    val field = fpsField ?: return
    try {
        val actual = field.getInt(null)
        val spoofed = (actual * multiplier).toInt()
        if (spoofed != actual) field.setInt(null, spoofed)
    } catch (_: Throwable) {
    }
}

private fun initializeFromLoadedClasses(): Boolean {
    val loaded = globalInstrumentation.allLoadedClasses
    val wrapper = loaded.firstOrNull { it.name == "net.badlion.client.Wrapper" } ?: return false
    val instance = try { wrapper.getMethod("getInstance").invoke(null) } catch (_: Throwable) { null } ?: return false
    val profileMethod = try { wrapper.getMethod("getActiveModProfile") } catch (_: Throwable) { return false }
    val profile = try { profileMethod.invoke(instance) } catch (_: Throwable) { null } ?: return false
    getInstance = wrapper.getMethod("getInstance")
    getActiveProfile = profileMethod
    activeProfile = profile
    initialized = true
    return true
}

private fun applyText(profile: Any) {
    if (isModuleEnabled<ChangeModStrings>()) {
        val strings = getModule<ChangeModStrings>()
        mod(profile, "showFPS")?.let { setString(it, "textModPrefix", strings.fpsText) }
        mod(profile, "showCPS")?.let { setString(it, "customPrefix", strings.cpsText) }
        mod(profile, "levelHead")?.let { setString(it, "displayValue", strings.levelHeadText) }
        mod(profile, "nickHider")?.let { setString(it, "selfName", strings.nickhiderText) }
    }
    if (isModuleEnabled<ToggleSprintText>()) {
        val strings = getModule<ToggleSprintText>()
        mod(profile, "toggleSprint")?.let {
            setString(it, "sprintingText", strings.sprintingText)
            setString(it, "flyingText", strings.flyingText)
        }
        mod(profile, "toggleSneak")?.let {
            setString(it, "sneakingText", strings.sneakingText)
        }
    }
}

private fun mod(profile: Any, name: String): Any? {
    return try {
        field(profile.javaClass, name)?.get(profile)
    } catch (_: Throwable) {
        null
    }
}

private fun field(type: Class<*>, name: String): Field? {
    var current: Class<*>? = type
    while (current != null) {
        try {
            val found = current.getDeclaredField(name)
            found.isAccessible = true
            return found
        } catch (_: Throwable) {
            current = current.superclass
        }
    }
    return null
}

private fun setString(target: Any, name: String, value: String) {
    try {
        val found = field(target.javaClass, name) ?: return
        if (found.type == String::class.java) found.set(target, value)
    } catch (_: Throwable) {
    }
}

private fun clearBadlionAdPanels() {
    val ads = getModule<BadlionAds>()
    if (!ads.isEnabled || !ads.removeImagePanels) return
    val now = System.currentTimeMillis()
    if (adClass == null) {
        if (now - adScanAt < 500L) return
        adScanAt = now
        adClass = globalInstrumentation.allLoadedClasses.firstOrNull { it.name == "net.badlion.a.yk" } ?: return
        adHolderField = try {
            adClass!!.getDeclaredField("imagePanels").also { it.isAccessible = true }
        } catch (_: Throwable) {
            return
        }
    }
    val holder = try {
        adHolderField?.get(null)
    } catch (_: Throwable) {
        null
    } ?: return
    if (adListFields == null) {
        adListFields = listOf("mainImagePanels", "subImagePanels", "bottomRightPanels").mapNotNull { name ->
            try {
                holder.javaClass.getDeclaredField(name).also { it.isAccessible = true }
            } catch (_: Throwable) {
                null
            }
        }
    }
    for (field in adListFields.orEmpty()) {
        val list = try {
            field.get(holder) as? MutableList<*>
        } catch (_: Throwable) {
            null
        } ?: continue
        if (list.isNotEmpty()) {
            try {
                list.clear()
            } catch (_: Throwable) {
            }
        }
    }
}
