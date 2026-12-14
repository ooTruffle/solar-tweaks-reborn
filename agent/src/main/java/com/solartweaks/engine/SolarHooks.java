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
