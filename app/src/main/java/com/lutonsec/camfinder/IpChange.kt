package com.lutonsec.camfinder

import java.net.InetSocketAddress
import java.net.Socket
import java.net.URLEncoder

/**
 * Change a camera's IP, any brand: the maker's own method first (Hikvision ISAPI, Axis VAPIX, Dahua family CGI,
 * Reolink API), then ONVIF for every other brand. Same logic as the Windows app.
 * A rejected password stops at once (never retried — account lock-out safety).
 * A request that reached the camera but got no answer counts as done: cameras often switch before replying.
 */
object IpChange {
    const val WRONG_PASSWORD = "The camera rejected the user / password — not retried, so the account can't get locked."
    private const val ONVIF_LOGIN_REFUSED = "The camera refused this login over ONVIF. Some brands only allow ONVIF " +
        "for separate ONVIF users — add one in the camera's web page (Open in browser), or change the IP there."

    fun setIp(d: Device, user: String, pass: String, ip: String, mask: String, gw: String): OpResult {
        if (!portOpen(d.ip, port(d), 2500)) return OpResult.bad(L.t("Couldn't reach the camera at {0}.", d.ip))
        val kind = Details.brandKind(d)
        var r: OpResult? = try {
            when (kind) {
                "hik" -> hik(d, user, pass, ip, mask, gw)
                "axis" -> axis(d, user, pass, ip, mask, gw)
                "dahua" -> dahua(d, user, pass, ip, mask, gw)
                else -> if (d.brand.equals("Reolink", true) || d.vendor.contains("Reolink", true)) reolink(d, user, pass, ip, mask, gw) else null
            }
        } catch (e: Exception) { OpResult.bad(e.message ?: "error") }
        if (r != null && (r.ok || r.message == WRONG_PASSWORD)) return r
        // Axis only takes ONVIF from separate ONVIF users, so ONVIF won't rescue an Axis failure — say what Axis said.
        if (kind == "axis" && r != null) return r
        val o = onvif(d, user, pass, ip, mask, gw)
        if (o.ok || r == null) return o
        return OpResult.bad(r.message + L.t("   (ONVIF also failed: ") + o.message + ")")
    }

    private fun doneMsg(ip: String) = "Camera set to $ip. It switches over now — run Find again to see it at the new IP."

    // -1 = the camera dropped the connection (it already switched); success then.
    private fun send(method: String, url: String, u: String, p: String, body: String?, ct: String?): Pair<Int, String> =
        try { Http.send(method, url, u, p, body?.toByteArray(Charsets.UTF_8), ct, 8000) } catch (_: Exception) { -1 to "" }

    private fun hik(d: Device, u: String, p: String, ip: String, mask: String, gw: String): OpResult {
        val body = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<IPAddress xmlns=\"http://www.hikvision.com/ver20/XMLSchema\" version=\"2.0\">" +
            "<ipVersion>v4</ipVersion><addressingType>static</addressingType>" +
            "<ipAddress>$ip</ipAddress><subnetMask>$mask</subnetMask>" +
            "<DefaultGateway><ipAddress>${gw.ifEmpty { ip }}</ipAddress></DefaultGateway></IPAddress>"
        val (st, r) = send("PUT", base(d) + "/ISAPI/System/Network/interfaces/1/ipAddress", u, p, body, "application/xml")
        if (st == -1) return OpResult.good(doneMsg(ip) + L.t(" (It switched before answering.)"))
        if (st == 401) return OpResult.bad(WRONG_PASSWORD)
        if (st != 200) return OpResult.bad(L.t("Hikvision refused the change: HTTP {0} {1}", st, tag(r, "statusString")))
        if (r.contains("rebootRequired", true) || tag(r, "statusCode") == "7") {
            send("PUT", base(d) + "/ISAPI/System/reboot", u, p, "", "application/xml")
            return OpResult.good(L.t("Camera set to {0}. It is restarting to apply it — give it a minute, then run Find again.", ip))
        }
        return OpResult.good(doneMsg(ip))
    }

    private fun axis(d: Device, u: String, p: String, ip: String, mask: String, gw: String): OpResult {
        val prefix = NetUtil.prefixFromMask(mask)
        val done = "Axis camera set to $ip/$prefix. It switches over now — run Find again to see it at the new IP."
        // AXIS OS 10 and newer: network settings API
        val json = "{\"apiVersion\":\"1.0\",\"method\":\"setIPv4AddressConfiguration\",\"params\":{\"deviceName\":\"eth0\"," +
            "\"configurationMode\":\"static\"" + (if (gw.isNotEmpty()) ",\"staticDefaultRouter\":\"$gw\"" else "") +
            ",\"staticAddressConfigurations\":[{\"address\":\"$ip\",\"prefixLength\":$prefix}]}}"
        var (st, r) = send("POST", base(d) + "/axis-cgi/network_settings.cgi", u, p, json, "application/json")
        if (st == -1) return OpResult.good(L.t("{0} (It switched before answering.)", done))
        if (st == 401) return OpResult.bad(WRONG_PASSWORD)
        if (st == 200 && !r.contains("\"error\"")) return OpResult.good(done)
        val why1 = if (st == 200) jsonStr(r, "message") else "HTTP $st"
        // Older AXIS OS: parameter API
        val q = "/axis-cgi/param.cgi?action=update&Network.BootProto=none&Network.IPAddress=${enc(ip)}&Network.SubnetMask=${enc(mask)}" +
            (if (gw.isNotEmpty()) "&Network.DefaultRouter=${enc(gw)}" else "")
        send("GET", base(d) + q, u, p, null, null).let { st = it.first; r = it.second }
        if (st == -1) return OpResult.good(L.t("{0} (It switched before answering.)", done))
        if (st == 401) return OpResult.bad(WRONG_PASSWORD)
        if (st == 200 && r.trim().startsWith("OK", true)) return OpResult.good(done)
        return OpResult.bad(L.t("The Axis camera refused the change ({0}; {1}).", why1.ifEmpty { "network API" }, if (st == 200) r.trim() else "HTTP $st"))
    }

    private fun dahua(d: Device, u: String, p: String, ip: String, mask: String, gw: String): OpResult {
        var ifc = "eth0"
        val (s0, r0) = send("GET", base(d) + "/cgi-bin/configManager.cgi?action=getConfig&name=Network", u, p, null, null)
        if (s0 == 401) return OpResult.bad(WRONG_PASSWORD)
        kv(r0, "table.Network.DefaultInterface").let { if (it.isNotEmpty()) ifc = it }
        val q = "/cgi-bin/configManager.cgi?action=setConfig&Network.$ifc.IPAddress=${enc(ip)}&Network.$ifc.SubnetMask=${enc(mask)}" +
            (if (gw.isNotEmpty()) "&Network.$ifc.DefaultGateway=${enc(gw)}" else "") + L.t("&Network.{0}.DhcpEnable=false", ifc)
        val (st, r) = send("GET", base(d) + q, u, p, null, null)
        if (st == -1) return OpResult.good(doneMsg(ip) + L.t(" (It switched before answering.)"))
        if (st == 401) return OpResult.bad(WRONG_PASSWORD)
        if (st == 200 && r.trim().startsWith("OK", true)) return OpResult.good(doneMsg(ip))
        return OpResult.bad(L.t("The camera refused the change ({0}).", if (st == 200) r.trim() else "HTTP $st"))
    }

    // Reolink's own API (ONVIF is off by default on many Reolink models). Null = not Reolink's API, let ONVIF try.
    private fun reolink(d: Device, u: String, p: String, ip: String, mask: String, gw: String): OpResult? {
        val login = "[{\"cmd\":\"Login\",\"param\":{\"User\":{\"Version\":\"0\",\"userName\":\"${jsonEsc(u)}\",\"password\":\"${jsonEsc(p)}\"}}}]"
        var (st, r) = send("POST", base(d) + "/cgi-bin/api.cgi?cmd=Login", "", "", login, "application/json")
        if (st != 200) return null
        val tok = Regex("\"Token\"\\s*:\\s*\\{[^}]*\"name\"\\s*:\\s*\"([^\"]+)\"").find(r)
            ?: return if (r.contains("\"code\"")) OpResult.bad(WRONG_PASSWORD) else null
        val t = tok.groupValues[1]
        send("POST", base(d) + "/cgi-bin/api.cgi?cmd=GetLocalLink&token=$t", "", "", "[{\"cmd\":\"GetLocalLink\",\"action\":0,\"param\":{}}]", "application/json")
            .let { r = it.second }
        val dns = Regex("\"dns\"\\s*:\\s*(\\{[^}]*\\})").find(r)?.groupValues?.get(1)
            ?: L.t("{\"auto\":0,\"dns1\":\"{0}\",\"dns2\":\"8.8.8.8\"}", gw.ifEmpty { "8.8.8.8" })
        val set = "[{\"cmd\":\"SetLocalLink\",\"action\":0,\"param\":{\"LocalLink\":{\"type\":\"Static\",\"static\":{\"ip\":\"$ip\"," +
            "\"mask\":\"$mask\",\"gateway\":\"${gw.ifEmpty { ip }}\"},\"dns\":$dns}}}]"
        send("POST", base(d) + "/cgi-bin/api.cgi?cmd=SetLocalLink&token=$t", "", "", set, "application/json").let { st = it.first; r = it.second }
        if (st == -1) return OpResult.good(doneMsg(ip) + L.t(" (It switched before answering.)"))
        if (st == 200 && Regex("\"code\"\\s*:\\s*0").containsMatchIn(r)) return OpResult.good(doneMsg(ip))
        return OpResult.bad(L.t("The Reolink camera refused the change ({0}).", if (st == 200) r.trim() else "HTTP $st"))
    }

    // ONVIF: signed with the camera's own clock (a fresh camera may think it's 1970); HTTP Digest on top if asked.
    private fun onvif(d: Device, user: String, pass: String, ip: String, mask: String, gw: String): OpResult {
        val prefix = NetUtil.prefixFromMask(mask)
        val url = if (d.onvifXAddr.isNotEmpty()) Details.rehost(d.onvifXAddr, d) else base(d) + "/onvif/device_service"
        val off = try {
            val (s, r) = Onvif.soap(url, "", "", 0L, "<tds:GetSystemDateAndTime/>")
            if (s == 200) Details.cameraUtc(r)?.let { it - System.currentTimeMillis() } ?: 0L else 0L
        } catch (_: Exception) { 0L }
        fun call(body: String): Pair<Int, String> = try { Onvif.soapAuth(url, user, pass, off, body) } catch (_: Exception) { -1 to "" }

        var (st, r) = call("<tds:GetNetworkInterfaces/>")
        if (st == -1 || st == 0) return OpResult.bad(L.t("Couldn't reach ONVIF on this camera. ONVIF may be turned off — enable it in the camera's web page (Open in browser), or change the IP there."))
        if (isAuthFault(r, st)) return OpResult.bad(ONVIF_LOGIN_REFUSED)
        if (st != 200) return OpResult.bad(L.t("ONVIF isn't answering on this camera ({0}). Enable ONVIF in the camera's web page, or change the IP there.", fault(r, st)))
        val token = Regex("token=\"([^\"]+)\"").find(r)?.groupValues?.get(1) ?: "eth0"

        // Gateway first: once the IP changes the camera stops answering on its old address.
        if (gw.isNotEmpty()) call("<tds:SetNetworkDefaultGateway><tds:IPv4Address>${esc(gw)}</tds:IPv4Address></tds:SetNetworkDefaultGateway>")
        val set = "<tds:SetNetworkInterfaces><tds:InterfaceToken>${esc(token)}</tds:InterfaceToken>" +
            "<tds:NetworkInterface><tt:Enabled>true</tt:Enabled><tt:IPv4><tt:Enabled>true</tt:Enabled>" +
            "<tt:Manual><tt:Address>${esc(ip)}</tt:Address><tt:PrefixLength>$prefix</tt:PrefixLength></tt:Manual>" +
            "<tt:DHCP>false</tt:DHCP></tt:IPv4></tds:NetworkInterface></tds:SetNetworkInterfaces>"
        call(set).let { st = it.first; r = it.second }
        val done = "IP set to $ip/$prefix via ONVIF."
        if (st == -1) return OpResult.good(L.t("{0} It switches over now — run Find again. (It switched before answering.)", done))
        if (isAuthFault(r, st)) return OpResult.bad(ONVIF_LOGIN_REFUSED)
        if (st != 200) return OpResult.bad(L.t("The camera refused the new IP: {0}", fault(r, st)))
        if (Regex("<(?:\\w+:)?RebootNeeded>\\s*true", RegexOption.IGNORE_CASE).containsMatchIn(r)) {
            call("<tds:SystemReboot/>")
            return OpResult.good(L.t("{0} The camera is restarting to apply it — give it a minute, then run Find again.", done))
        }
        return OpResult.good(L.t("{0} Run Find again to see it at the new IP.", done))
    }

    private fun isAuthFault(r: String, st: Int) = st == 401 ||
        (st >= 400 && Regex("NotAuthorized|not authorized|authority failure|Sender not Authorized", RegexOption.IGNORE_CASE).containsMatchIn(r))

    private fun fault(xml: String, st: Int): String = tag(xml, "Text").ifEmpty { tag(xml, "faultstring") }.ifEmpty { "HTTP $st" }

    private fun port(d: Device) = if (d.httpPort > 0) d.httpPort else 80
    private fun base(d: Device): String {
        val p = port(d)
        return (if (p == 443) "https://" else "http://") + d.ip + (if (p == 80 || p == 443) "" else ":$p")
    }
    private fun portOpen(ip: String, port: Int, ms: Int) =
        try { Socket().use { it.connect(InetSocketAddress(ip, port), ms); true } } catch (_: Exception) { false }
    private fun tag(xml: String, local: String): String =
        Regex("<(?:\\w+:)?$local[^>]*>(.*?)</(?:\\w+:)?$local>", setOf(RegexOption.IGNORE_CASE, RegexOption.DOT_MATCHES_ALL))
            .find(xml)?.groupValues?.get(1)?.trim() ?: ""
    private fun kv(text: String, key: String): String =
        Regex("^" + Regex.escape(key) + "=(.*)$", RegexOption.MULTILINE).find(text)?.groupValues?.get(1)?.trim() ?: ""
    private fun jsonStr(js: String, key: String): String =
        Regex("\"" + Regex.escape(key) + "\"\\s*:\\s*\"([^\"]*)\"").find(js)?.groupValues?.get(1) ?: ""
    private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")
    private fun esc(s: String) = s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;")
    private fun jsonEsc(s: String) = s.replace("\\", "\\\\").replace("\"", "\\\"")
}
