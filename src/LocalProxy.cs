using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PeakProxyPc
{
    // Local HTTP proxy on 127.0.0.1 that forwards through the upstream profile.
    public class LocalProxy
    {
        public int Port { get; private set; }
        public long UpBytes, DownBytes, Connections, Errors;
        public event Action<string> Log;
        TcpListener listener;
        Thread thread;
        volatile bool running;
        Profile profile; string user, pass;
        public bool Running { get { return running; } }

        public void Start(Profile p, string u, string pw, int port)
        {
            Stop();
            profile = p; user = u; pass = pw; Port = port;
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            running = true;
            thread = new Thread(AcceptLoop) { IsBackground = true, Name = "PeakProxyLocal" };
            thread.Start();
        }

        public void Stop()
        {
            running = false;
            try { if (listener != null) listener.Stop(); } catch { }
            listener = null;
        }

        void AcceptLoop()
        {
            while (running)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { if (running) Thread.Sleep(100); continue; }
                Interlocked.Increment(ref Connections);
                var t = new Thread(() => Handle(client)) { IsBackground = true };
                t.Start();
            }
        }

        void Handle(TcpClient client)
        {
            Stream upstream = null;
            try
            {
                client.NoDelay = true;
                NetworkStream local = client.GetStream();
                local.ReadTimeout = 30000;
                string requestLine = Upstream.ReadLine(local);
                if (string.IsNullOrEmpty(requestLine)) return;
                string[] parts = requestLine.Split(new char[] { ' ' });
                if (parts.Length < 3) { Reply(local, 400, "Bad Request"); return; }
                string method = parts[0].ToUpperInvariant();
                string target = parts[1];
                var headers = new StringBuilder();
                long contentLength = -1;
                string line;
                while ((line = Upstream.ReadLine(local)) != null && line.Length > 0)
                {
                    headers.Append(line).Append("\r\n");
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        long.TryParse(line.Substring(15).Trim(), out contentLength);
                }
                string host; int port; string path = target;
                if (method == "CONNECT")
                {
                    if (!SplitHostPort(target, 443, out host, out port)) { Reply(local, 400, "Bad CONNECT"); return; }
                    upstream = Upstream.Connect(profile, user, pass, host, port, 20000);
                    byte[] ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                    local.Write(ok, 0, ok.Length);
                    Emit("CONNECT " + host + ":" + port);
                }
                else
                {
                    Uri uri;
                    if (!Uri.TryCreate(target, UriKind.Absolute, out uri)) { Reply(local, 400, "Absolute URI chahiye"); return; }
                    host = uri.Host; port = uri.Port;
                    path = uri.PathAndQuery;
                    upstream = Upstream.Connect(profile, user, pass, host, port, 20000);
                    string head = method + " " + path + " HTTP/1.1\r\n" + StripProxyHeaders(headers.ToString()) + "\r\n";
                    byte[] hb = Encoding.ASCII.GetBytes(head);
                    upstream.Write(hb, 0, hb.Length);
                    Interlocked.Add(ref UpBytes, hb.Length);
                    if (contentLength > 0) CopyExact(local, upstream, contentLength, true);
                    Emit(method + " " + host + ":" + port);
                }
                local.ReadTimeout = -1;
                var up = new Thread(() => Pump(local, upstream, true)) { IsBackground = true };
                up.Start();
                Pump(upstream, local, false);
                try { client.Close(); } catch { }
                up.Join(2000);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref Errors);
                Emit("Error: " + ex.Message);
            }
            finally
            {
                try { if (upstream != null) upstream.Dispose(); } catch { }
                try { client.Close(); } catch { }
            }
        }

        void Pump(Stream from, Stream to, bool isUp)
        {
            byte[] buf = new byte[65536];
            try
            {
                int n;
                while ((n = from.Read(buf, 0, buf.Length)) > 0)
                {
                    to.Write(buf, 0, n);
                    to.Flush();
                    if (isUp) Interlocked.Add(ref UpBytes, n);
                    else Interlocked.Add(ref DownBytes, n);
                }
            }
            catch { }
            try { to.Flush(); } catch { }
        }

        void CopyExact(Stream from, Stream to, long count, bool isUp)
        {
            byte[] buf = new byte[65536];
            long left = count;
            while (left > 0)
            {
                int n = from.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) break;
                to.Write(buf, 0, n);
                if (isUp) Interlocked.Add(ref UpBytes, n);
                left -= n;
            }
            to.Flush();
        }

        static string StripProxyHeaders(string headers)
        {
            var sb = new StringBuilder();
            foreach (string line in headers.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
                { sb.Append("Connection: close\r\n"); continue; }
                sb.Append(line).Append("\r\n");
            }
            return sb.ToString();
        }

        static bool SplitHostPort(string target, int defaultPort, out string host, out int port)
        {
            host = null; port = defaultPort;
            if (string.IsNullOrEmpty(target)) return false;
            int colon = target.LastIndexOf(':');
            if (colon > 0 && int.TryParse(target.Substring(colon + 1), out port))
                host = target.Substring(0, colon).Trim('[', ']');
            else host = target.Trim('[', ']');
            return ProfileRules.Host(host) && port >= 1 && port <= 65535;
        }

        static void Reply(Stream s, int code, string text)
        {
            try
            {
                byte[] b = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " " + text + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                s.Write(b, 0, b.Length);
            }
            catch { }
        }

        void Emit(string msg)
        {
            var handler = Log;
            if (handler != null) handler(DateTime.Now.ToString("HH:mm:ss") + "  " + msg);
        }
    }
}
