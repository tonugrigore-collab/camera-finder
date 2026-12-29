using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace CamFinder
{
    /// <summary>
    /// Decides what a device IS from the shared rule list (app/src/main/assets/devicetypes.json, embedded as
    /// the "devicetypes" resource — the Android app reads the same file). First matching rule wins.
    /// </summary>
    public static class DeviceTypes
    {
        [DataContract]
        public class Rule
        {
            [DataMember(Name = "type")] public string Type;
            [DataMember(Name = "src")] public string[] Src;
            [DataMember(Name = "model")] public string[] Model;
            [DataMember(Name = "text")] public string[] Text;
            [DataMember(Name = "vendor")] public string[] Vendor;
            [DataMember(Name = "ports")] public int[] Ports;
            [DataMember(Name = "privmac")] public bool PrivMac;
            [DataMember(Name = "snmp")] public bool Snmp;
            [DataMember(Name = "anyport")] public bool AnyPort;
        }

        [DataContract]
        class File { [DataMember(Name = "rules")] public List<Rule> Rules; }

        static List<Rule> _rules;

        public static List<Rule> Rules
        {
            get
            {
                if (_rules != null) return _rules;
                try
                {
                    using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("devicetypes"))
                        _rules = s == null ? new List<Rule>() : Load(s);
                }
                catch { _rules = new List<Rule>(); }
                return _rules;
            }
        }

        public static List<Rule> Load(Stream s)
        {
            var f = (File)new DataContractJsonSerializer(typeof(File)).ReadObject(s);
            return f == null || f.Rules == null ? new List<Rule>() : f.Rules;
        }

        public static void UseRules(List<Rule> rules) { _rules = rules; }

        /// <summary>A random "private" MAC (phones and laptops hide their real one): second hex digit 2, 6, A or E.</summary>
        public static bool IsPrivateMac(string mac)
        {
            if (string.IsNullOrEmpty(mac) || mac.Length < 2) return false;
            char c = char.ToUpperInvariant(mac[1]);
            return c == '2' || c == '6' || c == 'A' || c == 'E';
        }

        public static string Classify(Device d, ICollection<int> open, bool snmpAnswered)
        {
            string src = d.Source ?? "";
            string model = (d.Model ?? "").ToUpperInvariant();
            string vendor = " " + (d.Vendor ?? "").ToLowerInvariant() + " ";
            string text = " " + string.Join(" ", new[] { d.Name, d.Model, d.Brand, d.Info }).ToLowerInvariant() + " ";
            if (open == null) open = new int[0];
            // model-number rules are for Hikvision / Dahua / Axis numbering only
            string b = (d.Brand ?? "") + " " + (d.Vendor ?? "");
            bool modelOk = src.Contains("SADP") || src.Contains("Dahua") || src.Contains("DVRIP") || src.Contains("ONVIF") ||
                           b.IndexOf("Hikvision", StringComparison.OrdinalIgnoreCase) >= 0 || b.IndexOf("Dahua", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           b.IndexOf("Axis", StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (var r in Rules)
            {
                if (r.Src != null) foreach (var x in r.Src) if (src.Contains(x)) return r.Type;
                if (r.Model != null && modelOk && model.Length > 0) foreach (var x in r.Model) if (model.StartsWith(x, StringComparison.Ordinal)) return r.Type;
                if (r.Text != null) foreach (var x in r.Text) if (text.Contains(x)) return r.Type;
                if (r.Vendor != null && vendor.Trim().Length > 0) foreach (var x in r.Vendor) if (vendor.Contains(x)) return r.Type;
                if (r.Ports != null) foreach (var p in r.Ports) if (open.Contains(p)) return r.Type;
                if (r.PrivMac && IsPrivateMac(d.Mac)) return r.Type;
                if (r.Snmp && snmpAnswered) return r.Type;
                if (r.AnyPort && open.Count > 0) return r.Type;
            }
            return "?";
        }
    }
}
