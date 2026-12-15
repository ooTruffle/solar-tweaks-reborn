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

    private static volatile boolean enabled;
    private static volatile String server = "https://clientmetics.fluffykiwi.net";
    private static volatile String userAgent = "SolarEngine (Clientmetics capes; Lunar Client 1.8.9)";

    private static final Map<UUID, Long> seen = new ConcurrentHashMap<>();
    private static final Map<UUID, Cape> capes = new ConcurrentHashMap<>();
    private static final Map<String, Frames> images = new ConcurrentHashMap<>();
    private static final Map<String, Boolean> failed = new ConcurrentHashMap<>();
    private static final Map<String, Boolean> downloading = new ConcurrentHashMap<>();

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

    /** The cape texture (a ResourceLocation) for a player, or null to leave the cape to the game. */
    public static Object capeFor(Object player) {
        if (!enabled || player == null) return null;
        try {
            if (game == null) start(player.getClass().getClassLoader());
            UUID uuid = (UUID) Mc.getUniqueID(player);
            if (uuid == null) return null;
            if (seen.put(uuid, System.currentTimeMillis()) == null) syncSoon = true;
            Cape cape = capes.get(uuid);
            if (cape == null) return null;
            Frames frames = images.get(cape.hash);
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
            once("render", t);
            return null;
        }
    }

    private static synchronized void start(ClassLoader loader) {
        if (game != null) return;
        game = loader;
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
                if (seen.isEmpty() && self == null) {
                    lastSync = now;
                    continue;
                }
                syncSoon = false;
                lastSync = now;
                sync();
            } catch (InterruptedException e) {
                return;
            } catch (Throwable t) {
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
        body.append("]}");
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
        if (self != null) {
            Cape own = Cape.parse(root.get("cape"));
            if (own != null) next.put(self, own);
        }
        // Answers cover the players asked about: drop capes of players who no longer wear one.
        for (UUID uuid : lookup) if (!next.containsKey(uuid)) capes.remove(uuid);
        capes.putAll(next);
    }

    private static boolean loggedIn() throws Exception {
        long now = System.currentTimeMillis();
        if (token != null && now < tokenExpires - 60_000) return true;
        if (now < loginBlockedUntil) return false;
        loginBlockedUntil = now + 60_000; // at most one login attempt a minute
        String serverId = serverId();
        Object[] profile = Mc.joinServer(serverId); // {name, uuid}, via the game's session service
        String body = "{\"name\":" + Json.quote((String) profile[0]) + ",\"serverId\":" + Json.quote(serverId) + "}";
        Http r = post("/v1/login", body, null);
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
            post("/v1/leave", "{}", t);
        } catch (Throwable ignored) {
            // best effort while the game closes
        }
    }

    private static void fetch(Cape cape) {
        if (failed.containsKey(cape.hash) || downloading.putIfAbsent(cape.hash, Boolean.TRUE) != null) return;
        Thread t = new Thread(() -> {
            try {
                images.put(cape.hash, download(cape));
            } catch (Throwable e) {
                failed.put(cape.hash, Boolean.TRUE);
                once("cape " + cape.id, e);
            } finally {
                downloading.remove(cape.hash);
            }
        }, "Solar Clientmetics cape " + cape.id);
        t.setDaemon(true);
        t.start();
    }

    private static Frames download(Cape cape) throws Exception {
        Http r = get("/v1/capes/" + cape.id + ".png");
        if (r.status != 200) throw new IOException("answered " + r.status);
        if (!cape.hash.equals(sha256(r.body))) throw new IOException("changed on the server (hash mismatch)");
        BufferedImage image = javax.imageio.ImageIO.read(new ByteArrayInputStream(r.body));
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

    // ------------------------------------------------------------------ Minecraft (reflection)

    /** The game's classes, reached through the class loader that loaded the player. */
    private static final class Mc {
        private static final Map<String, Method> methods = new ConcurrentHashMap<>();

        static Class<?> cls(String name) throws ClassNotFoundException {
            return Class.forName(name, true, game);
        }

        static Method method(Class<?> owner, String name, Class<?>... args) throws NoSuchMethodException {
            String key = owner.getName() + "#" + name + "/" + args.length;
            Method m = methods.get(key);
            if (m == null) {
                m = owner.getMethod(name, args);
                methods.put(key, m);
            }
            return m;
        }

        static Object getUniqueID(Object entity) throws Exception {
            return method(entity.getClass(), "getUniqueID").invoke(entity);
        }

        static Object minecraft() throws Exception {
            return method(cls("net.minecraft.client.Minecraft"), "getMinecraft").invoke(null);
        }

        /** Mojang session join for the signed-in account. Returns {name, uuid}. */
        static Object[] joinServer(String serverId) throws Exception {
            Object mc = minecraft();
            Object session = method(mc.getClass(), "getSession").invoke(mc);
            Object service = method(mc.getClass(), "getSessionService").invoke(mc);
            Object profile = method(session.getClass(), "getProfile").invoke(session);
            Class<?> gameProfile = cls("com.mojang.authlib.GameProfile");
            Method join = method(cls("com.mojang.authlib.minecraft.MinecraftSessionService"),
                    "joinServer", gameProfile, String.class, String.class);
            // The token goes straight from the game's session object to Mojang's own session
            // service, as when joining a server; it is not kept or logged here.
            join.invoke(service, profile, method(session.getClass(), "getToken").invoke(session), serverId);
            Object name = method(gameProfile, "getName").invoke(profile);
            Object id = method(gameProfile, "getId").invoke(profile);
            return new Object[]{name, id};
        }

        /** A DynamicTexture with these pixels, registered under domain:path. Render thread only. */
        static Object upload(String domain, String path, int w, int h, int[] argb) throws Exception {
            Class<?> rlClass = cls("net.minecraft.util.ResourceLocation");
            Object location = rlClass.getConstructor(String.class, String.class).newInstance(domain, path);
            Class<?> dtClass = cls("net.minecraft.client.renderer.texture.DynamicTexture");
            Constructor<?> ctor = dtClass.getConstructor(int.class, int.class);
            Object texture = ctor.newInstance(w, h);
            int[] data = (int[]) method(dtClass, "getTextureData").invoke(texture);
            System.arraycopy(argb, 0, data, 0, Math.min(argb.length, data.length));
            method(dtClass, "updateDynamicTexture").invoke(texture);
            Object mc = minecraft();
            Object manager = method(mc.getClass(), "getTextureManager").invoke(mc);
            method(manager.getClass(), "loadTexture", rlClass,
                    cls("net.minecraft.client.renderer.texture.ITextureObject")).invoke(manager, location, texture);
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

    private static Http request(String method, String path, String json, String bearer) throws IOException {
        HttpURLConnection c = (HttpURLConnection) new URL(server + path).openConnection();
        c.setRequestMethod(method);
        c.setConnectTimeout(8_000);
        c.setReadTimeout(15_000);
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
        String letters = "abcdefghijklmnopqrstuvwxyz0123456789";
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
