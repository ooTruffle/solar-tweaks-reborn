import java.lang.invoke.*;
import java.lang.reflect.*;
import java.util.zip.ZipFile;
// Loads classes from a Genesis bake.zip in an isolated loader WITHOUT initializing them,
// then forces linking (=> HotSpot bytecode verification incl. StackMapTable) of the target classes.
public class Link {
    static ZipFile z; static java.util.List<ZipFile> extra = new java.util.ArrayList<>();
    static class L extends ClassLoader {
        L() { super(null); }
        protected Class<?> findClass(String n) throws ClassNotFoundException {
            try {
                var e = z.getEntry(n);
                ZipFile src = z;
                if (e == null) for (ZipFile x : extra) { e = x.getEntry(n.replace('.', '/') + ".class"); if (e != null) { src = x; break; } }
                if (e == null) return ClassLoader.getPlatformClassLoader().loadClass(n);
                byte[] b = src.getInputStream(e).readAllBytes();
                return defineClass(n, b, 0, b.length);
            } catch (java.io.IOException ex) { throw new ClassNotFoundException(n, ex); }
        }
    }
    public static void main(String[] a) throws Throwable {
        z = new ZipFile(a[0]);
        int i0 = 1;
        while (a[i0].endsWith(".jar")) extra.add(new ZipFile(a[i0++]));
        L l = new L();
        for (int i = i0; i < a.length; i++) {
            Class<?> c = Class.forName(a[i], false, l);
            try {
                // Resolving a method handle links (and verifies) the class but does not run <clinit>.
                Method m = c.getDeclaredMethods()[0];
                MethodHandles.Lookup lk = MethodHandles.privateLookupIn(c, MethodHandles.lookup());
                lk.unreflect(m);
                System.out.println("LINKED+VERIFIED " + a[i]);
            } catch (VerifyError ve) {
                System.out.println("VERIFY ERROR " + a[i] + ": " + ve);
            } catch (Throwable t) {
                System.out.println("other " + a[i] + ": " + t);
            }
        }
    }
}
