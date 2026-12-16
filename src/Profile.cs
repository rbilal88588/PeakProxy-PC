using System;
using System.Collections.Generic;

namespace PeakProxyPc
{
    public class Profile
    {
        public string Id = Guid.NewGuid().ToString();
        public string Name = "";
        public string Host = "";
        public int Port = 8080;
        public string Protocol = "HTTP"; // HTTP or SOCKS5
        public bool Tls = true;
        public string Dns = "";
        public string Username = "";
        public string PasswordProtected = ""; // DPAPI base64, empty = no login
        public bool HasLogin { get { return !string.IsNullOrEmpty(PasswordProtected); } }
        public override string ToString()
        {
            return Name + "  (" + Protocol + (Tls ? "+TLS" : "") + " " + Host + ":" + Port + ")";
        }
    }

    public static class ProfileRules
    {
        public static bool Host(string h)
        {
            if (string.IsNullOrEmpty(h) || h.Length > 253) return false;
            foreach (char c in h)
                if (!(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' || c == ':')) return false;
            return !h.StartsWith(".") && !h.EndsWith(".") && !h.Contains("..");
        }
        public static string Validate(Profile p, string user, string pass)
        {
            if (string.IsNullOrWhiteSpace(p.Name)) return "Name likhein.";
            if (!Host(p.Host.Trim())) return "Host ghalat hai.";
            if (p.Port < 1 || p.Port > 65535) return "Port 1-65535 hona chahiye.";
            if (p.Protocol != "HTTP" && p.Protocol != "SOCKS5") return "Protocol HTTP ya SOCKS5 chunein.";
            if (!string.IsNullOrEmpty(p.Dns) && !Host(p.Dns.Trim())) return "Test DNS ghalat hai.";
            if (string.IsNullOrEmpty(user) != string.IsNullOrEmpty(pass))
                return "Username aur password dono likhein ya dono khali chhodein.";
            return null;
        }
    }
}
