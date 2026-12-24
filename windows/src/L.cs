using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization.Json;

namespace CamFinder
{
    /// App languages. English text is the key; the embedded i18n.<lang> files (the same JSON files the Android
    /// app uses) map it to the translation. Missing entries fall back to English. Placeholders are {0}, {1}…
    /// Leading/trailing spaces and line breaks are kept as written.
    public static class L
    {
        public static readonly string[][] Langs = {
            new[] { "", "Automatic" }, new[] { "en", "English" }, new[] { "ro", "Română" }, new[] { "ru", "Русский" },
            new[] { "fr", "Français" }, new[] { "es", "Español" } };
        static readonly HashSet<string> Supported = new HashSet<string> { "ro", "ru", "fr", "es" };
        static Dictionary<string, string> _map = new Dictionary<string, string>();
        static string _forced;
        public static string Lang = "en";

        public static void Force(string code) { _forced = code; }

        public static string Chosen { get { try { return Settings.Current.Language ?? ""; } catch { return ""; } } }

        public static void Init()
        {
            string pick = _forced ?? Chosen;
            if (string.IsNullOrEmpty(pick)) pick = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            Lang = Supported.Contains(pick) ? pick : "en";
            _map = new Dictionary<string, string>();
            if (Lang == "en") return;
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("i18n." + Lang))
                {
                    if (s == null) return;
                    var ser = new DataContractJsonSerializer(typeof(Dictionary<string, string>),
                        new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
                    _map = (Dictionary<string, string>)ser.ReadObject(s) ?? new Dictionary<string, string>();
                }
            }
            catch { _map = new Dictionary<string, string>(); }
        }

        public static string T(string s, params object[] args)
        {
            if (s == null) return "";
            int a = 0, b = s.Length;
            while (a < b && char.IsWhiteSpace(s[a])) a++;
            while (b > a && char.IsWhiteSpace(s[b - 1])) b--;
            string core = s.Substring(a, b - a), tr;
            string outS = s.Substring(0, a) + (_map.TryGetValue(core, out tr) ? tr : core) + s.Substring(b);
            if (args != null) for (int i = 0; i < args.Length; i++) outS = outS.Replace("{" + i + "}", args[i] == null ? "" : args[i].ToString());
            return outS;
        }
    }
}
