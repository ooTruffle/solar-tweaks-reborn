// Accounts: reads the account the user signed into in Lunar's launcher
// (%USERPROFILE%\.lunarclient\settings\game\accounts.json) at runtime and refreshes it the
// same way launcher 3.8.7 does (three flows, picked by the "aid" claim of the Minecraft token).
// Tokens are only held in memory, passed to the game and written back to Lunar's own file
// after a refresh (as Lunar does). They are never logged or printed.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SolarLauncher
{
    public sealed class AuthException : Exception
    {
        public AuthException(string msg) : base(msg) { }
        public AuthException(string msg, Exception inner) : base(msg, inner) { }
    }

    public sealed class Account
    {
        public string LocalId, Name, Uuid, Xuid, Type;
        internal string AccessToken, RefreshToken;
        public DateTime? ExpiresAtUtc;
        public bool HasRefreshToken { get { return !string.IsNullOrEmpty(RefreshToken); } }
        public bool HasAccessToken { get { return !string.IsNullOrEmpty(AccessToken); } }

        public string Flow
        {
            get
            {
                JObj p = Util.JwtPayload(AccessToken);
                string aid = p == null ? null : p.Str("aid");
                if (aid == Auth.LunarOAuthClientId) return "oauth";
                if (aid == Auth.XboxAppClientId) return "device_code";
                return "sisu";
            }
        }

        public string Describe()
        {
            string exp = ExpiresAtUtc.HasValue ? ExpiresAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "unknown";
            string state = !ExpiresAtUtc.HasValue ? "" : ExpiresAtUtc.Value < DateTime.UtcNow ? " (expired, will refresh)" :
                ExpiresAtUtc.Value < DateTime.UtcNow.AddHours(12) ? " (expires soon, will refresh)" : "";
            return Name + "  [" + Util.Dashed(Uuid) + "]  token valid until " + exp + state + (HasRefreshToken ? "" : "  (no refresh token: sign in again in Lunar)");
        }
    }

    public static class Auth
    {
        public const string LunarOAuthClientId = "4358653d-21f6-4697-96bb-7963ff974196";
        public const string XboxAppClientId = "00000000402b5328";
        const string MbiScope = "service::user.auth.xboxlive.com::MBI_SSL";
        const string XalUserAgent = "XAL Win32 2021.11.20220411.002";
        static readonly object Gate = new object();

        // ---------------------------------------------------------------- accounts.json
        static JObj ReadRoot()
        {
            string f = AppPaths.AccountsFile;
            if (!File.Exists(f)) return null;
            for (int i = 0; ; i++)
            {
                try
                {
                    using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (StreamReader r = new StreamReader(fs, Encoding.UTF8))
                        return Json.Parse(r.ReadToEnd()) as JObj;
                }
                catch (IOException) { if (i >= 5) throw; Thread.Sleep(200); }
            }
        }

        static Account FromJson(JObj a)
        {
            Account x = new Account();
            x.LocalId = a.Str("localId");
            JObj mp = a.Obj("minecraftProfile");
            x.Name = mp == null ? a.Str("username") : mp.Str("name");
            x.Uuid = Util.Dashless(mp == null ? null : mp.Str("id"));
            x.Xuid = a.Str("remoteId");
            x.Type = a.Str("type");
            x.AccessToken = a.Str("accessToken");
            x.RefreshToken = a.Str("refreshToken");
            DateTime d;
            string e = a.Str("accessTokenExpiresAt");
            if (e != null && DateTime.TryParse(e, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d)) x.ExpiresAtUtc = d;
            return x;
        }

        public static List<Account> List()
        {
            List<Account> r = new List<Account>();
            JObj root = ReadRoot();
            JObj accs = root == null ? null : root.Obj("accounts");
            if (accs == null) return r;
            foreach (KeyValuePair<string, object> kv in accs) { JObj a = kv.Value as JObj; if (a != null) r.Add(FromJson(a)); }
            return r;
        }

        /// <summary>Same choice as the launcher: activeAccountLocalId, otherwise the first account.</summary>
        public static Account Active()
        {
            JObj root = ReadRoot();
            if (root == null) return null;
            JObj accs = root.Obj("accounts");
            if (accs == null || accs.Count == 0) return null;
            string active = root.Str("activeAccountLocalId");
            if (active != null && accs.Obj(active) != null) return FromJson(accs.Obj(active));
            return FromJson(accs[0].Value as JObj);
        }

        public static Account ByUuid(string uuid)
        {
            string d = Util.Dashless(uuid);
            foreach (Account a in List()) if (a.Uuid == d) return a;
            return null;
        }

        static void WriteRoot(JObj root)
        {
            string text = Json.Write(root, "  ");   // JSON.stringify(e, null, 2), like the launcher
            try { Util.WriteTextAtomic(AppPaths.AccountsFile, text); }
            catch (IOException) { File.WriteAllText(AppPaths.AccountsFile, text, new UTF8Encoding(false)); }
        }

        static void SaveTokens(Account a, string accessToken, string refreshToken, string expiresAtIso, string xuid)
        {
            JObj root = ReadRoot();
            JObj acc = root == null || root.Obj("accounts") == null ? null : root.Obj("accounts").Obj(a.LocalId);
            if (acc == null) throw new AuthException("Account " + a.Name + " disappeared from accounts.json while refreshing.");
            acc.Set("accessToken", accessToken);
            acc.Set("refreshToken", refreshToken);
            acc.Set("accessTokenExpiresAt", expiresAtIso);
            WriteRoot(root);
        }

        public static void SetActive(Account a)
        {
            JObj root = ReadRoot();
            if (root == null) return;
            if (root.Str("activeAccountLocalId") == a.LocalId) return;
            root.Set("activeAccountLocalId", a.LocalId);
            WriteRoot(root);
        }

        /// <summary>Copy accounts.json next to itself before a user-initiated change. Null if there was nothing to copy.</summary>
        public static string BackupAccounts()
        {
            string f = AppPaths.AccountsFile;
            if (!File.Exists(f)) return null;
            string backup = f + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try { File.Copy(f, backup, true); return backup; }
            catch { return null; }
        }

        /// <summary>Removes an account. If it was the active one, the first remaining account becomes active.</summary>
        public static Account Remove(Account a)
        {
            lock (Gate)
            {
                JObj root = ReadRoot();
                JObj accs = root == null ? null : root.Obj("accounts");
                if (accs == null) throw new AuthException("accounts.json has no accounts list.");
                if (!accs.Has(a.LocalId)) throw new AuthException("Account " + a.Name + " is no longer in accounts.json.");
                accs.Remove(a.LocalId);
                Account next = null;
                if (root.Str("activeAccountLocalId") == a.LocalId)
                {
                    for (int i = 0; i < accs.Count; i++)
                    {
                        JObj o = accs[i].Value as JObj;
                        if (o != null) { next = FromJson(o); break; }
                    }
                    if (next != null) root.Set("activeAccountLocalId", next.LocalId);
                    else root.Remove("activeAccountLocalId");
                }
                WriteRoot(root);
                return next;
            }
        }

        /// <summary>Finds an account by Minecraft UUID (dashed or not) or by Lunar's localId.</summary>
        public static Account Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            Account a = ByUuid(id);
            if (a != null) return a;
            foreach (Account x in List()) if (x.LocalId == id) return x;
            return null;
        }

        // ---------------------------------------------------------------- refresh
        /// <summary>
        /// Launcher W5e(): refresh when the token expires within 12 hours. If the refresh fails but the
        /// old token has not expired yet, keep using it. Returns the (possibly refreshed) account.
        /// </summary>
        public static Account EnsureFresh(Account a, Action<string> log)
        {
            if (a.ExpiresAtUtc.HasValue && a.ExpiresAtUtc.Value > DateTime.UtcNow.AddHours(12)) return a;
            try { return Refresh(a, log); }
            catch (Exception e)
            {
                if (a.ExpiresAtUtc.HasValue && a.ExpiresAtUtc.Value > DateTime.UtcNow)
                {
                    log("Could not refresh the access token (" + e.Message + "), launching with the current one.");
                    return a;
                }
                throw;
            }
        }

        public static Account Refresh(Account a, Action<string> log)
        {
            lock (Gate)
            {
                // Another refresh (e.g. the game asking over IPC) may already have updated the file.
                Account latest = ByUuid(a.Uuid) ?? a;
                if (latest.ExpiresAtUtc.HasValue && latest.ExpiresAtUtc.Value > DateTime.UtcNow.AddHours(12)) return latest;
                if (!latest.HasRefreshToken)
                    throw new AuthException("Account " + latest.Name + " has no refresh token. Sign in again (in the official launcher, or with the device-code button).");
                string flow = latest.Flow;
                log("Refreshing Minecraft session for " + latest.Name + " (" + flow + " flow)...");
                string[] ms;
                McLogin mc;
                if (flow == "oauth")
                {
                    ms = MsRefresh("https://login.microsoftonline.com/consumers/oauth2/v2.0/token", LunarOAuthClientId, latest.RefreshToken, "XboxLive.signin offline_access");
                    mc = XboxToMinecraft(ms[0], false);
                }
                else if (flow == "device_code")
                {
                    ms = MsRefresh("https://login.live.com/oauth20_token.srf", XboxAppClientId, latest.RefreshToken, MbiScope);
                    mc = XboxToMinecraft(ms[0], true);
                }
                else
                {
                    ms = MsRefresh("https://login.live.com/oauth20_token.srf", XboxAppClientId, latest.RefreshToken, MbiScope);
                    mc = new Sisu().Refresh(ms[0]);
                }
                string newRefresh = ms[1] ?? latest.RefreshToken;
                SaveTokens(latest, mc.AccessToken, newRefresh, mc.ExpiresAtIso, mc.Xuid);
                log("Session refreshed; accounts.json updated (new expiry " + mc.ExpiresAtIso + ").");
                Account r = ByUuid(latest.Uuid);
                if (r == null) throw new AuthException("Account vanished after refresh");
                return r;
            }
        }

        static Dictionary<string, string> LunarHeaders()
        {
            Dictionary<string, string> h = new Dictionary<string, string>();
            h["User-Agent"] = Lunar.UserAgent;
            return h;
        }

        /// <summary>Returns { msAccessToken, msRefreshToken }.</summary>
        static string[] MsRefresh(string url, string clientId, string refreshToken, string scope)
        {
            Dictionary<string, string> f = new Dictionary<string, string>();
            f["client_id"] = clientId;
            f["refresh_token"] = refreshToken;
            f["grant_type"] = "refresh_token";
            f["scope"] = scope;
            HttpResult r = Http.Send("POST", url, Http.FormEncode(f), "application/x-www-form-urlencoded", LunarHeaders(), 15000);
            JObj j = SafeJson(r.Body);
            if (!r.Ok)
            {
                if (r.Status == 400 && j != null && j.Str("error") == "invalid_grant")
                    throw new AuthException("Microsoft refresh token is no longer valid. Sign in again in the official launcher (or use the device-code sign-in).");
                throw new AuthException("Failed to refresh Microsoft access token (HTTP " + r.Status + ")");
            }
            return new[] { j.Str("access_token"), j.Str("refresh_token") };
        }

        static JObj SafeJson(string s) { try { return Json.Parse(s) as JObj; } catch { return null; } }

        sealed class McLogin { public string AccessToken, ExpiresAtIso, Xuid; }

        static string Iso(DateTime utc) { return utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture); }

        static McLogin ParseMc(HttpResult r, string what)
        {
            JObj j = SafeJson(r.Body);
            if (!r.Ok || j == null || j.Str("access_token") == null) throw new AuthException("Failed to " + what + " (HTTP " + r.Status + ")");
            McLogin m = new McLogin();
            m.AccessToken = j.Str("access_token");
            m.ExpiresAtIso = Iso(DateTime.UtcNow.AddSeconds(j.Int("expires_in", 86400)));
            JObj p = Util.JwtPayload(m.AccessToken);
            m.Xuid = p == null ? null : p.Str("xuid");
            return m;
        }

        /// <summary>wA() + TA() + rk(): Xbox user token, XSTS, login_with_xbox. rpsT = "t=" prefix (device-code app) instead of "d=".</summary>
        static McLogin XboxToMinecraft(string msAccess, bool rpsT)
        {
            Dictionary<string, string> h = LunarHeaders();
            h["Accept"] = "application/json";
            JObj props = new JObj();
            props.Set("AuthMethod", "RPS");
            props.Set("SiteName", "user.auth.xboxlive.com");
            props.Set("RpsTicket", (rpsT ? "t=" : "d=") + msAccess);
            JObj body = new JObj();
            body.Set("Properties", props);
            body.Set("RelyingParty", "http://auth.xboxlive.com");
            body.Set("TokenType", "JWT");
            HttpResult r = Http.Send("POST", "https://user.auth.xboxlive.com/user/authenticate", Json.Compact(body), "application/json", h, 15000);
            JObj j = SafeJson(r.Body);
            if (!r.Ok || j == null) throw new AuthException("Failed to authenticate with Xbox Live (HTTP " + r.Status + ")");
            string userToken = j.Str("Token");

            JObj xp = new JObj();
            xp.Set("SandboxId", "RETAIL");
            JArr ut = new JArr(); ut.Add(userToken);
            xp.Set("UserTokens", ut);
            JObj xb = new JObj();
            xb.Set("RelyingParty", "rp://api.minecraftservices.com/");
            xb.Set("TokenType", "JWT");
            xb.Set("Properties", xp);
            r = Http.Send("POST", "https://xsts.auth.xboxlive.com/xsts/authorize", Json.Compact(xb), "application/json", h, 15000);
            j = SafeJson(r.Body);
            if (!r.Ok || j == null) throw new AuthException("Failed to authorize with XSTS (HTTP " + r.Status + (j != null && j.Str("XErr") != null ? ", XErr " + j.Str("XErr") : "") + ")");
            string uhs = ((JObj)((JArr)j.Obj("DisplayClaims").Get("xui"))[0]).Str("uhs");
            string xsts = j.Str("Token");

            JObj mb = new JObj();
            mb.Set("identityToken", "XBL3.0 x=" + uhs + ";" + xsts);
            r = Http.Send("POST", "https://api.minecraftservices.com/authentication/login_with_xbox", Json.Compact(mb), "application/json", h, 15000);
            return ParseMc(r, "log in to Minecraft with Xbox");
        }

        // ---------------------------------------------------------------- SISU (default flow)
        sealed class Sisu
        {
            readonly ECDsaCng key = new ECDsaCng(256);
            JObj jwk;
            string cvBase;
            int cvN;
            string deviceToken;
            DateTime issueInstant;

            public Sisu()
            {
                key.HashAlgorithm = CngAlgorithm.Sha256;
                byte[] blob = key.Key.Export(CngKeyBlobFormat.EccPublicBlob);   // magic, cbKey, X, Y
                int len = BitConverter.ToInt32(blob, 4);
                byte[] x = new byte[len], y = new byte[len];
                Array.Copy(blob, 8, x, 0, len);
                Array.Copy(blob, 8 + len, y, 0, len);
                jwk = new JObj();
                jwk.Set("kty", "EC");
                jwk.Set("x", Util.B64Url(x));
                jwk.Set("y", Util.B64Url(y));
                jwk.Set("crv", "P-256");
                jwk.Set("alg", "ES256");
                jwk.Set("use", "sig");
                byte[] cv = new byte[16];
                using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(cv);
                cvBase = Convert.ToBase64String(cv).Substring(0, 22);
            }

            string Cv { get { return cvBase + "." + cvN; } }

            /// <summary>IA(): Xbox request signature over (version, time, POST, path, auth, body).</summary>
            string Sign(string url, string payload, DateTime when)
            {
                long secs = (long)(when - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                ulong ft = (ulong)(secs + 11644473600L) * 10000000UL;
                MemoryStream ms = new MemoryStream();
                WriteBE32(ms, 1); ms.WriteByte(0); WriteBE64(ms, ft); ms.WriteByte(0);
                WriteNT(ms, "POST"); WriteNT(ms, new Uri(url).AbsolutePath); WriteNT(ms, ""); WriteNT(ms, payload);
                byte[] sig = key.SignData(ms.ToArray());   // IEEE P1363 r||s, like dsaEncoding ieee-p1363
                MemoryStream o = new MemoryStream();
                WriteBE32(o, 1); WriteBE64(o, ft); o.Write(sig, 0, sig.Length);
                return Convert.ToBase64String(o.ToArray());
            }

            static void WriteBE32(Stream s, int v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
            static void WriteBE64(Stream s, ulong v) { for (int i = 7; i >= 0; i--) s.WriteByte((byte)(v >> (i * 8))); }
            static void WriteNT(Stream s, string v) { byte[] b = Encoding.UTF8.GetBytes(v); s.Write(b, 0, b.Length); s.WriteByte(0); }

            Dictionary<string, string> Headers(string signature)
            {
                Dictionary<string, string> h = new Dictionary<string, string>();
                h["User-Agent"] = Lunar.UserAgent;
                h["Cache-Control"] = "no-store, must-revalidate, no-cache";
                h["x-xbl-contract-version"] = "1";
                h["MS-CV"] = Cv;
                h["Signature"] = signature;
                return h;
            }

            void DeviceToken()
            {
                string id = "{" + Guid.NewGuid().ToString() + "}";
                JObj props = new JObj();
                props.Set("AuthMethod", "ProofOfPossession");
                props.Set("Id", id);
                props.Set("DeviceType", "Win32");
                props.Set("SerialNumber", id);
                props.Set("Version", "10.16.0");
                props.Set("ProofKey", jwk);
                JObj body = new JObj();
                body.Set("Properties", props);
                body.Set("RelyingParty", "http://auth.xboxlive.com");
                body.Set("TokenType", "JWT");
                string payload = Json.Compact(body);
                const string url = "https://device.auth.xboxlive.com/device/authenticate";
                Dictionary<string, string> h = Headers(Sign(url, payload, DateTime.UtcNow));
                h["User-Agent"] = XalUserAgent;
                HttpResult r = Http.Send("POST", url, payload, "application/json", h, 15000);
                JObj j = SafeJson(r.Body);
                if (!r.Ok || j == null) throw new AuthException("Failed to get SISU device token (HTTP " + r.Status + ")");
                deviceToken = j.Str("Token");
                DateTime ii;
                issueInstant = DateTime.TryParse(j.Str("IssueInstant"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out ii) ? ii : DateTime.UtcNow;
            }

            public void DeviceTokenForTest() { DeviceToken(); if (string.IsNullOrEmpty(deviceToken)) throw new AuthException("empty device token"); }

            /// <summary>WA.refresh(): device token, then UA(): sisu/authorize, signed XSTS, launcher/login.</summary>
            public McLogin Refresh(string msAccess)
            {
                DeviceToken();
                cvN++;
                JObj ab = new JObj();
                ab.Set("AccessToken", "t=" + msAccess);
                ab.Set("AppId", XboxAppClientId);
                ab.Set("DeviceToken", deviceToken);
                ab.Set("Sandbox", "RETAIL");
                ab.Set("SiteName", "user.auth.xboxlive.com");
                ab.Set("ProofKey", jwk);
                string payload = Json.Compact(ab);
                const string aurl = "https://sisu.xboxlive.com/authorize";
                HttpResult r = Http.Send("POST", aurl, payload, "", Headers(Sign(aurl, payload, issueInstant)), 15000);
                JObj j = SafeJson(r.Body);
                if (!r.Ok || j == null)
                {
                    string page = j == null ? null : j.Str("WebPage");
                    if (page != null && page.Contains("yotiagecheck.html")) throw new AuthException("Xbox needs age verification for this account (open Lunar's launcher to complete it).");
                    throw new AuthException("Failed to authorize with SISU (HTTP " + r.Status + ")");
                }
                string title = j.Obj("TitleToken").Str("Token");
                string user = j.Obj("UserToken").Str("Token");

                cvN++;
                JObj xp = new JObj();
                xp.Set("SandboxId", "RETAIL");
                JArr ut = new JArr(); ut.Add(user);
                xp.Set("UserTokens", ut);
                xp.Set("DeviceToken", deviceToken);
                xp.Set("TitleToken", title);
                xp.Set("ProofKey", jwk);
                JObj xb = new JObj();
                xb.Set("RelyingParty", "rp://api.minecraftservices.com/");
                xb.Set("TokenType", "JWT");
                xb.Set("Properties", xp);
                payload = Json.Compact(xb);
                const string xurl = "https://xsts.auth.xboxlive.com/xsts/authorize";
                r = Http.Send("POST", xurl, payload, "application/json", Headers(Sign(xurl, payload, issueInstant)), 15000);
                j = SafeJson(r.Body);
                if (!r.Ok || j == null) throw new AuthException("Failed to authenticate with XSTS (HTTP " + r.Status + ")");
                string uhs = ((JObj)((JArr)j.Obj("DisplayClaims").Get("xui"))[0]).Str("uhs");
                string xsts = j.Str("Token");

                JObj lb = new JObj();
                lb.Set("platform", "PC_LAUNCHER");
                lb.Set("xtoken", "XBL3.0 x=" + uhs + ";" + xsts);
                Dictionary<string, string> h = new Dictionary<string, string>();
                h["User-Agent"] = Lunar.UserAgent;
                h["Accept"] = "application/json";
                r = Http.Send("POST", "https://api.minecraftservices.com/launcher/login", Json.Compact(lb), "application/json", h, 15000);
                return ParseMc(r, "log in with launcher");
            }
        }

        /// <summary>
        /// Checks the SISU request signing against Xbox without any user data: a device token request
        /// only needs the freshly generated key. A bad signature is rejected by Xbox with 400/401.
        /// </summary>
        public static bool SisuDeviceSelfTest()
        {
            Sisu s = new Sisu();
            try
            {
                s.DeviceTokenForTest();
                Console.WriteLine("Xbox accepted the signed device-token request (signature format OK).");
                return true;
            }
            catch (Exception e) { Console.WriteLine("Device token request failed: " + e.Message); return false; }
        }

        // ---------------------------------------------------------------- device-code sign-in (BA flow)
        public sealed class DeviceCode
        {
            public string Code, UserCode, VerificationUri, VerificationUriComplete;
            public int Interval, ExpiresIn;
        }

        public static DeviceCode StartDeviceCode()
        {
            Dictionary<string, string> f = new Dictionary<string, string>();
            f["client_id"] = XboxAppClientId;
            f["scope"] = MbiScope;
            f["response_type"] = "device_code";
            HttpResult r = Http.Send("POST", "https://login.live.com/oauth20_connect.srf", Http.FormEncode(f), "application/x-www-form-urlencoded", LunarHeaders(), 15000);
            JObj j = SafeJson(r.Body);
            if (!r.Ok || j == null) throw new AuthException("Failed to request a Microsoft device code (HTTP " + r.Status + ")");
            DeviceCode d = new DeviceCode();
            d.Code = j.Str("device_code");
            d.UserCode = j.Str("user_code");
            d.VerificationUri = j.Str("verification_uri");
            d.VerificationUriComplete = j.Str("verification_uri_complete") ?? (d.VerificationUri + (d.VerificationUri.Contains("?") ? "&" : "?") + "otc=" + Uri.EscapeDataString(d.UserCode));
            d.Interval = j.Int("interval", 5);
            d.ExpiresIn = j.Int("expires_in", 900);
            return d;
        }

        /// <summary>Polls until the user finishes signing in, then logs in to Minecraft and adds the account to Lunar's accounts.json (UMe()).</summary>
        public static Account CompleteDeviceCode(DeviceCode d, Func<bool> cancelled, Action<string> log)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(d.ExpiresIn);
            int interval = d.Interval;
            string msAccess = null, msRefresh = null;
            while (true)
            {
                for (int i = 0; i < interval * 10; i++) { if (cancelled()) throw new AuthException("Sign-in cancelled"); Thread.Sleep(100); }
                if (DateTime.UtcNow >= until) throw new AuthException("The code expired before you finished signing in.");
                Dictionary<string, string> f = new Dictionary<string, string>();
                f["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code";
                f["client_id"] = XboxAppClientId;
                f["device_code"] = d.Code;
                HttpResult r;
                try { r = Http.Send("POST", "https://login.live.com/oauth20_token.srf", Http.FormEncode(f), "application/x-www-form-urlencoded", LunarHeaders(), 15000); }
                catch (Exception) { continue; }
                JObj j = SafeJson(r.Body);
                if (r.Ok && j != null) { msAccess = j.Str("access_token"); msRefresh = j.Str("refresh_token"); break; }
                string err = j == null ? null : j.Str("error");
                if (err == "authorization_pending") continue;
                if (err == "slow_down") { interval += 5; continue; }
                if (err == "expired_token") throw new AuthException("The code expired before you finished signing in.");
                if (err == "authorization_declined" || err == "access_denied") throw new AuthException("Sign-in was declined.");
                throw new AuthException("Unexpected device-code error: " + (err ?? ("HTTP " + r.Status)));
            }
            log("Microsoft sign-in done, logging in to Minecraft...");
            McLogin mc = XboxToMinecraft(msAccess, true);

            Dictionary<string, string> h = new Dictionary<string, string>();
            h["User-Agent"] = Lunar.UserAgent;
            h["Authorization"] = "Bearer " + mc.AccessToken;
            HttpResult ent = Http.Send("GET", "https://api.minecraftservices.com/entitlements/license?requestId=" + Guid.NewGuid(), null, null, h, 15000);
            JObj ej = SafeJson(ent.Body);
            bool owns = false;
            if (ej != null && ej.Arr("items") != null)
                foreach (object o in ej.Arr("items")) { JObj it = o as JObj; if (it != null && (it.Str("name") == "product_minecraft" || it.Str("name") == "game_minecraft")) owns = true; }
            if (!owns) throw new AuthException("This Microsoft account has not purchased Minecraft: Java Edition.");
            HttpResult pr = Http.Send("GET", "https://api.minecraftservices.com/minecraft/profile", null, null, h, 15000);
            JObj pj = SafeJson(pr.Body);
            if (!pr.Ok || pj == null || pj.Str("id") == null) throw new AuthException("This account has no Minecraft profile yet (create a username in the official launcher first).");

            lock (Gate)
            {
                JObj root = ReadRoot() ?? new JObj();
                JObj accs = root.Obj("accounts");
                if (accs == null) { accs = new JObj(); root.Set("accounts", accs); }
                string uuid = Util.Dashless(pj.Str("id"));
                for (int i = accs.Count - 1; i >= 0; i--)
                {
                    JObj a = accs[i].Value as JObj;
                    JObj mp = a == null ? null : a.Obj("minecraftProfile");
                    if (mp != null && Util.Dashless(mp.Str("id")) == uuid) accs.RemoveAt(i);
                }
                string localId = Guid.NewGuid().ToString("N");
                JObj acc = new JObj();
                acc.Set("accessToken", mc.AccessToken);
                acc.Set("accessTokenExpiresAt", mc.ExpiresAtIso);
                acc.Set("localId", localId);
                acc.Set("refreshToken", msRefresh);
                JObj prof = new JObj(); prof.Set("id", uuid); prof.Set("name", pj.Str("name"));
                acc.Set("minecraftProfile", prof);
                acc.Set("remoteId", mc.Xuid);
                acc.Set("type", "Xbox");
                acc.Set("username", pj.Str("name"));
                acc.Set("eligibleForMigration", false);
                acc.Set("hasMultipleProfiles", false);
                acc.Set("legacy", false);
                acc.Set("persistent", true);
                acc.Set("userProperties", new JArr());
                accs.Set(localId, acc);
                root.Set("activeAccountLocalId", localId);
                Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.AccountsFile));
                WriteRoot(root);
                log("Added " + pj.Str("name") + " to the accounts list and made it active.");
                return ByUuid(uuid);
            }
        }

        // ---------------------------------------------------------------- game IPC RefreshAccount
        /// <summary>What the launcher does when the game calls AuthService.RefreshAccount: switch to that account and make sure its session is valid.</summary>
        public static bool HandleGameRefresh(string uuid, Action<string> log)
        {
            try
            {
                Account a = ByUuid(uuid);
                if (a == null) { log("Game asked to refresh unknown account " + Util.MaskId(uuid)); return false; }
                SetActive(a);
                if (!a.ExpiresAtUtc.HasValue || a.ExpiresAtUtc.Value < DateTime.UtcNow) Refresh(a, log);
                return true;
            }
            catch (Exception e)
            {
                log("Account refresh for the game failed: " + e.Message);
                return false;
            }
        }
    }
}
