using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace SolarLauncher
{
    public sealed class HttpResult
    {
        public int Status;
        public string Body;
        public WebHeaderCollection Headers;
        public bool Ok { get { return Status >= 200 && Status < 300; } }
    }

    public static class Http
    {
        static Http()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            ServicePointManager.Expect100Continue = false;
        }

        public static HttpResult Send(string method, string url, string body, string contentType, IDictionary<string, string> headers, int timeoutMs)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> h in headers)
                {
                    if (string.Equals(h.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)) req.UserAgent = h.Value;
                    else if (string.Equals(h.Key, "Accept", StringComparison.OrdinalIgnoreCase)) req.Accept = h.Value;
                    else if (string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) contentType = h.Value;
                    else req.Headers[h.Key] = h.Value;
                }
            }
            if (body != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(body);
                if (contentType != "") req.ContentType = contentType ?? "application/json";   // "" = send no Content-Type (axios does that for raw string bodies)
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            HttpWebResponse resp;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException e)
            {
                resp = e.Response as HttpWebResponse;
                if (resp == null) throw;
            }
            using (resp)
            using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                HttpResult res = new HttpResult();
                res.Status = (int)resp.StatusCode;
                res.Body = r.ReadToEnd();
                res.Headers = resp.Headers;
                return res;
            }
        }

        public static string FormEncode(IDictionary<string, string> form)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in form)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(kv.Key)).Append('=').Append(Uri.EscapeDataString(kv.Value));
            }
            return sb.ToString();
        }

        /// <summary>Downloads to a temp file, checks the SHA-1, then moves it into place.</summary>
        public static void DownloadVerified(string url, string dest, string expectedSha1, Action<string> log)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            string tmp = dest + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";
            try
            {
                using (WebClient wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = Lunar.UserAgent;
                    wc.DownloadFile(url, tmp);
                }
                if (!string.IsNullOrEmpty(expectedSha1))
                {
                    string got = Util.Sha1File(tmp);
                    if (!string.Equals(got, expectedSha1, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("SHA-1 mismatch for " + url + " (got " + got + ", expected " + expectedSha1 + ")");
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(tmp, dest);
            }
            finally
            {
                if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
            }
        }
    }

    public static class Util
    {
        public static string Sha1File(string path)
        {
            using (SHA1 sha = SHA1.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
                return Hex(sha.ComputeHash(fs));
        }

        public static string Sha1(byte[] data)
        {
            using (SHA1 sha = SHA1.Create()) return Hex(sha.ComputeHash(data));
        }

        public static string Sha256File(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
                return Hex(sha.ComputeHash(fs));
        }

        public static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        public static byte[] B64UrlDecode(string s)
        {
            string t = s.Replace('-', '+').Replace('_', '/');
            while (t.Length % 4 != 0) t += "=";
            return Convert.FromBase64String(t);
        }

        public static string B64Url(byte[] b)
        {
            return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>Reads the payload of a JWT without validating it (same as jose decodeJwt). Never logs it.</summary>
        public static JObj JwtPayload(string jwt)
        {
            if (string.IsNullOrEmpty(jwt)) return null;
            string[] parts = jwt.Split('.');
            if (parts.Length < 2) return null;
            try { return Json.Parse(Encoding.UTF8.GetString(B64UrlDecode(parts[1]))) as JObj; }
            catch { return null; }
        }

        public static string Dashless(string uuid) { return uuid == null ? null : uuid.Replace("-", "").ToLowerInvariant(); }

        public static string Dashed(string uuid)
        {
            string d = Dashless(uuid);
            if (d == null || d.Length != 32) return uuid;
            return d.Substring(0, 8) + "-" + d.Substring(8, 4) + "-" + d.Substring(12, 4) + "-" + d.Substring(16, 4) + "-" + d.Substring(20);
        }

        /// <summary>Quotes one argument for CreateProcess / CommandLineToArgvW (what Java's launcher parses).</summary>
        public static string QuoteArg(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"', '\n', '\v' }) < 0) return a;
            StringBuilder sb = new StringBuilder("\"");
            int bs = 0;
            foreach (char c in a)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; continue; }
                sb.Append('\\', bs); bs = 0; sb.Append(c);
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static string JoinCommandLine(IList<string> args)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < args.Count; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(QuoteArg(args[i]));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Splits a user "JVM arguments" string the way the Lunar launcher does (whitespace separated,
        /// a token may be wrapped in single or double quotes).
        /// </summary>
        public static List<string> SplitArgs(string input)
        {
            List<string> r = new List<string>();
            if (string.IsNullOrEmpty(input)) return r;
            StringBuilder cur = new StringBuilder();
            char quote = '\0';
            bool any = false;
            foreach (char c in input)
            {
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0'; else cur.Append(c);
                    continue;
                }
                if ((c == '"' || c == '\'') && (cur.Length == 0 || "=:".IndexOf(cur[cur.Length - 1]) >= 0)) { quote = c; any = true; continue; }
                if (char.IsWhiteSpace(c)) { if (cur.Length > 0 || any) r.Add(cur.ToString()); cur.Length = 0; any = false; continue; }
                cur.Append(c);
            }
            if (cur.Length > 0 || any) r.Add(cur.ToString());
            return r;
        }

        public static string ReadText(string path) { return File.ReadAllText(path, Encoding.UTF8); }

        /// <summary>Writes through a temp file + replace so a crash never leaves a half-written file.</summary>
        public static void WriteTextAtomic(string path, string text)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null, true);
            else File.Move(tmp, path);
        }

        public static string MaskId(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (s.Length <= 8) return "****";
            return s.Substring(0, 4) + "..." + s.Substring(s.Length - 4);
        }
    }
}
