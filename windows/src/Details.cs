using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace CamFinder
{
    /// <summary>
    /// Uses the camera password to read Model, Serial, number of heads (video channels) and, per head, the
    /// camera's own snapshot and RTSP addresses.
    ///
    /// ONVIF is the universal path (any ONVIF camera: Hanwha, Avigilon, Bosch, Vivotek, Uniview, Dahua,
    /// Honeywell, Hikvision…). Native paths run first for brands that often switch ONVIF off or keep it on
    /// separate users: Hikvision (ISAPI), Dahua family (CGI), Axis (VAPIX), Uniview (LAPI), Hanwha (SUNAPI).
    ///
    /// Lock-out safety: Hikvision/Dahua lock an account after a few wrong passwords, so the first rejection
    /// stops all further logins to that camera with those credentials (Device.AuthFailedCreds).
    /// </summary>
    public static class Details
    {
        public const int MaxHeads = 16;

        // Which devices are worth asking (don't send logins to printers and routers).
        public static bool LooksLikeCamera(Device d)
        {
            string t = (d.Type ?? "").ToLowerInvariant();
            if (t.Contains("camera") || t.Contains("nvr") || t.Contains("dvr")) return true;
            if (!string.IsNullOrEmpty(d.OnvifXAddr)) return true;
            string s = d.Source ?? "";
            if (s.Contains("ONVIF") || s.Contains("SADP") || s.Contains("Dahua") || s.Contains("DVRIP") || s.Contains("Xiongmai")) return true;
            return BrandKind(d) != "";
        }

        public static string BrandKind(Device d)
        {
            string b = ((d.Brand ?? "") + " " + (d.Vendor ?? "")).ToLowerInvariant();
            if (b.Contains("hikvision") || b.Contains("hilook") || b.Contains("ezviz")) return "hik";
            if (b.Contains("axis")) return "axis";
            if (b.Contains("dahua") || b.Contains("honeywell") || b.Contains("amcrest") || b.Contains("lorex") || b.Contains("alerton")) return "dahua";
            if (b.Contains("uniview")) return "uniview";
            if (b.Contains("hanwha") || b.Contains("wisenet") || b.Contains("samsung techwin")) return "hanwha";
            return "";
        }

        /// <summary>Fill Model / Serial / Heads / per-head URIs. Safe to call repeatedly (skips repeats).</summary>
        public static void Fill(Device d, string user, string pass)
        {
            if (string.IsNullOrEmpty(user)) return;
            string creds = user + "\n" + (pass ?? "");
            if (d.AuthFailedCreds == creds || d.DetailsCreds == creds) return;
            d.DetailsCreds = creds;
            if (!PortOpen(d.Ip, HttpPort(d), 1500)) return;

            string kind = BrandKind(d);
            int native = 0;   // 1 = answered, -1 = password rejected, 0 = no answer / not that API
            try
            {
                switch (kind)
                {
                    case "hik": native = HikFill(d, user, pass); break;
                    case "dahua": native = DahuaFill(d, user, pass); break;
                    case "axis": native = AxisFill(d, user, pass); break;
                    case "uniview": native = UniviewFill(d, user, pass); break;
                    case "hanwha": native = HanwhaFill(d, user, pass); break;
                }
            }
            catch { native = 0; }
            if (native == -1) { d.AuthFailedCreds = creds; return; }

            // Hikvision, Dahua and Axis native APIs already gave everything (and Axis ONVIF needs separate
            // ONVIF users, Hik often has ONVIF off) — don't spend extra logins on ONVIF there.
            bool skipOnvif = native == 1 && (kind == "hik" || kind == "dahua" || kind == "axis");
            if (!skipOnvif)
            {
                int ov = 0;
                try { ov = OnvifFill(d, user, pass); } catch { ov = 0; }
                if (ov == -1 && native != 1) { d.AuthFailedCreds = creds; return; }
            }
            if (d.Heads == 0 && (!string.IsNullOrEmpty(d.Model) || !string.IsNullOrEmpty(d.Serial))) d.Heads = 1;
        }

        // ---- per-head addresses used by the report ------------------------------------------------

        /// <summary>Snapshot URLs to try for head h (1-based): the camera's own ONVIF address first, then native.</summary>
        public static List<string> HeadSnapshotUrls(Device d, int h)
        {
            var L = new List<string>();
            if (d.SnapshotUris.Count >= h && !string.IsNullOrEmpty(d.SnapshotUris[h - 1])) L.Add(d.SnapshotUris[h - 1]);
            string b = Base(d);
            switch (BrandKind(d))
            {
                case "hik": L.Add(b + "/ISAPI/Streaming/channels/" + h + "01/picture"); break;
                case "dahua": L.Add(b + "/cgi-bin/snapshot.cgi?channel=" + h); break;
                case "axis": L.Add(b + "/axis-cgi/jpg/image.cgi?camera=" + h); break;
                case "uniview": L.Add(b + "/LAPI/V1.0/Channels/" + (h - 1) + "/Media/Video/Streams/0/Snapshot"); break;
                case "hanwha": L.Add(b + "/stw-cgi/video.cgi?msubmenu=snapshot&action=view&Channel=" + (h - 1)); break;
            }
            return L;
        }

        /// <summary>RTSP URLs (with credentials) for head h — for grabbing one frame with ffmpeg.</summary>
        public static List<string> HeadStreamUrls(Device d, int h, string user, string pass)
        {
            var L = new List<string>();
            string cred = string.IsNullOrEmpty(user) ? "" : Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(pass ?? "") + "@";
            if (d.StreamUris.Count >= h && !string.IsNullOrEmpty(d.StreamUris[h - 1])) L.Add(AddCreds(d.StreamUris[h - 1], cred));
            string pre = "rtsp://" + cred + d.Ip + ":554";
            switch (BrandKind(d))
            {
                case "hik": L.Add(pre + "/Streaming/Channels/" + h + "02"); break;
                case "dahua": L.Add(pre + "/cam/realmonitor?channel=" + h + "&subtype=1"); break;
                case "axis": L.Add(pre + "/axis-media/media.amp?camera=" + h); break;
                case "uniview": L.Add(pre + "/unicast/c" + h + "/s1/live"); break;
                case "hanwha": L.Add(pre + "/" + (h - 1) + "/profile2/media.smp"); break;
            }
            return L;
        }

        // ---- native APIs -----------------------------------------------------------------------------

        private static int HikFill(Device d, string u, string p)
        {
            int st; string r = Get(d, "/ISAPI/System/deviceInfo", u, p, out st);
            if (st == 401) return -1;
            if (st != 200) return 0;
            d.Model = First(Tag(r, "model"), d.Model);
            d.Serial = First(Tag(r, "serialNumber"), d.Serial);
            string type = Tag(r, "deviceType").ToUpperInvariant();
            int n = 0;
            if (type.Contains("NVR") || type.Contains("DVR"))
            {
                d.Type = type.Contains("DVR") ? "DVR" : "NVR";
                r = Get(d, "/ISAPI/ContentMgmt/InputProxy/channels", u, p, out st);
                if (st == 200) n = Regex.Matches(r, "<InputProxyChannel[\\s>]").Count;
            }
            if (n == 0)
            {
                r = Get(d, "/ISAPI/System/Video/inputs/channels", u, p, out st);
                if (st == 200) n = Regex.Matches(r, "<VideoInputChannel[\\s>]").Count;
            }
            d.Heads = Math.Max(d.Heads, Math.Max(1, n));
            return 1;
        }

        private static int DahuaFill(Device d, string u, string p)
        {
            int st; string r = Get(d, "/cgi-bin/magicBox.cgi?action=getSerialNo", u, p, out st);
            if (st == 401) return -1;
            if (st != 200) return 0;
            string sn = KV(r, "sn"); if (sn != "") d.Serial = sn;
            r = Get(d, "/cgi-bin/magicBox.cgi?action=getDeviceType", u, p, out st);
            if (st == 200) { string t = KV(r, "type"); if (t != "") d.Model = t; }
            int n = 0;
            r = Get(d, "/cgi-bin/devVideoInput.cgi?action=getCollect", u, p, out st);
            if (st == 200) int.TryParse(KV(r, "result"), out n);
            d.Heads = Math.Max(d.Heads, Math.Max(1, n));
            return 1;
        }

        private static int AxisFill(Device d, string u, string p)
        {
            int st; string r = Get(d, "/axis-cgi/param.cgi?action=list&group=root.Brand,root.Properties.System", u, p, out st);
            if (st == 401) return -1;
            if (st != 200 || r.IndexOf("root.", StringComparison.Ordinal) < 0) return 0;
            string m = First(KV(r, "root.Brand.ProdNbr"), KV(r, "root.Brand.ProdShortName"));
            if (m != "") d.Model = m;
            string sn = KV(r, "root.Properties.System.SerialNumber"); if (sn != "") d.Serial = sn;
            if (string.IsNullOrEmpty(d.Brand)) d.Brand = "Axis";
            int n = 0;
            r = Get(d, "/axis-cgi/param.cgi?action=list&group=root.ImageSource", u, p, out st);
            if (st == 200)
            {
                var idx = new HashSet<string>();
                foreach (Match x in Regex.Matches(r, "root\\.ImageSource\\.I(\\d+)\\.")) idx.Add(x.Groups[1].Value);
                n = idx.Count;
            }
            d.Heads = Math.Max(d.Heads, Math.Max(1, n));
            return 1;
        }

        private static int UniviewFill(Device d, string u, string p)
        {
            int st; string r = Get(d, "/LAPI/V1.0/System/DeviceInfo", u, p, out st);
            if (st == 401) return -1;
            if (st != 200) return 0;
            string m = JsonStr(r, "DeviceModel"); if (m != "") d.Model = m;
            string sn = JsonStr(r, "SerialNumber"); if (sn != "") d.Serial = sn;
            return (m != "" || sn != "") ? 1 : 0;
        }

        private static int HanwhaFill(Device d, string u, string p)
        {
            int st; string r = Get(d, "/stw-cgi/system.cgi?msubmenu=deviceinfo&action=view", u, p, out st);
            if (st == 401) return -1;
            if (st != 200) return 0;
            string m = KV(r, "Model"); if (m != "") d.Model = m;
            string sn = KV(r, "SerialNumber"); if (sn != "") d.Serial = sn;
            return (m != "" || sn != "") ? 1 : 0;
        }

        // ---- ONVIF (universal) -----------------------------------------------------------------------

        private static int OnvifFill(Device d, string user, string pass)
        {
            string devUrl;
            if (!string.IsNullOrEmpty(d.OnvifXAddr)) devUrl = Rehost(d.OnvifXAddr, d);
            else devUrl = Base(d) + "/onvif/device_service";

            int st;
            // 1) the camera's clock — no login needed; also tells us ONVIF is there at all
            string r = Onvif.Soap(devUrl, null, null, TimeSpan.Zero, "<tds:GetSystemDateAndTime/>", out st);
            if (st != 200) return 0;
            TimeSpan off = TimeSpan.Zero;
            DateTime cam;
            if (TryCameraUtc(r, out cam)) off = cam - DateTime.UtcNow;

            // 2) model / serial / maker
            r = Onvif.Soap(devUrl, user, pass, off, "<tds:GetDeviceInformation/>", out st);
            if (IsAuthFail(r, st)) return -1;
            if (st == 200)
            {
                if (string.IsNullOrEmpty(d.Model)) d.Model = Tag(r, "Model");
                if (string.IsNullOrEmpty(d.Serial)) d.Serial = Tag(r, "SerialNumber");
                string man = Tag(r, "Manufacturer");
                if (string.IsNullOrEmpty(d.Brand) && man != "") d.Brand = ShortBrand(man);
            }

            // 3) media service address
            r = Onvif.Soap(devUrl, user, pass, off,
                "<tds:GetCapabilities><tds:Category>Media</tds:Category></tds:GetCapabilities>", out st);
            var mm = Regex.Match(r, "<(?:\\w+:)?Media\\b[^>]*>.*?<(?:\\w+:)?XAddr>\\s*(.*?)\\s*</",
                                 RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (!mm.Success) return 1;
            string mediaUrl = Rehost(WebUtility.HtmlDecode(mm.Groups[1].Value), d);

            // 4) profiles → one per video source = one per head
            r = Onvif.Soap(mediaUrl, user, pass, off, "<trt:GetProfiles/>", out st);
            if (st != 200) return 1;
            var heads = new List<string>();
            var seen = new HashSet<string>();
            foreach (Match pm in Regex.Matches(r, "<(?:\\w+:)?Profiles\\b([^>]*)>(.*?)</(?:\\w+:)?Profiles>",
                                               RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var tok = Regex.Match(pm.Groups[1].Value, "token=\"([^\"]+)\"");
                if (!tok.Success) continue;
                string src = Tag(pm.Groups[2].Value, "SourceToken");
                if (src == "") continue;                       // audio/metadata-only profile
                if (seen.Add(src)) heads.Add(tok.Groups[1].Value);
            }
            if (heads.Count == 0) return 1;
            d.Heads = Math.Max(d.Heads, heads.Count);

            var snaps = new List<string>(); var streams = new List<string>();
            int i = 0;
            foreach (var tok in heads)
            {
                if (++i > MaxHeads) break;
                string su = "", ru = "";
                try
                {
                    r = Onvif.Soap(mediaUrl, user, pass, off,
                        "<trt:GetSnapshotUri><trt:ProfileToken>" + Xml(tok) + "</trt:ProfileToken></trt:GetSnapshotUri>", out st);
                    if (st == 200) su = Rehost(WebUtility.HtmlDecode(Tag(r, "Uri")), d);
                }
                catch { }
                try
                {
                    r = Onvif.Soap(mediaUrl, user, pass, off,
                        "<trt:GetStreamUri><trt:StreamSetup><tt:Stream>RTP-Unicast</tt:Stream><tt:Transport><tt:Protocol>RTSP</tt:Protocol></tt:Transport></trt:StreamSetup>" +
                        "<trt:ProfileToken>" + Xml(tok) + "</trt:ProfileToken></trt:GetStreamUri>", out st);
                    if (st == 200) ru = Rehost(WebUtility.HtmlDecode(Tag(r, "Uri")), d);
                }
                catch { }
                snaps.Add(su); streams.Add(ru);
            }
            d.SnapshotUris = snaps; d.StreamUris = streams;
            return 1;
        }

        private static bool IsAuthFail(string r, int st)
        {
            if (st == 401) return true;
            return st >= 400 && Regex.IsMatch(r ?? "", "NotAuthorized|not authorized|authority failure|Sender not Authorized", RegexOptions.IgnoreCase);
        }

        internal static bool TryCameraUtc(string r, out DateTime utc)
        {
            utc = DateTime.MinValue;
            var b = Regex.Match(r ?? "", "<(?:\\w+:)?UTCDateTime>(.*?)</(?:\\w+:)?UTCDateTime>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (!b.Success) return false;
            string x = b.Groups[1].Value;
            int y, mo, da, h, mi, s;
            if (!int.TryParse(Tag(x, "Year"), out y) || !int.TryParse(Tag(x, "Month"), out mo) || !int.TryParse(Tag(x, "Day"), out da)) return false;
            int.TryParse(Tag(x, "Hour"), out h); int.TryParse(Tag(x, "Minute"), out mi); int.TryParse(Tag(x, "Second"), out s);
            try { utc = new DateTime(y, mo, da, h, mi, s, DateTimeKind.Utc); return true; } catch { return false; }
        }

        private static string ShortBrand(string man)
        {
            string m = man.ToLowerInvariant();
            if (m.Contains("hikvision")) return "Hikvision";
            if (m.Contains("dahua")) return "Dahua";
            if (m.Contains("axis")) return "Axis";
            if (m.Contains("hanwha") || m.Contains("samsung")) return "Hanwha";
            if (m.Contains("uniview")) return "Uniview";
            if (m.Contains("avigilon")) return "Avigilon";
            if (m.Contains("bosch")) return "Bosch";
            if (m.Contains("vivotek")) return "Vivotek";
            if (m.Contains("honeywell")) return "Honeywell";
            return man.Trim();
        }

        // ---- helpers -------------------------------------------------------------------------------

        private static int HttpPort(Device d) { return d.HttpPort > 0 ? d.HttpPort : 80; }

        private static string Base(Device d)
        {
            int port = HttpPort(d);
            return (port == 443 ? "https://" : "http://") + d.Ip + ((port == 80 || port == 443) ? "" : ":" + port);
        }

        private static string Get(Device d, string path, string u, string p, out int st)
        {
            st = 0;
            try { return Http.Send("GET", Base(d) + path, u, p, null, null, 6000, out st) ?? ""; }
            catch { st = 0; return ""; }
        }

        // Cameras sometimes report their own address as a stale IP or hostname — always talk to the IP we found.
        internal static string Rehost(string url, Device d)
        {
            if (string.IsNullOrEmpty(url)) return "";
            return Regex.Replace(url, "^(\\w+://)(?:[^@/]*@)?(\\[[^\\]]*\\]|[^/:?]+)", m => m.Groups[1].Value + d.Ip);
        }

        private static string AddCreds(string rtsp, string cred)
        {
            if (cred == "" || rtsp.Contains("@")) return rtsp;
            var m = Regex.Match(rtsp, "^(\\w+://)(.*)$");
            return m.Success ? m.Groups[1].Value + cred + m.Groups[2].Value : rtsp;
        }

        private static bool PortOpen(string ip, int port, int ms)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(ip, port, null, null);
                    bool ok = ar.AsyncWaitHandle.WaitOne(ms) && c.Connected;
                    try { c.EndConnect(ar); } catch { }
                    return ok;
                }
            }
            catch { return false; }
        }

        internal static string Tag(string xml, string local)
        {
            var m = Regex.Match(xml ?? "", "<(?:\\w+:)?" + local + "(?:\\s[^>]*)?>(.*?)</(?:\\w+:)?" + local + ">",
                                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        internal static string KV(string text, string key)
        {
            var m = Regex.Match(text ?? "", "(?m)^\\s*" + Regex.Escape(key) + "\\s*=\\s*(.*?)\\s*$");
            return m.Success ? m.Groups[1].Value : "";
        }

        private static string JsonStr(string js, string key)
        {
            var m = Regex.Match(js ?? "", "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : "";
        }

        private static string First(params string[] v) { foreach (var x in v) if (!string.IsNullOrEmpty(x)) return x; return ""; }
        private static string Xml(string s) { return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;"); }
    }
}
