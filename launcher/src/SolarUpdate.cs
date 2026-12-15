// Solar Tweaks Reborn updates: the latest GitHub release of the project (engine, launcher and
// menu files ship together in its installer) against the version the installer recorded.
//   ui-solar-update            @@SOLARUPDATE {installed, latest, newer, page, asset, assetName, notes}
//   ui-solar-install <url>     downloads that release's installer (@@PROGRESS n) and starts it
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;

namespace SolarLauncher
{
    public static class SolarUpdate
    {
        const string Repo = "ooTruffle/solar-tweaks-reborn";
        const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
        const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
        const string Marker = ".solar-tweaks-reborn";

        /// <summary>The installed version (written by the installer), or null for a copy not installed by it.</summary>
        public static string InstalledVersion()
        {
            try
            {
                string f = Path.Combine(AppPaths.SolarHome, Marker);
                return File.Exists(f) ? File.ReadAllText(f).Trim() : null;
            }
            catch { return null; }
        }

        public static int Check()
        {
            Dictionary<string, string> h = new Dictionary<string, string>();
            h["User-Agent"] = "SolarTweaksReborn-launcher";
            h["Accept"] = "application/vnd.github+json";
            HttpResult r = Http.Send("GET", LatestApi, null, null, h, 15000);
            if (r.Status == 404) { Machine.Emit("SOLARUPDATE", Json.Compact(Result(null, null, null, null, null))); return 0; }
            if (!r.Ok) throw new InvalidOperationException("GitHub answered " + r.Status + " when checking for updates.");
            JObj rel = Json.Parse(r.Body) as JObj;
            if (rel == null) throw new InvalidOperationException("GitHub sent an unexpected answer.");
            string tag = rel.Str("tag_name") ?? "";
            string latest = tag.TrimStart('v', 'V');
            string asset = null, assetName = null;
            JArr assets = rel.Arr("assets");
            if (assets != null)
            {
                foreach (object o in assets)
                {
                    JObj a = o as JObj;
                    if (a == null) continue;
                    string name = a.Str("name") ?? "";
                    string url = a.Str("browser_download_url") ?? "";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0
                        && url.StartsWith(DownloadPrefix, StringComparison.Ordinal))
                    {
                        asset = url;
                        assetName = name;
                        break;
                    }
                }
            }
            string notes = rel.Str("body") ?? "";
            if (notes.Length > 1500) notes = notes.Substring(0, 1500) + "…";
            Machine.Emit("SOLARUPDATE", Json.Compact(Result(latest, rel.Str("html_url"), asset, assetName, notes)));
            return 0;
        }

        static JObj Result(string latest, string page, string asset, string assetName, string notes)
        {
            string installed = InstalledVersion();
            JObj o = new JObj();
            o.Set("installed", installed);
            o.Set("latest", latest);
            o.Set("newer", latest != null && installed != null && Compare(latest, installed) > 0);
            o.Set("page", page ?? "https://github.com/" + Repo + "/releases");
            o.Set("asset", asset);
            o.Set("assetName", assetName);
            o.Set("notes", notes);
            return o;
        }

        /// <summary>Compares dotted versions numerically ("1.0.10" > "1.0.9"); text after a "-" is ignored.</summary>
        public static int Compare(string a, string b)
        {
            string[] x = a.Split('-')[0].Split('.'), y = b.Split('-')[0].Split('.');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = i < x.Length ? Num(x[i]) : 0, q = i < y.Length ? Num(y[i]) : 0;
                if (p != q) return p.CompareTo(q);
            }
            return 0;
        }

        static int Num(string s)
        {
            Match m = Regex.Match(s, @"^\d+");
            int n;
            return m.Success && int.TryParse(m.Value, out n) ? n : 0;
        }

        public static int Install(List<string> args)
        {
            string url = args.Count > 1 ? args[1] : null;   // args[0] is the command
            // Only this project's own release downloads.
            if (url == null || !url.StartsWith(DownloadPrefix, StringComparison.Ordinal) || !url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Not a Solar Tweaks Reborn release download: " + url);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string name = Path.GetFileName(new Uri(url).LocalPath);
            string dir = Path.Combine(Path.GetTempPath(), "SolarTweaksReborn-update");
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, name);
            string part = dest + ".part";
            Machine.Log("Downloading " + name + "...");
            using (WebClient wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "SolarTweaksReborn-launcher";
                int last = -1;
                wc.DownloadProgressChanged += delegate (object s, DownloadProgressChangedEventArgs e)
                {
                    if (e.ProgressPercentage != last) { last = e.ProgressPercentage; Machine.Emit("PROGRESS", last.ToString()); }
                };
                try { wc.DownloadFileTaskAsync(new Uri(url), part).Wait(); }
                catch (AggregateException e)
                {
                    try { File.Delete(part); } catch { }
                    Exception inner = e.GetBaseException();
                    WebException we = inner as WebException;
                    HttpWebResponse hr = we != null ? we.Response as HttpWebResponse : null;
                    throw new InvalidOperationException("Could not download the update" + (hr != null ? " (GitHub answered " + (int)hr.StatusCode + ")" : "") + ": " + inner.Message);
                }
            }
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(part, dest);
            Machine.Log("Downloaded " + name + " (" + new FileInfo(dest).Length + " bytes).");
            if (args.Contains("--no-start")) { Machine.Emit("DONE", "{}"); return 0; }   // for testing
            // Install over this copy: the installer keeps config.json and the launcher settings.
            ProcessStartInfo p = new ProcessStartInfo(dest, "\"/D=" + AppPaths.SolarHome.TrimEnd('\\') + "\"");
            p.UseShellExecute = true;
            Process.Start(p);
            Machine.Emit("DONE", "{}");
            return 0;
        }
    }
}
