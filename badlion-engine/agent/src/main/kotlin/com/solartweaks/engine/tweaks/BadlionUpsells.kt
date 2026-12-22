package com.solartweaks.engine.tweaks

import com.solartweaks.engine.*
import java.lang.reflect.Modifier

private var lastUpsellApply = 0L
private var upsellStartupAt = 0L
private var cachedUiManager: Any? = null
private var lastSwitchedMenu: Any? = null
private var lastSwitchAttempt = 0L

/**
 * Removes the paid Store/Premium surfaces from the Badlion Cosmetics menu and redirects the
 * Cosmetics landing page to Your Cosmetics. It uses only Badlion's own UI event actions and
 * visibility flags; no account or server state is changed.
 */
fun applyBadlionUpsellCleanup() {
    if (!isModuleEnabled<BadlionAds>()) return
    val ads = getModule<BadlionAds>()
    if (!ads.removeStoreUpsells) return
    val now = System.currentTimeMillis()
    if (upsellStartupAt == 0L) upsellStartupAt = now + 10000L
    if (now < upsellStartupAt) return
    if (now - lastUpsellApply < 700L) return
    lastUpsellApply = now

    val manager = cachedUiManager ?: findUiManager()?.also { cachedUiManager = it } ?: return
    val menu = currentMenu(manager) ?: return
    val menuClass = menu.javaClass.name
    if (menuClass != "net.badlion.a.jJ" && menuClass != "net.badlion.a.jX") return
    runCatching { hideUpsellElements(menu) }
    if (menuClass == "net.badlion.a.jJ" &&
        (lastSwitchedMenu !== menu || now - lastSwitchAttempt > 3000L)
    ) {
        lastSwitchedMenu = menu
        lastSwitchAttempt = now
        runCatching { clickYourCosmetics(menu) }
    }
}

private fun findUiManager(): Any? {
    val classes = globalInstrumentation.allLoadedClasses
    val dbClass = classes.firstOrNull { it.name == "net.badlion.a.db" } ?: return null
    val db = runCatching { dbClass.getMethod("getInstance").invoke(null) }.getOrNull() ?: return null
    val wrapper = readField(db, "minecraft")
    return findObjectOfType(wrapper, "net.badlion.a.yQ", 0, 5, HashSet())
        ?: findObjectOfType(db, "net.badlion.a.yQ", 0, 5, HashSet())
}

private fun currentMenu(manager: Any): Any? {
    val deque = readField(manager, "UH") as? Iterable<*>
    val current = deque?.firstOrNull()
    if (current != null) return current
    val menus = readField(manager, "UG") as? List<*>
    return menus?.lastOrNull()
}

private fun hideUpsellElements(menu: Any) {
    val holder = renderMap(menu) ?: return
    val render = eventValue(holder, "RENDER") ?: return
    for (fieldName in listOf("listeners", "Uy")) {
        val collection = readField(render, fieldName) as? Collection<*> ?: continue
        for (element in collection) {
            if (element == null) continue
            val text = readField(element, "text") as? String
            val texture = readField(element, "textureKey") as? String
            if (text == "Store" || text == "Premium" || texture == "cosmetics-category-icon-premium") {
                writeField(element, "hidden", true)
            }
        }
    }
}

private fun clickYourCosmetics(menu: Any) {
    val holder = renderMap(menu) ?: return
    val render = eventValue(holder, "RENDER") ?: return
    val renderElements = readField(render, "listeners") as? Collection<*> ?: return
    val target = renderElements.firstOrNull {
        it != null && readField(it, "text") == "Your Cosmetics"
    }
        ?: return
    val click = eventValue(holder, "MOUSE_CLICK") ?: return
    for (fieldName in listOf("Uy", "listeners")) {
        val collection = readField(click, fieldName) as? Collection<*> ?: continue
        for (item in collection) {
            if (item == null || readField(item, "CG") !== target) continue
            val action = readField(item, "Yw") ?: continue
            val onClick = runCatching {
                action.javaClass.getMethod("onClick").also { it.isAccessible = true }
            }.getOrNull() ?: continue
            onClick.invoke(action)
            return
        }
    }
}

private fun renderMap(menu: Any): Map<*, *>? {
    val elements = readField(menu, "TG") as? List<*> ?: return null
    for (element in elements) {
        val map = readField(element ?: continue, "Uq") as? Map<*, *> ?: continue
        if (map.keys.any { it?.toString() == "RENDER" }) return map
    }
    return null
}

private fun eventValue(holder: Map<*, *>, name: String): Any? =
    holder.entries.firstOrNull { it.key?.toString() == name }?.value

private fun readField(owner: Any, name: String): Any? {
    var scope: Class<*>? = owner.javaClass
    while (scope != null) {
        val current = scope
        val field = runCatching { current.getDeclaredField(name) }.getOrNull()
        if (field != null) {
            field.isAccessible = true
            return runCatching { field.get(owner) }.getOrNull()
        }
        scope = current.superclass
    }
    return null
}

private fun writeField(owner: Any, name: String, value: Any?) {
    var scope: Class<*>? = owner.javaClass
    while (scope != null) {
        val current = scope
        val field = runCatching { current.getDeclaredField(name) }.getOrNull()
        if (field != null) {
            field.isAccessible = true
            runCatching { field.set(owner, value) }
            return
        }
        scope = current.superclass
    }
}

private fun findObjectOfType(
    value: Any?,
    typeName: String,
    depth: Int,
    maxDepth: Int,
    visited: MutableSet<Int>,
): Any? {
    if (value == null || depth > maxDepth) return null
    if (value.javaClass.name == typeName) return value
    if (!visited.add(System.identityHashCode(value))) return null
    if (value is Collection<*>) {
        for (item in value) {
            findObjectOfType(item, typeName, depth + 1, maxDepth, visited)?.let { return it }
        }
        return null
    }
    if (value is Map<*, *>) {
        for ((key, item) in value) {
            findObjectOfType(key, typeName, depth + 1, maxDepth, visited)?.let { return it }
            findObjectOfType(item, typeName, depth + 1, maxDepth, visited)?.let { return it }
        }
        return null
    }
    val name = value.javaClass.name
    if (!name.startsWith("net.badlion.") && !name.startsWith("java.util.") &&
        !name.startsWith("com.google.") && !name.startsWith("com.mojang.")) return null
    var scope: Class<*>? = value.javaClass
    while (scope != null && scope.name != "java.lang.Object") {
        val current = scope
        for (field in current.declaredFields) {
            if (Modifier.isStatic(field.modifiers)) continue
            val item = runCatching { field.isAccessible = true; field.get(value) }.getOrNull() ?: continue
            findObjectOfType(item, typeName, depth + 1, maxDepth, visited)?.let { return it }
        }
        scope = current.superclass
    }
    return null
}
