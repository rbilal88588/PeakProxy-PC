using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace PeakProxyPc
{
    public static class Upstream
    {
        // Opens a TCP tunnel through the profile proxy to host:port. Caller owns the stream.
        public static Stream Connect(Profile p, string user, string pass, string host, int port, int timeoutMs)
        {
            var client = new TcpClient();
            try
            {
                var ar = client.BeginConnect(p.Host, p.Port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) throw new TimeoutException("Proxy se connect timeout.");
                client.EndConnect(ar);
                client.NoDelay = true;
                Stream stream = client.GetStream();
                stream.ReadTimeout = timeoutMs;
                stream.WriteTimeout = timeoutMs;
                if (p.Tls)
                {
                    var ssl = new SslStream(stream, false);
                    ssl.AuthenticateAsClient(p.Host);
                    stream = ssl;
                }
                if (p.Protocol == "SOCKS5") Socks5(stream, user, pass, host, port);
                else HttpConnect(stream, user, pass, host, port);
                stream.ReadTimeout = -1;
                stream.WriteTimeout = -1;
                return new OwnedStream(stream, client);
            }
            catch { try { client.Close(); } catch { } throw; }
        }

        static void HttpConnect(Stream s, string user, string pass, string host, int port)
        {
            var sb = new StringBuilder();
            sb.Append("CONNECT ").Append(host).Append(':').Append(port).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(host).Append(':').Append(port).Append("\r\n");
            if (!string.IsNullOrEmpty(user))
            {
                string token = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));
                sb.Append("Proxy-Authorization: Basic ").Append(token).Append("\r\n");
            }
            sb.Append("Proxy-Connection: keep-alive\r\n\r\n");
            byte[] req = Encoding.ASCII.GetBytes(sb.ToString());
            s.Write(req, 0, req.Length);
            string status = ReadLine(s);
            if (status == null || !status.Contains(" 200"))
                throw new IOException("Proxy CONNECT fail: " + (status ?? "no response"));
            string line;
            while ((line = ReadLine(s)) != null && line.Length > 0) { }
        }

        static void Socks5(Stream s, string user, string pass, string host, int port)
        {
            bool auth = !string.IsNullOrEmpty(user);
            s.Write(auth ? new byte[] { 5, 2, 0, 2 } : new byte[] { 5, 1, 0 }, 0, auth ? 4 : 3);
            byte[] hello = ReadExact(s, 2);
            if (hello[0] != 5) throw new IOException("SOCKS5 jawab ghalat hai.");
            if (hello[1] == 2)
            {
                if (!auth) throw new IOException("Proxy login mang raha hai.");
                byte[] u = Encoding.UTF8.GetBytes(user);
                byte[] pw = Encoding.UTF8.GetBytes(pass);
                if (u.Length > 255 || pw.Length > 255) throw new IOException("Login bohat lamba hai.");
                var ms = new MemoryStream();
                ms.WriteByte(1); ms.WriteByte((byte)u.Length); ms.Write(u, 0, u.Length);
                ms.WriteByte((byte)pw.Length); ms.Write(pw, 0, pw.Length);
                byte[] body = ms.ToArray();
                s.Write(body, 0, body.Length);
                byte[] resp = ReadExact(s, 2);
                if (resp[1] != 0) throw new IOException("SOCKS5 login reject ho gaya.");
            }
            else if (hello[1] != 0) throw new IOException("SOCKS5 auth method support nahi.");
            byte[] hb = Encoding.UTF8.GetBytes(host);
            if (hb.Length > 255) throw new IOException("Host bohat lamba hai.");
            var req = new MemoryStream();
            req.Write(new byte[] { 5, 1, 0, 3, (byte)hb.Length }, 0, 5);
            req.Write(hb, 0, hb.Length);
            req.WriteByte((byte)(port >> 8)); req.WriteByte((byte)port);
            byte[] rb = req.ToArray();
            s.Write(rb, 0, rb.Length);
            byte[] head = ReadExact(s, 4);
            if (head[1] != 0) throw new IOException("SOCKS5 connect fail, code " + head[1]);
            int skip;
            if (head[3] == 1) skip = 4;
            else if (head[3] == 4) skip = 16;
            else if (head[3] == 3) skip = ReadExact(s, 1)[0];
            else throw new IOException("SOCKS5 address type ghalat hai.");
            ReadExact(s, skip + 2);
        }

        public static string ReadLine(Stream s)
        {
            var ms = new MemoryStream();
            int b;
            while ((b = s.ReadByte()) >= 0)
            {
                if (b == '\n') break;
                if (b != '\r') ms.WriteByte((byte)b);
                if (ms.Length > 65536) throw new IOException("Header bohat bara hai.");
            }
            if (b < 0 && ms.Length == 0) return null;
            return Encoding.ASCII.GetString(ms.ToArray());
        }

        public static byte[] ReadExact(Stream s, int count)
        {
            byte[] buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = s.Read(buf, off, count - off);
                if (n <= 0) throw new EndOfStreamException();
                off += n;
            }
            return buf;
        }

        class OwnedStream : Stream
        {
            readonly Stream inner; readonly TcpClient client;
            public OwnedStream(Stream i, TcpClient c) { inner = i; client = c; }
            public override bool CanRead { get { return true; } }
            public override bool CanWrite { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { inner.Flush(); }
            public override int Read(byte[] b, int o, int c) { return inner.Read(b, o, c); }
            public override void Write(byte[] b, int o, int c) { inner.Write(b, o, c); }
            public override long Seek(long o, SeekOrigin l) { throw new NotSupportedException(); }
            public override void SetLength(long v) { throw new NotSupportedException(); }
            protected override void Dispose(bool disposing)
            {
                if (disposing) { try { inner.Dispose(); } catch { } try { client.Close(); } catch { } }
                base.Dispose(disposing);
            }
        }
    }
}
