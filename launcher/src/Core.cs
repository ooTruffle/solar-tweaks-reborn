using System;
using System.IO;

namespace SolarLauncher
{
    public sealed class PrepareOptions
    {
        public bool DryRun;          // never writes, downloads, refreshes or starts anything
        public bool AnonymousApi;    // send a random installation id to the launch API (testing)
        public bool Offline;         // do not call the launch API, use the cached manifest
        public bool NoAccount;       // do not read accounts.json, use a placeholder (testing)
    }

    public enum UpdateChoice { Update, UseInstalled, Cancel }

    public sealed class Prepared
    {
        public LaunchManifest Manifest;
        public FileReport Report;
        public Account Account;
        public string InstallationId;
        public bool Ready;
    }

    public static class Core
    {
        /// <summary>
        /// Everything the official launcher does before spawning the JVM, minus Overwolf/analytics/mod
        /// management: launch API request, file check (and update if the user agrees), natives,
        /// account selection and token refresh.
        /// </summary>
        public static Prepared Prepare(LauncherSettings s, PrepareOptions o, Func<FileReport, bool, UpdateChoice> askUpdate, Action<string> log)
        {
            // Solar Tweaks Reborn (and the Solar Engine in it) is for Minecraft 1.8 only.
            GameLauncher.RequireSupportedVersion(s);
            Prepared p = new Prepared();
            Lunar.LauncherVersion = s.EffectiveLauncherVersion;
            p.InstallationId = Lunar.InstallationId();
            if (p.InstallationId == null) log("Warning: the installation id was not found (launcher-cache\\installation-id); using 'not specified'.");
            string apiInstallationId = o.AnonymousApi ? Guid.NewGuid().ToString() : p.InstallationId;

            // 1. launch manifest
            LaunchManifest cached = null;
            try { cached = Lunar.LoadCachedManifest(s); } catch (Exception e) { log("Ignoring unreadable cached manifest: " + e.Message); }
            if (s.UseLaunchApi && !o.Offline)
            {
                try { p.Manifest = Lunar.FetchLaunch(s, apiInstallationId, log); }
                catch (Exception e)
                {
                    log("Launch API request failed: " + e.Message);
                    if (cached == null) throw new IOException("The launch API is unreachable and there is no cached manifest yet. Connect to the internet and try again.");
                    log("Using the manifest cached at " + cached.FetchedAt + " (no canary token).");
                    p.Manifest = cached;
                }
            }
            else
            {
                if (cached == null) throw new IOException("Offline mode needs a cached manifest; run once with the launch API enabled.");
                p.Manifest = cached;
                log("Offline: using the manifest cached at " + cached.FetchedAt + ".");
            }

            // 2. files
            log("Checking installed game files...");
            p.Report = Lunar.Verify(p.Manifest, s.EffectiveAssetIndex);
            log(p.Report.Describe().TrimEnd());
            if (!p.Report.UpToDate)
            {
                bool cachedUsable = false;
                FileReport cachedReport = null;
                if (!p.Manifest.FromCache && cached != null)
                {
                    cachedReport = Lunar.Verify(cached, s.EffectiveAssetIndex);
                    cachedUsable = cachedReport.UpToDate;
                }
                UpdateChoice c = askUpdate == null ? UpdateChoice.Cancel : askUpdate(p.Report, cachedUsable);
                if (c == UpdateChoice.Cancel) { p.Ready = false; return p; }
                if (c == UpdateChoice.UseInstalled)
                {
                    if (!cachedUsable) throw new InvalidOperationException("The installed files do not match any known manifest; update first.");
                    log("Launching the installed version (manifest from " + cached.FetchedAt + ").");
                    p.Manifest = cached;
                    p.Report = cachedReport;
                }
                else if (o.DryRun) log("[dry-run] Would download the files listed above from the CDN.");
                else
                {
                    Lunar.Update(p.Manifest, p.Report, log);
                    p.Report = Lunar.Verify(p.Manifest, s.EffectiveAssetIndex);
                    if (!p.Report.UpToDate) throw new IOException("Files still differ after the update:\n" + p.Report.Describe());
                }
            }
            if (p.Report.NativesMissing)
            {
                if (o.DryRun) log("[dry-run] Would extract natives into " + p.Report.NativesDir);
                else Lunar.ExtractNatives(p.Manifest, p.Report.NativesDir, log);
            }
            if (!o.DryRun && !p.Manifest.FromCache && p.Report.UpToDate) Lunar.SaveManifest(s, p.Manifest);

            // 3. account
            if (o.NoAccount)
            {
                p.Account = new Account();
                p.Account.Name = "Player"; p.Account.Uuid = "00000000000000000000000000000000"; p.Account.Xuid = "0";
                p.Account.AccessToken = "placeholder-not-a-token";
                log("[test] Not reading accounts.json; using a placeholder account.");
            }
            else
            {
                Account a = Auth.Active();
                if (a == null) throw new AuthException("No account found in accounts.json. Sign in once in the official launcher, or use 'Sign in with Microsoft (device code)'.");
                log("Account: " + a.Describe());
                if (o.DryRun)
                {
                    if (!a.ExpiresAtUtc.HasValue || a.ExpiresAtUtc.Value < DateTime.UtcNow.AddHours(12)) log("[dry-run] Would refresh the session first (" + a.Flow + " flow).");
                }
                else a = Auth.EnsureFresh(a, log);
                p.Account = a;
            }
            p.Ready = true;
            return p;
        }
    }
}
