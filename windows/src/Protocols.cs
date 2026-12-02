using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CamFinder
{
    /// <summary>Result of a config/reset operation, surfaced to the UI.</summary>
    public class OpResult
    {
        public bool Ok;
        public string Message = "";
        public static OpResult Good(string m) { return new OpResult { Ok = true, Message = m }; }
        public static OpResult Bad(string m) { return new OpResult { Ok = false, Message = m }; }
    }

    /// <summary>Minimal HTTP client with Basic/Digest auth, used for Hikvision ISAPI and ONVIF SOAP.</summary>
    public static class Http
    {
        static Http()
        {
            // LAN installer tool: accept self-signed camera certs and modern TLS.
            try { ServicePointManager.ServerCertificateValidationCallback = delegate { return true; }; } catch { }
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls; } catch { }
        }

        public static string Send(string method, string url, string user, string pass,
                                  string body, string contentType, int timeoutMs, out int status)
        {
            status = 0;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowWriteStreamBuffering = true;    // so the body can be resent after a 401 challenge
            req.KeepAlive = false;
            req.UserAgent = "CameraFinder";
            if (!string.IsNullOrEmpty(user))
            {
                var cache = new CredentialCache();
                var nc = new NetworkCredential(user, pass);
                try { cache.Add(new Uri(url), "Digest", nc); } catch { }
                try { cache.Add(new Uri(url), "Basic", nc); } catch { }
                req.Credentials = cache;
                req.PreAuthenticate = true;
            }
            if (body != null)
            {
                byte[] b = Encoding.UTF8.GetBytes(body);
                req.ContentType = contentType ?? "text/xml; charset=utf-8";
                req.ContentLength = b.Length;
                using (var rs = req.GetRequestStream()) rs.Write(b, 0, b.Length);
            }
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    status = (int)resp.StatusCode;
                    using (var sr = new StreamReader(resp.GetResponseStream())) return sr.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                var hr = wex.Response as HttpWebResponse;
                if (hr != null)
                {
                    status = (int)hr.StatusCode;
                    try { using (var sr = new StreamReader(hr.GetResponseStream())) return sr.ReadToEnd(); }
                    catch { return ""; }
                }
                throw;
            }
        }
    }

    public static class MaskUtil
    {
        public static int PrefixLength(string mask)
        {
            try
            {
                uint m = NetUtil.IpToUint(IPAddress.Parse(mask));
                // count set bits regardless of endianness
                int c = 0; while (m != 0) { c += (int)(m & 1); m >>= 1; } return c;
            }
            catch { return 24; }
        }
        public static string FromPrefix(int prefix)
        {
            uint m = prefix >= 32 ? 0xFFFFFFFF : (prefix <= 0 ? 0 : (0xFFFFFFFF << (32 - prefix)));
            return string.Format("{0}.{1}.{2}.{3}", (m >> 24) & 0xFF, (m >> 16) & 0xFF, (m >> 8) & 0xFF, m & 0xFF);
        }
    }

    /// <summary>
    /// ONVIF over SOAP with WS-Security UsernameToken digest. This is the universal path: Axis, Hanwha,
    /// Uniview, Bosch, Avigilon, Vivotek, Dahua, Honeywell (Dahua OEM) and Hikvision all speak it.
    /// </summary>
    public static class Onvif
    {
        private const string NS_S = "http://www.w3.org/2003/05/soap-envelope";
        private const string NS_TDS = "http://www.onvif.org/ver10/device/wsdl";
        private const string NS_TT = "http://www.onvif.org/ver10/schema";

        public static string ServiceUrl(Device d)
        {
            if (!string.IsNullOrEmpty(d.OnvifXAddr)) return d.OnvifXAddr;
            return "http://" + d.Ip + "/onvif/device_service";
        }

        private static string Header(string user, string pass) { return Header(user, pass, TimeSpan.Zero); }

        // clockOffset = camera time − PC time. ONVIF rejects a login whose timestamp is far from the camera's
        // own clock, and a fresh camera often still thinks it's 1970 — so we sign with the camera's time.
        private static string Header(string user, string pass, TimeSpan clockOffset)
        {
            if (string.IsNullOrEmpty(user)) return "";
            var rnd = new byte[16]; new Random().NextBytes(rnd);
            string nonceB64 = Convert.ToBase64String(rnd);
            string created = (DateTime.UtcNow + clockOffset).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
            byte[] createdB = Encoding.UTF8.GetBytes(created);
            byte[] passB = Encoding.UTF8.GetBytes(pass ?? "");
            byte[] cat = new byte[rnd.Length + createdB.Length + passB.Length];
            Buffer.BlockCopy(rnd, 0, cat, 0, rnd.Length);
            Buffer.BlockCopy(createdB, 0, cat, rnd.Length, createdB.Length);
            Buffer.BlockCopy(passB, 0, cat, rnd.Length + createdB.Length, passB.Length);
            string digest;
            using (var sha = SHA1.Create()) digest = Convert.ToBase64String(sha.ComputeHash(cat));
            return
"<s:Header><Security s:mustUnderstand=\"1\" xmlns=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\">" +
"<UsernameToken><Username>" + Esc(user) + "</Username>" +
"<Password Type=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest\">" + digest + "</Password>" +
"<Nonce EncodingType=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary\">" + nonceB64 + "</Nonce>" +
"<Created xmlns=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\">" + created + "</Created>" +
"</UsernameToken></Security></s:Header>";
        }

        private static string Envelope(string user, string pass, string bodyInner) { return Envelope(user, pass, bodyInner, TimeSpan.Zero); }

        private static string Envelope(string user, string pass, string bodyInner, TimeSpan clockOffset)
        {
            return
"<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
"<s:Envelope xmlns:s=\"" + NS_S + "\" xmlns:tds=\"" + NS_TDS + "\" xmlns:tt=\"" + NS_TT + "\">" +
Header(user, pass, clockOffset) +
"<s:Body>" + bodyInner + "</s:Body></s:Envelope>";
        }

        // camera time − PC time, per camera, remembered for 5 minutes. A fresh camera often still thinks it's 1970,
        // and ONVIF rejects logins whose timestamp is far from the camera's own clock.
        private static readonly Dictionary<string, KeyValuePair<DateTime, TimeSpan>> _clock = new Dictionary<string, KeyValuePair<DateTime, TimeSpan>>();
        private static TimeSpan ClockOffset(Device d)
        {
            lock (_clock)
            {
                KeyValuePair<DateTime, TimeSpan> c;
                if (_clock.TryGetValue(d.Ip, out c) && (DateTime.UtcNow - c.Key).TotalMinutes < 5) return c.Value;
            }
            TimeSpan off = TimeSpan.Zero;
            try
            {
                int st;
                string r = Http.Send("POST", ServiceUrl(d), null, null, Envelope(null, null, "<tds:GetSystemDateAndTime/>"),
                                     "application/soap+xml; charset=utf-8", 5000, out st);
                DateTime cam;
                if (st == 200 && Details.TryCameraUtc(r, out cam)) off = cam - DateTime.UtcNow;
            }
            catch { }
            lock (_clock) _clock[d.Ip] = new KeyValuePair<DateTime, TimeSpan>(DateTime.UtcNow, off);
            return off;
        }

        /// <summary>SOAP call to any ONVIF service URL (device or media), signed with the camera's clock.
        /// Declares the device (tds), media (trt) and schema (tt) namespaces.</summary>
        public static string Soap(string url, string user, string pass, TimeSpan clockOffset, string bodyInner, out int status)
        {
            string env =
"<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
"<s:Envelope xmlns:s=\"" + NS_S + "\" xmlns:tds=\"" + NS_TDS + "\" xmlns:tt=\"" + NS_TT + "\" xmlns:trt=\"http://www.onvif.org/ver10/media/wsdl\">" +
Header(user, pass, clockOffset) +
"<s:Body>" + bodyInner + "</s:Body></s:Envelope>";
            return Http.Send("POST", url, null, null, env, "application/soap+xml; charset=utf-8", 6000, out status);
        }

        private static string Call(Device d, string user, string pass, string bodyInner, out int status)
        {
            TimeSpan off = string.IsNullOrEmpty(user) ? TimeSpan.Zero : ClockOffset(d);
            return Http.Send("POST", ServiceUrl(d), null, null, Envelope(user, pass, bodyInner, off),
                             "application/soap+xml; charset=utf-8", 8000, out status);
        }

        public static OpResult GetInfo(Device d, string user, string pass)
        {
            try
            {
                int st; string r = Call(d, user, pass, "<tds:GetDeviceInformation/>", out st);
                if (st == 200)
                {
                    d.Model = First(Tag(r, "Model"), d.Model);
                    d.Serial = First(Tag(r, "SerialNumber"), d.Serial);
                    string man = Tag(r, "Manufacturer");
                    return OpResult.Good(man + " " + d.Model + " (fw " + Tag(r, "FirmwareVersion") + ")");
                }
                return OpResult.Bad(Fault(r, st));
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        public static OpResult SetIp(Device d, string user, string pass, string ip, string mask, string gw)
        {
            try
            {
                int st;
                string r = Call(d, user, pass, "<tds:GetNetworkInterfaces/>", out st);
                string token = AttrToken(r);
                if (string.IsNullOrEmpty(token)) token = "eth0";
                int prefix = MaskUtil.PrefixLength(mask);
                string set =
"<tds:SetNetworkInterfaces><tds:InterfaceToken>" + Esc(token) + "</tds:InterfaceToken>" +
"<tds:NetworkInterface><tt:Enabled>true</tt:Enabled>" +
"<tt:IPv4><tt:Enabled>true</tt:Enabled>" +
"<tt:Manual><tt:Address>" + Esc(ip) + "</tt:Address><tt:PrefixLength>" + prefix + "</tt:PrefixLength></tt:Manual>" +
"<tt:DHCP>false</tt:DHCP></tt:IPv4></tds:NetworkInterface></tds:SetNetworkInterfaces>";
                r = Call(d, user, pass, set, out st);
                if (st != 200) return OpResult.Bad("Set IP failed: " + Fault(r, st));
                if (!string.IsNullOrEmpty(gw))
                {
                    int st2;
                    Call(d, user, pass, "<tds:SetNetworkDefaultGateway><tds:IPv4Address>" + Esc(gw) +
                                        "</tds:IPv4Address></tds:SetNetworkDefaultGateway>", out st2);
                }
                return OpResult.Good("IP set to " + ip + "/" + prefix + " via ONVIF. The camera may reboot to apply.");
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        public static OpResult FactoryReset(Device d, string user, string pass, bool hard)
        {
            try
            {
                int st;
                string r = Call(d, user, pass, "<tds:SetSystemFactoryDefault><tds:FactoryDefault>" +
                                (hard ? "Hard" : "Soft") + "</tds:FactoryDefault></tds:SetSystemFactoryDefault>", out st);
                return st == 200 ? OpResult.Good("Factory reset sent (" + (hard ? "hard" : "soft") + "). Camera is resetting.")
                                 : OpResult.Bad(Fault(r, st));
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        public static OpResult Reboot(Device d, string user, string pass)
        {
            try { int st; string r = Call(d, user, pass, "<tds:SystemReboot/>", out st);
                  return st == 200 ? OpResult.Good("Reboot sent.") : OpResult.Bad(Fault(r, st)); }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        private static string AttrToken(string xml)
        {
            var m = Regex.Match(xml, "token=\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : "";
        }
        private static string Fault(string xml, int st)
        {
            string reason = Tag(xml, "Text");
            if (string.IsNullOrEmpty(reason)) reason = Tag(xml, "faultstring");
            return string.IsNullOrEmpty(reason) ? ("HTTP " + st) : reason;
        }
        private static string Tag(string xml, string local)
        {
            var m = Regex.Match(xml, "<(?:\\w+:)?" + local + "[^>]*>(.*?)</(?:\\w+:)?" + local + ">",
                                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }
        private static string First(params string[] v) { foreach (var x in v) if (!string.IsNullOrEmpty(x)) return x; return ""; }
        private static string Esc(string s) { return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;"); }
    }

    /// <summary>Hikvision (and Hik-OEM) native path over ISAPI/HTTP digest — faster and richer than ONVIF.</summary>
    public static class Hik
    {
        public static OpResult GetInfo(Device d, string user, string pass)
        {
            try
            {
                int st; string r = Http.Send("GET", Url(d, "/ISAPI/System/deviceInfo"), user, pass, null, null, 7000, out st);
                if (st == 200)
                {
                    d.Model = First(Tag(r, "model"), d.Model);
                    d.Serial = First(Tag(r, "serialNumber"), d.Serial);
                    return OpResult.Good(Tag(r, "deviceName") + " " + d.Model + " fw " + Tag(r, "firmwareVersion"));
                }
                return OpResult.Bad("HTTP " + st);
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        public static OpResult SetIp(Device d, string user, string pass, string ip, string mask, string gw)
        {
            try
            {
                string body =
"<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
"<IPAddress xmlns=\"http://www.hikvision.com/ver20/XMLSchema\" version=\"2.0\">" +
"<ipVersion>v4</ipVersion><addressingType>static</addressingType>" +
"<ipAddress>" + ip + "</ipAddress><subnetMask>" + mask + "</subnetMask>" +
"<DefaultGateway><ipAddress>" + (string.IsNullOrEmpty(gw) ? ip : gw) + "</ipAddress></DefaultGateway>" +
"</IPAddress>";
                int st; string r = Http.Send("PUT", Url(d, "/ISAPI/System/Network/interfaces/1/ipAddress"),
                                             user, pass, body, "application/xml", 8000, out st);
                return st == 200 ? OpResult.Good("IP set to " + ip + " via Hikvision ISAPI.")
                                 : OpResult.Bad("ISAPI set IP: HTTP " + st + " " + Tag(r, "statusString"));
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        /// <summary>mode "full" resets everything incl. the admin password; "basic" keeps network settings.</summary>
        public static OpResult FactoryReset(Device d, string user, string pass, bool full)
        {
            try
            {
                int st; string r = Http.Send("PUT", Url(d, "/ISAPI/System/factoryReset?mode=" + (full ? "full" : "basic")),
                                             user, pass, "", "application/xml", 8000, out st);
                return st == 200 ? OpResult.Good("Factory reset (" + (full ? "full" : "basic") + ") sent.")
                                 : OpResult.Bad("HTTP " + st + " " + Tag(r, "statusString"));
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        public static OpResult Reboot(Device d, string user, string pass)
        {
            try { int st; Http.Send("PUT", Url(d, "/ISAPI/System/reboot"), user, pass, "", "application/xml", 8000, out st);
                  return st == 200 ? OpResult.Good("Reboot sent.") : OpResult.Bad("HTTP " + st); }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        private static string Url(Device d, string path)
        {
            int port = d.HttpPort > 0 ? d.HttpPort : 80;
            string scheme = (port == 443) ? "https" : "http";
            string host = (port == 80 || port == 443) ? d.Ip : d.Ip + ":" + port;
            return scheme + "://" + host + path;
        }
        private static string Tag(string xml, string local)
        {
            var m = Regex.Match(xml, "<(?:\\w+:)?" + local + "[^>]*>(.*?)</(?:\\w+:)?" + local + ">",
                                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }
        private static string First(params string[] v) { foreach (var x in v) if (!string.IsNullOrEmpty(x)) return x; return ""; }
    }
}
