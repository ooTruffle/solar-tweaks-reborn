package com.solartweaks.engine.tweaks

import com.solartweaks.engine.*
import java.io.BufferedReader
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.InputStreamReader
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.lang.reflect.Field
import java.lang.reflect.Method
import java.lang.reflect.Modifier
import java.lang.reflect.Proxy
import java.util.Properties

private const val COSMETIC_DB = "net.badlion.a.db"
private const val COSMETIC_MANAGER = "net.badlion.a.aCY"
private const val COSMETIC_STATE = "net.badlion.clientcommon.type.cosmetics.response.a"
private const val COSMETIC_ITEM = "net.badlion.a.aCV"
private const val COSMETIC_NODE = "net.badlion.a.aNN"
private const val COSMETIC_TYPE = "net.badlion.a.aNI"
private const val EMOTE_MANAGER = "net.badlion.a.ek"
private const val EMOTE_RESOURCES = "net.badlion.clientcommon.util.x"
private const val EMOTE_LIST = "net.badlion.a.aDs"
private const val EMOTE_ENTRY = "net.badlion.a.aDr"
private const val EMOTE_MODEL = "net.badlion.clientcommon.emotes.emotes.Emote"

private var lastLocalCosmeticApply = 0L
private var localCosmeticStartupAt = 0L
private var lastCosmeticError = ""
private var catalogNoticeLogged = false
private var emoteNoticeLogged = false
private var cachedEmoteIds: List<String>? = null
private var cachedEmoteCosmeticIds: List<Int>? = null
private var equipCaptureInstalled = false
private var lastEquipCaptureAttempt = 0L
private val equipCaptureLock = Any()
private val pendingEnableIds = LinkedHashSet<Int>()
private val pendingDisableIds = LinkedHashSet<Int>()
private var pendingDisableAll = false
private val localSelections = HashMap<Any, Int>()
private val locallyDisabledTypes = HashSet<Any>()
private var persistedSelectionsLoaded = false
private var lastPersistError = ""
@Volatile
private var suppressEquipCaptureUntil = 0L

/**
 * Local-only cosmetic/emote unlock, ported from the OpenBadlion cosmetic research agent.
 *
 * The client's own catalog is used to synthesize entries into the local wardrobe list and
 * rebuild its owned cache. No request is sent, the server still decides what may actually be
 * equipped, and other players never see local entries. Selected type/id entries are persisted in a
 * sidecar next to the engine config. Badlion class names are pinned to the 1.8.9 client build this
 * fork targets.
 */
fun applyLocalCosmeticOverrides() {
    if (!isModuleEnabled<BadlionLocalCosmetics>()) return
    val now = System.currentTimeMillis()
    if (localCosmeticStartupAt == 0L) localCosmeticStartupAt = now + 8000L
    if (now < localCosmeticStartupAt) return
    if (now - lastLocalCosmeticApply < 2000L) return
    lastLocalCosmeticApply = now

    val module = getModule<BadlionLocalCosmetics>()
    runCatching { if (module.markPremium) markLocalPremium() }

    val dbClass = badlionClass(COSMETIC_DB) ?: return
    val db = runCatching { dbClass.getMethod("getInstance").invoke(null) }.getOrNull() ?: return
    val manager = runCatching { dbClass.getMethod("eY").invoke(db) }.getOrNull() ?: return
    val loader = dbClass.classLoader

    var injected = false
    if (module.addCatalogToOwnedCache) {
        injected = runCatching { unlockCatalog(manager, loader) }
            .onFailure { logCosmeticFailure(it) }
            .getOrDefault(false)
    }
    if (module.seedEmoteEntitlements) {
        injected = runCatching { unlockEmotes(db, dbClass, manager, loader) }
            .onFailure { logCosmeticFailure(it) }
            .getOrDefault(false) || injected
    }
    runCatching { ensureEquipCapture(manager) }
        .onFailure { logCosmeticFailure(it) }
    runCatching { applyEquipOverlay(manager, loader, injected) }
        .onFailure { logCosmeticFailure(it) }
}

/**
 * Captures the client's cosmetic selection log lines and applies the selected items to the local
 * wardrobe list even when the server refuses the equip. The server remains authoritative; this
 * only changes what this client renders.
 */
private fun ensureEquipCapture(manager: Any) {
    if (equipCaptureInstalled) return
    val now = System.currentTimeMillis()
    if (now - lastEquipCaptureAttempt < 5000L) return
    lastEquipCaptureAttempt = now

    val logger = findStaticLogger(manager) ?: return
    val appenderClass = runCatching {
        Class.forName("org.apache.logging.log4j.core.Appender", false, logger.javaClass.classLoader)
    }.getOrNull() ?: return
    if (!appenderClass.isInterface) return
    val handler = java.lang.reflect.InvocationHandler { proxy, method, args ->
        when (method.name) {
            "append" -> {
                runCatching { args?.getOrNull(0)?.let { parseEquipEvent(it) } }
                null
            }
            "getName" -> "solar-equip-capture"
            "start", "stop", "setHandler", "setLayout" -> null
            "isStarted", "ignoreExceptions" -> true
            "equals" -> proxy === args?.getOrNull(0)
            "hashCode" -> System.identityHashCode(proxy)
            "toString" -> "SolarEquipCapture"
            else -> defaultReturn(method.returnType)
        }
    }
    val appender = Proxy.newProxyInstance(appenderClass.classLoader, arrayOf(appenderClass), handler)
    val addAppender = runCatching {
        logger.javaClass.methods.firstOrNull {
            it.name == "addAppender" && it.parameterCount == 1 &&
                it.parameterTypes[0].isAssignableFrom(appenderClass)
        }
    }.getOrNull() ?: return
    addAppender.invoke(logger, appender)
    equipCaptureInstalled = true
}

private fun findStaticLogger(manager: Any): Any? {
    var scope: Class<*>? = manager.javaClass
    while (scope != null) {
        val current = scope
        for (f in current.declaredFields) {
            if (!Modifier.isStatic(f.modifiers)) continue
            runCatching { f.isAccessible = true }
            val value = runCatching { f.get(null) }.getOrNull() ?: continue
            if (value.javaClass.name.startsWith("org.apache.logging.log4j.")) return value
        }
        scope = current.superclass
    }
    return null
}

private fun defaultReturn(type: Class<*>): Any? = when {
    type == Boolean::class.javaPrimitiveType -> false
    type == Int::class.javaPrimitiveType -> 0
    type == Long::class.javaPrimitiveType -> 0L
    type == Short::class.javaPrimitiveType -> 0.toShort()
    type == Byte::class.javaPrimitiveType -> 0.toByte()
    type == Char::class.javaPrimitiveType -> '\u0000'
    type == Float::class.javaPrimitiveType -> 0f
    type == Double::class.javaPrimitiveType -> 0.0
    else -> null
}

private fun parseEquipEvent(event: Any) {
    if (System.currentTimeMillis() < suppressEquipCaptureUntil) return
    val message = runCatching { event.javaClass.getMethod("getMessage").invoke(event) }.getOrNull() ?: return
    val format = runCatching { message.javaClass.getMethod("getFormat").invoke(message) as? String }.getOrNull()
    val formatted = runCatching { message.javaClass.getMethod("getFormattedMessage").invoke(message) as? String }.getOrNull()
    val text = format ?: formatted ?: return
    if (text.startsWith("Disabling all cosmetics")) {
        synchronized(equipCaptureLock) { pendingDisableAll = true }
        return
    }
    val enabling = text.startsWith("Enabling cosmetic")
    val disabling = text.startsWith("Disabling cosmetic") && !text.startsWith("Disabling all cosmetics")
    if (!enabling && !disabling) return
    val params = runCatching {
        message.javaClass.getMethod("getParameters").invoke(message) as? Array<*>
    }.getOrNull()
    val id = (params?.firstOrNull() as? Number)?.toInt()
        ?: Regex("(\\d+)").find(formatted ?: text)?.groupValues?.getOrNull(1)?.toIntOrNull()
        ?: return
    synchronized(equipCaptureLock) {
        if (enabling) pendingEnableIds.add(id) else pendingDisableIds.add(id)
    }
}

private fun applyEquipOverlay(manager: Any, loader: ClassLoader?, injectionChanged: Boolean) {
    val state = fieldValueOfType(manager, COSMETIC_STATE) ?: return
    val list = field(state.javaClass, "cosmetics")?.get(state) as? MutableList<*> ?: return
    val itemClass = badlionClass(COSMETIC_ITEM, loader) ?: return
    val itemId = field(itemClass, "cosmeticId") ?: return
    val itemType = field(itemClass, "cosmeticType") ?: return
    val activeField = field(itemClass, "active") ?: return

    @Suppress("UNCHECKED_CAST")
    val items = list as MutableList<Any?>
    val enabledById = HashMap<Int, MutableList<Any>>()
    for (entry in items) {
        if (entry == null) continue
        enabledById.getOrPut(itemId.getInt(entry)) { ArrayList() }.add(entry)
    }
    val loadedNow = loadPersistedSelections(items, itemType)

    val enableIds = synchronized(equipCaptureLock) {
        val copy = pendingEnableIds.toList()
        pendingEnableIds.clear()
        copy
    }
    val disableIds = synchronized(equipCaptureLock) {
        val copy = pendingDisableIds.toList()
        pendingDisableIds.clear()
        copy
    }
    val disableAll = synchronized(equipCaptureLock) {
        val value = pendingDisableAll
        pendingDisableAll = false
        value
    }

    var processed = false
    var persistedDirty = disableAll
    if (disableAll) {
        localSelections.clear()
        locallyDisabledTypes.clear()
        processed = true
    }

    for (id in enableIds) {
        val entries = enabledById[id] ?: continue
        processed = true
        persistedDirty = true
        for (entry in entries) {
            val type = itemType.get(entry) ?: continue
            localSelections[type] = id
            locallyDisabledTypes.remove(type)
        }
    }
    for (id in disableIds) {
        val entries = enabledById[id] ?: continue
        processed = true
        persistedDirty = true
        for (entry in entries) {
            val type = itemType.get(entry) ?: continue
            if (localSelections[type] == id) localSelections.remove(type)
            locallyDisabledTypes.add(type)
        }
    }
    if (persistedDirty) savePersistedSelections()

    if (!injectionChanged && !loadedNow && !processed) return

    var changed = false
    synchronized(items) {
        for (entry in items) {
            if (entry == null) continue
            val type = itemType.get(entry) ?: continue
            val id = itemId.getInt(entry)
            val current = activeField.getBoolean(entry)
            val desired = when {
                locallyDisabledTypes.contains(type) -> false
                localSelections.containsKey(type) -> localSelections[type] == id
                disableAll -> false
                else -> current
            }
            if (desired != current) {
                activeField.setBoolean(entry, desired)
                changed = true
            }
        }
    }
    if (injectionChanged || changed) {
        rebuild(state)
    }
}

private fun cosmeticTypeName(type: Any?): String? = when (type) {
    null -> null
    is Enum<*> -> type.name
    else -> type.toString()
}

private fun selectionStoreFile(): File? {
    val directory = runCatching { globalConfigFile.parentFile }.getOrNull() ?: return null
    return File(directory, "cosmetic-selections.properties")
}

/**
 * Restores locally selected cosmetic ids from the sidecar file next to the engine config.
 * Selections are keyed by cosmetic type so repeated ids in different slots stay independent.
 */
private fun loadPersistedSelections(items: List<Any?>, itemType: Field): Boolean {
    if (persistedSelectionsLoaded) return false
    val file = selectionStoreFile() ?: return false
    if (!file.isFile) {
        persistedSelectionsLoaded = true
        return false
    }

    val typeByName = HashMap<String, Any>()
    for (entry in items) {
        if (entry == null) continue
        val type = itemType.get(entry) ?: continue
        val name = cosmeticTypeName(type) ?: continue
        typeByName[name] = type
    }

    val properties = Properties()
    val loaded = runCatching { FileInputStream(file).use { properties.load(it) } }.isSuccess
    if (!loaded) {
        persistedSelectionsLoaded = true
        return false
    }
    val selectedNames = properties.stringPropertyNames().filter { it.startsWith("selected.") }
    if (selectedNames.isNotEmpty() && typeByName.isEmpty()) return false
    localSelections.clear()
    locallyDisabledTypes.clear()
    var restored = false
    for (name in properties.stringPropertyNames()) {
        if (name.startsWith("selected.")) {
            val type = typeByName[name.removePrefix("selected.")] ?: continue
            val id = properties.getProperty(name).toIntOrNull() ?: continue
            localSelections[type] = id
            restored = true
        } else if (name.startsWith("disabledType.")) {
            val type = typeByName[name.removePrefix("disabledType.")] ?: continue
            locallyDisabledTypes.add(type)
            restored = true
        }
    }
    persistedSelectionsLoaded = true
    return restored
}

private fun savePersistedSelections() {
    val file = selectionStoreFile() ?: return
    try {
        val properties = Properties()
        for ((type, id) in localSelections.entries.sortedBy { cosmeticTypeName(it.key) ?: "" }) {
            val name = cosmeticTypeName(type) ?: continue
            properties.setProperty("selected.$name", id.toString())
        }
        for (type in locallyDisabledTypes) {
            val name = cosmeticTypeName(type) ?: continue
            properties.setProperty("disabledType.$name", "true")
        }
        val directory = file.parentFile
        if (directory != null && !directory.exists()) directory.mkdirs()
        val temp = File(directory, file.name + ".tmp")
        FileOutputStream(temp).use { properties.store(it, "Solar Tweaks local cosmetic selections") }
        Files.move(temp.toPath(), file.toPath(), StandardCopyOption.REPLACE_EXISTING)
    } catch (failure: Throwable) {
        val message = failure.toString()
        if (message != lastPersistError) {
            lastPersistError = message
            println("Solar Engine: could not save local cosmetic selections: $message")
        }
    }
}

private fun markLocalPremium() {
    val wrapperClass = badlionClass("net.badlion.client.Wrapper") ?: return
    val wrapper = wrapperClass.getMethod("getInstance").invoke(null) ?: return
    field(wrapperClass, "premium")?.setBoolean(wrapper, true)
}

private fun unlockCatalog(manager: Any, loader: ClassLoader?): Boolean {
    val state = fieldValueOfType(manager, COSMETIC_STATE) ?: return false
    val list = field(state.javaClass, "cosmetics")?.get(state) as? MutableList<*> ?: return false
    if (list.isEmpty()) return false
    val catalog = field(manager.javaClass, "registeredCosmetics")?.get(manager) as? Map<*, *> ?: return false
    if (catalog.isEmpty()) return false

    val itemClass = badlionClass(COSMETIC_ITEM, loader) ?: return false
    val nodeClass = badlionClass(COSMETIC_NODE, loader) ?: return false
    val itemId = field(itemClass, "cosmeticId") ?: return false
    val itemType = field(itemClass, "cosmeticType") ?: return false
    val allocator = unsafeAllocator() ?: return false
    val unsafe = allocator.first
    val allocate = allocator.second
    val nodeId = method(nodeClass, "brv") ?: return false
    val nodeType = method(nodeClass, "buJ") ?: return false

    var added = 0
    @Suppress("UNCHECKED_CAST")
    val items = list as MutableList<Any?>
    synchronized(items) {
        val present = HashSet<String>()
        for (entry in items) {
            if (entry == null) continue
            present.add(itemId.getInt(entry).toString() + ":" + itemType.get(entry))
        }
        for (node in catalog.values) {
            if (node == null) continue
            val id = nodeId.invoke(node) as? Number ?: continue
            val type = nodeType.invoke(node) ?: continue
            val key = id.toInt().toString() + ":" + type
            if (present.add(key)) {
                val item = allocate.invoke(unsafe, itemClass) ?: continue
                itemId.setInt(item, id.toInt())
                itemType.set(item, type)
                items.add(item)
                added++
            }
        }
    }
    if (added > 0) {
        if (!catalogNoticeLogged) {
            println("Solar Engine: local wardrobe unlocked ($added catalog entries; ${items.size} local entries)")
            catalogNoticeLogged = true
        }
    }
    return added > 0
}

private fun unlockEmotes(db: Any, dbClass: Class<*>, manager: Any, loader: ClassLoader?): Boolean {
    val emoteManager = fieldValueOfType(db, EMOTE_MANAGER)
        ?: field(db.javaClass, "ek")?.get(db)
        ?: return false
    val ids = emoteIds(dbClass, loader) ?: return false
    val cosmetics = emoteCosmeticIds(dbClass, loader, ids) ?: return false
    val owned = field(emoteManager.javaClass, "oT")?.get(emoteManager) as? MutableSet<*> ?: return false
    var addedIds = 0
    @Suppress("UNCHECKED_CAST")
    val ownedIds = owned as MutableSet<String>
    synchronized(ownedIds) {
        for (id in ids) {
            if (ownedIds.add(id)) addedIds++
        }
    }

    var addedCosmetics = 0
    if (cosmetics.isNotEmpty()) {
        val state = fieldValueOfType(manager, COSMETIC_STATE)
        val list = state?.let { field(it.javaClass, "cosmetics")?.get(it) as? MutableList<*> }
        val itemClass = badlionClass(COSMETIC_ITEM, loader)
        val typeEnum = badlionClass(COSMETIC_TYPE, loader)
        val emoteType = typeEnum?.getField("EMOTE")?.get(null)
        val itemId = itemClass?.let { field(it, "cosmeticId") }
        val itemType = itemClass?.let { field(it, "cosmeticType") }
        val allocator = unsafeAllocator()
        val unsafe = allocator?.first
        val allocate = allocator?.second
        if (state != null && list != null && itemClass != null && itemType != null && itemId != null &&
            emoteType != null && unsafe != null && allocate != null
        ) {
            @Suppress("UNCHECKED_CAST")
            val items = list as MutableList<Any?>
            synchronized(items) {
                val present = HashSet<Int>()
                for (entry in items) {
                    if (entry != null) present.add(itemId.getInt(entry))
                }
                for (id in cosmetics) {
                    if (present.add(id)) {
                        val item = allocate.invoke(unsafe, itemClass) ?: continue
                        itemId.setInt(item, id)
                        itemType.set(item, emoteType)
                        items.add(item)
                        addedCosmetics++
                    }
                }
            }
        }
    }

    if (addedIds > 0 || addedCosmetics > 0) {
        if (addedIds > 0) {
            runCatching { emoteManager.javaClass.getMethod("load").invoke(emoteManager) }
        }
        if (!emoteNoticeLogged) {
            println("Solar Engine: local emote catalog seeded (+$addedIds ids, +$addedCosmetics emote entries)")
            emoteNoticeLogged = true
        }
    }
    return addedCosmetics > 0
}

private fun emoteIds(dbClass: Class<*>, loader: ClassLoader?): List<String>? {
    cachedEmoteIds?.let { return it }
    val entries = emoteEntries(dbClass, loader) ?: return null
    val result = entries.first
    if (result.isNotEmpty()) {
        cachedEmoteIds = result
        cachedEmoteCosmeticIds = entries.second
    }
    return result
}

private fun emoteCosmeticIds(
    dbClass: Class<*>,
    loader: ClassLoader?,
    ids: List<String>,
): List<Int>? {
    cachedEmoteCosmeticIds?.let { return it }
    val entries = emoteEntries(dbClass, loader) ?: return null
    if (entries.first.isNotEmpty()) {
        cachedEmoteIds = entries.first
        cachedEmoteCosmeticIds = entries.second
        return entries.second
    }
    return if (ids.isEmpty()) emptyList() else null
}

/** Returns the bundled emote ids and their numeric EMOTE-cosmetic ids, or null when not readable yet. */
private fun emoteEntries(
    dbClass: Class<*>,
    loader: ClassLoader?,
): Pair<List<String>, List<Int>>? {
    val resources = badlionClass(EMOTE_RESOURCES, loader) ?: return null
    val listClass = badlionClass(EMOTE_LIST, loader) ?: return null
    val entryClass = badlionClass(EMOTE_ENTRY, loader) ?: return null
    val modelClass = badlionClass(EMOTE_MODEL, loader) ?: return null
    val gson = field(dbClass, "iR")?.get(null) ?: return null
    val open = runCatching { resources.getMethod("getResourceAsStream", String::class.java) }.getOrNull()
        ?: return null
    val fromJson = runCatching {
        gson.javaClass.getMethod("fromJson", java.io.Reader::class.java, Class::class.java)
    }.getOrNull() ?: return null
    val getList = method(listClass, "buG") ?: return null
    val getEmote = method(entryClass, "bcj") ?: return null
    val getEntryId = method(entryClass, "brv") ?: return null
    val emoteId = field(modelClass, "id") ?: return null

    val stream = runCatching { open.invoke(null, "blc/cosmetics/emotes.json") as? java.io.InputStream }.getOrNull()
        ?: return null
    return try {
        val reader = BufferedReader(InputStreamReader(stream, Charsets.UTF_8))
        val shape = fromJson.invoke(gson, reader, listClass) ?: return null
        val entries = getList.invoke(shape) as? List<*> ?: return null
        val ids = ArrayList<String>(entries.size)
        val cosmeticIds = ArrayList<Int>(entries.size)
        for (entry in entries) {
            if (entry == null) continue
            val emote = getEmote.invoke(entry) ?: continue
            val id = emoteId.get(emote) as? String ?: continue
            ids.add(id)
            (getEntryId.invoke(entry) as? Number)?.let { cosmeticIds.add(it.toInt()) }
        }
        ids to cosmeticIds
    } catch (_: Throwable) {
        null
    } finally {
        runCatching { stream.close() }
    }
}

private fun rebuild(state: Any) {
    suppressEquipCaptureUntil = System.currentTimeMillis() + 3000L
    runCatching { method(state.javaClass, "gt")?.invoke(state) }
}

private fun unsafeAllocator(): Pair<Any, Method>? {
    return runCatching {
        val unsafeClass = Class.forName("sun.misc.Unsafe")
        val f = unsafeClass.getDeclaredField("theUnsafe")
        f.isAccessible = true
        val unsafe = f.get(null)
        val allocate = unsafeClass.getMethod("allocateInstance", Class::class.java)
        unsafe to allocate
    }.getOrNull()
}

private fun badlionClass(name: String, loader: ClassLoader? = null): Class<*>? {
    globalInstrumentation.allLoadedClasses.firstOrNull { it.name == name }?.let { return it }
    return runCatching {
        Class.forName(name, false, loader ?: ClassLoader.getSystemClassLoader())
    }.getOrNull()
}

private fun fieldValueOfType(owner: Any, typeName: String): Any? {
    var scope: Class<*>? = owner.javaClass
    while (scope != null) {
        for (f in scope.declaredFields) {
            f.isAccessible = true
            val value = runCatching { f.get(owner) }.getOrNull() ?: continue
            if (value.javaClass.name == typeName) return value
        }
        scope = scope.superclass
    }
    return null
}

private fun field(type: Class<*>, name: String): Field? {
    var current: Class<*>? = type
    while (current != null) {
        val scope = current
        val found = runCatching { scope.getDeclaredField(name) }.getOrNull()
        if (found != null) {
            found.isAccessible = true
            return found
        }
        current = scope.superclass
    }
    return null
}

private fun method(type: Class<*>, name: String): Method? {
    var current: Class<*>? = type
    while (current != null) {
        val scope = current
        val found = runCatching { scope.getDeclaredMethod(name) }.getOrNull()
        if (found != null) {
            found.isAccessible = true
            return found
        }
        current = scope.superclass
    }
    return null
}

private fun logCosmeticFailure(error: Throwable) {
    val text = error.toString()
    if (text != lastCosmeticError) {
        lastCosmeticError = text
        println("Solar Engine: local cosmetic unlock failed: $text")
    }
}
