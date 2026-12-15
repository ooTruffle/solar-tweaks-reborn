package com.solartweaks.engine;

import java.awt.image.BufferedImage;
import java.io.InputStream;
import java.lang.reflect.Field;
import java.lang.reflect.Method;

/**
 * Draws the Solar Tweaks logo as a font glyph, for the client tag. The icon is the white logo
 * from the project's branding (resources/solar-tweaks.png), tinted with the colour the font is
 * currently drawing in; the tag string sets that to Solar Tweaks red.
 *
 * <p>The tag uses a private-use character. FontRenderer.renderChar is hooked to draw the texture
 * here instead of a text glyph, and getCharWidthFloat is hooked to give it the icon's width.
 * Everything Minecraft-specific is reached by reflection, so this class compiles and loads
 * without the game.
 */
final class SolarTagIcons {
    /** The private-use character standing for the Solar Tweaks logo in a tag string. */
    static final char ICON = '\uE900';
    /** The space the icon takes in a font row (8 px icon + 2 px gap). */
    static final float ADVANCE = 10.0F;

    private static final int TEXTURE_SIZE = 32;
    private static final int ICON_SIZE = 8;
    private static final int ICON_COLOR = 0xE74C3C;

    private static volatile boolean ready;
    private static volatile boolean failed;
    private static volatile Object minecraft;
    private static volatile Object textureManager;
    private static volatile Object location;
    private static volatile Method bindTexture;
    private static volatile Method drawScaled;
    private static volatile Method enableBlend;
    private static volatile Method blendFunc;
    private static volatile Method setColor;
    private static volatile Field posX;
    private static volatile Field posY;
    private static volatile Field red;
    private static volatile Field green;
    private static volatile Field blue;
    private static volatile Field alpha;
    private static volatile Field currentTexture;

    private SolarTagIcons() {}

    /** Prepares the icon texture and reflection handles. Safe to call more than once. */
    static boolean prepare(ClassLoader loader) {
        if (ready) return true;
        if (failed || loader == null) return false;
        synchronized (SolarTagIcons.class) {
            if (ready) return true;
            if (failed) return false;
            try {
                minecraft = ClientTags.Mc.minecraft(loader);
                Class<?> mcClass = minecraft.getClass();
                Class<?> tmClass = Class.forName("net.minecraft.client.renderer.texture.TextureManager", true, loader);
                Class<?> dtClass = Class.forName("net.minecraft.client.renderer.texture.DynamicTexture", true, loader);
                Class<?> rlClass = Class.forName("net.minecraft.util.ResourceLocation", true, loader);
                Class<?> frClass = Class.forName("net.minecraft.client.gui.FontRenderer", true, loader);
                Class<?> guiClass = Class.forName("net.minecraft.client.gui.Gui", true, loader);
                Class<?> glClass = Class.forName("net.minecraft.client.renderer.GlStateManager", true, loader);

                textureManager = ClientTags.Mc.find(mcClass, "textureManager",
                        new String[]{"getTextureManager", "func_110434_K"},
                        m -> ClientTags.Mc.returns(m, tmClass)).invoke(minecraft);
                bindTexture = tmClass.getMethod("bindTexture", rlClass);
                drawScaled = guiClass.getMethod("drawScaledCustomSizeModalRect",
                        int.class, int.class, float.class, float.class,
                        int.class, int.class, int.class, int.class, float.class, float.class);
                enableBlend = glClass.getMethod("enableBlend");
                blendFunc = glClass.getMethod("tryBlendFuncSeparate", int.class, int.class, int.class, int.class);
                setColor = glClass.getMethod("color", float.class, float.class, float.class, float.class);

                BufferedImage image;
                try (InputStream in = SolarTagIcons.class.getResourceAsStream("/solar-tweaks.png")) {
                    if (in == null) throw new IllegalStateException("missing solar-tweaks.png");
                    image = javax.imageio.ImageIO.read(in);
                }
                if (image == null) throw new IllegalStateException("unreadable solar-tweaks.png");
                Object texture = dtClass.getConstructor(int.class, int.class).newInstance(TEXTURE_SIZE, TEXTURE_SIZE);
                Method getData = find(dtClass, new String[]{"getTextureData", "func_110565_c"});
                Method update = find(dtClass, new String[]{"updateDynamicTexture", "func_110564_a"});
                int[] pixels = (int[]) getData.invoke(texture);
                image.getRGB(0, 0, TEXTURE_SIZE, TEXTURE_SIZE, pixels, 0, TEXTURE_SIZE);
                update.invoke(texture);
                Method dynamic = tmClass.getMethod("getDynamicTextureLocation", String.class, dtClass);
                location = dynamic.invoke(textureManager, "solartweaks_tag", texture);

                posX = publicField(frClass, "posX");
                posY = publicField(frClass, "posY");
                red = publicField(frClass, "red");
                green = publicField(frClass, "green");
                blue = publicField(frClass, "blue");
                alpha = publicField(frClass, "alpha");
                currentTexture = declaredField(frClass, "currentTexture");
                ready = true;
                return true;
            } catch (Throwable t) {
                failed = true;
                log("icon: " + t.getClass().getSimpleName() + (t.getMessage() != null ? " - " + t.getMessage() : ""));
                return false;
            }
        }
    }

    /** The width of an icon character, or -1 for every other character. */
    static float width(char c) {
        return c == ICON ? ADVANCE : -1.0F;
    }

    /** Draws the icon at the font renderer's current position; returns its advance, or -1. */
    static float draw(Object fontRenderer, char c) {
        if (c != ICON) return -1.0F;
        if (!ready) {
            if (!prepare(fontRenderer.getClass().getClassLoader())) return -1.0F;
        }
        try {
            float x = posX.getFloat(fontRenderer);
            float y = posY.getFloat(fontRenderer);
            float r = red.getFloat(fontRenderer);
            float g = green.getFloat(fontRenderer);
            float b = blue.getFloat(fontRenderer);
            float a = alpha.getFloat(fontRenderer);
            // An unstyled font starts black; the tag string sets red before the icon, but keep a
            // sane colour in case another caller uses the character directly.
            if (r == 0.0F && g == 0.0F && b == 0.0F) {
                r = ((ICON_COLOR >> 16) & 0xFF) / 255.0F;
                g = ((ICON_COLOR >> 8) & 0xFF) / 255.0F;
                b = (ICON_COLOR & 0xFF) / 255.0F;
            }
            bindTexture.invoke(textureManager, location);
            enableBlend.invoke(null);
            blendFunc.invoke(null, 770, 771, 1, 0);
            setColor.invoke(null, r, g, b, a);
            int ix = (int) x;
            int iy = (int) y;
            drawScaled.invoke(null, ix, iy, 0.0F, 0.0F, TEXTURE_SIZE, TEXTURE_SIZE,
                    ICON_SIZE, ICON_SIZE, (float) TEXTURE_SIZE, (float) TEXTURE_SIZE);
            // FontRenderer caches the bound page; make it bind its own page again for the next glyph.
            if (currentTexture != null) currentTexture.set(fontRenderer, null);
            return ADVANCE;
        } catch (Throwable t) {
            failed = true;
            log("draw: " + t.getClass().getSimpleName() + (t.getMessage() != null ? " - " + t.getMessage() : ""));
            return -1.0F;
        }
    }

    private static Method find(Class<?> owner, String[] names) throws NoSuchMethodException {
        for (String name : names) {
            for (Method m : owner.getMethods()) {
                if (m.getName().equals(name) && m.getParameterTypes().length == 0) return m;
            }
        }
        throw new NoSuchMethodException(owner.getName() + ": " + java.util.Arrays.toString(names));
    }

    private static Field publicField(Class<?> owner, String name) throws NoSuchFieldException {
        Field f = owner.getField(name);
        f.setAccessible(true);
        return f;
    }

    private static Field declaredField(Class<?> owner, String name) {
        try {
            Field f = owner.getDeclaredField(name);
            f.setAccessible(true);
            return f;
        } catch (Throwable t) {
            return null;
        }
    }

    private static void log(String message) {
        System.out.println("[SolarEngine] clientTags: " + message);
    }
}
