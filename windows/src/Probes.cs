using System;
using System.Collections.Generic;
using System.Text;

namespace CamFinder
{
    /// <summary>
    /// Discovery for devices that aren't cameras: BACnet (building control), EtherNet/IP (Allen-Bradley and
    /// other PLCs), PROFINET DCP (Siemens, Interroll and other industrial gear) and a real mDNS/Bonjour reader
    /// (printers, TVs, Macs, NAS). Only standard "who is there" requests — nothing is changed on any device.
    /// The same parsers exist in the Android app (Probes.kt).
    /// </summary>
    public static class Probes
    {
        // ---- BACnet/IP Who-Is (UDP 47808, broadcast) ----
        public static byte[] BuildBacnetWhoIs()
        {
            // BVLC: original-broadcast, length 12 | NPDU: v1, no reply expected, dest = global broadcast | APDU: Who-Is
            return new byte[] { 0x81, 0x0B, 0x00, 0x0C, 0x01, 0x20, 0xFF, 0xFF, 0x00, 0xFF, 0x10, 0x08 };
        }

        public static Device ParseBacnetIAm(byte[] d, string fromIp)
        {
            if (d.Length < 12 || d[0] != 0x81) return null;
            int i = 4;
            if (d[1] == 0x04) i = 10;                       // forwarded-NPDU carries the original sender's address
            if (i + 2 > d.Length || d[i] != 0x01) return null;
            byte ctl = d[i + 1]; i += 2;
            if ((ctl & 0x20) != 0) { if (i + 3 > d.Length) return null; int dlen = d[i + 2]; i += 3 + dlen; }
            if ((ctl & 0x08) != 0) { if (i + 3 > d.Length) return null; int slen = d[i + 2]; i += 3 + slen; }
            if ((ctl & 0x20) != 0) i += 1;                  // hop count
            if (i + 2 > d.Length || d[i] != 0x10 || d[i + 1] != 0x00) return null;   // unconfirmed I-Am
            i += 2;
            // object identifier: application tag 12, length 4
            if (i + 5 > d.Length || d[i] != 0xC4) return null;
            uint oid = (uint)(d[i + 1] << 24 | d[i + 2] << 16 | d[i + 3] << 8 | d[i + 4]);
            uint instance = oid & 0x3FFFFF;
            i += 5;
            long vendor = -1;
            for (int n = 0; n < 3 && i < d.Length; n++)     // max-APDU, segmentation, vendor-id
            {
                int len = d[i] & 0x07; int tag = d[i] >> 4;
                if (i + 1 + len > d.Length) break;
                long v = 0; for (int k = 0; k < len; k++) v = (v << 8) | d[i + 1 + k];
                if (n == 2 && tag == 2) vendor = v;
                i += 1 + len;
            }
            var dev = new Device { Ip = fromIp, Source = "BACnet", Type = "Building control" };
            dev.Name = "BACnet device " + instance;
            string vn = BacnetVendor(vendor);
            if (vn != "") dev.Brand = vn;
            return dev;
        }

        // Vendor IDs from the ASHRAE list (only the common ones; unknown ones show as BACnet only).
        public static string BacnetVendor(long id)
        {
            switch (id)
            {
                case 2: return "Trane";
                case 5: return "Johnson Controls";
                case 7: return "Siemens";
                case 8: return "Delta Controls";
                case 10: return "Schneider Electric";
                case 16: return "Carrier";
                case 17: return "Honeywell";
                case 18: return "Alerton";
                case 24: return "Automated Logic";
                case 35: return "Reliable Controls";
                case 36: return "Tridium";
                case 364: return "Distech Controls";
                default: return "";
            }
        }

        // ---- EtherNet/IP List Identity (UDP 44818, broadcast) ----
        public static byte[] BuildEipListIdentity()
        {
            var b = new byte[24];
            b[0] = 0x63;                                     // command ListIdentity, everything else zero
            return b;
        }

        public static Device ParseEip(byte[] d, string fromIp)
        {
            if (d.Length < 24 + 2 + 4 + 2 + 16 + 14 || d[0] != 0x63 || d[1] != 0x00) return null;
            int i = 24;
            int count = d[i] | d[i + 1] << 8; i += 2;
            if (count < 1) return null;
            int type = d[i] | d[i + 1] << 8; i += 4;         // item type 0x0C + item length
            if (type != 0x0C) return null;
            i += 2;                                          // encapsulation version
            string ip = d[i + 4] + "." + d[i + 5] + "." + d[i + 6] + "." + d[i + 7];
            i += 16;                                         // socket address
            int vendor = d[i] | d[i + 1] << 8; i += 2;
            i += 2;                                          // device type
            i += 2;                                          // product code
            int revMaj = d[i], revMin = d[i + 1]; i += 2;
            i += 2;                                          // status
            uint serial = (uint)(d[i] | d[i + 1] << 8 | d[i + 2] << 16 | d[i + 3] << 24); i += 4;
            if (i >= d.Length) return null;
            int nl = d[i]; i++;
            if (i + nl > d.Length) nl = d.Length - i;
            string name = Encoding.ASCII.GetString(d, i, nl).Trim();
            var dev = new Device { Ip = ip == "0.0.0.0" ? fromIp : ip, Source = "EtherNet/IP", Type = "PLC/Industrial" };
            dev.Model = name;
            dev.Serial = serial.ToString("X8");
            if (vendor == 1) dev.Brand = "Allen-Bradley";
            else if (vendor == 47) dev.Brand = "Omron";
            else if (vendor == 90) dev.Brand = "HMS";
            else if (vendor == 108) dev.Brand = "Beckhoff";
            return dev;
        }

        // ---- PROFINET DCP Identify All (raw Ethernet, needs Npcap) ----
        public static byte[] BuildDcpIdentify(byte[] myMac)
        {
            var f = new byte[60];
            byte[] dst = { 0x01, 0x0E, 0xCF, 0x00, 0x00, 0x00 };
            Buffer.BlockCopy(dst, 0, f, 0, 6);
            Buffer.BlockCopy(myMac, 0, f, 6, 6);
            f[12] = 0x88; f[13] = 0x92;                      // PROFINET
            f[14] = 0xFE; f[15] = 0xFE;                      // FrameID: DCP Identify multicast request
            f[16] = 0x05; f[17] = 0x00;                      // Identify, request
            f[18] = 0x54; f[19] = 0x43; f[20] = 0x46; f[21] = 0x01;   // Xid "TCF\x01"
            f[22] = 0x00; f[23] = 0x80;                      // response delay factor
            f[24] = 0x00; f[25] = 0x04;                      // DCP data length
            f[26] = 0xFF; f[27] = 0xFF; f[28] = 0x00; f[29] = 0x00;   // block: All selector
            return f;
        }

        public static Device ParseDcp(byte[] f, int len)
        {
            int e = 12;
            if (len < 30) return null;
            if (f[e] == 0x81 && f[e + 1] == 0x00) e += 4;    // VLAN tag
            if (f[e] != 0x88 || f[e + 1] != 0x92) return null;
            int i = e + 2;
            if (f[i] != 0xFE || f[i + 1] != 0xFF) return null;   // identify response
            if (f[i + 2] != 0x05 || f[i + 3] != 0x01) return null;
            int dlen = f[i + 10] << 8 | f[i + 11];
            i += 12;
            int end = Math.Min(len, i + dlen);
            var d = new Device { Source = "PROFINET", Type = "PLC/Industrial" };
            d.Mac = string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}", f[6], f[7], f[8], f[9], f[10], f[11]);
            while (i + 4 <= end)
            {
                int opt = f[i], sub = f[i + 1], bl = f[i + 2] << 8 | f[i + 3];
                int ds = i + 4 + 2, dl = bl - 2;             // skip BlockInfo
                if (ds + dl > end || dl < 0) break;
                if (opt == 1 && sub == 2 && dl >= 12)
                {
                    d.Ip = f[ds] + "." + f[ds + 1] + "." + f[ds + 2] + "." + f[ds + 3];
                    d.Mask = f[ds + 4] + "." + f[ds + 5] + "." + f[ds + 6] + "." + f[ds + 7];
                    d.Gateway = f[ds + 8] + "." + f[ds + 9] + "." + f[ds + 10] + "." + f[ds + 11];
                }
                else if (opt == 2 && sub == 1) d.Model = Encoding.ASCII.GetString(f, ds, dl).Trim('\0', ' ');
                else if (opt == 2 && sub == 2) d.Name = Encoding.ASCII.GetString(f, ds, dl).Trim('\0', ' ');
                i += 4 + bl + (bl % 2);                      // blocks are padded to even length
            }
            if (d.Gateway == "0.0.0.0") d.Gateway = "";
            if (string.IsNullOrEmpty(d.Ip) || d.Ip == "0.0.0.0") return null;
            return d;
        }

        // ---- mDNS / Bonjour reader ----
        public class Mdns
        {
            public List<string> Services = new List<string>();   // e.g. _ipp._tcp
            public string Instance = "";                         // e.g. "Brother HL-L2350DW series"
            public string Host = "";                             // e.g. "BRW1234.local"
            public string Model = "";                            // TXT ty= / md= / model= / usb_MDL=
            public string Friendly = "";                         // TXT fn= (Chromecast)
            public string Text = "";                             // everything, for the type rules
        }

        public static Mdns ParseMdns(byte[] d)
        {
            var r = new Mdns();
            if (d.Length < 12) return null;
            int qd = d[4] << 8 | d[5], an = d[6] << 8 | d[7], ns = d[8] << 8 | d[9], ar = d[10] << 8 | d[11];
            if ((d[2] & 0x80) == 0) return null;             // a question, not an answer
            int i = 12;
            for (int q = 0; q < qd; q++) { ReadName(d, ref i); i += 4; }
            var sb = new StringBuilder();
            int total = an + ns + ar;
            for (int k = 0; k < total && i + 10 <= d.Length; k++)
            {
                string name = ReadName(d, ref i);
                if (i + 10 > d.Length) break;
                int type = d[i] << 8 | d[i + 1];
                int rdl = d[i + 8] << 8 | d[i + 9];
                int rd = i + 10;
                i = rd + rdl;
                if (i > d.Length) break;
                sb.Append(name).Append(' ');
                if (type == 12)          // PTR: service -> instance
                {
                    int p = rd; string target = ReadName(d, ref p);
                    sb.Append(target).Append(' ');
                    AddService(r, name); AddService(r, target);
                    string inst = InstanceOf(target);
                    if (inst != "" && !inst.StartsWith("_") && (r.Instance == "" || IsPreferred(target))) r.Instance = inst;
                }
                else if (type == 33 && rdl > 6)   // SRV -> host
                {
                    int p = rd + 6; string host = ReadName(d, ref p);
                    if (r.Host == "") r.Host = host;
                    AddService(r, name);
                }
                else if (type == 16)     // TXT
                {
                    int p = rd;
                    while (p < rd + rdl)
                    {
                        int l = d[p]; p++;
                        if (p + l > rd + rdl) break;
                        string kv = Encoding.UTF8.GetString(d, p, l); p += l;
                        sb.Append(kv).Append(' ');
                        int eq = kv.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = kv.Substring(0, eq).ToLowerInvariant(), val = kv.Substring(eq + 1).Trim();
                        if (val == "") continue;
                        if ((key == "ty" || key == "usb_mdl" || key == "md" || key == "model" || key == "product") && r.Model == "")
                            r.Model = val.Trim('(', ')');
                        if (key == "fn" && r.Friendly == "") r.Friendly = val;
                    }
                    AddService(r, name);
                }
                else if (type == 1 && r.Host == "") r.Host = name;
            }
            r.Text = sb.ToString();
            return r;
        }

        static bool IsPreferred(string full)
        {
            string f = full.ToLowerInvariant();
            return f.Contains("._ipp.") || f.Contains("._googlecast.") || f.Contains("._airplay.") || f.Contains("._device-info.");
        }

        static void AddService(Mdns r, string name)
        {
            var parts = name.Split('.');
            for (int k = 0; k + 1 < parts.Length; k++)
                if (parts[k].StartsWith("_") && (parts[k + 1] == "_tcp" || parts[k + 1] == "_udp"))
                {
                    string s = parts[k] + "." + parts[k + 1];
                    if (s != "_services._dns-sd" && !r.Services.Contains(s)) r.Services.Add(s);
                }
        }

        static string InstanceOf(string full)
        {
            int k = full.IndexOf("._", StringComparison.Ordinal);
            return k > 0 ? full.Substring(0, k) : "";
        }

        static string ReadName(byte[] d, ref int i)
        {
            var sb = new StringBuilder();
            int p = i; bool jumped = false; int guard = 0;
            while (p < d.Length && guard++ < 64)
            {
                int l = d[p];
                if (l == 0) { p++; break; }
                if ((l & 0xC0) == 0xC0)
                {
                    if (p + 1 >= d.Length) { p = d.Length; break; }
                    int ptr = (l & 0x3F) << 8 | d[p + 1];
                    if (!jumped) i = p + 2;
                    jumped = true; p = ptr; continue;
                }
                p++;
                if (p + l > d.Length) { p = d.Length; break; }
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.UTF8.GetString(d, p, l));
                p += l;
            }
            if (!jumped) i = p;
            return sb.ToString();
        }

        // ---- NetBIOS node status (UDP 137): the Windows computer name ----
        public static byte[] BuildNetbiosStatus()
        {
            var b = new List<byte> { 0x13, 0x37, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x20, 0x43, 0x4B };
            for (int k = 0; k < 30; k++) b.Add(0x41);          // "*" + 15 zero bytes, half-ASCII encoded
            b.AddRange(new byte[] { 0x00, 0x00, 0x21, 0x00, 0x01 });
            return b.ToArray();
        }

        public static string ParseNetbiosStatus(byte[] d)
        {
            if (d.Length < 57 || d[0] != 0x13 || d[1] != 0x37) return "";
            int i = 12;
            while (i < d.Length && d[i] != 0) { if ((d[i] & 0xC0) == 0xC0) { i++; break; } i += d[i] + 1; }
            i += 1 + 2 + 2 + 4 + 2;                          // end, type, class, ttl, rdlength
            if (i >= d.Length) return "";
            int n = d[i]; i++;
            for (int k = 0; k < n && i + 18 <= d.Length; k++, i += 18)
            {
                byte suffix = d[i + 15]; int flags = d[i + 16] << 8 | d[i + 17];
                if (suffix == 0x00 && (flags & 0x8000) == 0) return Encoding.ASCII.GetString(d, i, 15).Trim();
            }
            return "";
        }
    }
}
