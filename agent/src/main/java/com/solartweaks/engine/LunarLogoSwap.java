package com.solartweaks.engine;

import java.awt.Graphics2D;
import java.awt.RenderingHints;
import java.awt.image.BufferedImage;
import java.io.InputStream;
import java.lang.reflect.Method;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Draws the Solar Tweaks logo in place of Lunar's logo on the nametags of players who report
 * Solar Tweaks to the ClientTag server, so Lunar players show as Lunar and Solar Tweaks players
 * as Solar Tweaks.
 *
 * <p>Lunar draws that logo in RendererLivingEntity.lunar$renderNametagAdditions from one fixed
 * texture, tinted with the player's Lunar colour; nothing there says which player it is. So the
 * label methods that lead to it report their entity first ({@link #label}), and the texture
 * ({@link #logo}) and tint ({@link #tint}) are swapped while that entity is a Solar Tweaks
 * player. Render thread only. Everything Minecraft-specific is reached by reflection.
 */
public final class LunarLogoSwap {
    private static final int SIZE = 64;
    /** How long a swapped logo keeps ClientTags from also prefixing that player's name. */
    private static final long SWAPPED_TTL_MS = 2_000;

    private static volatile UUID current;
    private static volatile Object location;
    private static volatile boolean failed;
    private static final Map<UUID, Long> swapped = new ConcurrentHashMap<>();

    private LunarLogoSwap() {}

    /** The entity whose label is being drawn. */
    public static void label(Object entity) {
        try {
            current = entity == null ? null : ClientTags.solarUuid(entity);
        } catch (Throwable t) {
            current = null;
        }
    }

    /** The player whose tab-list logo is drawn next (the tab list knows the UUID itself). */
    public static void player(Object uuid) {
        try {
            current = uuid instanceof UUID && ClientTags.solar((UUID) uuid) ? (UUID) uuid : null;
        } catch (Throwable t) {
            current = null;
        }
    }

    /**
     * Lunar's logo texture (nametag or tab list), or the Solar Tweaks logo for its players.
     * A custom logo pack in overrides/ replaces Lunar's logo files too, and those are what Lunar
     * draws next to every Lunar player; so Lunar players get Lunar's original logo back here.
     */
    public static Object logo(Object lunarLogo) {
        UUID uuid = current;
        if (lunarLogo == null) return null;
        if (uuid == null) return original(lunarLogo);
        Object l = location(lunarLogo.getClass().getClassLoader());
        if (l == null) return lunarLogo;
        swapped.put(uuid, System.currentTimeMillis());
        return l;
    }

    /** The asset overrides folder (set at startup), or null when overrides are off. */
    public static volatile String overrides;

    /** Lunar textures (by "lunar:logo/...") -> the same image as packaged in Lunar, or itself. */
    private static final Map<String, Object> originals = new ConcurrentHashMap<>();

    /** Lunar's own logo for this texture when a logo pack overrides it, else the texture itself. */
    private static Object original(Object lunarLogo) {
        String key = String.valueOf(lunarLogo);
        Object o = originals.get(key);
        if (o != null) return o;
        o = lunarLogo;
        try {
            String path = assetPath(lunarLogo);
            ClassLoader loader = lunarLogo.getClass().getClassLoader();
            String dir = overrides;
            if (dir != null && new java.io.File(dir, path).isFile()) {
                byte[] png = packaged(loader, path);
                if (png == null) System.out.println("[SolarEngine] clientTags: Lunar's own " + path + " not found");
                if (png != null) {
                    BufferedImage img = javax.imageio.ImageIO.read(new java.io.ByteArrayInputStream(png));
                    if (img != null) {
                        int w = img.getWidth(), h = img.getHeight();
                        BufferedImage argbImg = new BufferedImage(w, h, BufferedImage.TYPE_INT_ARGB);
                        Graphics2D g = argbImg.createGraphics();
                        g.drawImage(img, 0, 0, null);
                        g.dispose();
                        String name = "lunar_logo_" + Integer.toHexString(key.hashCode());
                        o = upload(loader, name, w, h, argbImg.getRGB(0, 0, w, h, null, 0, w));
                        System.out.println("[SolarEngine] clientTags: Lunar players keep Lunar's own " + path);
                    }
                }
            }
        } catch (Throwable t) {
            Throwable c = t instanceof java.lang.reflect.InvocationTargetException && t.getCause() != null ? t.getCause() : t;
            System.out.println("[SolarEngine] clientTags: Lunar logo " + key + ": " + c.getClass().getSimpleName()
                    + (c.getMessage() != null ? " - " + c.getMessage() : ""));
            o = lunarLogo;
        }
        originals.put(key, o);
        return o;
    }

    /** "assets/<domain>/<path>" of a texture location (Lunar's bridge$getDomain/getPath, or "domain:path"). */
    private static String assetPath(Object location) throws Exception {
        String domain = null, path = null;
        for (Method m : location.getClass().getMethods()) {
            if (m.getParameterTypes().length != 0 || m.getReturnType() != String.class) continue;
            if (m.getName().equals("bridge$getDomain") || m.getName().equals("getResourceDomain")) domain = (String) m.invoke(location);
            if (m.getName().equals("bridge$getPath") || m.getName().equals("getResourcePath")) path = (String) m.invoke(location);
        }
        if (domain == null || path == null) {
            String key = String.valueOf(location);
            int colon = key.indexOf(':');
            if (colon < 0) throw new IllegalArgumentException("not a texture location: " + key);
            domain = key.substring(0, colon);
            path = key.substring(colon + 1);
        }
        return "assets/" + domain + "/" + path;
    }

    /** The file as packaged in Lunar's jars, skipping the overrides folder. */
    private static byte[] packaged(ClassLoader loader, String path) throws Exception {
        // Lunar's jars sit next to the ones on the game's class path (offline/multiver).
        java.util.LinkedHashSet<java.io.File> dirs = new java.util.LinkedHashSet<>();
        for (String entry : System.getProperty("java.class.path", "").split(java.io.File.pathSeparator)) {
            java.io.File parent = new java.io.File(entry).getAbsoluteFile().getParentFile();
            if (parent != null) dirs.add(parent);
        }
        dirs.add(new java.io.File(System.getProperty("user.home"), ".lunarclient/offline/multiver"));
        for (java.io.File d : dirs) {
            java.io.File jar = new java.io.File(d, "lunar.jar");
            if (!jar.isFile()) continue;
            try (java.util.zip.ZipFile z = new java.util.zip.ZipFile(jar)) {
                java.util.zip.ZipEntry e = z.getEntry(path);
                if (e != null) try (InputStream in = z.getInputStream(e)) { return readAll(in); }
            }
        }
        try {
            java.util.Enumeration<java.net.URL> all = loader.getResources(path);
            while (all.hasMoreElements()) {
                java.net.URL u = all.nextElement();
                if (!"jar".equals(u.getProtocol())) continue;
                java.net.URLConnection c = u.openConnection();
                c.setUseCaches(false);
                try (InputStream in = c.getInputStream()) { return readAll(in); }
            }
        } catch (Throwable ignored) {
        }
        return null;
    }

    private static byte[] readAll(InputStream in) throws java.io.IOException {
        java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream();
        byte[] buf = new byte[8192];
        for (int n; (n = in.read(buf)) > 0; ) out.write(buf, 0, n);
        return out.toByteArray();
    }

    /** The logo's tint: Lunar's colour, or untinted white (same alpha) for the Solar logo. */
    public static int tint(int argb) {
        return current != null && location != null ? (argb & 0xFF000000) | 0xFFFFFF : argb;
    }

    /** Whether this player's Lunar logo was just drawn as the Solar logo. */
    static boolean swapped(UUID uuid) {
        Long at = uuid == null ? null : swapped.get(uuid);
        return at != null && System.currentTimeMillis() - at < SWAPPED_TTL_MS;
    }

    private static Object location(ClassLoader loader) {
        Object l = location;
        if (l != null || failed || loader == null) return l;
        synchronized (LunarLogoSwap.class) {
            if (location != null || failed) return location;
            try {
                BufferedImage src;
                try (InputStream in = LunarLogoSwap.class.getResourceAsStream("/solar-tweaks-red.png")) {
                    if (in == null) throw new IllegalStateException("missing solar-tweaks-red.png");
                    src = javax.imageio.ImageIO.read(in);
                }
                if (src == null) throw new IllegalStateException("unreadable solar-tweaks-red.png");
                BufferedImage img = new BufferedImage(SIZE, SIZE, BufferedImage.TYPE_INT_ARGB);
                Graphics2D g = img.createGraphics();
                g.setRenderingHint(RenderingHints.KEY_INTERPOLATION, RenderingHints.VALUE_INTERPOLATION_BICUBIC);
                g.setRenderingHint(RenderingHints.KEY_RENDERING, RenderingHints.VALUE_RENDER_QUALITY);
                g.drawImage(src, 0, 0, SIZE, SIZE, null);
                g.dispose();
                int[] argb = img.getRGB(0, 0, SIZE, SIZE, null, 0, SIZE);
                location = upload(loader, "nametag_logo", SIZE, SIZE, argb);
                System.out.println("[SolarEngine] clientTags: Solar Tweaks players get the Solar logo on their nametag");
                return location;
            } catch (Throwable t) {
                failed = true;
                Throwable c = t instanceof java.lang.reflect.InvocationTargetException && t.getCause() != null ? t.getCause() : t;
                System.out.println("[SolarEngine] clientTags: nametag logo: " + c.getClass().getSimpleName()
                        + (c.getMessage() != null ? " - " + c.getMessage() : ""));
                return null;
            }
        }
    }

    /** A DynamicTexture with these pixels, registered under solartweaks:<name>. */
    private static Object upload(ClassLoader loader, String name, int width, int height, int[] argb) throws Exception {
        Class<?> rlClass = Class.forName("net.minecraft.util.ResourceLocation", true, loader);
        Class<?> dtClass = Class.forName("net.minecraft.client.renderer.texture.DynamicTexture", true, loader);
        Class<?> itoClass = Class.forName("net.minecraft.client.renderer.texture.ITextureObject", true, loader);
        Class<?> tmClass = Class.forName("net.minecraft.client.renderer.texture.TextureManager", true, loader);
        Object loc = rlClass.getConstructor(String.class, String.class).newInstance("solartweaks", name);
        Object texture = dtClass.getConstructor(int.class, int.class).newInstance(width, height);
        Method data = ClientTags.Mc.find(dtClass, "dt.data", new String[]{"getTextureData", "func_110565_c"},
                m -> ClientTags.Mc.noArgs(m) && ClientTags.Mc.returns(m, int[].class));
        int[] pixels = (int[]) data.invoke(texture);
        System.arraycopy(argb, 0, pixels, 0, Math.min(argb.length, pixels.length));
        ClientTags.Mc.find(dtClass, "dt.update", new String[]{"updateDynamicTexture", "func_110564_a"},
                m -> ClientTags.Mc.noArgs(m) && m.getReturnType() == void.class && m.getDeclaringClass() == dtClass
                        && !java.lang.reflect.Modifier.isStatic(m.getModifiers())).invoke(texture);
        Object mc = ClientTags.Mc.minecraft(loader);
        Object manager = ClientTags.Mc.find(mc.getClass(), "textureManager", new String[]{"getTextureManager", "func_110434_K"},
                m -> ClientTags.Mc.noArgs(m) && ClientTags.Mc.returns(m, tmClass)).invoke(mc);
        ClientTags.Mc.find(tmClass, "tm.loadTexture", new String[]{"loadTexture", "func_110579_a"},
                m -> m.getReturnType() == boolean.class && m.getParameterTypes().length == 2
                        && m.getParameterTypes()[0] == rlClass && m.getParameterTypes()[1] == itoClass).invoke(manager, loc, texture);
        return loc;
    }
}
