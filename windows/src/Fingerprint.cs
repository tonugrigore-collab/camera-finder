using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace CamFinder
{
    /// <summary>
    /// Works out what a device IS (camera / printer / switch / PC / NAS) by which TCP ports answer plus an
    /// SNMP sysDescr read. Turns the camera finder into a general network inventory.
    /// </summary>
    public static class Fingerprint
    {
        static readonly int[] TcpPorts = { 80, 443, 554, 8000, 37777, 34567, 8899, 9100, 631, 515, 22, 445, 139, 3389, 23, 8080, 21, 5000, 88, 81, 8081, 85, 7001, 9000, 8888 };
        // Web ports for "Open in Browser", most-preferred first (80 wins when it's open).
        static readonly int[] WebPref = { 80, 8080, 88, 81, 8000, 8081, 85, 7001, 9000, 8888, 443 };

        public class Result { public HashSet<int> Open = new HashSet<int>(); public string Snmp = ""; }

        public static Result Probe(string ip)
        {
            var res = new Result();
            var bag = new ConcurrentBag<int>();
            var threads = new List<Thread>();
            foreach (int port in TcpPorts)
            {
                int p = port;
                var t = new Thread(() => { if (TcpOpen(ip, p, 250)) bag.Add(p); }) { IsBackground = true };
                threads.Add(t); t.Start();
            }
            foreach (var t in threads) t.Join(700);
            foreach (var p in bag) res.Open.Add(p);
            res.Snmp = Snmp.SysDescr(ip, 300);
            return res;
        }

        static bool TcpOpen(string ip, int port, int timeout)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(ip, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeout)) return false;
                    c.EndConnect(ar); return true;     // throws if refused
                }
            }
            catch { return false; }
        }

        public static void InferType(Device d, Result r)
        {
            var o = r.Open;
            string vendor = (d.Vendor ?? "").ToLowerInvariant();
            string snmp = r.Snmp ?? "";
            string s = snmp.ToLowerInvariant();

            bool cameraProto = d.Source != null && (d.Source.Contains("ONVIF") || d.Source.Contains("SADP") ||
                                d.Source.Contains("Dahua") || d.Source.Contains("DVRIP") || d.Source.Contains("Xiongmai"));

            if (cameraProto || o.Contains(554) || o.Contains(8000) || o.Contains(37777) || o.Contains(34567) || o.Contains(8899))
                d.Type = "Camera";
            else if (o.Contains(9100) || o.Contains(631) || o.Contains(515) || s.Contains("jetdirect") || s.Contains("laserjet") || s.Contains("printer"))
                d.Type = "Printer";
            else if (s.Contains("switch") || s.Contains("router") || s.Contains("cisco") || s.Contains("mikrotik") ||
                     s.Contains("ubiquiti") || s.Contains("juniper") || s.Contains("aruba") || s.Contains("procurve") ||
                     s.Contains("netgear") || s.Contains("fortinet") || s.Contains("edgeos") || s.Contains("routeros"))
                d.Type = "Switch/Router";
            else if (o.Contains(445) || o.Contains(3389) || o.Contains(139))
                d.Type = "Windows PC";
            else if (o.Contains(22) || o.Contains(5000))
                d.Type = "Linux/NAS";
            else if (snmp.Length > 0)
                d.Type = "Network device";
            else if (IsPrinterVendor(vendor))
                d.Type = "Printer";
            else if (IsNetVendor(vendor))
                d.Type = "Switch/Router";
            else if (o.Contains(80) || o.Contains(443) || o.Contains(8080))
                d.Type = "Web device";
            else
                d.Type = o.Count > 0 ? "Host" : "?";

            if (string.IsNullOrEmpty(d.Model) && snmp.Length > 0) d.Model = Trunc(snmp, 48);

            d.HttpPort = PickWebPort(o, d.HttpPort);   // so the Port column + Open in Browser use the real web port
        }

        /// <summary>Choose the web port to open: keep one already learned via ONVIF/SADP, else the first open
        /// web-ish port (80 preferred). This is what lets the app reach an NVR whose UI is on e.g. :88 or :8000.</summary>
        public static int PickWebPort(HashSet<int> open, int current)
        {
            if (current != 80 && current > 0) return current;     // a specific port already discovered — keep it
            foreach (int p in WebPref) if (open.Contains(p)) return p;
            return current > 0 ? current : 80;
        }

        static bool IsPrinterVendor(string v) =>
            v.Contains("brother") || v.Contains("lexmark") || v.Contains("kyocera") || v.Contains("ricoh") ||
            v.Contains("epson") || v.Contains("canon") || v.Contains("xerox") || v.Contains("zebra");

        static bool IsNetVendor(string v) =>
            v.Contains("cisco") || v.Contains("ubiquiti") || v.Contains("netgear") || v.Contains("aruba") ||
            v.Contains("juniper") || v.Contains("mikrotik") || v.Contains("fortinet") || v.Contains("zyxel") ||
            v.Contains("ruckus") || v.Contains("extreme") || v.Contains("d-link") || v.Contains("tp-link");

        static string Trunc(string s, int n) { s = s.Replace("\r", " ").Replace("\n", " ").Trim(); return s.Length <= n ? s : s.Substring(0, n) + "…"; }
    }

    /// <summary>Minimal SNMP v1 GET of sysDescr (1.3.6.1.2.1.1.1.0), community "public". Names switches/printers/routers.</summary>
    static class Snmp
    {
        public static string SysDescr(string ip, int timeout)
        {
            try
            {
                byte[] oid = { 0x2b, 0x06, 0x01, 0x02, 0x01, 0x01, 0x01, 0x00 }; // 1.3.6.1.2.1.1.1.0
                byte[] req = BuildGet("public", oid);
                using (var u = new UdpClient())
                {
                    u.Client.ReceiveTimeout = timeout;
                    u.Send(req, req.Length, ip, 161);
                    var ep = new IPEndPoint(IPAddress.Any, 0);
                    byte[] resp = u.Receive(ref ep);
                    return ParseValueAfterOid(resp, oid);
                }
            }
            catch { return ""; }
        }

        static byte[] Tlv(byte tag, byte[] val) { var b = new byte[val.Length + 2]; b[0] = tag; b[1] = (byte)val.Length; Buffer.BlockCopy(val, 0, b, 2, val.Length); return b; }
        static byte[] Cat(params byte[][] parts) { int n = 0; foreach (var p in parts) n += p.Length; var b = new byte[n]; int o = 0; foreach (var p in parts) { Buffer.BlockCopy(p, 0, b, o, p.Length); o += p.Length; } return b; }

        static byte[] BuildGet(string community, byte[] oid)
        {
            byte[] varbind = Tlv(0x30, Cat(Tlv(0x06, oid), Tlv(0x05, new byte[0])));
            byte[] vbl = Tlv(0x30, varbind);
            byte[] reqid = { 0x12, 0x34, 0x56, 0x78 };
            byte[] pdu = Tlv(0xA0, Cat(Tlv(0x02, reqid), Tlv(0x02, new byte[] { 0 }), Tlv(0x02, new byte[] { 0 }), vbl));
            byte[] comm = Tlv(0x04, Encoding.ASCII.GetBytes(community));
            byte[] ver = Tlv(0x02, new byte[] { 0 });
            return Tlv(0x30, Cat(ver, comm, pdu));
        }

        static string ParseValueAfterOid(byte[] resp, byte[] oid)
        {
            for (int i = 0; i + 2 + oid.Length < resp.Length; i++)
            {
                if (resp[i] != 0x06 || resp[i + 1] != oid.Length) continue;
                bool match = true;
                for (int j = 0; j < oid.Length; j++) if (resp[i + 2 + j] != oid[j]) { match = false; break; }
                if (!match) continue;
                int vi = i + 2 + oid.Length;           // value tag index
                if (vi + 1 >= resp.Length) return "";
                byte vtag = resp[vi];
                int li = vi + 1;
                int len = resp[li]; int di = li + 1;
                if ((len & 0x80) != 0) { int nb = len & 0x7f; len = 0; for (int k = 0; k < nb && di < resp.Length; k++) len = (len << 8) | resp[di++]; }
                if (di + len > resp.Length) len = resp.Length - di;
                return vtag == 0x04 ? Encoding.UTF8.GetString(resp, di, len) : "";
            }
            return "";
        }
    }
}
