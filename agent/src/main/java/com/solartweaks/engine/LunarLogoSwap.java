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

    /** Lunar's nametag logo texture, or the Solar Tweaks logo for a Solar Tweaks player. */
    public static Object logo(Object lunarLogo) {
        UUID uuid = current;
        if (uuid == null || lunarLogo == null) return lunarLogo;
        Object l = location(lunarLogo.getClass().getClassLoader());
        if (l == null) return lunarLogo;
        swapped.put(uuid, System.currentTimeMillis());
        return l;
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
                location = upload(loader, argb);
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

    /** A DynamicTexture with these pixels, registered under solartweaks:nametag_logo. */
    private static Object upload(ClassLoader loader, int[] argb) throws Exception {
        Class<?> rlClass = Class.forName("net.minecraft.util.ResourceLocation", true, loader);
        Class<?> dtClass = Class.forName("net.minecraft.client.renderer.texture.DynamicTexture", true, loader);
        Class<?> itoClass = Class.forName("net.minecraft.client.renderer.texture.ITextureObject", true, loader);
        Class<?> tmClass = Class.forName("net.minecraft.client.renderer.texture.TextureManager", true, loader);
        Object loc = rlClass.getConstructor(String.class, String.class).newInstance("solartweaks", "nametag_logo");
        Object texture = dtClass.getConstructor(int.class, int.class).newInstance(SIZE, SIZE);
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
