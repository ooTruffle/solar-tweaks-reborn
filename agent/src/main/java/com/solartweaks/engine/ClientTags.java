package com.solartweaks.engine;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.lang.reflect.Method;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Reports Solar Tweaks to the ClientTag server and shows the Solar Tweaks tag on the players
 * around us who report it there.
 *
 * <p>Protocol, as the ClientTag mod uses it:
 * <ul>
 *   <li>a Mojang session join with a random serverId, made through the game's own session service
 *       (Solar never reads or sends the access token itself), then
 *       {@code POST /v1/login {name, serverId}} -> {@code {token, expiresIn}};</li>
 *   <li>{@code POST /v1/sync {clients: ["solartweaks"], showTag: false, lookup: [uuid]}}
 *       with {@code Authorization: Bearer <token>} -> {@code {users: {uuid: [client ids]}}}; the
 *       sync also keeps our own presence alive;</li>
 *   <li>{@code POST /v1/leave {}} when we stop being on a server.</li>
 * </ul>
 *
 * <p>Only the players already on screen (tab list and nametags) are ever looked up. The tag
 * itself is drawn by hooks in {@link SolarHooks}, which pass the network player or entity here
 * through the system class loader; every Minecraft-specific piece is reached by reflection, so
 * this class compiles and loads without the game.
 */
public final class ClientTags {
    private static final int SYNC_INTERVAL_MS = 30_000;
    private static final int MIN_SYNC_GAP_MS = 5_000;
    private static final long SEEN_TTL_MS = 60_000;
    /** Leave the server's presence after this long without drawing any player (in a menu). */
    private static final long IDLE_LEAVE_MS = 5 * 60_000;
    private static final int MAX_LOOKUP = 512;
    private static final int MAX_SEEN = 2048;
    private static final int MAX_BYTES = 1 << 20;
    private static final String CLIENT_ID = "solartweaks";
    private static final SecureRandom RANDOM = new SecureRandom();

    private static volatile boolean enabled;
    private static volatile String server = "https://clienttags.fluffykiwi.net";
    private static volatile String userAgent = "SolarEngine (Solar Tweaks tag; Lunar Client 1.8.9)";
    private static volatile ClassLoader game;
    private static volatile Thread worker;
    private static volatile boolean syncSoon;
    private static volatile long lastActivity;
    private static volatile UUID self;
    private static volatile long generation;
    private static volatile String prefixString;
    private static volatile Object prefixComponent;
    private static volatile Method componentAppend;
    private static volatile Class<?> componentClass;
    private static volatile boolean componentsBroken;

    /** Players on screen, and when we last saw them. */
    private static final Map<UUID, Long> seen = new ConcurrentHashMap<>();
    /** Players the ClientTag server says are running Solar Tweaks (plus ourselves). */
    private static final Set<UUID> tags = ConcurrentHashMap.newKeySet();
    /** Nametag components we already prefixed, so drawing stays allocation-light. */
    private static final Map<UUID, Wrapped> wrapped = new ConcurrentHashMap<>();
    private static final Map<String, Boolean> logged = new ConcurrentHashMap<>();
    private static final Map<String, Method> uuidMethods = new ConcurrentHashMap<>();

    // Worker thread only.
    private static volatile String token;
    private static long tokenExpires;
    private static long loginBlockedUntil;
    private static boolean present;

    private ClientTags() {}

    /** Called by the agent when the clientTags module is on. */
    public static void configure(String serverUrl, String engineVersion) {
        if (serverUrl != null && !serverUrl.trim().isEmpty()) {
            String s = serverUrl.trim();
            while (s.endsWith("/")) s = s.substring(0, s.length() - 1);
            server = s;
        }
        userAgent = "SolarEngine/" + engineVersion + " (Solar Tweaks tag; Lunar Client 1.8.9)";
        enabled = true;
        if (worker == null) {
            synchronized (ClientTags.class) {
                if (worker == null) {
                    Thread t = new Thread(ClientTags::loop, "Solar ClientTags");
                    t.setDaemon(true);
                    worker = t;
                    t.start();
                    Runtime.getRuntime().addShutdownHook(new Thread(ClientTags::leave, "Solar ClientTags leave"));
                }
            }
        }
    }

    // ------------------------------------------------------------------ hooks (game threads)

    /** Prefixes a tab-list player name, or returns it unchanged. */
    public static String name(String name, Object networkInfo) {
        if (!enabled || name == null || networkInfo == null) return name;
        try {
            rememberLoader(networkInfo);
            UUID uuid = uuidOf(networkInfo);
            if (uuid == null) return name;
            note(uuid);
            if (!tags.contains(uuid)) return name;
            String prefix = tagPrefix();
            if (prefix == null || name.startsWith(prefix)) return name;
            return prefix + name;
        } catch (Throwable t) {
            once("tab name", t);
            return name;
        }
    }

    /**
     * The player's UUID if the ClientTag server says they run Solar Tweaks, else null (used by
     * {@link LunarLogoSwap} for the nametag logo). Also counts them as on screen.
     */
    static UUID solarUuid(Object entity) throws Exception {
        if (!enabled || entity == null) return null;
        rememberLoader(entity);
        UUID uuid = uuidOf(entity);
        if (uuid == null) return null;
        note(uuid);
        return tags.contains(uuid) ? uuid : null;
    }

    /** Whether the ClientTag server says this player runs Solar Tweaks. Counts them as on screen. */
    static boolean solar(UUID uuid) {
        if (!enabled || uuid == null) return false;
        note(uuid);
        return tags.contains(uuid);
    }

    /** Prefixes a Lunar display component, or returns it unchanged. */
    public static Object componentFor(Object component, Object entity) {
        if (!enabled || component == null || entity == null) return component;
        try {
            rememberLoader(entity);
            UUID uuid = uuidOf(entity);
            if (uuid == null) return component;
            note(uuid);
            if (!tags.contains(uuid) || componentsBroken) return component;
            // Their Lunar logo already shows as the Solar logo: no second icon before the name.
            if (LunarLogoSwap.swapped(uuid)) return component;
            Wrapped old = wrapped.get(uuid);
            long g = generation;
            if (old != null && old.original == component && old.generation == g) return old.tagged;
            Object prefix = prefix();
            if (prefix == null) return component;
            Object tagged = componentAppend.invoke(prefix, component);
            if (tagged == null) return component;
            if (wrapped.size() > 8192) wrapped.clear();
            wrapped.put(uuid, new Wrapped(component, tagged, g));
            return tagged;
        } catch (Throwable t) {
            componentsBroken = true;
            once("nametag", t);
            return component;
        }
    }

    private static void rememberLoader(Object gameObject) {
        if (game == null) {
            ClassLoader loader = gameObject.getClass().getClassLoader();
            if (loader != null) game = loader;
        }
    }

    /** The string that goes before a tagged name: the Solar Tweaks logo, or ST if it can't be loaded. */
    private static String tagPrefix() {
        String prefix = prefixString;
        if (prefix != null) return prefix;
        synchronized (ClientTags.class) {
            if (prefixString != null) return prefixString;
            boolean icon = SolarTagIcons.prepare(game);
            String next = icon
                    ? "\u00A7c" + SolarTagIcons.ICON + "\u00A7r"
                    : "\u00A7cST\u00A7r ";
            prefixString = next;
            return next;
        }
    }

    /** The component to put before a tagged name, built from the tag prefix string. */
    private static Object prefix() {
        Object p = prefixComponent;
        if (p != null) return p;
        synchronized (ClientTags.class) {
            if (prefixComponent != null) return prefixComponent;
            try {
                String text = tagPrefix();
                Class<?> loaderClass = Class.forName(
                        "com.moonsworth.lunar.lib.adventure.text.serializer.legacy.LegacyComponentSerializer",
                        true, game);
                Object serializer = loaderClass.getMethod("legacySection").invoke(null);
                Object icon = loaderClass.getMethod("deserialize", String.class).invoke(serializer, text);
                Class<?> cc = Class.forName("com.moonsworth.lunar.lib.adventure.text.Component", true, game);
                Method append = cc.getMethod("append", cc);
                // Root in the default style: a red icon component appended to an empty root,
                // so appending the player's own component does not inherit the icon's colour.
                Object empty = cc.getMethod("empty").invoke(null);
                Object prefix = append.invoke(empty, icon);
                componentClass = cc;
                componentAppend = append;
                prefixComponent = prefix;
                return prefix;
            } catch (Throwable t) {
                componentsBroken = true;
                once("prefix component", t);
                return null;
            }
        }
    }

    /** Draws the Solar Tweaks logo character; called from the FontRenderer hook. */
    public static float drawChar(Object fontRenderer, char c) {
        return SolarTagIcons.draw(fontRenderer, c);
    }

    /** The width of the Solar Tweaks logo character; called from the FontRenderer hook. */
    public static float charWidth(char c) {
        return SolarTagIcons.width(c);
    }

    private static final class Wrapped {
        final Object original;
        final Object tagged;
        final long generation;

        Wrapped(Object original, Object tagged, long generation) {
            this.original = original;
            this.tagged = tagged;
            this.generation = generation;
        }
    }

    private static void note(UUID uuid) {
        long now = System.currentTimeMillis();
        if (now - lastActivity > 1000L) lastActivity = now;
        UUID me = self;
        if (uuid == null || uuid.version() != 4 || uuid.equals(me)) return;
        Long at = seen.get(uuid);
        if (at == null) {
            if (seen.size() < MAX_SEEN) {
                seen.put(uuid, now);
                syncSoon = true;
            }
        } else if (now - at > 10_000L) {
            seen.put(uuid, now);
        }
    }

    private static UUID uuidOf(Object gameObject) throws Exception {
        Class<?> c = gameObject.getClass();
        Method m = uuidMethods.get(c.getName());
        if (m == null) {
            m = findUuidMethod(c);
            if (m == null) return null;
            uuidMethods.put(c.getName(), m);
        }
        Object value = m.invoke(gameObject);
        if (value instanceof UUID) return (UUID) value;
        // getGameProfile() (or Lunar's bridge$getGameProfile()) -> GameProfile.getId()
        if (value != null) {
            Method id = value.getClass().getMethod("getId");
            Object uuid = id.invoke(value);
            if (uuid instanceof UUID) return (UUID) uuid;
        }
        return null;
    }

    private static Method findUuidMethod(Class<?> c) {
        String[] names = {"getUniqueID", "bridge$getUniqueID", "getUniqueId", "bridge$getUniqueId", "func_110124_au"};
        for (String name : names) {
            for (Method m : c.getMethods()) {
                if (m.getName().equals(name) && m.getParameterTypes().length == 0
                        && m.getReturnType() == UUID.class && !java.lang.reflect.Modifier.isStatic(m.getModifiers())) {
                    return m;
                }
            }
        }
        String[] profiles = {"getGameProfile", "bridge$getGameProfile", "func_146103_bH"};
        for (String name : profiles) {
            for (Method m : c.getMethods()) {
                if (m.getName().equals(name) && m.getParameterTypes().length == 0
                        && !java.lang.reflect.Modifier.isStatic(m.getModifiers())) {
                    return m;
                }
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ background

    private static void loop() {
        long lastSync = 0;
        while (true) {
            try {
                Thread.sleep(500L);
                long now = System.currentTimeMillis();
                seen.values().removeIf(at -> now - at > SEEN_TTL_MS);
                if (now - lastActivity > IDLE_LEAVE_MS) {
                    if (present) {
                        leavePresence();
                        present = false;
                    }
                    lastSync = 0;
                    continue;
                }
                boolean due = now - lastSync >= SYNC_INTERVAL_MS
                        || (syncSoon && now - lastSync >= MIN_SYNC_GAP_MS);
                if (!due) continue;
                syncSoon = false;
                lastSync = now;
                if (sync()) present = true;
            } catch (InterruptedException e) {
                return;
            } catch (Throwable t) {
                Throwable cause = t instanceof java.lang.reflect.InvocationTargetException && t.getCause() != null ? t.getCause() : t;
                once("sync", cause);
            }
        }
    }

    private static boolean sync() throws Exception {
        if (!loggedIn()) return false;
        UUID me = self;
        if (me != null) tags.add(me);
        StringBuilder body = new StringBuilder("{\"clients\":[\"")
                .append(CLIENT_ID).append("\"],\"showTag\":false,\"lookup\":[");
        int n = 0;
        Set<UUID> lookup = new HashSet<>();
        for (UUID uuid : seen.keySet()) {
            if (n == MAX_LOOKUP) break;
            if (me != null && me.equals(uuid)) continue;
            lookup.add(uuid);
            if (n++ > 0) body.append(',');
            body.append('"').append(uuid).append('"');
        }
        body.append("]}");
        Http r = post("/v1/sync", body.toString(), token);
        if (r.status == 401) {
            token = null;
            tags.clear();
            wrapped.clear();
            generation++;
            return false;
        }
        if (r.status != 200) throw new IOException("sync answered " + r.status);
        Object json = ClientmeticsCapes.Json.parse(r.text());
        if (!(json instanceof Map)) return false;
        Map<?, ?> root = (Map<?, ?>) json;
        Set<UUID> next = new HashSet<>();
        Object users = root.get("users");
        if (users instanceof Map) {
            for (Map.Entry<?, ?> e : ((Map<?, ?>) users).entrySet()) {
                UUID uuid = uuid(String.valueOf(e.getKey()));
                if (uuid == null || !(e.getValue() instanceof Iterable)) continue;
                for (Object id : (Iterable<?>) e.getValue()) {
                    if (CLIENT_ID.equals(String.valueOf(id))) {
                        next.add(uuid);
                        break;
                    }
                }
            }
        }
        if (me != null) next.add(me);
        if (!next.equals(tags)) {
            tags.clear();
            tags.addAll(next);
            wrapped.clear();
            generation++;
        }
        return true;
    }

    private static boolean loggedIn() throws Exception {
        long now = System.currentTimeMillis();
        if (token != null && now < tokenExpires - 60_000L) return true;
        if (now < loginBlockedUntil) return false;
        ClassLoader g = game;
        if (g == null) return false;
        loginBlockedUntil = now + 15_000L; // after a failure, try again in 15 s
        String serverId = serverId();
        Object[] profile;
        Http r;
        synchronized (SessionJoins.LOCK) { // one join at a time, until the server has checked it
            profile = Mc.joinServer(serverId, g); // {name, uuid}, via the game's session service
            String body = "{\"name\":" + ClientmeticsCapes.Json.quote((String) profile[0])
                    + ",\"serverId\":" + ClientmeticsCapes.Json.quote(serverId) + "}";
            r = post("/v1/login", body, null);
        }
        if (r.status != 200) throw new IOException("login answered " + r.status);
        Object json = ClientmeticsCapes.Json.parse(r.text());
        if (!(json instanceof Map)) throw new IOException("bad login answer");
        Map<?, ?> m = (Map<?, ?>) json;
        Object t = m.get("token");
        if (!(t instanceof String)) throw new IOException("login gave no token");
        long ttl = m.get("expiresIn") instanceof Number ? ((Number) m.get("expiresIn")).longValue() * 1000 : 3_600_000L;
        token = (String) t;
        tokenExpires = now + ttl;
        self = profile[1] instanceof UUID ? (UUID) profile[1] : uuid(String.valueOf(m.get("uuid")));
        loginBlockedUntil = 0L;
        log("signed in to " + server);
        return true;
    }

    private static void leavePresence() {
        String t = token;
        if (t != null) {
            try {
                post("/v1/leave", "{}", t);
            } catch (Throwable ignored) {
                // best effort; presence expires on the server by itself
            }
        }
        tags.clear();
        wrapped.clear();
        generation++;
        syncSoon = false;
    }

    private static void leave() {
        leavePresence();
    }

    // ------------------------------------------------------------------ HTTP

    private static final class Http {
        final int status;
        final byte[] body;

        Http(int status, byte[] body) {
            this.status = status;
            this.body = body;
        }

        String text() {
            return new String(body, StandardCharsets.UTF_8);
        }
    }

    private static Http post(String path, String json, String bearer) throws IOException {
        HttpURLConnection c = (HttpURLConnection) new URL(server + path).openConnection();
        c.setRequestMethod("POST");
        c.setConnectTimeout(8_000);
        c.setReadTimeout(15_000);
        c.setInstanceFollowRedirects(false);
        c.setRequestProperty("User-Agent", userAgent);
        c.setRequestProperty("Accept", "application/json");
        if (bearer != null) c.setRequestProperty("Authorization", "Bearer " + bearer);
        byte[] out = json.getBytes(StandardCharsets.UTF_8);
        c.setDoOutput(true);
        c.setRequestProperty("Content-Type", "application/json");
        c.setFixedLengthStreamingMode(out.length);
        try (OutputStream o = c.getOutputStream()) {
            o.write(out);
        }
        int status = c.getResponseCode();
        InputStream in = status >= 400 ? c.getErrorStream() : c.getInputStream();
        byte[] body = new byte[0];
        if (in != null) {
            try (InputStream i = in) {
                ByteArrayOutputStream buf = new ByteArrayOutputStream();
                byte[] b = new byte[16384];
                int n;
                while ((n = i.read(b)) > 0) {
                    buf.write(b, 0, n);
                    if (buf.size() > MAX_BYTES) throw new IOException("answer too large");
                }
                body = buf.toByteArray();
            }
        }
        c.disconnect();
        return new Http(status, body);
    }

    // ------------------------------------------------------------------ Minecraft (reflection)

    /** The game's classes, reached through the loader that loaded the player. */
    static final class Mc {
        private static final Map<String, Method> cache = new ConcurrentHashMap<>();

        interface Test {
            boolean ok(Method m);
        }

        static Method find(Class<?> owner, String key, String[] names, Test test) throws NoSuchMethodException {
            String k = owner.getName() + "#" + key;
            Method hit = cache.get(k);
            if (hit != null) return hit;
            Method[] all = owner.getMethods();
            for (String n : names) {
                for (Method m : all) {
                    if (m.getName().equals(n) && test.ok(m)) {
                        hit = m;
                        break;
                    }
                }
                if (hit != null) break;
            }
            if (hit == null) {
                for (Method m : all) {
                    if (!test.ok(m)) continue;
                    if (hit != null) {
                        throw new NoSuchMethodException(owner.getName() + ": more than one " + key
                                + " (" + hit.getName() + ", " + m.getName() + ")");
                    }
                    hit = m;
                }
            }
            if (hit == null) throw new NoSuchMethodException(owner.getName() + ": no " + key);
            hit.setAccessible(true);
            cache.put(k, hit);
            return hit;
        }

        static boolean noArgs(Method m) {
            return m.getParameterTypes().length == 0;
        }

        static boolean returns(Method m, Class<?> type) {
            return noArgs(m) && m.getReturnType() == type && !java.lang.reflect.Modifier.isStatic(m.getModifiers());
        }

        static Object minecraft(ClassLoader loader) throws Exception {
            Class<?> mc = Class.forName("net.minecraft.client.Minecraft", true, loader);
            return find(mc, "instance", new String[]{"getMinecraft", "func_71410_x"},
                    m -> noArgs(m) && java.lang.reflect.Modifier.isStatic(m.getModifiers()) && m.getReturnType() == mc).invoke(null);
        }

        /** Mojang session join for the signed-in account. Returns {name, uuid}. */
        static Object[] joinServer(String serverId, ClassLoader loader) throws Exception {
            Object mc = minecraft(loader);
            Class<?> sessionClass = Class.forName("net.minecraft.util.Session", true, loader);
            Class<?> serviceClass = Class.forName("com.mojang.authlib.minecraft.MinecraftSessionService", true, loader);
            Class<?> gameProfile = Class.forName("com.mojang.authlib.GameProfile", true, loader);
            Object session = find(mc.getClass(), "session", new String[]{"getSession", "func_110432_I"},
                    m -> returns(m, sessionClass)).invoke(mc);
            Object service = find(mc.getClass(), "sessionService", new String[]{"getSessionService", "func_152347_ac"},
                    m -> returns(m, serviceClass)).invoke(mc);
            Object profile = find(sessionClass, "profile", new String[]{"getProfile", "func_148256_e"},
                    m -> returns(m, gameProfile)).invoke(session);
            String token = token(sessionClass, session);
            // The token goes straight from the game's session object to Mojang's own session
            // service, as when joining a server; it is not kept or logged here.
            serviceClass.getMethod("joinServer", gameProfile, String.class, String.class)
                    .invoke(service, profile, token, serverId);
            return new Object[]{gameProfile.getMethod("getName").invoke(profile), gameProfile.getMethod("getId").invoke(profile)};
        }

        private static String token(Class<?> sessionClass, Object session) throws Exception {
            for (String n : new String[]{"getToken", "bridge$getToken", "func_148254_d"}) {
                try {
                    Method m = sessionClass.getMethod(n);
                    if (m.getReturnType() == String.class) return (String) m.invoke(session);
                } catch (NoSuchMethodException ignored) {
                    // next
                }
            }
            // Renamed: the session id string is "token:<token>:<uuid>".
            for (Method m : sessionClass.getMethods()) {
                if (!returns(m, String.class)) continue;
                Object v = m.invoke(session);
                if (v instanceof String && ((String) v).startsWith("token:")) {
                    String[] parts = ((String) v).split(":");
                    if (parts.length >= 3) return parts[1];
                }
            }
            throw new NoSuchMethodException("session token getter");
        }
    }

    // ------------------------------------------------------------------ helpers

    private static String serverId() {
        String letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
        StringBuilder sb = new StringBuilder(32);
        for (int i = 0; i < 32; i++) sb.append(letters.charAt(RANDOM.nextInt(letters.length())));
        return sb.toString();
    }

    private static UUID uuid(String s) {
        try {
            return UUID.fromString(s);
        } catch (Exception e) {
            return null;
        }
    }

    /** Logs a problem once per kind (no spam from the render thread). Never includes tokens. */
    private static void once(String what, Throwable t) {
        if (logged.putIfAbsent(what, Boolean.TRUE) == null) {
            Throwable cause = t instanceof java.lang.reflect.InvocationTargetException && t.getCause() != null ? t.getCause() : t;
            log(what + ": " + cause.getClass().getSimpleName() + (cause.getMessage() != null ? " - " + cause.getMessage() : ""));
        }
    }

    private static void log(String message) {
        System.out.println("[SolarEngine] clientTags: " + message);
    }
}
