using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace CamFinder
{
    /// <summary>
    /// What the app remembers between runs: saved logins (the last one used is filled in at start) and the
    /// DHCP server values. Kept in %LOCALAPPDATA%\TotalCamFinder\settings.json. Passwords are encrypted with
    /// Windows DPAPI for the current Windows user — the file is useless on another PC or another account.
    /// </summary>
    [DataContract]
    public class Settings
    {
        [DataMember(Order = 1)] public List<SavedLogin> Logins = new List<SavedLogin>();
        [DataMember(Order = 2)] public int LastLogin = -1;
        [DataMember(Order = 3)] public string DhcpServer = "";
        [DataMember(Order = 4)] public string DhcpMask = "";
        [DataMember(Order = 5)] public string DhcpFrom = "";
        [DataMember(Order = 6)] public string DhcpTo = "";
        [DataMember(Order = 7)] public string LastProject = "";
        [DataMember(Order = 8)] public string Language = "";   // "" = follow Windows

        static readonly object Gate = new object();
        static Settings _cur;
        internal static string FilePath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TotalCamFinder", "settings.json");

        public static Settings Current
        {
            get { lock (Gate) { if (_cur == null) _cur = Load(); return _cur; } }
        }

        internal static void Reset() { lock (Gate) _cur = null; }   // tests

        static Settings Load()
        {
            try
            {
                // Moving from the old name: carry the logins and DHCP values over once.
                string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string old = System.IO.Path.Combine(la, "CamScout", "settings.json");          // 3.0 test name
                if (!File.Exists(old)) old = System.IO.Path.Combine(la, "CameraFinder", "settings.json");
                if (!File.Exists(FilePath) && File.Exists(old))
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath));
                    File.Copy(old, FilePath);
                }
                if (File.Exists(FilePath))
                    using (var fs = File.OpenRead(FilePath))
                    {
                        var s = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(fs);
                        if (s.Logins == null) s.Logins = new List<SavedLogin>();
                        s.Logins.RemoveAll(l => l == null);
                        foreach (var f in new[] { "DhcpServer", "DhcpMask", "DhcpFrom", "DhcpTo", "LastProject", "Language" })
                        { var fi = typeof(Settings).GetField(f); if (fi.GetValue(s) == null) fi.SetValue(s, ""); }
                        if (s.LastLogin >= s.Logins.Count) s.LastLogin = s.Logins.Count - 1;
                        return s;
                    }
            }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath));
                    string tmp = FilePath + ".tmp";
                    using (var fs = File.Create(tmp))
                    using (var w = JsonReaderWriterFactory.CreateJsonWriter(fs, new UTF8Encoding(false), false, true))
                        new DataContractJsonSerializer(typeof(Settings)).WriteObject(w, this);
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                    else File.Move(tmp, FilePath);
                }
                catch { }
            }
        }

        public SavedLogin Last { get { return LastLogin >= 0 && LastLogin < Logins.Count ? Logins[LastLogin] : null; } }

        /// <summary>Remember this user + password (the same pair isn't saved twice) and make it the one in use.</summary>
        public SavedLogin Remember(string user, string pass)
        {
            int i = Logins.FindIndex(l => l.User == user && l.Password == pass);
            if (i < 0) { Logins.Add(SavedLogin.Make(user, pass)); i = Logins.Count - 1; }
            LastLogin = i;
            Save();
            return Logins[i];
        }

        public void Use(SavedLogin l) { int i = Logins.IndexOf(l); if (i >= 0) { LastLogin = i; Save(); } }

        public void Forget(SavedLogin l)
        {
            var last = Last;
            Logins.Remove(l);
            LastLogin = last == null || last == l ? -1 : Logins.IndexOf(last);
            Save();
        }

        /// <summary>The name shown in the list — just the user name; "admin (2)" when one name has several passwords.</summary>
        public string Label(SavedLogin l)
        {
            int n = 0, mine = 0;
            foreach (var x in Logins) if (x.User == l.User) { n++; if (x == l) mine = n; }
            return n > 1 ? l.User + "  (" + mine + ")" : l.User;
        }

        public void RememberDhcp(string srv, string mask, string from, string to)
        {
            DhcpServer = srv; DhcpMask = mask; DhcpFrom = from; DhcpTo = to;
            Save();
        }
    }

    [DataContract]
    public class SavedLogin
    {
        [DataMember(Order = 1)] public string User = "";
        [DataMember(Order = 2)] public string Secret = "";   // DPAPI-encrypted password, base64

        public static SavedLogin Make(string user, string pass) { return new SavedLogin { User = user, Secret = Protect(pass) }; }

        public string Password { get { return Unprotect(Secret); } }

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CameraFinder.login");   // keep: older saved passwords use it

        static string Protect(string s)
        {
            try { return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s ?? ""), Entropy, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }

        static string Unprotect(string b64)
        {
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(b64 ?? ""), Entropy, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
    }
}
