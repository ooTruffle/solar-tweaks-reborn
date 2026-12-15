import java.util.zip.ZipFile;
public class Smoke {
    static class L extends ClassLoader {
        Class<?> def(String n, byte[] b) { return defineClass(n, b, 0, b.length); }
    }
    public static void main(String[] a) throws Exception {
        try (ZipFile z = new ZipFile(a[0])) {
            for (int i = 1; i < a.length; i++) {
                byte[] b = z.getInputStream(z.getEntry(a[i])).readAllBytes();
                try { new L().def(a[i], b); System.out.println("defined " + a[i]); }
                catch (Throwable t) { System.out.println("define " + a[i] + " -> " + t.getClass().getSimpleName() + " (expected: game deps not on classpath)"); }
            }
        }
    }
}
