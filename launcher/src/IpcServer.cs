// Minimal replacement for the launcher's "gameipc" module.
// The game connects to ws://127.0.0.1:<--ipcPort> with an "lc-handshake" header
// (base64 protobuf Handshake{launchId=1, processId=2, installationId=3}). Messages are
// protobuf LauncherboundIPCMessage / GameboundIPCMessage. The official launcher ignores
// services it does not know; we do the same and only implement AuthService.RefreshAccount.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SolarLauncher
{
    public sealed class IpcServer : IDisposable
    {
        public const int BasePort = 28190;
        public int Port { get; private set; }
        readonly string installationId;
        readonly HashSet<string> launchIds = new HashSet<string>();
        readonly HashSet<string> ignoredLogged = new HashSet<string>();
        readonly Action<string> log;
        TcpListener listener;
        volatile bool stopping;
        int connections;
        public int ActiveConnections { get { return connections; } }

        public IpcServer(string installationId, Action<string> log)
        {
            this.installationId = installationId;
            this.log = log;
        }

        public void AllowLaunch(string launchId) { lock (launchIds) launchIds.Add(launchId); }

        /// <summary>Like the launcher: try 28190, then the next ports (the official launcher may hold 28190).</summary>
        public void Start()
        {
            for (int i = 0; i < 30; i++)
            {
                try
                {
                    TcpListener l = new TcpListener(IPAddress.Loopback, BasePort + i);
                    l.ExclusiveAddressUse = true;
                    l.Start();
                    listener = l;
                    Port = BasePort + i;
                    break;
                }
                catch (SocketException) { }
            }
            if (listener == null) throw new IOException("No free IPC port between " + BasePort + " and " + (BasePort + 29));
            Thread t = new Thread(AcceptLoop);
            t.IsBackground = true;
            t.Name = "ipc-accept";
            t.Start();
            log("[IPC] Listening on 127.0.0.1:" + Port);
        }

        void AcceptLoop()
        {
            while (!stopping)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch { if (stopping) return; continue; }
                Thread t = new Thread(() => Serve(c));
                t.IsBackground = true;
                t.Name = "ipc-conn";
                t.Start();
            }
        }

        public void Dispose()
        {
            stopping = true;
            try { if (listener != null) listener.Stop(); } catch { }
        }

        // ------------------------------------------------------------ connection
        void Serve(TcpClient c)
        {
            Interlocked.Increment(ref connections);
            string launchId = null;
            bool accepted = false;
            try
            {
                c.NoDelay = true;
                NetworkStream ns = c.GetStream();
                Dictionary<string, string> headers = ReadHttpHeaders(ns);
                if (headers == null) return;
                string key;
                if (!headers.TryGetValue("sec-websocket-key", out key))
                {
                    WriteAscii(ns, "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    return;
                }
                string accept;
                using (SHA1 sha = SHA1.Create())
                    accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                WriteAscii(ns, "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");

                // Same checks as the launcher's attemptToIdentify(), including the close code 4401.
                string hs;
                if (!headers.TryGetValue("lc-handshake", out hs)) { log("[IPC] Rejected: no handshake"); SendClose(ns, 4401, "Authentication required: no handshake provided."); return; }
                Dictionary<int, object> h;
                try { h = Proto.Decode(Convert.FromBase64String(hs)); }
                catch { SendClose(ns, 4401, "Authentication required: failed to process handshake."); return; }
                launchId = Proto.Str(h, 1);
                string inst = Proto.Str(h, 3);
                if (string.IsNullOrEmpty(launchId)) { SendClose(ns, 4401, "Authentication required: no launch ID provided."); return; }
                if (inst != installationId) { log("[IPC] Rejected: installation id does not match"); SendClose(ns, 4401, "Authentication required: Installation ID does not match."); return; }
                accepted = true;
                bool known; lock (launchIds) known = launchIds.Contains(launchId);
                log("[IPC] Game connected (launch " + launchId.Substring(0, Math.Min(8, launchId.Length)) + (known ? "" : ", not started by this launcher") + ")");

                while (!stopping)
                {
                    int opcode; byte[] payload;
                    if (!ReadFrame(ns, out opcode, out payload)) break;
                    if (opcode == 0x8) { SendFrame(ns, 0x8, payload.Length >= 2 ? new[] { payload[0], payload[1] } : new byte[0]); break; }
                    if (opcode == 0x9) { SendFrame(ns, 0xA, payload); continue; }
                    if (opcode == 0x2) HandleMessage(ns, payload);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (Exception e) { log("[IPC] Connection error: " + e.Message); }
            finally
            {
                Interlocked.Decrement(ref connections);
                try { c.Close(); } catch { }
                if (accepted) log("[IPC] Game disconnected");
            }
        }

        void HandleMessage(NetworkStream ns, byte[] payload)
        {
            Dictionary<int, object> m = Proto.Decode(payload);
            byte[] requestId = Proto.Bytes(m, 1);
            string service = Proto.Str(m, 2);
            string method = Proto.Str(m, 3);
            byte[] input = Proto.Bytes(m, 4) ?? new byte[0];

            if (service == "lunarclient.gameipc.auth.v1.AuthService" && method == "RefreshAccount")
            {
                string uuid = null;
                Dictionary<int, object> req = Proto.Decode(input);
                byte[] u = Proto.Bytes(req, 1);
                if (u != null)
                {
                    Dictionary<int, object> uf = Proto.Decode(u);
                    ulong hi = uf.ContainsKey(1) ? (ulong)uf[1] : 0, lo = uf.ContainsKey(2) ? (ulong)uf[2] : 0;
                    uuid = hi.ToString("x16") + lo.ToString("x16");
                }
                log("[IPC] Game requested RefreshAccount");
                bool ok = uuid != null && Auth.HandleGameRefresh(uuid, log);
                MemoryStream resp = new MemoryStream();
                if (ok) { Proto.WriteTag(resp, 1, 0); Proto.WriteVarint(resp, 1); }
                // error stays ACCOUNT_ERROR_UNSPECIFIED (0) on failure, like the launcher
                Reply(ns, requestId, resp.ToArray());
                return;
            }
            // Unknown service/method: the official launcher logs and ignores it, so do we.
            // Lunar polls some services every couple of seconds, so log each one only once.
            string key = service + "/" + method;
            bool first;
            lock (ignoredLogged) first = ignoredLogged.Add(key);
            if (first) log("[IPC] Ignored " + key);
        }

        void Reply(NetworkStream ns, byte[] requestId, byte[] output)
        {
            MemoryStream rpc = new MemoryStream();
            if (requestId != null && requestId.Length > 0) Proto.WriteBytes(rpc, 1, requestId);
            if (output.Length > 0) Proto.WriteBytes(rpc, 2, output);
            MemoryStream msg = new MemoryStream();
            Proto.WriteBytes(msg, 1, rpc.ToArray());   // GameboundIPCMessage.rpcResponse = 1
            lock (ns) SendFrame(ns, 0x2, msg.ToArray());
        }

        // ------------------------------------------------------------ websocket plumbing
        static Dictionary<string, string> ReadHttpHeaders(NetworkStream ns)
        {
            MemoryStream buf = new MemoryStream();
            int matched = 0;
            byte[] end = { 13, 10, 13, 10 };
            while (buf.Length < 65536)
            {
                int b = ns.ReadByte();
                if (b < 0) return null;
                buf.WriteByte((byte)b);
                matched = b == end[matched] ? matched + 1 : (b == 13 ? 1 : 0);
                if (matched == 4) break;
            }
            string[] lines = Encoding.ASCII.GetString(buf.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            Dictionary<string, string> h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                if (c > 0) h[lines[i].Substring(0, c).Trim().ToLowerInvariant()] = lines[i].Substring(c + 1).Trim();
            }
            return h;
        }

        static void WriteAscii(Stream s, string text) { byte[] b = Encoding.ASCII.GetBytes(text); s.Write(b, 0, b.Length); s.Flush(); }

        static void ReadExactly(Stream s, byte[] b, int n)
        {
            int off = 0;
            while (off < n) { int r = s.Read(b, off, n - off); if (r <= 0) throw new IOException("closed"); off += r; }
        }

        static bool ReadFrame(Stream s, out int opcode, out byte[] payload)
        {
            opcode = 0; payload = null;
            MemoryStream msg = new MemoryStream();
            int firstOpcode = -1;
            while (true)
            {
                byte[] h = new byte[2];
                try { ReadExactly(s, h, 2); } catch (IOException) { return false; }
                bool fin = (h[0] & 0x80) != 0;
                int op = h[0] & 0x0F;
                bool masked = (h[1] & 0x80) != 0;
                long len = h[1] & 0x7F;
                if (len == 126) { byte[] e = new byte[2]; ReadExactly(s, e, 2); len = (e[0] << 8) | e[1]; }
                else if (len == 127) { byte[] e = new byte[8]; ReadExactly(s, e, 8); len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | e[i]; }
                if (len > 64 * 1024 * 1024) return false;
                byte[] mask = new byte[4];
                if (masked) ReadExactly(s, mask, 4);
                byte[] data = new byte[len];
                ReadExactly(s, data, (int)len);
                if (masked) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i & 3];
                if (op >= 0x8) { opcode = op; payload = data; return true; }   // control frames are never fragmented
                if (firstOpcode < 0) firstOpcode = op;
                msg.Write(data, 0, data.Length);
                if (fin) { opcode = firstOpcode; payload = msg.ToArray(); return true; }
            }
        }

        static void SendFrame(Stream s, int opcode, byte[] data)
        {
            MemoryStream f = new MemoryStream();
            f.WriteByte((byte)(0x80 | opcode));
            if (data.Length < 126) f.WriteByte((byte)data.Length);
            else if (data.Length <= 0xFFFF) { f.WriteByte(126); f.WriteByte((byte)(data.Length >> 8)); f.WriteByte((byte)data.Length); }
            else { f.WriteByte(127); for (int i = 7; i >= 0; i--) f.WriteByte((byte)((long)data.Length >> (i * 8))); }
            f.Write(data, 0, data.Length);
            byte[] b = f.ToArray();
            s.Write(b, 0, b.Length);
            s.Flush();
        }

        static void SendClose(Stream s, int code, string reason)
        {
            byte[] r = Encoding.UTF8.GetBytes(reason);
            byte[] p = new byte[2 + r.Length];
            p[0] = (byte)(code >> 8); p[1] = (byte)code;
            Array.Copy(r, 0, p, 2, r.Length);
            SendFrame(s, 0x8, p);
        }
    }

    /// <summary>Just enough protobuf to read/write the IPC messages.</summary>
    public static class Proto
    {
        public static Dictionary<int, object> Decode(byte[] b)
        {
            Dictionary<int, object> r = new Dictionary<int, object>();
            int p = 0;
            while (p < b.Length)
            {
                ulong tag = ReadVarint(b, ref p);
                int field = (int)(tag >> 3), wire = (int)(tag & 7);
                switch (wire)
                {
                    case 0: r[field] = ReadVarint(b, ref p); break;
                    case 1: r[field] = BitConverter.ToUInt64(b, p); p += 8; break;
                    case 2:
                        int len = (int)ReadVarint(b, ref p);
                        byte[] d = new byte[len];
                        Array.Copy(b, p, d, 0, len);
                        p += len;
                        r[field] = d;
                        break;
                    case 5: r[field] = (ulong)BitConverter.ToUInt32(b, p); p += 4; break;
                    default: throw new FormatException("Unsupported wire type " + wire);
                }
            }
            return r;
        }

        static ulong ReadVarint(byte[] b, ref int p)
        {
            ulong v = 0; int shift = 0;
            while (true)
            {
                byte x = b[p++];
                v |= (ulong)(x & 0x7F) << shift;
                if ((x & 0x80) == 0) return v;
                shift += 7;
            }
        }

        public static byte[] Bytes(Dictionary<int, object> m, int f) { object o; return m.TryGetValue(f, out o) ? o as byte[] : null; }
        public static string Str(Dictionary<int, object> m, int f) { byte[] b = Bytes(m, f); return b == null ? null : Encoding.UTF8.GetString(b); }

        public static void WriteVarint(Stream s, ulong v)
        {
            while (v >= 0x80) { s.WriteByte((byte)(v | 0x80)); v >>= 7; }
            s.WriteByte((byte)v);
        }

        public static void WriteTag(Stream s, int field, int wire) { WriteVarint(s, (ulong)((field << 3) | wire)); }

        public static void WriteBytes(Stream s, int field, byte[] data)
        {
            WriteTag(s, field, 2);
            WriteVarint(s, (ulong)data.Length);
            s.Write(data, 0, data.Length);
        }

        public static void WriteString(Stream s, int field, string v) { WriteBytes(s, field, Encoding.UTF8.GetBytes(v)); }

        public static void WriteFixed64(Stream s, int field, ulong v)
        {
            WriteTag(s, field, 1);
            s.Write(BitConverter.GetBytes(v), 0, 8);
        }
    }
}
