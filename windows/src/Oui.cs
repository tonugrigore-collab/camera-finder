using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace CamFinder
{
    /// <summary>
    /// IEEE OUI (MAC prefix) -> manufacturer name lookup. This is what lets the app name *every* brand in the
    /// world, even a camera that answers no discovery protocol: we see its MAC via ARP and name the maker.
    /// Data source: nmap-mac-prefixes (IEEE registry). Loaded from oui.txt next to the exe if present,
    /// otherwise from the gzip embedded in the exe.
    /// </summary>
    public static class Oui
    {
        private static readonly Dictionary<string, string> Map = new Dictionary<string, string>();
        public static bool Loaded { get; private set; }

        public static void EnsureLoaded()
        {
            if (Loaded) return;
            try
            {
                string beside = Path.Combine(AppDir(), "oui.txt");
                if (File.Exists(beside))
                {
                    using (var sr = new StreamReader(beside)) Parse(sr);
                }
                else
                {
                    var asm = Assembly.GetExecutingAssembly();
                    using (Stream s = asm.GetManifestResourceStream("oui"))
                    {
                        if (s != null)
                        using (var gz = new GZipStream(s, CompressionMode.Decompress))
                        using (var sr = new StreamReader(gz)) Parse(sr);
                    }
                }
            }
            catch { /* lookups will just return empty */ }
            Loaded = true;
        }

        private static void Parse(StreamReader sr)
        {
            string line;
            while ((line = sr.ReadLine()) != null)
            {
                if (line.Length < 8 || line[0] == '#') continue;
                int sp = line.IndexOf(' ');
                if (sp < 6) continue;
                string prefix = line.Substring(0, sp).Trim().ToUpperInvariant();
                string vendor = line.Substring(sp + 1).Trim();
                if (prefix.Length == 6 && vendor.Length > 0 && !Map.ContainsKey(prefix))
                    Map[prefix] = vendor;
            }
        }

        /// <summary>mac may be "AA:BB:CC:..", "AABBCC..", "aa-bb-cc-..". Returns "" if unknown.</summary>
        public static string Vendor(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return "";
            EnsureLoaded();
            var sb = new StringBuilder(6);
            foreach (char c in mac)
            {
                if (Uri.IsHexDigit(c)) sb.Append(char.ToUpperInvariant(c));
                if (sb.Length == 6) break;
            }
            if (sb.Length < 6) return "";
            string v;
            return Map.TryGetValue(sb.ToString(), out v) ? v : "";
        }

        /// <summary>Collapse the long IEEE name into a short, friendly brand word for the grid.</summary>
        public static string ShortBrand(string vendor)
        {
            if (string.IsNullOrEmpty(vendor)) return "";
            string v = vendor.ToLowerInvariant();
            if (v.Contains("hikvision")) return "Hikvision";
            if (v.Contains("dahua")) return "Dahua";
            if (v.Contains("axis")) return "Axis";
            if (v.Contains("hanwha") || v.Contains("samsung tech") || v.Contains("techwin")) return "Hanwha";
            if (v.Contains("uniview") || v.Contains("univision") || v.Contains("zhejiang uniview")) return "Uniview";
            if (v.Contains("honeywell")) return "Honeywell";
            if (v.Contains("avigilon")) return "Avigilon";
            if (v.Contains("vivotek")) return "Vivotek";
            if (v.Contains("milesight")) return "Milesight";
            if (v.Contains("ubiquiti")) return "Ubiquiti";
            if (v.Contains("bosch")) return "Bosch";
            if (v.Contains("pelco")) return "Pelco";
            if (v.Contains("reolink")) return "Reolink";
            if (v.Contains("amcrest")) return "Amcrest";
            if (v.Contains("xiongmai") || v.Contains("xm ")) return "Xiongmai";
            if (v.Contains("tp-link") || v.Contains("tplink")) return "TP-Link";
            if (v.Contains("lorex")) return "Lorex";
            // fall back to first token, trimmed of punctuation
            string[] parts = vendor.Split(new[] { ' ', ',', '.' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts[0] : vendor;
        }

        private static string AppDir()
        {
            try { return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "."; }
            catch { return "."; }
        }
    }
}
