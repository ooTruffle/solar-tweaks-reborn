package com.solartweaks.engine;

import java.awt.image.BufferedImage;
import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.lang.reflect.Constructor;
import java.lang.reflect.Method;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Capes from the Clientmetics server (the ones uploaded with its {@code upload-cape.mjs}), shown on
 * the players the server says wear them. Only that server's own capes; no other client's.
 *
 * <p>Protocol, as the Clientmetics mod uses it:
 * <ul>
 *   <li>a Mojang session join with a random serverId, made through the game's own session service
 *       (Solar never reads or sends the access token itself), then
 *       {@code POST /v1/login {name, serverId}} -> {@code {token, expiresIn}};</li>
 *   <li>{@code POST /v1/sync {lookup: [uuid]}} with {@code Authorization: Bearer <token>} ->
 *       {@code {capes: {uuid: cape}, cape: ours}}, a cape being {@code {id, hash, fps, ...}};</li>
 *   <li>{@code GET /v1/capes/<id>.png}, checked against the cape's SHA-256.</li>
 * </ul>
 * A cape PNG is the vanilla 64x32 layout at any scale, or such frames stacked top to bottom.
 * Recolourable capes show in their uploaded colours.
 *
 * <p>Called from the game's render thread through {@link #capeFor(Object)} (by a hook in the cape
 * layer, through the system class loader); everything Minecraft-specific is done by reflection on
 * the game's own classes, so this class compiles and loads without them.
 */
public final class ClientmeticsCapes {
    private static final int SYNC_INTERVAL_MS = 10_000;
    private static final int MIN_SYNC_GAP_MS = 3_000;   // the server allows 30 syncs a minute
    private static final int SEEN_TTL_MS = 60_000;      // look players up while rendered recently
    private static final int MAX_LOOKUP = 512;
    private static final int MAX_FRAMES = 64;
    private static final int MAX_WIDTH = 2048;
    private static final int MAX_BYTES = 12 << 20;
    /** Shutdown hooks must not hold the game's process open; leave is best effort. */
    private static final int LEAVE_TIMEOUT_MS = 1_500;

    private static volatile boolean enabled;
    private static volatile String server = "https://clientmetics.fluffykiwi.net";
    private static volatile String userAgent = "SolarEngine (Clientmetics capes; Lunar Client 1.8.9)";

    private static final Map<UUID, Long> seen = new ConcurrentHashMap<>();
    private static final Map<UUID, Cape> capes = new ConcurrentHashMap<>();
    private static final Map<String, Frames> images = new ConcurrentHashMap<>();
    /** Cape hashes whose download failed, and when: tried again after FAILED_RETRY_MS. */
    private static final Map<String, Long> failed = new ConcurrentHashMap<>();
    private static final long FAILED_RETRY_MS = 30_000;
    private static final Map<String, Boolean> downloading = new ConcurrentHashMap<>();

    // Locker panel (see web()): what the last sync said we may wear, and a pick to send.
    private static volatile List<Map<?, ?>> available = new ArrayList<>();
    private static volatile String ownId;
    private static volatile boolean synced;
    private static volatile String problem;
    private static volatile long webWanted;
    private static final java.util.concurrent.atomic.AtomicReference<String> pick = new java.util.concurrent.atomic.AtomicReference<>();
    private static final Map<String, byte[]> previews = new ConcurrentHashMap<>();

    private static volatile ClassLoader game;
    private static volatile Thread worker;
    private static volatile boolean syncSoon;

    private static String token;
    private static long tokenExpires;
    private static UUID self;
    private static long loginBlockedUntil;

    private ClientmeticsCapes() {}

    /** Called by the agent when the clientmeticsCapes module is on. */
    public static void configure(String serverUrl, String engineVersion) {
        if (serverUrl != null && !serverUrl.trim().isEmpty()) {
            String s = serverUrl.trim();
            while (s.endsWith("/")) s = s.substring(0, s.length() - 1);
            server = s;
        }
        userAgent = "SolarEngine/" + engineVersion + " (Clientmetics capes; Lunar Client 1.8.9)";
        enabled = true;
    }

    // ------------------------------------------------------------------ render thread

    /** The game's class loader, learned from the agent's transformer when the first game class loads. */
    static void noteGameLoader(ClassLoader loader) {
        if (loader != null && game == null) game = loader;
    }

    /** The cape texture (a ResourceLocation) for a player, or null to leave the cape to the game. */
    public static Object capeFor(Object player) {
        if (!enabled || player == null) return null;
        try {
            if (worker == null) start(player.getClass().getClassLoader());
            UUID uuid = (UUID) Mc.getUniqueID(player);
            if (uuid == null) return null;
            if (seen.put(uuid, System.currentTimeMillis()) == null) syncSoon = true;
            Cape cape = capes.get(uuid);
            if (cape == null) return null;
            Frames frames = images.get(cape.hash);
            if (frames == null && previews.containsKey(cape.hash)) {
                try {
                    frames = decode(previews.get(cape.hash));
                    images.put(cape.hash, frames);
                } catch (Exception e) {
                    frames = null;
                }
            }
            if (frames == null) {
                fetch(cape);
                return null;
            }
            int n = frames.locations.length;
            int i = n == 1 ? 0 : (int) ((System.currentTimeMillis() * cape.fps / 1000L) % n);
            Object location = frames.locations[i];
            if (location == null) {
                location = Mc.upload("solarcm", cape.hash + "/" + i, frames.width, frames.height, frames.argb[i]);
                frames.locations[i] = location;
                frames.argb[i] = null;
            }
            return location;
        } catch (Throwable t) {
            Throwable cause = t instanceof java.lang.reflect.InvocationTargetException && t.getCause() != null ? t.getCause() : t;
            once("render " + cause.getClass().getSimpleName() + " " + cause.getMessage(), t);
            return null;
        }
    }

    private static synchronized void start(ClassLoader loader) {
        if (loader != null && game == null) game = loader;
        if (worker != null || game == null) return;
        Thread t = new Thread(ClientmeticsCapes::loop, "Solar Clientmetics capes");
        t.setDaemon(true);
        worker = t;
        t.start();
        Runtime.getRuntime().addShutdownHook(new Thread(ClientmeticsCapes::leave, "Solar Clientmetics leave"));
    }

    // ------------------------------------------------------------------ background

    private static void loop() {
        long lastSync = 0;
        while (true) {
            try {
                Thread.sleep(500);
                long now = System.currentTimeMillis();
                boolean due = now - lastSync >= SYNC_INTERVAL_MS || (syncSoon && now - lastSync >= MIN_SYNC_GAP_MS);
                if (!due) continue;
                seen.values().removeIf(at -> now - at > SEEN_TTL_MS);
                if (seen.isEmpty() && self == null && now - webWanted > SEEN_TTL_MS) {
                    lastSync = now;
                    continue;
                }
                syncSoon = false;
                lastSync = now;
                sync();
                problem = null;
            } catch (InterruptedException e) {
                return;
            } catch (Throwable t) {
                Throwable cause = t instanceof java.lang.reflect.InvocationTargetException && t.getCause() != null ? t.getCause() : t;
                problem = cause.getClass().getSimpleName() + (cause.getMessage() != null ? ": " + cause.getMessage() : "");
                once("sync", t);
            }
        }
    }

    private static void sync() throws Exception {
        if (!loggedIn()) return;
        StringBuilder body = new StringBuilder("{\"lookup\":[");
        int n = 0;
        List<UUID> lookup = new ArrayList<>(seen.keySet());
        if (self != null && !lookup.contains(self)) lookup.add(0, self);
        for (UUID uuid : lookup) {
            if (n == MAX_LOOKUP) break;
            if (n++ > 0) body.append(',');
            body.append('"').append(uuid).append('"');
        }
        body.append(']');
        // A pick from the locker panel: an id to wear, or "" to take ours off (null to the server).
        String picked = pick.get();
        if (picked != null) body.append(",\"cape\":").append(picked.isEmpty() ? "null" : Json.quote(picked));
        body.append('}');
        Http r = post("/v1/sync", body.toString(), token);
        if (r.status == 401) {
            token = null;
            return;
        }
        if (r.status != 200) throw new IOException("sync answered " + r.status);
        Object json = Json.parse(r.text());
        if (!(json instanceof Map)) return;
        Map<?, ?> root = (Map<?, ?>) json;
        Map<UUID, Cape> next = new HashMap<>();
        Object list = root.get("capes");
        if (list instanceof Map) {
            for (Map.Entry<?, ?> e : ((Map<?, ?>) list).entrySet()) {
                Cape cape = Cape.parse(e.getValue());
                UUID uuid = uuid(String.valueOf(e.getKey()));
                if (cape != null && uuid != null) next.put(uuid, cape);
            }
        }
        Cape own = Cape.parse(root.get("cape"));
        if (picked != null) pick.compareAndSet(picked, null);
        // A pick made while this sync was out isn't in its answer: keep showing that pick.
        boolean newer = pick.get() != null;
        if (newer) {
            next.remove(self);
        } else {
            if (self != null && own != null) next.put(self, own);
            if (self != null && own == null) capes.remove(self);
            ownId = own == null ? null : own.id;
        }
        List<Map<?, ?>> avail = new ArrayList<>();
        if (root.get("available") instanceof List) {
            for (Object o : (List<?>) root.get("available")) if (Cape.parse(o) != null) avail.add((Map<?, ?>) o);
        }
        available = avail;
        synced = true;
        // Answers cover the players asked about: drop capes of players who no longer wear one.
        for (UUID uuid : lookup) if (!next.containsKey(uuid) && !(newer && uuid.equals(self))) capes.remove(uuid);
        capes.putAll(next);
    }

    /**
     * Shows a locker pick on our own player straight away, before the server has it; the next
     * sync's answer confirms it (or, if the server refused, puts back what it says we wear).
     */
    private static void wearLocally(String id) {
        UUID me = self;
        if (me == null) return;
        if (id.isEmpty()) {
            capes.remove(me);
            ownId = null;
            return;
        }
        Map<?, ?> m = findAvailable(id);
        Cape cape = m == null ? null : Cape.parse(m);
        if (cape == null) return;
        capes.put(me, cape);
        ownId = cape.id;
        if (!images.containsKey(cape.hash) && !previews.containsKey(cape.hash)) fetch(cape);
    }

    private static boolean loggedIn() throws Exception {
        long now = System.currentTimeMillis();
        if (token != null && now < tokenExpires - 60_000) return true;
        if (now < loginBlockedUntil) return false;
        loginBlockedUntil = now + 15_000; // after a failure, try again in 15 s
        String serverId = serverId();
        Object[] profile;
        Http r;
        synchronized (SessionJoins.LOCK) { // one join at a time, until the server has checked it
            profile = Mc.joinServer(serverId); // {name, uuid}, via the game's session service
            String body = "{\"name\":" + Json.quote((String) profile[0]) + ",\"serverId\":" + Json.quote(serverId) + "}";
            r = post("/v1/login", body, null);
        }
        if (r.status != 200) throw new IOException("login answered " + r.status);
        Object json = Json.parse(r.text());
        if (!(json instanceof Map)) throw new IOException("bad login answer");
        Map<?, ?> m = (Map<?, ?>) json;
        Object t = m.get("token");
        if (!(t instanceof String)) throw new IOException("login gave no token");
        long ttl = m.get("expiresIn") instanceof Number ? ((Number) m.get("expiresIn")).longValue() * 1000 : 3_600_000L;
        token = (String) t;
        tokenExpires = now + ttl;
        self = profile[1] instanceof UUID ? (UUID) profile[1] : uuid(String.valueOf(m.get("uuid")));
        loginBlockedUntil = 0;
        log("signed in to " + server);
        return true;
    }

    private static void leave() {
        String t = token;
        if (t == null) return;
        try {
            post("/v1/leave", "{}", t, LEAVE_TIMEOUT_MS, LEAVE_TIMEOUT_MS);
        } catch (Throwable ignored) {
            // best effort while the game closes
        }
    }

    private static boolean recentlyFailed(String hash) {
        Long at = failed.get(hash);
        if (at == null) return false;
        if (System.currentTimeMillis() - at < FAILED_RETRY_MS) return true;
        failed.remove(hash, at);
        return false;
    }

    private static void fetch(Cape cape) {
        if (recentlyFailed(cape.hash) || downloading.putIfAbsent(cape.hash, Boolean.TRUE) != null) return;
        Thread t = new Thread(() -> {
            try {
                images.put(cape.hash, download(cape));
            } catch (Throwable e) {
                failed.put(cape.hash, System.currentTimeMillis());
                once("cape " + cape.id, e);
            } finally {
                downloading.remove(cape.hash);
            }
        }, "Solar Clientmetics cape " + cape.id);
        t.setDaemon(true);
        t.start();
    }

    private static Frames download(Cape cape) throws Exception {
        byte[] png = previews.get(cape.hash); // the locker preview may have it already (hash-checked)
        if (png == null) {
            Http r = get("/v1/capes/" + cape.id + ".png");
            if (r.status != 200) throw new IOException("answered " + r.status);
            if (!cape.hash.equals(sha256(r.body))) throw new IOException("changed on the server (hash mismatch)");
            png = r.body;
        }
        return decode(png);
    }

    private static Frames decode(byte[] png) throws Exception {
        BufferedImage image = javax.imageio.ImageIO.read(new ByteArrayInputStream(png));
        if (image == null) throw new IOException("not a PNG");
        int w = image.getWidth();
        int fh = w / 2;
        if (w < 64 || w > MAX_WIDTH || fh == 0 || image.getHeight() % fh != 0) {
            throw new IOException("not the cape layout (" + w + "x" + image.getHeight() + ")");
        }
        int count = Math.min(MAX_FRAMES, image.getHeight() / fh);
        int[][] argb = new int[count][];
        for (int i = 0; i < count; i++) argb[i] = image.getRGB(0, i * fh, w, fh, null, 0, w);
        return new Frames(w, fh, argb);
    }

    // ------------------------------------------------------------------ locker panel (web UI)

    /**
     * Answers the locker panel in Lunar's web UI (menu.js), through Solar's hook on the UI's file
     * handler. Paths under {@code /solar/clientmetics/}:
     * <ul>
     *   <li>{@code state/<cb>.js} -> {@code <cb>({...})}: sign-in state, our cape, and the capes we
     *       may pick;</li>
     *   <li>{@code pick/<cb>/<id>.js} -> picks a cape ({@code ~}: none), sent with the next sync
     *       (within ~3 s), then answers like state;</li>
     *   <li>{@code cape/<id>/<n>.png} -> that cape's image, for the preview (null until downloaded;
     *       n only defeats caching).</li>
     * </ul>
     * Everything is in the path: Lunar's UI file handler may not pass query strings on.
     * Never blocks: the UI asks again for anything not ready yet. Returns null for unknown paths.
     */
    public static byte[] web(String path) {
        if (!enabled || path == null) return null;
        try {
            String p = path.replace('\\', '/');
            int at = p.indexOf("solar/clientmetics/");
            if (at < 0) return null;
            p = p.substring(at + "solar/clientmetics/".length());
            String query = "";
            int q = p.indexOf('?');
            if (q >= 0) {
                query = p.substring(q + 1);
                p = p.substring(0, q);
            }
            webWanted = System.currentTimeMillis();
            if (!synced) syncSoon = true;
            if (worker == null && game != null) start(game);
            if (logged.putIfAbsent("web", Boolean.TRUE) == null) log("locker panel connected (" + p + ")");
            String[] seg = p.split("/");
            String last = seg[seg.length - 1];
            if (seg.length == 2 && seg[0].equals("state") && last.endsWith(".js")) {
                query = "cb=" + last.substring(0, last.length() - 3);
                p = "state.js";
            } else if (seg.length == 3 && seg[0].equals("pick") && last.endsWith(".js")) {
                String id = last.substring(0, last.length() - 3);
                query = "cb=" + seg[1] + "&id=" + (id.equals("~") ? "" : id);
                p = "pick.js";
            } else if (seg.length == 3 && seg[0].equals("cape") && last.endsWith(".png")) {
                p = "cape/" + seg[1] + ".png";
            }
            String cb = param(query, "cb");
            if (cb == null || !cb.matches("[A-Za-z_$][A-Za-z0-9_$.]{0,63}")) cb = "void";
            if (p.equals("state.js")) return script(cb, stateJson());
            if (p.equals("pick.js")) {
                String id = param(query, "id");
                if (id == null) return null;
                if (!id.isEmpty() && findAvailable(id) == null) return script(cb, "{\"error\":\"not available\"}");
                pick.set(id);
                syncSoon = true;
                wearLocally(id);
                return script(cb, stateJson());
            }
            if (p.startsWith("cape/") && p.endsWith(".png")) {
                Map<?, ?> m = findAvailable(p.substring(5, p.length() - 4));
                Cape cape = m == null ? null : Cape.parse(m);
                if (cape == null) return null;
                byte[] png = previews.get(cape.hash);
                if (png == null) fetchPreview(cape);
                return png;
            }
        } catch (Throwable t) {
            once("locker", t);
        }
        return null;
    }

    private static Map<?, ?> findAvailable(String id) {
        for (Map<?, ?> m : available) if (id.equals(m.get("id"))) return m;
        return null;
    }

    private static String param(String query, String name) {
        for (String part : query.split("&")) {
            int e = part.indexOf('=');
            String k = e < 0 ? part : part.substring(0, e);
            if (!k.equals(name)) continue;
            try {
                return java.net.URLDecoder.decode(e < 0 ? "" : part.substring(e + 1), "UTF-8");
            } catch (Exception ex) {
                return null;
            }
        }
        return null;
    }

    private static byte[] script(String cb, String json) {
        return (cb + "(" + json + ");").getBytes(StandardCharsets.UTF_8);
    }

    private static String stateJson() {
        StringBuilder sb = new StringBuilder("{");
        sb.append("\"server\":").append(Json.quote(server));
        sb.append(",\"running\":").append(game != null);
        sb.append(",\"signedIn\":").append(token != null);
        sb.append(",\"synced\":").append(synced);
        String pr = problem;
        sb.append(",\"problem\":").append(pr == null ? "null" : Json.quote(pr));
        String own = ownId;
        sb.append(",\"cape\":").append(own == null ? "null" : Json.quote(own));
        String pk = pick.get();
        sb.append(",\"pending\":").append(pk == null ? "null" : Json.quote(pk));
        sb.append(",\"available\":[");
        int n = 0;
        for (Map<?, ?> m : available) {
            Cape c = Cape.parse(m);
            if (c == null) continue;
            if (n++ > 0) sb.append(',');
            sb.append("{\"id\":").append(Json.quote(c.id));
            sb.append(",\"name\":").append(Json.quote(m.get("name") instanceof String ? (String) m.get("name") : c.id));
            sb.append(",\"fps\":").append(c.fps);
            if (m.get("variantOf") instanceof String) sb.append(",\"variantOf\":").append(Json.quote((String) m.get("variantOf")));
            if (m.get("swatch") instanceof String && ((String) m.get("swatch")).matches("#[0-9a-fA-F]{6}")) sb.append(",\"swatch\":").append(Json.quote((String) m.get("swatch")));
            sb.append(",\"smooth\":").append(Boolean.TRUE.equals(m.get("smooth")));
            sb.append('}');
        }
        return sb.append("]}").toString();
    }

    private static void fetchPreview(Cape cape) {
        if (recentlyFailed(cape.hash) || downloading.putIfAbsent("preview:" + cape.hash, Boolean.TRUE) != null) return;
        Thread t = new Thread(() -> {
            try {
                Http r = get("/v1/capes/" + cape.id + ".png");
                if (r.status != 200) throw new IOException("answered " + r.status);
                if (!cape.hash.equals(sha256(r.body))) throw new IOException("changed on the server (hash mismatch)");
                previews.put(cape.hash, r.body);
            } catch (Throwable e) {
                once("preview " + cape.id, e);
            } finally {
                downloading.remove("preview:" + cape.hash);
            }
        }, "Solar Clientmetics preview " + cape.id);
        t.setDaemon(true);
        t.start();
    }

    // ------------------------------------------------------------------ Minecraft (reflection)

    /** The game's classes, reached through the class loader that loaded the player. */
    private static final class Mc {
        // Lunar renames Minecraft's methods at runtime (class names stay readable), so each method
        // is found by its signature, preferring the readable name, Lunar's bridge$ name or the SRG
        // name when one exists. Results are cached per class.
        private static final Map<String, Method> cache = new ConcurrentHashMap<>();

        static Class<?> cls(String name) throws ClassNotFoundException {
            return Class.forName(name, true, game);
        }

        interface Test {
            boolean ok(Method m);
        }

        /** A public method of owner (or its supers): the first of names, else the only one passing test. */
        static Method find(Class<?> owner, String key, String[] names, Test test) throws NoSuchMethodException {
            String k = owner.getName() + "#" + key;
            Method hit = cache.get(k);
            if (hit != null) return hit;
            Method[] all = owner.getMethods();
            for (String n : names) {
                for (Method m : all) if (m.getName().equals(n) && test.ok(m)) { hit = m; break; }
                if (hit != null) break;
            }
            if (hit == null) {
                for (Method m : all) {
                    if (!test.ok(m)) continue;
                    if (hit != null) throw new NoSuchMethodException(owner.getName() + ": more than one " + key + " (" + hit.getName() + ", " + m.getName() + ")");
                    hit = m;
                }
                if (hit != null) log("found " + key + " by signature: " + hit.getDeclaringClass().getName() + "." + hit.getName());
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

        static Object getUniqueID(Object entity) throws Exception {
            Class<?> c = entity.getClass();
            try {
                return find(c, "uuid", new String[]{"getUniqueID", "bridge$getUniqueID", "func_110124_au"},
                        m -> returns(m, UUID.class) && (m.getName().equals("getUniqueID") || m.getName().equals("bridge$getUniqueID") || m.getName().equals("func_110124_au")))
                        .invoke(entity);
            } catch (NoSuchMethodException e) {
                // the game profile's id is the player's UUID
                Class<?> gp = cls("com.mojang.authlib.GameProfile");
                Object profile = find(c, "profile", new String[]{"getGameProfile", "bridge$getGameProfile", "func_146103_bH"},
                        m -> returns(m, gp)).invoke(entity);
                return profile == null ? null : gp.getMethod("getId").invoke(profile);
            }
        }

        static Object minecraft() throws Exception {
            Class<?> mc = cls("net.minecraft.client.Minecraft");
            return find(mc, "instance", new String[]{"getMinecraft", "func_71410_x"},
                    m -> noArgs(m) && java.lang.reflect.Modifier.isStatic(m.getModifiers()) && m.getReturnType() == mc).invoke(null);
        }

        /** Mojang session join for the signed-in account. Returns {name, uuid}. */
        static Object[] joinServer(String serverId) throws Exception {
            Object mc = minecraft();
            Class<?> sessionClass = cls("net.minecraft.util.Session");
            Class<?> serviceClass = cls("com.mojang.authlib.minecraft.MinecraftSessionService");
            Class<?> gameProfile = cls("com.mojang.authlib.GameProfile");
            Object session = find(mc.getClass(), "session", new String[]{"getSession", "func_110432_I"}, m -> returns(m, sessionClass)).invoke(mc);
            Object service = find(mc.getClass(), "sessionService", new String[]{"getSessionService", "func_152347_ac"}, m -> returns(m, serviceClass)).invoke(mc);
            Object profile = find(sessionClass, "profile", new String[]{"getProfile", "func_148256_e"}, m -> returns(m, gameProfile)).invoke(session);
            String token = token(sessionClass, session);
            // The token goes straight from the game's session object to Mojang's own session
            // service, as when joining a server; it is not kept or logged here.
            serviceClass.getMethod("joinServer", gameProfile, String.class, String.class).invoke(service, profile, token, serverId);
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

        /** A DynamicTexture with these pixels, registered under domain:path. Render thread only. */
        static Object upload(String domain, String path, int w, int h, int[] argb) throws Exception {
            Class<?> rlClass = cls("net.minecraft.util.ResourceLocation");
            Class<?> dtClass = cls("net.minecraft.client.renderer.texture.DynamicTexture");
            Class<?> itoClass = cls("net.minecraft.client.renderer.texture.ITextureObject");
            Class<?> tmClass = cls("net.minecraft.client.renderer.texture.TextureManager");
            Object location = rlClass.getConstructor(String.class, String.class).newInstance(domain, path);
            Object texture = dtClass.getConstructor(int.class, int.class).newInstance(w, h);
            int[] data = (int[]) find(dtClass, "data", new String[]{"getTextureData", "func_110565_c"}, m -> returns(m, int[].class)).invoke(texture);
            System.arraycopy(argb, 0, data, 0, Math.min(argb.length, data.length));
            find(dtClass, "update", new String[]{"updateDynamicTexture", "func_110564_a"},
                    m -> noArgs(m) && m.getReturnType() == void.class && m.getDeclaringClass() == dtClass
                            && !java.lang.reflect.Modifier.isStatic(m.getModifiers())).invoke(texture);
            Object mc = minecraft();
            Object manager = find(mc.getClass(), "textureManager", new String[]{"getTextureManager", "func_110434_K"}, m -> returns(m, tmClass)).invoke(mc);
            find(tmClass, "loadTexture", new String[]{"loadTexture", "func_110579_a"},
                    m -> m.getReturnType() == boolean.class && m.getParameterTypes().length == 2
                            && m.getParameterTypes()[0] == rlClass && m.getParameterTypes()[1] == itoClass).invoke(manager, location, texture);
            return location;
        }
    }

    // ------------------------------------------------------------------ data

    private static final class Cape {
        final String id;
        final String hash;
        final int fps;

        Cape(String id, String hash, int fps) {
            this.id = id;
            this.hash = hash;
            this.fps = fps;
        }

        static Cape parse(Object o) {
            if (!(o instanceof Map)) return null;
            Map<?, ?> m = (Map<?, ?>) o;
            Object id = m.get("id");
            Object hash = m.get("hash");
            if (!(id instanceof String) || !(hash instanceof String)) return null;
            if (!((String) id).matches("[a-z0-9_-]{1,32}") || !((String) hash).matches("[0-9a-f]{64}")) return null;
            int fps = m.get("fps") instanceof Number ? ((Number) m.get("fps")).intValue() : 10;
            return new Cape((String) id, (String) hash, Math.max(1, Math.min(60, fps)));
        }
    }

    private static final class Frames {
        final int width;
        final int height;
        final int[][] argb;
        final Object[] locations;

        Frames(int width, int height, int[][] argb) {
            this.width = width;
            this.height = height;
            this.argb = argb;
            this.locations = new Object[argb.length];
        }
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

    private static Http get(String path) throws IOException {
        return request("GET", path, null, null);
    }

    private static Http post(String path, String json, String bearer) throws IOException {
        return request("POST", path, json, bearer);
    }

    private static Http post(String path, String json, String bearer, int connectTimeoutMs, int readTimeoutMs) throws IOException {
        return request("POST", path, json, bearer, connectTimeoutMs, readTimeoutMs);
    }

    private static Http request(String method, String path, String json, String bearer) throws IOException {
        return request(method, path, json, bearer, 8_000, 15_000);
    }

    private static Http request(String method, String path, String json, String bearer, int connectTimeoutMs, int readTimeoutMs) throws IOException {
        HttpURLConnection c = (HttpURLConnection) new URL(server + path).openConnection();
        c.setRequestMethod(method);
        c.setConnectTimeout(connectTimeoutMs);
        c.setReadTimeout(readTimeoutMs);
        c.setInstanceFollowRedirects(false);
        c.setRequestProperty("User-Agent", userAgent);
        c.setRequestProperty("Accept", "application/json, image/png");
        if (bearer != null) c.setRequestProperty("Authorization", "Bearer " + bearer);
        if (json != null) {
            byte[] out = json.getBytes(StandardCharsets.UTF_8);
            c.setDoOutput(true);
            c.setRequestProperty("Content-Type", "application/json");
            c.setFixedLengthStreamingMode(out.length);
            try (OutputStream o = c.getOutputStream()) {
                o.write(out);
            }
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

    // ------------------------------------------------------------------ helpers

    private static final SecureRandom RANDOM = new SecureRandom();

    private static String serverId() {
        String letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ"; // the server accepts letters only
        StringBuilder sb = new StringBuilder(32);
        for (int i = 0; i < 32; i++) sb.append(letters.charAt(RANDOM.nextInt(letters.length())));
        return sb.toString();
    }

    private static String sha256(byte[] data) throws Exception {
        byte[] d = MessageDigest.getInstance("SHA-256").digest(data);
        StringBuilder sb = new StringBuilder(64);
        for (byte b : d) sb.append(String.format("%02x", b & 0xff));
        return sb.toString();
    }

    private static UUID uuid(String s) {
        try {
            return UUID.fromString(s);
        } catch (Exception e) {
            return null;
        }
    }

    private static final Map<String, Boolean> logged = new ConcurrentHashMap<>();

    /** Logs a problem once per kind (no spam from the render thread). Never includes tokens. */
    private static void once(String what, Throwable t) {
        if (logged.putIfAbsent(what, Boolean.TRUE) == null) {
            Throwable cause = t instanceof java.lang.reflect.InvocationTargetException && t.getCause() != null ? t.getCause() : t;
            log(what + ": " + cause.getClass().getSimpleName() + (cause.getMessage() != null ? " - " + cause.getMessage() : ""));
        }
    }

    private static void log(String message) {
        System.out.println("[SolarEngine] clientmeticsCapes: " + message);
    }

    /** A small JSON reader: objects become LinkedHashMaps, arrays Lists, numbers Doubles/Longs. */
    static final class Json {
        private final String s;
        private int i;

        private Json(String s) {
            this.s = s;
        }

        static Object parse(String text) throws IOException {
            Json j = new Json(text);
            j.ws();
            Object v = j.value(0);
            j.ws();
            if (j.i != j.s.length()) throw new IOException("trailing JSON");
            return v;
        }

        static String quote(String v) {
            StringBuilder sb = new StringBuilder("\"");
            for (int k = 0; k < v.length(); k++) {
                char c = v.charAt(k);
                if (c == '"' || c == '\\') sb.append('\\').append(c);
                else if (c == '<' || c == 0x2028 || c == 0x2029) sb.append(String.format("\\u%04x", (int) c)); // safe inside a script
                else if (c < 0x20) sb.append(String.format("\\u%04x", (int) c));
                else sb.append(c);
            }
            return sb.append('"').toString();
        }

        private void ws() {
            while (i < s.length() && Character.isWhitespace(s.charAt(i))) i++;
        }

        private IOException err() {
            return new IOException("bad JSON at " + i);
        }

        private Object value(int depth) throws IOException {
            if (depth > 32 || i >= s.length()) throw err();
            char c = s.charAt(i);
            if (c == '{') {
                i++;
                Map<String, Object> m = new LinkedHashMap<>();
                ws();
                if (peek('}')) return m;
                while (true) {
                    ws();
                    if (i >= s.length() || s.charAt(i) != '"') throw err();
                    String k = string();
                    ws();
                    expect(':');
                    ws();
                    m.put(k, value(depth + 1));
                    ws();
                    if (peek('}')) return m;
                    expect(',');
                }
            }
            if (c == '[') {
                i++;
                List<Object> l = new ArrayList<>();
                ws();
                if (peek(']')) return l;
                while (true) {
                    ws();
                    l.add(value(depth + 1));
                    ws();
                    if (peek(']')) return l;
                    expect(',');
                }
            }
            if (c == '"') return string();
            if (s.startsWith("true", i)) { i += 4; return Boolean.TRUE; }
            if (s.startsWith("false", i)) { i += 5; return Boolean.FALSE; }
            if (s.startsWith("null", i)) { i += 4; return null; }
            int start = i;
            while (i < s.length() && "+-0123456789.eE".indexOf(s.charAt(i)) >= 0) i++;
            if (start == i) throw err();
            String num = s.substring(start, i);
            try {
                if (num.indexOf('.') < 0 && num.indexOf('e') < 0 && num.indexOf('E') < 0) return Long.parseLong(num);
                return Double.parseDouble(num);
            } catch (NumberFormatException e) {
                throw err();
            }
        }

        private boolean peek(char c) {
            if (i < s.length() && s.charAt(i) == c) {
                i++;
                return true;
            }
            return false;
        }

        private void expect(char c) throws IOException {
            if (!peek(c)) throw err();
        }

        private String string() throws IOException {
            i++; // opening quote
            StringBuilder sb = new StringBuilder();
            while (i < s.length()) {
                char c = s.charAt(i++);
                if (c == '"') return sb.toString();
                if (c != '\\') {
                    sb.append(c);
                    continue;
                }
                if (i >= s.length()) break;
                char e = s.charAt(i++);
                switch (e) {
                    case 'n': sb.append('\n'); break;
                    case 't': sb.append('\t'); break;
                    case 'r': sb.append('\r'); break;
                    case 'b': sb.append('\b'); break;
                    case 'f': sb.append('\f'); break;
                    case 'u':
                        if (i + 4 > s.length()) throw err();
                        sb.append((char) Integer.parseInt(s.substring(i, i + 4), 16));
                        i += 4;
                        break;
                    default: sb.append(e);
                }
            }
            throw err();
        }
    }
}
