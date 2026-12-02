using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace CamFinder
{
    /// <summary>
    /// A project = one site, scanned in parts. Use it when not every camera can be online at once (a PoE switch
    /// that can't power them all, cameras moved between ports…): scan what's up, add it as a part, swap, scan again,
    /// add another part — then export one report with everything.
    ///
    /// Each part keeps its own copy of the devices, including model / serial / heads and the snapshots taken when
    /// the part was added, so the final report works even with those cameras unplugged.
    ///
    /// Merging: the same device (same MAC) seen in several parts becomes one record — the newest values win, and
    /// an IP change between parts is noted. Devices without a MAC are matched by IP. Two different devices
    /// (different MACs) with the same IP are flagged as an IP conflict.
    /// Saved as JSON (*.cfproject).
    /// </summary>
    [DataContract]
    public class Project
    {
        public const string Extension = ".cfproject";

        [DataMember(Order = 1)] public int Format = 1;
        [DataMember(Order = 2)] public string Name = "";
        [DataMember(Order = 3)] public List<ProjectPart> Parts = new List<ProjectPart>();

        public string Path;   // where it's saved (not stored in the file)

        public static Project Create(string path)
        {
            var p = new Project { Path = path, Name = System.IO.Path.GetFileNameWithoutExtension(path) };
            p.Save();
            return p;
        }

        public static Project Load(string path)
        {
            using (var fs = File.OpenRead(path))
            {
                var p = (Project)new DataContractJsonSerializer(typeof(Project)).ReadObject(fs);
                if (p.Parts == null) p.Parts = new List<ProjectPart>();
                foreach (var part in p.Parts) if (part.Devices == null) part.Devices = new List<ProjectDevice>();
                if (string.IsNullOrEmpty(p.Name)) p.Name = System.IO.Path.GetFileNameWithoutExtension(path);
                p.Path = path;
                return p;
            }
        }

        /// <summary>Write the project (to a temp file first, so a crash can't leave a half-written project).</summary>
        public void Save()
        {
            string tmp = Path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var w = JsonReaderWriterFactory.CreateJsonWriter(fs, new UTF8Encoding(false), false, true))
                new DataContractJsonSerializer(typeof(Project)).WriteObject(w, this);
            if (File.Exists(Path)) File.Replace(tmp, Path, null);
            else File.Move(tmp, Path);
        }

        public string NextPartLabel() { return "Part " + (Parts.Count + 1); }

        /// <summary>All parts merged into one list: duplicates removed, IP changes noted, IP conflicts flagged.</summary>
        public List<MergedDevice> Merge()
        {
            var list = new List<MergedDevice>();
            var byMac = new Dictionary<string, MergedDevice>();
            foreach (var part in Parts)
                foreach (var pd in part.Devices ?? new List<ProjectDevice>())
                {
                    string mac = NormMac(pd.Mac), ip = pd.Ip ?? "";
                    MergedDevice m = null;
                    if (mac.Length > 0)
                    {
                        if (!byMac.TryGetValue(mac, out m))
                        {
                            // seen before without a MAC at this IP? then it's the same device — give it the MAC now
                            m = list.FirstOrDefault(x => NormMac(x.Dev.Mac).Length == 0 && x.Dev.Ip == ip);
                            if (m != null) byMac[mac] = m;
                        }
                    }
                    else
                        m = list.FirstOrDefault(x => x.Dev.Ip == ip && ip.Length > 0);

                    if (m == null)
                    {
                        m = new MergedDevice();
                        list.Add(m);
                        if (mac.Length > 0) byMac[mac] = m;
                    }
                    else if (ip.Length > 0 && m.Dev.Ip.Length > 0 && ip != m.Dev.Ip)
                    {
                        m.Notes.Add("IP changed: " + m.Dev.Ip + " (" + m.LastPart + ") → " + ip + " (" + part.Label + ")");
                        m.IpChanged = true;
                    }
                    m.Apply(pd, part.Label);
                }

            // Two different devices answering on the same IP — a real conflict on site.
            foreach (var g in list.Where(x => x.Dev.Ip.Length > 0).GroupBy(x => x.Dev.Ip).Where(g => g.Count() > 1))
                foreach (var m in g)
                {
                    m.Conflict = true;
                    var others = g.Where(o => o != m).Select(o => o.Dev.Mac.Length > 0 ? "MAC " + o.Dev.Mac : "another device");
                    m.Notes.Insert(0, "SAME IP as " + string.Join(", ", others.ToArray()) + " — IP conflict");
                }
            foreach (var m in list)
                if (m.PasswordRejected) m.Notes.Add("Password was rejected — no model / serial / pictures");
            return list;
        }

        public static string NormMac(string mac)
        {
            var sb = new StringBuilder();
            foreach (char c in mac ?? "") if (Uri.IsHexDigit(c)) sb.Append(char.ToUpperInvariant(c));
            return sb.Length == 12 ? sb.ToString() : "";
        }
    }

    [DataContract]
    public class ProjectPart
    {
        [DataMember(Order = 1)] public string Label = "";
        [DataMember(Order = 2)] public string Added = "";
        [DataMember(Order = 3)] public List<ProjectDevice> Devices = new List<ProjectDevice>();

        public override string ToString()
        {
            int n = Devices == null ? 0 : Devices.Count;
            return Label + "   —   " + n + " device" + (n == 1 ? "" : "s") + "   ·   " + Added;
        }
    }

    /// <summary>A device as saved in a project part (a copy — independent of the live list).</summary>
    [DataContract]
    public class ProjectDevice
    {
        [DataMember(Order = 1)] public string Ip = "";
        [DataMember(Order = 2)] public string Mac = "";
        [DataMember(Order = 3)] public string Vendor = "";
        [DataMember(Order = 4)] public string Brand = "";
        [DataMember(Order = 5)] public string Type = "";
        [DataMember(Order = 6)] public string Model = "";
        [DataMember(Order = 7)] public string Name = "";
        [DataMember(Order = 8)] public string Serial = "";
        [DataMember(Order = 9)] public int Heads;
        [DataMember(Order = 10)] public string Mask = "";
        [DataMember(Order = 11)] public string Gateway = "";
        [DataMember(Order = 12)] public int HttpPort = 80;
        [DataMember(Order = 13)] public string Source = "";
        [DataMember(Order = 14)] public bool Activated = true;
        [DataMember(Order = 15)] public bool PasswordRejected;
        [DataMember(Order = 16)] public List<string> Snapshots;   // base64 JPEG per head (null = no picture for that head)

        public static ProjectDevice From(Device d, List<string> snapshots)
        {
            return new ProjectDevice
            {
                Ip = d.Ip ?? "", Mac = d.Mac ?? "", Vendor = d.Vendor ?? "", Brand = d.Brand ?? "", Type = d.Type ?? "",
                Model = d.Model ?? "", Name = d.Name ?? "", Serial = d.Serial ?? "", Heads = d.Heads,
                Mask = d.Mask ?? "", Gateway = d.Gateway ?? "", HttpPort = d.HttpPort, Source = d.Source ?? "",
                Activated = d.Activated,
                PasswordRejected = !string.IsNullOrEmpty(d.AuthFailedCreds) && d.AuthFailedCreds == d.DetailsCreds,
                Snapshots = snapshots != null && snapshots.Exists(s => s != null) ? new List<string>(snapshots) : null
            };
        }
    }

    /// <summary>One device in the merged project view / report.</summary>
    public class MergedDevice
    {
        public Device Dev = new Device();
        public List<string> Snapshots;
        public List<string> Parts = new List<string>();
        public List<string> Notes = new List<string>();
        public bool Conflict, IpChanged, PasswordRejected;
        public string LastPart = "";

        // Newer non-empty values win; the IP is always the newest seen.
        internal void Apply(ProjectDevice p, string part)
        {
            Func<string, string, string> pick = (cur, nw) => string.IsNullOrEmpty(nw) ? (cur ?? "") : nw;
            Dev.Ip = pick(Dev.Ip, p.Ip);
            Dev.Mac = pick(Dev.Mac, PrettyMac(p.Mac));
            Dev.Vendor = pick(Dev.Vendor, p.Vendor);
            Dev.Brand = pick(Dev.Brand, p.Brand);
            Dev.Type = pick(Dev.Type, p.Type);
            Dev.Model = pick(Dev.Model, p.Model);
            Dev.Name = pick(Dev.Name, p.Name);
            Dev.Serial = pick(Dev.Serial, p.Serial);
            Dev.Mask = pick(Dev.Mask, p.Mask);
            Dev.Gateway = pick(Dev.Gateway, p.Gateway);
            Dev.Source = pick(Dev.Source, p.Source);
            if (p.Heads > 0) Dev.Heads = p.Heads;
            if (p.HttpPort > 0) Dev.HttpPort = p.HttpPort;
            Dev.Activated = p.Activated;
            PasswordRejected = p.PasswordRejected;
            if (p.Snapshots != null && p.Snapshots.Exists(s => s != null)) Snapshots = p.Snapshots;
            if (!Parts.Contains(part)) Parts.Add(part);
            LastPart = part;
        }

        static string PrettyMac(string mac)
        {
            string h = Project.NormMac(mac);
            if (h.Length != 12) return mac;
            var sb = new StringBuilder();
            for (int i = 0; i < 12; i += 2) { if (i > 0) sb.Append(':'); sb.Append(h, i, 2); }
            return sb.ToString();
        }

        public string NoteText { get { return string.Join("; ", Notes.ToArray()); } }
    }
}
