package com.solartweaks.engine;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.InputStream;
import java.net.URL;

/**
 * Template methods that the agent COPIES into Lunar classes (see AssetTweaks.kt).
 *
 * Rules for this class, because its bytecode is transplanted into foreign classes:
 *  - only JDK types and only static methods, all named "solar$...";
 *  - no lambdas, no string switch, no invokedynamic (compiled with --release 8, so string
 *    concatenation is plain StringBuilder);
 *  - calls between these methods use this class as owner; the copier rewrites that owner.
 * Every method swallows its own errors and falls back to Lunar's original behaviour.
 */
@SuppressWarnings("unused")
final class SolarHooks {
    private SolarHooks() {}

    /** Map a resource name / UI request path to an override file, or null. Only "assets/..." paths. */
    static File solar$file(String dir, String name) {
        try {
            if (dir == null || name == null) return null;
            String n = name.replace('\\', '/');
            int q = n.indexOf('?');
            if (q >= 0) n = n.substring(0, q);
            int i = n.indexOf("assets/");
            if (i < 0) return null;
            n = n.substring(i);
            if (n.indexOf("..") >= 0 || n.endsWith(".class")) return null;
            File f = new File(dir, n);
            return f.isFile() ? f : null;
        } catch (Throwable t) {
            return null;
        }
    }

    /** ClassLoader.findResource hook. */
    static URL solar$url(String dir, String name) {
        try {
            File f = solar$file(dir, name);
            return f == null ? null : f.toURI().toURL();
        } catch (Throwable t) {
            return null;
        }
    }

    /** ClassLoader.getResourceAsStream / menu UI request hook. */
    static InputStream solar$stream(String dir, String name) {
        try {
            if (name != null && name.indexOf("solar/clientmetics/") >= 0) {
                byte[] b = solar$cmweb(name);
                return b == null ? null : new ByteArrayInputStream(b);
            }
            File f = solar$file(dir, name);
            return f == null ? null : new FileInputStream(f);
        } catch (Throwable t) {
            return null;
        }
    }

    /**
     * Menu UI payload hook: when the page's index.html goes out, add the user's menu.css
     * (and menu.js, if present) to it. Any failure returns the original stream untouched.
     */
    static InputStream solar$page(String dir, String path, InputStream in) {
        try {
            if (dir == null || path == null || in == null) return in;
            String p = path.replace('\\', '/');
            int q = p.indexOf('?');
            if (q >= 0) p = p.substring(0, q);
            if (p.toLowerCase().endsWith(".js")) return solar$script(in);
            if (!p.toLowerCase().endsWith("index.html")) return in;
            File css = new File(dir, "menu.css");
            File js = new File(dir, "menu.js");
            if (!css.isFile() && !js.isFile()) return in;

            // Build the additions first, so a bad menu.css/menu.js never costs us the page itself.
            StringBuilder add = new StringBuilder();
            if (css.isFile()) {
                add.append("<style id=\"solar-tweaks-css\">\n")
                        .append(new String(solar$read(new FileInputStream(css)), "UTF-8"))
                        .append("\n</style>\n");
            }
            if (js.isFile()) {
                add.append("<script id=\"solar-tweaks-js\">\n")
                        .append(new String(solar$read(new FileInputStream(js)), "UTF-8"))
                        .append("\n</script>\n");
            }
            String html = new String(solar$read(in), "UTF-8");
            int head = html.toLowerCase().lastIndexOf("</head>");
            String out = head >= 0
                    ? html.substring(0, head) + add + html.substring(head)
                    : add + html;
            return new ByteArrayInputStream(out.getBytes("UTF-8"));
        } catch (Throwable t) {
            return in;
        }
    }

    /**
     * Menu UI scripts: gives the page's virtualised grid component (the locker's cosmetic list) a
     * hook, so menu.js can add cards to the list: at the top of the component,
     * {@code props = window.__solarGrid(props, jsx) || props}. Scripts without that component, or
     * where the shape doesn't match, go out unchanged. Also the sidebar's item counts, shown as
     * {@code (n)}: {@code window.__solarCount(props)} may say a different number.
     */
    static InputStream solar$script(InputStream in) {
        byte[] b;
        try {
            b = solar$read(in);
        } catch (Throwable t) {
            return in;
        }
        try {
            String s = new String(b, "UTF-8");
            if (s.indexOf("MultiplayerNavigationView") >= 0) {
                // The "Your Servers / Discover" bar over the multiplayer screen: render nothing.
                java.util.regex.Matcher nav = java.util.regex.Pattern.compile(
                        "=\\(\\)=>\\{(?=const [\\w$]+=[\\w$]+\\(\\),[\\w$]+=[\\w$]+\\([\\w$]+=>[\\w$]+\\.assetsclient\\.serverDiscovery\\.announcement\\))").matcher(s);
                if (nav.find()) {
                    s = s.substring(0, nav.end()) + "return null;" + s.substring(nav.end());
                    return new ByteArrayInputStream(s.getBytes("UTF-8"));
                }
                return new ByteArrayInputStream(b);
            }
            s = solar$noUpsell(s);
            if (s.indexOf("hasScrollbarCompensation") < 0) return new ByteArrayInputStream(s.getBytes("UTF-8"));
            java.util.regex.Matcher c = java.util.regex.Pattern.compile(
                    "\\[\"\\(\",([\\w$]+)\\.itemCount,\"\\)\"\\]").matcher(s);
            if (c.find()) {
                String e = c.group(1);
                s = s.substring(0, c.start()) + "[\"(\",(function(){try{var solar$n=window.__solarCount&&window.__solarCount(" + e
                        + ");return solar$n==null?" + e + ".itemCount:solar$n}catch(solar$x){return " + e + ".itemCount}})(),\")\"]"
                        + s.substring(c.end());
            }
            java.util.regex.Matcher m = java.util.regex.Pattern.compile(
                    "=([\\w$]+)\\.forwardRef\\(\\(([\\w$]+),[\\w$]+\\)=>\\{(?=const [\\w$]+=\\1\\.useRef\\(null\\),"
                            + "[\\w$]+=\\1\\.useRef\\(\\),\\[[\\w$]+,[\\w$]+\\]=\\1\\.useState\\(\\{width:0,height:0,"
                            + "hasScrollbarCompensation)").matcher(s);
            if (!m.find()) return new ByteArrayInputStream(s.getBytes("UTF-8"));
            java.util.regex.Matcher j = java.util.regex.Pattern.compile(
                    "totalItems===0\\?([\\w$]+)\\.jsx\\(").matcher(s);
            if (!j.find(m.end()) || j.start() - m.end() > 6000) return new ByteArrayInputStream(s.getBytes("UTF-8"));
            String e = m.group(2);
            String hook = "try{var solar$g=window.__solarGrid&&window.__solarGrid(" + e + "," + j.group(1)
                    + ".jsx);if(solar$g)" + e + "=solar$g}catch(solar$x){}";
            String out = s.substring(0, m.end()) + hook + s.substring(m.end());
            return new ByteArrayInputStream(out.getBytes("UTF-8"));
        } catch (Throwable t) {
            return new ByteArrayInputStream(b);
        }
    }

    /**
     * The wardrobe's store upsells: the cart "Shop" button under the sidebar (renders nothing) and,
     * for players without Lunar+, the "Lunar+ color" nametag section, which for them is only a
     * Subscribe prompt (the whole section renders nothing). Shapes that don't match stay as they are.
     */
    static String solar$noUpsell(String s) {
        int shop = s.indexOf("shopText,type:");
        if (shop >= 0) {
            java.util.regex.Matcher b = java.util.regex.Pattern.compile(
                    "[\\w$]+\\.jsx\\([\\w$]+,\\{children:[\\w$]+\\.jsx\\([\\w$]+,\\{stretch:!0,icon:").matcher(s);
            int at = -1;
            b.region(Math.max(0, shop - 4000), shop);
            while (b.find()) at = b.start();
            if (at > 0 && s.charAt(at - 1) == ',') s = s.substring(0, at) + "null&&" + s.substring(at);
        }
        java.util.regex.Matcher v = java.util.regex.Pattern.compile(
                ",([\\w$]+)=([\\w$]+)!==null&&!\\2\\.lunarPlus\\.isLunarPlus,").matcher(s);
        if (v.find()) {
            java.util.regex.Matcher r = java.util.regex.Pattern.compile(
                    "return ([\\w$]+)\\.jsxs\\(([\\w$]+),\\{className:\"nametagTour3\"").matcher(s);
            if (r.find(v.end()) && r.start() - v.end() < 3000)
                s = s.substring(0, r.start()) + "return " + v.group(1) + "?null:" + s.substring(r.start() + 7);
        }
        return s;
    }

    /**
     * Menu model JSON filter (Gson tree, accessed without compile-time Gson types).
     * Removes array entries that are
     *   - objects whose "id" is one of the keys (menu buttons), or
     *   - plain strings equal to one of the keys (home "additions" such as "advent").
     * Never removes an object just because something nested inside it matches; it recurses instead.
     * Returns the same (mutated) root. Any failure leaves the JSON as it is.
     */
    static Object solar$filter(Object root, String csv) {
        try {
            if (root == null || csv == null || csv.length() == 0) return root;
            solar$walk(root, csv.split(","), 0);
        } catch (Throwable t) {
            // leave as is
        }
        return root;
    }

    static void solar$walk(Object node, String[] keys, int depth) throws Exception {
        if (node == null || depth > 12) return;
        if (node instanceof Iterable) {
            java.util.Iterator<?> it = ((Iterable<?>) node).iterator();
            while (it.hasNext()) {
                Object e = it.next();
                if (e == null) continue;
                if (solar$hidden(e, keys)) {
                    it.remove();
                } else {
                    solar$walk(e, keys, depth + 1);
                }
            }
            return;
        }
        java.lang.reflect.Method entrySet;
        try {
            entrySet = node.getClass().getMethod("entrySet");
        } catch (NoSuchMethodException notAnObject) {
            return;
        }
        Object entries = entrySet.invoke(node);
        if (!(entries instanceof java.util.Set)) return;
        for (Object en : (java.util.Set<?>) entries) {
            if (en instanceof java.util.Map.Entry) solar$walk(((java.util.Map.Entry<?, ?>) en).getValue(), keys, depth + 1);
        }
    }

    static boolean solar$hidden(Object e, String[] keys) throws Exception {
        if (e instanceof Iterable) return false;
        String text;
        java.lang.reflect.Method get = null;
        try {
            get = e.getClass().getMethod("get", String.class);
        } catch (NoSuchMethodException notAnObject) {
            // primitive
        }
        if (get != null) {
            Object id = get.invoke(e, "id");
            if (id == null) return false;
            text = id.toString();
        } else {
            text = e.toString();
        }
        for (int i = 0; i < keys.length; i++) {
            if (keys[i].length() > 0 && text.equals("\"" + keys[i] + "\"")) return true;
        }
        return false;
    }

    /** ClientmeticsCapes.capeFor, found once through the system class loader (the agent's). */
    static java.lang.reflect.Method solar$cmCapeFor;
    static boolean solar$cmOff;
    static java.lang.reflect.Method solar$cmWeb;

    /**
     * The Clientmetics cape texture for a player (a ResourceLocation), or null. Never throws: any
     * problem turns the lookup off for the session and the game's own cape logic carries on.
     */
    static Object solar$cmcape(Object player) {
        if (solar$cmOff) return null;
        try {
            java.lang.reflect.Method m = solar$cmCapeFor;
            if (m == null) {
                Class<?> c = Class.forName("com.solartweaks.engine.ClientmeticsCapes", true, ClassLoader.getSystemClassLoader());
                m = c.getMethod("capeFor", Object.class);
                solar$cmCapeFor = m;
            }
            return m.invoke(null, player);
        } catch (Throwable t) {
            solar$cmOff = true;
            return null;
        }
    }

    /** Whether a texture location is one of Solar's Clientmetics cape textures ("solarcm:..."). */
    static boolean solar$cmours(Object location) {
        try {
            return location != null && String.valueOf(location).startsWith("solarcm:");
        } catch (Throwable t) {
            return false;
        }
    }

    /** Menu UI doesResourceExist hook: override files, and the Clientmetics locker paths. */
    static boolean solar$exists(String dir, String name) {
        if (name != null && name.indexOf("solar/clientmetics/") >= 0) return true;
        return solar$file(dir, name) != null;
    }

    /** The Clientmetics locker panel's answer for a UI path (ClientmeticsCapes.web), or null. */
    static byte[] solar$cmweb(String path) {
        try {
            java.lang.reflect.Method m = solar$cmWeb;
            if (m == null) {
                Class<?> c = Class.forName("com.solartweaks.engine.ClientmeticsCapes", true, ClassLoader.getSystemClassLoader());
                m = c.getMethod("web", String.class);
                solar$cmWeb = m;
            }
            return (byte[]) m.invoke(null, path);
        } catch (Throwable t) {
            return null;
        }
    }

    /** LunarLogoSwap's label/logo/tint, found once through the system class loader. */
    static java.lang.reflect.Method solar$llLabel;
    static java.lang.reflect.Method solar$llLogo;
    static java.lang.reflect.Method solar$llTint;
    static java.lang.reflect.Method solar$llPlayer;
    static boolean solar$llOff;

    static void solar$llFind() throws Exception {
        if (solar$llTint != null) return;
        Class<?> c = Class.forName("com.solartweaks.engine.LunarLogoSwap", true, ClassLoader.getSystemClassLoader());
        solar$llLabel = c.getMethod("label", Object.class);
        solar$llLogo = c.getMethod("logo", Object.class);
        solar$llPlayer = c.getMethod("player", Object.class);
        solar$llTint = c.getMethod("tint", int.class);
    }

    /** Tab-list logo hook: the player (UUID) whose logo is drawn next. */
    static void solar$tagTabPlayer(Object uuid) {
        if (solar$llOff) return;
        try {
            solar$llFind();
            solar$llPlayer.invoke(null, uuid);
        } catch (Throwable t) {
            solar$llOff = true;
        }
    }

    /** Nametag label hook: the entity whose label (and Lunar logo) is drawn next. */
    static void solar$tagLabel(Object entity) {
        if (solar$llOff) return;
        try {
            solar$llFind();
            solar$llLabel.invoke(null, entity);
        } catch (Throwable t) {
            solar$llOff = true;
        }
    }

    /** Nametag logo hook: Lunar's logo texture, or the Solar Tweaks logo for its players. */
    static Object solar$tagLogo(Object lunarLogo) {
        if (solar$llOff) return lunarLogo;
        try {
            solar$llFind();
            Object r = solar$llLogo.invoke(null, lunarLogo);
            return r == null ? lunarLogo : r;
        } catch (Throwable t) {
            solar$llOff = true;
            return lunarLogo;
        }
    }

    /** Nametag logo tint hook: Lunar's colour, or white for the Solar Tweaks logo. */
    static int solar$tagTint(int argb) {
        if (solar$llOff) return argb;
        try {
            solar$llFind();
            return ((Integer) solar$llTint.invoke(null, argb)).intValue();
        } catch (Throwable t) {
            solar$llOff = true;
            return argb;
        }
    }

    /** ClientTags.name, found once through the system class loader (the agent's). */
    static java.lang.reflect.Method solar$ctName;
    static java.lang.reflect.Method solar$ctComponent;
    static java.lang.reflect.Method solar$ctDrawChar;
    static java.lang.reflect.Method solar$ctCharWidth;
    static boolean solar$ctOff;

    /** Prefix a tab-list player name with the Solar Tweaks tag, or return it unchanged. */
    static String solar$tagName(String name, Object networkInfo) {
        if (solar$ctOff || name == null) return name;
        try {
            java.lang.reflect.Method m = solar$ctName;
            if (m == null) {
                Class<?> c = Class.forName("com.solartweaks.engine.ClientTags", true, ClassLoader.getSystemClassLoader());
                m = c.getMethod("name", String.class, Object.class);
                solar$ctName = m;
            }
            Object r = m.invoke(null, name, networkInfo);
            return r instanceof String ? (String) r : name;
        } catch (Throwable t) {
            solar$ctOff = true;
            return name;
        }
    }

    /** Prefix a Lunar display component with the Solar Tweaks tag, or return it unchanged. */
    static Object solar$tagComponent(Object component, Object entity) {
        if (solar$ctOff || component == null) return component;
        try {
            java.lang.reflect.Method m = solar$ctComponent;
            if (m == null) {
                Class<?> c = Class.forName("com.solartweaks.engine.ClientTags", true, ClassLoader.getSystemClassLoader());
                m = c.getMethod("componentFor", Object.class, Object.class);
                solar$ctComponent = m;
            }
            Object r = m.invoke(null, component, entity);
            return r != null ? r : component;
        } catch (Throwable t) {
            solar$ctOff = true;
            return component;
        }
    }

    /** Draws the Solar Tweaks logo glyph (FontRenderer.renderChar), or -1 if it isn't ours. */
    static float solar$tagDrawChar(Object fontRenderer, char c) {
        if (solar$ctOff) return -1.0F;
        try {
            java.lang.reflect.Method m = solar$ctDrawChar;
            if (m == null) {
                Class<?> k = Class.forName("com.solartweaks.engine.ClientTags", true, ClassLoader.getSystemClassLoader());
                m = k.getMethod("drawChar", Object.class, char.class);
                solar$ctDrawChar = m;
            }
            Object r = m.invoke(null, fontRenderer, Character.valueOf(c));
            return r instanceof Float ? ((Float) r).floatValue() : -1.0F;
        } catch (Throwable t) {
            solar$ctOff = true;
            return -1.0F;
        }
    }

    /** Width of the Solar Tweaks logo glyph (FontRenderer.getCharWidthFloat), or -1 if not ours. */
    static float solar$tagCharWidth(char c) {
        if (solar$ctOff) return -1.0F;
        try {
            java.lang.reflect.Method m = solar$ctCharWidth;
            if (m == null) {
                Class<?> k = Class.forName("com.solartweaks.engine.ClientTags", true, ClassLoader.getSystemClassLoader());
                m = k.getMethod("charWidth", char.class);
                solar$ctCharWidth = m;
            }
            Object r = m.invoke(null, Character.valueOf(c));
            return r instanceof Float ? ((Float) r).floatValue() : -1.0F;
        } catch (Throwable t) {
            solar$ctOff = true;
            return -1.0F;
        }
    }

    static byte[] solar$read(InputStream in) throws java.io.IOException {
        try {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[8192];
            int r;
            while ((r = in.read(buf)) != -1) out.write(buf, 0, r);
            return out.toByteArray();
        } finally {
            in.close();
        }
    }
}
