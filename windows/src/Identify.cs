using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace CamFinder
{
    /// <summary>
    /// Names a device that isn't a camera: Windows computer name (NetBIOS), the title of its web page, its
    /// UPnP description (TVs, routers, media boxes) and SNMP sysName. Read-only requests, no passwords.
    /// </summary>
    public static class Identify
    {
        public static void Enrich(Device d, Fingerprint.Result r)
        {
            var info = new StringBuilder(d.Info ?? "");
            // Windows / Samba computer name
            if (r.Open.Contains(139) || r.Open.Contains(445) || string.IsNullOrEmpty(d.Name))
            {
                string nb = NetbiosName(d.Ip, 400);
                if (nb != "") { if (string.IsNullOrEmpty(d.Name)) d.Name = nb; info.Append(" netbios ").Append(nb); }
            }
            // UPnP description: friendly name, maker, model, device type
            if (!string.IsNullOrEmpty(d.UpnpLocation))
            {
                string xml = Get(d.UpnpLocation, 1500);
                if (xml != "")
                {
                    string fn = Tag(xml, "friendlyName"), mf = Tag(xml, "manufacturer"), mn = Tag(xml, "modelName"),
                           num = Tag(xml, "modelNumber"), dt = Tag(xml, "deviceType");
                    if (string.IsNullOrEmpty(d.Name) && fn != "") d.Name = fn;
                    if (string.IsNullOrEmpty(d.Model) && mn != "") d.Model = (mn + (num != "" && !mn.Contains(num) ? " " + num : "")).Trim();
                    if (string.IsNullOrEmpty(d.Brand) && mf != "") d.Brand = Short(mf);
                    info.Append(' ').Append(fn).Append(' ').Append(mf).Append(' ').Append(mn).Append(' ').Append(dt);
                }
            }
            // SNMP
            if (r.Snmp != "") info.Append(' ').Append(r.Snmp);
            if (r.Snmp != "")
            {
                string sn = Snmp.SysName(d.Ip, 300);
                if (sn != "") { if (string.IsNullOrEmpty(d.Name)) d.Name = sn; info.Append(' ').Append(sn); }
            }
            // web page title + server header
            int port = Fingerprint.PickWebPort(r.Open, d.HttpPort);
            if (r.Open.Contains(port) || r.Open.Contains(80) || r.Open.Contains(443))
            {
                if (!r.Open.Contains(port)) port = r.Open.Contains(80) ? 80 : 443;
                string server, title = WebTitle(d.Ip, port, out server);
                if (title != "") info.Append(" title ").Append(title);
                if (server != "") info.Append(" server ").Append(server);
                if (string.IsNullOrEmpty(d.Name) && title != "" && !Generic(title)) d.Name = Trunc(title, 40);
            }
            d.Info = info.ToString().Trim();
        }

        static bool Generic(string t)
        {
            string l = t.ToLowerInvariant();
            return l == "login" || l == "index" || l == "home" || l == "web" || l.StartsWith("401") || l.StartsWith("403") ||
                   l.StartsWith("404") || l.Contains("loading") || l == "document" || l == "untitled";
        }

        public static string NetbiosName(string ip, int timeout)
        {
            try
            {
                using (var u = new UdpClient())
                {
                    u.Client.ReceiveTimeout = timeout;
                    byte[] q = Probes.BuildNetbiosStatus();
                    u.Send(q, q.Length, ip, 137);
                    var ep = new IPEndPoint(IPAddress.Any, 0);
                    return Probes.ParseNetbiosStatus(u.Receive(ref ep));
                }
            }
            catch { return ""; }
        }

        public static string WebTitle(string ip, int port, out string server)
        {
            server = "";
            string path = "/";
            for (int hop = 0; hop < 3; hop++)
            {
                string resp = Raw(ip, port, path, 1500);
                if (resp == "") return "";
                if (server == "") server = Header(resp, "Server");
                var t = Regex.Match(resp, @"<title[^>]*>\s*([^<]{1,120}?)\s*</title>", RegexOptions.IgnoreCase);
                if (t.Success) return WebUtility.HtmlDecode(t.Groups[1].Value).Trim();
                // follow a redirect on the same device (many devices send "/" to their login page)
                string loc = Header(resp, "Location");
                if (loc == "")
                {
                    var m = Regex.Match(resp, @"(?:location\.href|location\.replace\(|location\s*=|url=)\s*['""]?([^'"" ;>)]+)", RegexOptions.IgnoreCase);
                    if (m.Success) loc = m.Groups[1].Value;
                }
                if (loc == "") return "";
                if (loc.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    Uri u; if (!Uri.TryCreate(loc, UriKind.Absolute, out u) || u.Host != ip) return "";
                    port = u.Port; path = u.PathAndQuery;
                }
                else path = loc.StartsWith("/") ? loc : "/" + loc;
            }
            return "";
        }

        /// <summary>HTTP(S) GET of an absolute URL on the LAN (UPnP descriptions). Returns the body, or "".</summary>
        public static string Get(string url, int timeout)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return "";
            string r = Raw(u.Host, u.Port, u.PathAndQuery, timeout);
            int b = r.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            return b >= 0 ? r.Substring(b + 4) : "";
        }

        static string Raw(string host, int port, string path, int timeout)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeout)) return "";
                    c.EndConnect(ar);
                    c.ReceiveTimeout = timeout; c.SendTimeout = timeout;
                    Stream s = c.GetStream();
                    if (port == 443 || port == 8443)
                    {
                        var ssl = new SslStream(s, false, (a, b, ch, e) => true);   // devices use self-signed certificates
                        ssl.AuthenticateAsClient(host);
                        s = ssl;
                    }
                    byte[] req = Encoding.ASCII.GetBytes("GET " + path + " HTTP/1.0\r\nHost: " + host + "\r\nUser-Agent: TotalCamFinder\r\nAccept: */*\r\nConnection: close\r\n\r\n");
                    s.Write(req, 0, req.Length);
                    var ms = new MemoryStream(); var buf = new byte[4096];
                    DateTime end = DateTime.UtcNow.AddMilliseconds(timeout + 500);
                    while (ms.Length < 32768 && DateTime.UtcNow < end)
                    {
                        int n; try { n = s.Read(buf, 0, buf.Length); } catch { break; }
                        if (n <= 0) break; ms.Write(buf, 0, n);
                    }
                    s.Dispose();
                    byte[] all = ms.ToArray();
                    string txt = Encoding.UTF8.GetString(all);
                    var cs = Regex.Match(txt, @"charset\s*=\s*[""']?(gb2312|gbk|gb18030|big5|shift_jis|euc-kr|windows-125\d|iso-8859-\d+)", RegexOptions.IgnoreCase);
                    if (cs.Success) { try { txt = Encoding.GetEncoding(cs.Groups[1].Value).GetString(all); } catch { } }
                    return txt;
                }
            }
            catch { return ""; }
        }

        static string Header(string http, string name)
        {
            int end = http.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            string head = end > 0 ? http.Substring(0, end) : http;
            var m = Regex.Match(head, "^" + name + @"\s*:\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        static string Tag(string xml, string name)
        {
            var m = Regex.Match(xml, "<(?:\\w+:)?" + name + "[^>]*>\\s*([^<]*?)\\s*</", RegexOptions.IgnoreCase);
            return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : "";
        }

        static string Short(string maker)
        {
            string m = Regex.Replace(maker, @"(?i)[,.]?\s*(inc|ltd|llc|co|corp|corporation|gmbh|s\.?p\.?a|limited|electronics|technology|technologies)\.?\b", "").Trim(' ', ',', '.');
            return Trunc(m, 20);
        }

        static string Trunc(string s, int n) { s = s.Replace("\r", " ").Replace("\n", " ").Trim(); return s.Length <= n ? s : s.Substring(0, n) + "…"; }
    }
}
