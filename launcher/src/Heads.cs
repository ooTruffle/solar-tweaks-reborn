// The signed-in player's head for the account pill: Mojang's session server gives the skin URL,
// the skin comes from textures.minecraft.net, and the face (with the hat layer) is cut out here.
// Only the public UUID is sent; the skin is cached for a day and used offline.
using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;

namespace SolarLauncher
{
    public static class Heads
    {
        static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

        /// <summary>8x8 face pixels as ARGB (hat layer on top), or null when there is no skin.</summary>
        public static int[] Face(string uuid, Action<string> log)
        {
            string id = (uuid ?? "").Replace("-", "").ToLowerInvariant();
            if (id.Length != 32) return null;
            foreach (char ch in id) if (!Uri.IsHexDigit(ch)) return null;

            string dir = Path.Combine(AppPaths.CacheDir, "heads");
            Directory.CreateDirectory(dir);
            string cached = Path.Combine(dir, id + ".png");
            bool fresh = File.Exists(cached) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cached) < MaxAge;
            if (!fresh)
            {
                try
                {
                    byte[] skin = Download(id);
                    if (skin != null)
                    {
                        File.WriteAllBytes(cached + ".tmp", skin);
                        if (File.Exists(cached)) File.Delete(cached);
                        File.Move(cached + ".tmp", cached);
                    }
                }
                catch (Exception e)
                {
                    if (log != null) log("Could not fetch the skin for the account head (" + e.Message + ")" + (File.Exists(cached) ? "; using the cached one." : "."));
                }
            }
            if (!File.Exists(cached)) return null;
            try { return Crop(File.ReadAllBytes(cached)); }
            catch (Exception e) { if (log != null) log("Could not read the cached skin: " + e.Message); return null; }
        }

        static byte[] Download(string id)
        {
            HttpResult r = Http.Send("GET", "https://sessionserver.mojang.com/session/minecraft/profile/" + id, null, null, null, 10000);
            if (r.Status == 204 || r.Status == 404) return null;
            if (!r.Ok) throw new IOException("session server answered " + r.Status);
            JObj profile = Json.Parse(r.Body) as JObj;
            JArr props = profile == null ? null : profile.Arr("properties");
            if (props == null) return null;
            foreach (object p in props)
            {
                JObj prop = p as JObj;
                if (prop == null || prop.Str("name") != "textures") continue;
                JObj tex = Json.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(prop.Str("value")))) as JObj;
                JObj skin = tex == null || tex.Obj("textures") == null ? null : tex.Obj("textures").Obj("SKIN");
                string url = skin == null ? null : skin.Str("url");
                if (url == null) return null;   // default skin
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Host != "textures.minecraft.net") throw new IOException("unexpected skin host");
                using (WebClient wc = new WebClient())
                {
                    byte[] png = wc.DownloadData("https://textures.minecraft.net" + u.AbsolutePath);
                    if (png.Length > 1 << 20) throw new IOException("skin file too large");
                    return png;
                }
            }
            return null;
        }

        static int[] Crop(byte[] png)
        {
            using (MemoryStream ms = new MemoryStream(png))
            using (Bitmap bmp = new Bitmap(ms))
            {
                if (bmp.Width < 64 || bmp.Height < 32 || bmp.Width % 64 != 0) return null;
                int s = bmp.Width / 64;   // HD skins
                int[] face = new int[64];
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++)
                    {
                        Color b = Sample(bmp, 8 + x, 8 + y, s);
                        Color h = Sample(bmp, 40 + x, 8 + y, s);
                        int a = h.A;
                        int r = (h.R * a + b.R * (255 - a)) / 255, g = (h.G * a + b.G * (255 - a)) / 255, bl = (h.B * a + b.B * (255 - a)) / 255;
                        face[y * 8 + x] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | bl;
                    }
                return face;
            }
        }

        static Color Sample(Bitmap bmp, int x, int y, int s) { return bmp.GetPixel(x * s + s / 2, y * s + s / 2); }

        /// <summary>The face as RRGGBB hex, row by row (64 pixels, 384 digits).</summary>
        public static string Hex(int[] face)
        {
            StringBuilder sb = new StringBuilder(64 * 6);
            foreach (int p in face) sb.Append((p & 0xFFFFFF).ToString("x6"));
            return sb.ToString();
        }
    }
}
