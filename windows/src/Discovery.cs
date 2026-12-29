using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CamFinder
{
    /// <summary>
    /// Active multi-protocol discovery. Sends every camera-finder probe on every local NIC and listens for a
    /// few seconds. Because these probes are multicast/broadcast at layer 2, cameras reply even when their IP
    /// is in a different range than the laptop — that is how we catch an "unreachable" camera on the switch.
    ///
    /// Protocols: ONVIF WS-Discovery, Hikvision SADP, Dahua DHIP + DVRIP, Xiongmai/Sofia, mDNS/Bonjour and
    /// SSDP/UPnP. Plus Arp.Sweep for anything that stays silent. Every MAC is named via the IEEE OUI table.
    ///
    /// mDNS + SSDP are what catch a brand-new, unconfigured camera (e.g. an Axis straight out of the box on a
    /// bare switch with no DHCP): it sits on a 169.254 link-local address and stays quiet to ONVIF until its
    /// password is set, but it still answers Bonjour/UPnP — and the reply's source IP is the camera itself.
    /// </summary>
    public static class Discovery
    {
        public const string MCAST_WS = "239.255.255.250";   // ONVIF 3702, SADP 37020, SSDP 1900
        public const string MCAST_DAHUA = "239.255.255.251"; // DHIP 37810
        public const string MCAST_MDNS = "224.0.0.251";      // mDNS / Bonjour 5353

        // ---- probe builders (also unit-tested) ------------------------------------------------

        public static string BuildOnvifProbe()
        {
            string id = "uuid:" + Guid.NewGuid().ToString();
            return
"<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
"<e:Envelope xmlns:e=\"http://www.w3.org/2003/05/soap-envelope\" " +
"xmlns:w=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\" " +
"xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\" " +
"xmlns:dn=\"http://www.onvif.org/ver10/network/wsdl\">" +
"<e:Header>" +
"<w:MessageID>" + id + "</w:MessageID>" +
"<w:To e:mustUnderstand=\"true\">urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>" +
"<w:Action e:mustUnderstand=\"true\">http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action>" +
"</e:Header>" +
"<e:Body><d:Probe><d:Types>dn:NetworkVideoTransmitter</d:Types></d:Probe></e:Body>" +
"</e:Envelope>";
        }

        // Catch-all ONVIF probe with no Types filter — matches EVERY ONVIF device (NVRs, encoders, and
        // cameras whose firmware only answers the generic probe), which the camera-only probe above misses.
        public static string BuildOnvifProbeAll()
        {
            string id = "uuid:" + Guid.NewGuid().ToString();
            return
"<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
"<e:Envelope xmlns:e=\"http://www.w3.org/2003/05/soap-envelope\" " +
"xmlns:w=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\" " +
"xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\">" +
"<e:Header>" +
"<w:MessageID>" + id + "</w:MessageID>" +
"<w:To e:mustUnderstand=\"true\">urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>" +
"<w:Action e:mustUnderstand=\"true\">http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action>" +
"</e:Header><e:Body><d:Probe/></e:Body></e:Envelope>";
        }

        public static string BuildSadpProbe()
        {
            // Hikvision SADP v3 inquiry.
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                   "<Probe><Uuid>" + Guid.NewGuid().ToString().ToUpperInvariant() + "</Uuid>" +
                   "<Types>inquiry</Types></Probe>";
        }

        public static byte[] BuildDahuaDhipProbe()
        {
            string json = "{\"method\":\"DHDiscover.search\",\"params\":{\"mac\":\"\",\"uni\":1}}";
            byte[] body = Encoding.ASCII.GetBytes(json);
            byte[] hdr = new byte[32];
            // 20 00 00 00 'D' 'H' 'I' 'P'
            hdr[0] = 0x20; hdr[4] = (byte)'D'; hdr[5] = (byte)'H'; hdr[6] = (byte)'I'; hdr[7] = (byte)'P';
            // bytes 8..15 = 0
            // len at 16 (LE), 0 at 20, len at 24 (LE), 0 at 28
            PutU32LE(hdr, 16, (uint)body.Length);
            PutU32LE(hdr, 24, (uint)body.Length);
            byte[] pkt = new byte[hdr.Length + body.Length];
            Buffer.BlockCopy(hdr, 0, pkt, 0, hdr.Length);
            Buffer.BlockCopy(body, 0, pkt, hdr.Length, body.Length);
            return pkt;
        }

        public static byte[] BuildDahuaDvripProbe()
        {
            byte[] p = new byte[32];
            p[0] = 0xA3; p[1] = 0x01; p[16] = 0x02;
            return p;
        }

        public static byte[] BuildXiongmaiProbe()
        {
            // struct BBHIIHHI = 255,0,0,0,0,0,1530,0  (msg 1530 = 0x05FA little-endian at offset 14)
            byte[] p = new byte[20];
            p[0] = 0xFF;
            p[14] = 0xFA; p[15] = 0x05;
            return p;
        }

        private static void PutU32LE(byte[] b, int off, uint v)
        {
            b[off] = (byte)(v & 0xFF); b[off + 1] = (byte)((v >> 8) & 0xFF);
            b[off + 2] = (byte)((v >> 16) & 0xFF); b[off + 3] = (byte)((v >> 24) & 0xFF);
        }

        // mDNS/Bonjour query (DNS wire format). Asks for a few camera-relevant service types plus the
        // meta-query that makes every Bonjour responder answer. The QU bit (top bit of QCLASS) asks devices
        // to also unicast the reply to our source port, so we catch it even without binding :5353.
        public static byte[] BuildMdnsProbe()
        {
            string[] svcs = { "_axis-video._tcp.local", "_rtsp._tcp.local", "_http._tcp.local", "_services._dns-sd._udp.local",
                              "_ipp._tcp.local", "_printer._tcp.local", "_pdl-datastream._tcp.local", "_googlecast._tcp.local",
                              "_airplay._tcp.local", "_raop._tcp.local", "_smb._tcp.local", "_workstation._tcp.local",
                              "_device-info._tcp.local", "_hap._tcp.local", "_afpovertcp._tcp.local", "_spotify-connect._tcp.local" };
            var b = new List<byte>();
            b.Add(0); b.Add(0);                 // transaction ID
            b.Add(0); b.Add(0);                 // flags: standard query
            b.Add(0); b.Add((byte)svcs.Length); // QDCOUNT
            b.Add(0); b.Add(0);                 // ANCOUNT
            b.Add(0); b.Add(0);                 // NSCOUNT
            b.Add(0); b.Add(0);                 // ARCOUNT
            foreach (var s in svcs)
            {
                foreach (var label in s.Split('.'))
                {
                    if (label.Length == 0) continue;
                    b.Add((byte)label.Length);
                    foreach (char c in label) b.Add((byte)c);
                }
                b.Add(0);                       // end of name
                b.Add(0); b.Add(12);            // QTYPE = PTR
                b.Add(0x80); b.Add(0x01);       // QCLASS = IN, QU (unicast-response) bit set
            }
            return b.ToArray();
        }

        // SSDP / UPnP M-SEARCH. Devices answer by unicast to our source port, so no :1900 bind is needed.
        public static byte[] BuildSsdpProbe()
        {
            string s = "M-SEARCH * HTTP/1.1\r\n" +
                       "HOST: 239.255.255.250:1900\r\n" +
                       "MAN: \"ssdp:discover\"\r\n" +
                       "MX: 2\r\n" +
                       "ST: ssdp:all\r\n" +
                       "\r\n";
            return Encoding.ASCII.GetBytes(s);
        }

        // ---- scan engine ----------------------------------------------------------------------

        private class Listener
        {
            public Socket Sock;
            public Thread Thread;
        }

        /// <summary>
        /// Run discovery for <paramref name="seconds"/>. <paramref name="onFound"/> is called (from worker
        /// threads) for each parsed datagram; callers dedupe by Device.Key. Returns nothing — use onFound.
        /// </summary>
        public static void ScanAll(IList<LocalNic> nics, int seconds, Action<Device> onFound, Action<string> log)
        {
            if (log == null) log = delegate { };
            var listeners = new List<Listener>();
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);

            Action<Socket> spawnReader = delegate (Socket s)
            {
                var l = new Listener { Sock = s };
                l.Thread = new Thread(delegate ()
                {
                    byte[] buf = new byte[65535];
                    EndPoint any = new IPEndPoint(IPAddress.Any, 0);
                    try { s.ReceiveTimeout = 500; } catch { }
                    while (DateTime.UtcNow < deadline)
                    {
                        try
                        {
                            int n = s.ReceiveFrom(buf, ref any);
                            if (n <= 0) continue;
                            byte[] data = new byte[n];
                            Buffer.BlockCopy(buf, 0, data, 0, n);
                            var ep = (IPEndPoint)any;
                            Device d = ParseDatagram(data, ep);
                            if (d != null && !string.IsNullOrEmpty(d.Ip)) onFound(d);
                        }
                        catch (SocketException) { /* timeout */ }
                        catch { }
                    }
                });
                l.Thread.IsBackground = true;
                listeners.Add(l);
                l.Thread.Start();
            };

            // Fixed-port listeners (catch replies sent to the well-known port / multicast group).
            Socket sadp = MakeBound(37020, nics, MCAST_WS, log);
            Socket dhip = MakeBound(37810, nics, MCAST_DAHUA, log);
            Socket dvrip = MakeBound(5050, nics, null, log);
            Socket xm = MakeBound(34569, nics, null, log);
            Socket mdns = MakeBound(5353, nics, MCAST_MDNS, log);   // Bonjour replies come back to :5353
            Socket bacnet = MakeBound(47808, nics, null, log);      // BACnet I-Am is often broadcast to :47808
            foreach (var s in new[] { sadp, dhip, dvrip, xm, mdns, bacnet }) if (s != null) spawnReader(s);

            // Per-NIC ephemeral sender/receiver (catches ONVIF + any unicast replies to source port).
            var senders = new List<Socket>();
            foreach (var nic in nics)
            {
                Socket s = null;
                try
                {
                    s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Broadcast, true);
                    s.Bind(new IPEndPoint(nic.Ip, 0));
                    try { s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, nic.Ip.GetAddressBytes()); } catch { }
                    senders.Add(s);
                    spawnReader(s);
                }
                catch (Exception ex) { log("sender bind " + nic.Ip + ": " + ex.Message); if (s != null) s.Close(); }
            }

            // Pre-build probes.
            byte[] onvif = Encoding.UTF8.GetBytes(BuildOnvifProbe());
            byte[] onvifAll = Encoding.UTF8.GetBytes(BuildOnvifProbeAll());
            byte[] sadpP = Encoding.UTF8.GetBytes(BuildSadpProbe());
            byte[] dhipP = BuildDahuaDhipProbe();
            byte[] dvripP = BuildDahuaDvripProbe();
            byte[] xmP = BuildXiongmaiProbe();
            byte[] mdnsP = BuildMdnsProbe();
            byte[] ssdpP = BuildSsdpProbe();
            byte[] bacP = Probes.BuildBacnetWhoIs();
            byte[] eipP = Probes.BuildEipListIdentity();

            Action sendBurst = delegate
            {
                foreach (var nic in nics)
                {
                    IPAddress bc = NetUtil.Broadcast(nic);
                    foreach (var s in senders)
                    {
                        TrySend(s, onvif, MCAST_WS, 3702);
                        TrySend(s, onvifAll, MCAST_WS, 3702);
                        TrySend(s, sadpP, MCAST_WS, 37020);
                        TrySend(s, dhipP, MCAST_DAHUA, 37810);
                        TrySend(s, dhipP, "255.255.255.255", 37810);
                        TrySend(s, dhipP, bc.ToString(), 37810);
                        TrySend(s, dvripP, "255.255.255.255", 5050);
                        TrySend(s, dvripP, bc.ToString(), 5050);
                        TrySend(s, xmP, "255.255.255.255", 34569);
                        TrySend(s, xmP, bc.ToString(), 34569);
                        TrySend(s, mdnsP, MCAST_MDNS, 5353);    // Bonjour (catches unconfigured Axis etc.)
                        TrySend(s, ssdpP, MCAST_WS, 1900);      // SSDP / UPnP M-SEARCH
                        TrySend(s, bacP, bc.ToString(), 47808);  // BACnet Who-Is (building control)
                        TrySend(s, eipP, bc.ToString(), 44818);  // EtherNet/IP List Identity (PLCs)
                        TrySend(s, eipP, "255.255.255.255", 44818);
                    }
                }
                // also fire SADP/DHIP/mDNS from their fixed sockets so to-port replies are guaranteed captured
                TrySend(sadp, sadpP, MCAST_WS, 37020);
                TrySend(dhip, dhipP, MCAST_DAHUA, 37810);
                TrySend(dhip, dhipP, "255.255.255.255", 37810);
                TrySend(mdns, mdnsP, MCAST_MDNS, 5353);
                foreach (var nic in nics) TrySend(bacnet, bacP, NetUtil.Broadcast(nic).ToString(), 47808);
            };

            log("sending probes on " + nics.Count + " interface(s)...");
            sendBurst();
            Thread.Sleep(Math.Min(1500, seconds * 500));
            if (DateTime.UtcNow < deadline) sendBurst();   // second burst for stragglers

            foreach (var l in listeners) { try { l.Thread.Join(seconds * 1000 + 1000); } catch { } }
            foreach (var l in listeners) { try { l.Sock.Close(); } catch { } }
        }

        private static Socket MakeBound(int port, IList<LocalNic> nics, string joinGroup, Action<string> log)
        {
            try
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Broadcast, true);
                s.Bind(new IPEndPoint(IPAddress.Any, port));
                if (joinGroup != null)
                {
                    foreach (var nic in nics)
                    {
                        try { s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                              new MulticastOption(IPAddress.Parse(joinGroup), nic.Ip)); }
                        catch { }
                    }
                }
                return s;
            }
            catch (Exception ex) { if (log != null) log("bind :" + port + " failed (" + ex.Message + ")"); return null; }
        }

        private static void TrySend(Socket s, byte[] data, string ip, int port)
        {
            if (s == null) return;
            try { s.SendTo(data, new IPEndPoint(IPAddress.Parse(ip), port)); } catch { }
        }

        // ---- datagram parsing (auto-detects protocol by content) -------------------------------

        public static Device ParseDatagram(byte[] data, IPEndPoint from)
        {
            try
            {
                // mDNS/Bonjour replies arrive from port 5353; SSDP/UPnP replies from port 1900. The responder's
                // source address IS the camera, so these surface a device even when nothing else answers.
                if (from != null && from.Port == 5353) return ParseMdns(data, from);
                if (from != null && from.Port == 1900) return ParseSsdp(Encoding.ASCII.GetString(data), from);
                if (from != null && from.Port == 47808) return Probes.ParseBacnetIAm(data, from.Address.ToString());
                if (from != null && from.Port == 44818) return Probes.ParseEip(data, from.Address.ToString());
                if (data.Length > 12 && data[0] == 'H' && data[1] == 'T' && data[2] == 'T' && data[3] == 'P')
                {
                    string t = Encoding.ASCII.GetString(data);   // SSDP reply from a non-standard source port
                    if (t.IndexOf("USN:", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        t.IndexOf("\nST:", StringComparison.OrdinalIgnoreCase) >= 0)
                        return ParseSsdp(t, from);
                }
                if (data.Length >= 1 && (data[0] == (byte)'<' || LooksText(data)))
                {
                    string xml = Encoding.UTF8.GetString(data);
                    if (xml.IndexOf("XAddrs", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        xml.IndexOf("ProbeMatches", StringComparison.OrdinalIgnoreCase) >= 0)
                        return ParseOnvif(xml, from);
                    if (xml.IndexOf("IPv4Address", StringComparison.OrdinalIgnoreCase) >= 0)
                        return ParseSadp(xml, from);
                }
                // Dahua DHIP: 'DHIP' at offset 4, JSON body follows a 32-byte header
                if (data.Length > 32 && data[4] == 'D' && data[5] == 'H' && data[6] == 'I' && data[7] == 'P')
                    return ParseDahuaJson(data, from);
                // Dahua DVRIP binary
                if (data.Length > 137 && data[0] == 0xB3)
                    return ParseDvrip(data, from);
                // Xiongmai: 20-byte header, msg field (LE at 14) == 1531
                if (data.Length > 20 && (data[14] | (data[15] << 8)) == 1531)
                    return ParseXiongmai(data, from);
                // A JSON datagram with no DHIP header (some Dahua firmwares)
                if (data.Length > 8 && Array.IndexOf(data, (byte)'{') >= 0)
                {
                    string js = Encoding.UTF8.GetString(data);
                    if (js.Contains("IPAddress") || js.Contains("\"mac\"")) return ParseDahuaJson(data, from);
                }
            }
            catch { }
            return null;
        }

        private static bool LooksText(byte[] d)
        {
            int lim = Math.Min(d.Length, 8);
            for (int i = 0; i < lim; i++) { byte b = d[i]; if (b != 9 && b != 10 && b != 13 && (b < 32 || b > 126)) return false; }
            return true;
        }

        private static Device ParseOnvif(string xml, IPEndPoint from)
        {
            var d = new Device { Source = "ONVIF" };
            var m = Regex.Match(xml, @"https?://([0-9]{1,3}(?:\.[0-9]{1,3}){3})(?::(\d+))?/");
            if (m.Success)
            {
                d.Ip = m.Groups[1].Value;
                d.OnvifXAddr = m.Value.TrimEnd('/');
                var full = Regex.Match(xml, @"https?://[^\s<]+/onvif/device_service");
                if (full.Success) d.OnvifXAddr = full.Value;
            }
            else { d.Ip = from.Address.ToString(); }
            var name = Regex.Match(xml, @"onvif://www\.onvif\.org/name/([^\s<]+)");
            if (name.Success) d.Name = UrlDecodeScope(name.Groups[1].Value);
            var hw = Regex.Match(xml, @"onvif://www\.onvif\.org/hardware/([^\s<]+)");
            if (hw.Success) d.Model = UrlDecodeScope(hw.Groups[1].Value);
            return d;
        }

        private static string UrlDecodeScope(string s)
        {
            try { return Uri.UnescapeDataString(s).Replace('_', ' ').Trim(); } catch { return s; }
        }

        private static Device ParseSadp(string xml, IPEndPoint from)
        {
            var d = new Device { Source = "SADP" };
            d.Ip = Tag(xml, "IPv4Address");
            if (string.IsNullOrEmpty(d.Ip)) d.Ip = from.Address.ToString();
            d.Mac = NormMac(Tag(xml, "MAC"));
            // DeviceDescription is the model (e.g. DS-2CD2143G2-I); DeviceType is often only a number code.
            string dt = Tag(xml, "DeviceType"); long num;
            d.Model = First(Tag(xml, "DeviceDescription"), long.TryParse(dt, out num) ? "" : dt);
            d.Serial = First(Tag(xml, "SerialNO"), Tag(xml, "DeviceSN"));
            d.Mask = Tag(xml, "IPv4SubnetMask");
            d.Gateway = Tag(xml, "IPv4Gateway");
            string hp = Tag(xml, "HttpPort"); int hpp; if (int.TryParse(hp, out hpp) && hpp > 0) d.HttpPort = hpp;
            string act = Tag(xml, "Activated");
            if (!string.IsNullOrEmpty(act) && act.Trim().ToLowerInvariant() == "false") d.Activated = false;
            return d;
        }

        private static Device ParseDahuaJson(byte[] data, IPEndPoint from)
        {
            int brace = Array.IndexOf(data, (byte)'{');
            if (brace < 0) return null;
            string js = Encoding.UTF8.GetString(data, brace, data.Length - brace);
            var d = new Device { Source = "Dahua" };
            d.Ip = First(JsonStr(js, "IPAddress"), JsonStr(js, "IPv4Address"));
            if (string.IsNullOrEmpty(d.Ip)) d.Ip = from.Address.ToString();
            d.Mac = NormMac(First(JsonStr(js, "mac"), JsonStr(js, "MAC")));
            d.Model = First(JsonStr(js, "deviceType"), JsonStr(js, "DeviceType"));
            d.Serial = First(JsonStr(js, "serialNo"), JsonStr(js, "SerialNo"));
            d.Mask = First(JsonStr(js, "SubnetMask"), JsonStr(js, "IPv4SubnetMask"));
            d.Gateway = First(JsonStr(js, "DefaultGateway"), JsonStr(js, "Gateway"));
            return d;
        }

        private static Device ParseDvrip(byte[] data, IPEndPoint from)
        {
            var d = new Device { Source = "DVRIP" };
            try
            {
                // IP octets sit at [56..59] in order; MAC ascii at [120..136]; model ascii from 137
                d.Ip = string.Format("{0}.{1}.{2}.{3}", data[56], data[57], data[58], data[59]);
                d.Mac = NormMac(Encoding.ASCII.GetString(data, 120, 17));
                int modelLen = Math.Min(32, data.Length - 137);
                if (modelLen > 0) d.Model = Encoding.ASCII.GetString(data, 137, modelLen).Replace("\0", "").Trim();
                d.Name = Encoding.ASCII.GetString(data, 32, 16).Replace("\0", "").Trim();
            }
            catch { }
            if (string.IsNullOrEmpty(d.Ip) || d.Ip == "0.0.0.0") d.Ip = from.Address.ToString();
            return d;
        }

        private static Device ParseXiongmai(byte[] data, IPEndPoint from)
        {
            int len = data[16] | (data[17] << 8) | (data[18] << 16) | (data[19] << 24);
            if (len <= 0 || 20 + len > data.Length) len = data.Length - 20;
            string js = Encoding.UTF8.GetString(data, 20, len).Replace("\0", "");
            var d = new Device { Source = "Xiongmai", Brand = "Xiongmai" };
            d.Mac = NormMac(JsonStr(js, "MAC"));
            d.Ip = HexToIp(JsonStr(js, "HostIP"));
            if (string.IsNullOrEmpty(d.Ip)) d.Ip = from.Address.ToString();
            d.Mask = HexToIp(JsonStr(js, "Submask"));
            d.Gateway = HexToIp(JsonStr(js, "GateWay"));
            d.Name = JsonStr(js, "HostName");
            return d;
        }

        // mDNS/Bonjour reply: the camera is the source address. We read the printable DNS labels for a brand
        // hint and a hostname (e.g. "axis-b8a44f1c2d3e.local"); fingerprinting fills in the rest afterwards.
        private static Device ParseMdns(byte[] data, IPEndPoint from)
        {
            var m = Probes.ParseMdns(data);
            if (m == null) return null;
            var d = new Device { Source = "mDNS", Ip = from.Address.ToString() };
            string all = (m.Text + " " + string.Join(" ", m.Services.ToArray())).ToLowerInvariant();
            d.Brand = BrandFromHint(all);
            string host = m.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ? m.Host.Substring(0, m.Host.Length - 6) : m.Host;
            d.Name = m.Friendly != "" ? m.Friendly : m.Instance != "" ? m.Instance : host;
            d.Model = m.Model;
            d.Info = string.Join(" ", m.Services.ToArray()) + " " + m.Instance + " " + m.Model + " " + host;
            if (d.Name == "" && d.Model == "" && m.Services.Count == 0) return null;
            return d;
        }

        // SSDP / UPnP reply (M-SEARCH response or NOTIFY). Prefer the IP in the LOCATION URL, else the source.
        private static Device ParseSsdp(string t, IPEndPoint from)
        {
            var d = new Device { Source = "SSDP", Ip = from != null ? from.Address.ToString() : "" };
            var loc = Regex.Match(t, @"LOCATION:\s*https?://([0-9]{1,3}(?:\.[0-9]{1,3}){3})", RegexOptions.IgnoreCase);
            if (loc.Success) d.Ip = loc.Groups[1].Value;
            var full = Regex.Match(t, @"^LOCATION:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (full.Success) d.UpnpLocation = full.Groups[1].Value.Trim();
            d.Info = HeaderVal(t, "SERVER") + " " + HeaderVal(t, "ST");
            string hint = (HeaderVal(t, "SERVER") + " " + HeaderVal(t, "ST") + " " + HeaderVal(t, "USN")).ToLowerInvariant();
            d.Brand = BrandFromHint(hint);
            return d;
        }

        // Name a maker from any text hint (mDNS labels, SSDP headers). Only unambiguous camera brands.
        private static string BrandFromHint(string low)
        {
            if (string.IsNullOrEmpty(low)) return "";
            if (low.Contains("axis")) return "Axis";
            if (low.Contains("hikvision")) return "Hikvision";
            if (low.Contains("dahua")) return "Dahua";
            if (low.Contains("hanwha") || low.Contains("wisenet")) return "Hanwha";
            if (low.Contains("bosch")) return "Bosch";
            if (low.Contains("vivotek")) return "Vivotek";
            if (low.Contains("honeywell")) return "Honeywell";
            if (low.Contains("avigilon")) return "Avigilon";
            if (low.Contains("amcrest")) return "Amcrest";
            if (low.Contains("reolink")) return "Reolink";
            if (low.Contains("uniview")) return "Uniview";
            if (low.Contains("mobotix")) return "Mobotix";
            if (low.Contains("hanwha")) return "Hanwha";
            return "";
        }

        private static string HeaderVal(string http, string name)
        {
            var m = Regex.Match(http, "^" + Regex.Escape(name) + @"\s*:\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static string AsciiOf(byte[] d)
        {
            var sb = new StringBuilder(d.Length);
            foreach (byte b in d) sb.Append((b >= 32 && b <= 126) ? (char)b : ' ');
            return sb.ToString();
        }

        // ---- small parsing helpers -------------------------------------------------------------

        private static string Tag(string xml, string name)
        {
            var m = Regex.Match(xml, "<" + Regex.Escape(name) + ">(.*?)</" + Regex.Escape(name) + ">",
                                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static string JsonStr(string js, string key)
        {
            var m = Regex.Match(js, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static string HexToIp(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return "";
            hex = hex.Trim();
            if (hex.StartsWith("0x") || hex.StartsWith("0X")) hex = hex.Substring(2);
            uint v;
            if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return "";
            // value packed as 'I' little-endian -> octets are LE of the integer
            return string.Format("{0}.{1}.{2}.{3}", v & 0xFF, (v >> 8) & 0xFF, (v >> 16) & 0xFF, (v >> 24) & 0xFF);
        }

        private static string NormMac(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return "";
            var sb = new StringBuilder();
            foreach (char c in mac) if (Uri.IsHexDigit(c)) sb.Append(char.ToUpperInvariant(c));
            if (sb.Length < 12) return "";
            var outp = new StringBuilder();
            for (int i = 0; i < 12; i += 2) { if (i > 0) outp.Append(':'); outp.Append(sb[i]); outp.Append(sb[i + 1]); }
            return outp.ToString();
        }

        private static string First(params string[] vals)
        {
            foreach (var v in vals) if (!string.IsNullOrEmpty(v)) return v;
            return "";
        }
    }
}
