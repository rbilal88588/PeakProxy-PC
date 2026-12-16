using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace PeakProxyPc
{
    public static class Vault
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PeakProxyPc.v1");
        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(data);
        }
        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
    }

    public class AppData
    {
        public List<Profile> Profiles = new List<Profile>();
        public string SelectedId = "";
        public int LocalPort = 18080;
        public bool SetSystemProxy = true;
        public string PrevProxyEnable = null;
        public string PrevProxyServer = null;
        public bool WeSetProxy = false;
    }

    public static class Store
    {
        public static string Dir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PeakProxy");
                Directory.CreateDirectory(d);
                return d;
            }
        }
        static string FilePath { get { return Path.Combine(Dir, "profiles.json"); } }
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static AppData Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var data = Json.Deserialize<AppData>(File.ReadAllText(FilePath));
                    if (data != null) { if (data.Profiles == null) data.Profiles = new List<Profile>(); return data; }
                }
            }
            catch { }
            return new AppData();
        }

        public static void Save(AppData data)
        {
            File.WriteAllText(FilePath, Json.Serialize(data));
        }

        // Android-compatible export. Passwords only when includePasswords is true.
        public static string Export(List<Profile> profiles, bool includePasswords)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var p in profiles)
            {
                var o = new Dictionary<string, object>
                {
                    { "name", p.Name }, { "host", p.Host }, { "port", p.Port },
                    { "protocol", p.Protocol }, { "tls", p.Tls }, { "dns", p.Dns ?? "" }
                };
                if (includePasswords && p.HasLogin)
                {
                    o["username"] = p.Username ?? "";
                    o["password"] = Vault.Unprotect(p.PasswordProtected);
                }
                list.Add(o);
            }
            var root = new Dictionary<string, object>
            {
                { "app", "PeakProxy" }, { "formatVersion", 1 },
                { "includesPasswords", includePasswords }, { "profiles", list }
            };
            return Json.Serialize(root);
        }

        public static int Import(string text, List<Profile> into, out int skipped)
        {
            skipped = 0;
            int imported = 0;
            object parsed = Json.DeserializeObject(text);
            var root = parsed as Dictionary<string, object>;
            object[] arr = null;
            if (root != null && root.ContainsKey("profiles")) arr = root["profiles"] as object[];
            else arr = parsed as object[];
            if (arr == null) throw new InvalidDataException("Ye PeakProxy export file nahi lagti.");
            foreach (object item in arr)
            {
                try
                {
                    var o = item as Dictionary<string, object>;
                    if (o == null) { skipped++; continue; }
                    var p = new Profile
                    {
                        Name = Str(o, "name", "Imported Profile"),
                        Host = Str(o, "host", "").Trim(),
                        Port = Int(o, "port", 0),
                        Protocol = Str(o, "protocol", "HTTP").ToUpperInvariant(),
                        Tls = Bool(o, "tls", true),
                        Dns = Str(o, "dns", "").Trim(),
                        Username = Str(o, "username", "")
                    };
                    string pass = Str(o, "password", "");
                    if (ProfileRules.Validate(p, p.Username, pass) != null) { skipped++; continue; }
                    bool dup = into.Exists(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.Host, p.Host, StringComparison.OrdinalIgnoreCase)
                        && x.Port == p.Port && x.Protocol == p.Protocol);
                    if (dup) { skipped++; continue; }
                    if (!string.IsNullOrEmpty(pass)) p.PasswordProtected = Vault.Protect(pass);
                    into.Add(p);
                    imported++;
                }
                catch { skipped++; }
            }
            return imported;
        }

        static string Str(Dictionary<string, object> o, string k, string d)
        { object v; return o.TryGetValue(k, out v) && v != null ? v.ToString() : d; }
        static int Int(Dictionary<string, object> o, string k, int d)
        { object v; int n; return o.TryGetValue(k, out v) && v != null && int.TryParse(v.ToString(), out n) ? n : d; }
        static bool Bool(Dictionary<string, object> o, string k, bool d)
        { object v; bool b; return o.TryGetValue(k, out v) && v != null && bool.TryParse(v.ToString(), out b) ? b : d; }
    }

    public static class SystemProxy
    {
        const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        [DllImport("wininet.dll", SetLastError = true)]
        static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
        const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
        const int INTERNET_OPTION_REFRESH = 37;

        public static void Enable(AppData data, int localPort)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
            {
                if (!data.WeSetProxy)
                {
                    object en = key.GetValue("ProxyEnable");
                    object sv = key.GetValue("ProxyServer");
                    data.PrevProxyEnable = en == null ? null : en.ToString();
                    data.PrevProxyServer = sv == null ? null : sv.ToString();
                }
                key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
                key.SetValue("ProxyServer", "127.0.0.1:" + localPort, RegistryValueKind.String);
                key.SetValue("ProxyOverride", "<local>", RegistryValueKind.String);
            }
            data.WeSetProxy = true;
            Notify();
        }

        public static void Restore(AppData data)
        {
            if (!data.WeSetProxy) return;
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
            {
                int prev;
                if (data.PrevProxyEnable != null && int.TryParse(data.PrevProxyEnable, out prev))
                    key.SetValue("ProxyEnable", prev, RegistryValueKind.DWord);
                else key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                if (data.PrevProxyServer != null)
                    key.SetValue("ProxyServer", data.PrevProxyServer, RegistryValueKind.String);
                else key.DeleteValue("ProxyServer", false);
            }
            data.WeSetProxy = false;
            Notify();
        }

        static void Notify()
        {
            try
            {
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
            }
            catch { }
        }
    }
}
