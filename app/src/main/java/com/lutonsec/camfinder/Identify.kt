package com.lutonsec.camfinder

import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.net.URI
import java.nio.charset.Charset

/**
 * Names a device that isn't a camera: Windows computer name (NetBIOS), the title of its web page, its UPnP
 * description (TVs, routers, media boxes) and SNMP sysName. Read-only requests, no passwords.
 * Mirrors Identify.cs in the Windows app.
 */
object Identify {
    fun enrich(d: Device, r: Fingerprint.Result) {
        val info = StringBuilder(d.info)
        if (139 in r.open || 445 in r.open || d.name.isEmpty()) {
            val nb = netbiosName(d.ip, 400)
            if (nb.isNotEmpty()) { if (d.name.isEmpty()) d.name = nb; info.append(" netbios ").append(nb) }
        }
        if (d.upnpLocation.isNotEmpty()) {
            val xml = get(d.upnpLocation, 1500)
            if (xml.isNotEmpty()) {
                val fn = tag(xml, "friendlyName"); val mf = tag(xml, "manufacturer"); val mn = tag(xml, "modelName")
                val num = tag(xml, "modelNumber"); val dt = tag(xml, "deviceType")
                if (d.name.isEmpty() && fn.isNotEmpty()) d.name = fn
                if (d.model.isEmpty() && mn.isNotEmpty()) d.model = (mn + if (num.isNotEmpty() && !mn.contains(num)) " $num" else "").trim()
                if (d.brand.isEmpty() && mf.isNotEmpty()) d.brand = short(mf)
                info.append(' ').append(fn).append(' ').append(mf).append(' ').append(mn).append(' ').append(dt)
            }
        }
        if (r.snmp.isNotEmpty()) {
            info.append(' ').append(r.snmp)
            val sn = Snmp.sysName(d.ip, 300)
            if (sn.isNotEmpty()) { if (d.name.isEmpty()) d.name = sn; info.append(' ').append(sn) }
        }
        var port = Fingerprint.pickWebPort(r.open, d.httpPort)
        if (port in r.open || 80 in r.open) {
            if (port !in r.open || port == 443 || port == 8443) port = 80
            val (title, server) = webTitle(d.ip, port)
            if (title.isNotEmpty()) info.append(" title ").append(title)
            if (server.isNotEmpty()) info.append(" server ").append(server)
            if (d.name.isEmpty() && title.isNotEmpty() && !generic(title)) d.name = trunc(title, 40)
        }
        d.info = info.toString().trim()
    }

    private fun generic(t: String): Boolean {
        val l = t.lowercase()
        return l == "login" || l == "index" || l == "home" || l == "web" || l.startsWith("401") || l.startsWith("403") ||
            l.startsWith("404") || l.contains("loading") || l == "document" || l == "untitled"
    }

    fun netbiosName(ip: String, timeout: Int): String = try {
        DatagramSocket().use { u ->
            u.soTimeout = timeout
            val q = Probes.buildNetbiosStatus()
            u.send(DatagramPacket(q, q.size, InetAddress.getByName(ip), 137))
            val buf = ByteArray(1024); val p = DatagramPacket(buf, buf.size)
            u.receive(p)
            Probes.parseNetbiosStatus(buf.copyOf(p.length))
        }
    } catch (_: Exception) { "" }

    fun webTitle(ip: String, portIn: Int): Pair<String, String> {
        var server = ""; var path = "/"; var port = portIn
        for (hop in 0 until 3) {
            val resp = raw(ip, port, path, 1500)
            if (resp.isEmpty()) return Pair("", server)
            if (server.isEmpty()) server = header(resp, "Server")
            Regex("<title[^>]*>\\s*([^<]{1,120}?)\\s*</title>", RegexOption.IGNORE_CASE).find(resp)?.let {
                return Pair(htmlDecode(it.groupValues[1]).trim(), server)
            }
            var loc = header(resp, "Location")
            if (loc.isEmpty()) {
                Regex("(?:location\\.href|location\\.replace\\(|location\\s*=|url=)\\s*['\"]?([^'\" ;>)]+)", RegexOption.IGNORE_CASE)
                    .find(resp)?.let { loc = it.groupValues[1] }
            }
            if (loc.isEmpty()) return Pair("", server)
            if (loc.startsWith("http", true)) {
                val u = try { URI(loc) } catch (_: Exception) { return Pair("", server) }
                if (u.host != ip) return Pair("", server)
                port = if (u.port > 0) u.port else if (loc.startsWith("https", true)) 443 else 80
                path = (u.rawPath ?: "/").ifEmpty { "/" } + (if (u.rawQuery != null) "?" + u.rawQuery else "")
            } else path = if (loc.startsWith("/")) loc else "/$loc"
        }
        return Pair("", server)
    }

    /** HTTP(S) GET of an absolute URL on the LAN (UPnP descriptions). Returns the body, or "". */
    fun get(url: String, timeout: Int): String {
        val u = try { URI(url) } catch (_: Exception) { return "" }
        val host = u.host ?: return ""
        val port = if (u.port > 0) u.port else if (url.startsWith("https", true)) 443 else 80
        val path = (u.rawPath ?: "/").ifEmpty { "/" } + (if (u.rawQuery != null) "?" + u.rawQuery else "")
        val r = raw(host, port, path, timeout)
        val b = r.indexOf("\r\n\r\n")
        return if (b >= 0) r.substring(b + 4) else ""
    }

    private fun raw(host: String, port: Int, path: String, timeout: Int): String {
        return try {
            // plain HTTP only: Google Play rejects apps that accept any HTTPS certificate
            if (port == 443 || port == 8443) return ""
            val sock = Socket(); sock.connect(InetSocketAddress(host, port), timeout); sock.soTimeout = timeout
            sock.use { s ->
                val out: OutputStream = s.getOutputStream(); val inp: InputStream = s.getInputStream()
                out.write("GET $path HTTP/1.0\r\nHost: $host\r\nUser-Agent: TotalCamFinder\r\nAccept: */*\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII))
                out.flush()
                val ms = ByteArrayOutputStream(); val buf = ByteArray(4096)
                val end = System.currentTimeMillis() + timeout + 500
                while (ms.size() < 32768 && System.currentTimeMillis() < end) {
                    val n = try { inp.read(buf) } catch (_: Exception) { -1 }
                    if (n <= 0) break
                    ms.write(buf, 0, n)
                }
                val all = ms.toByteArray()
                var txt = String(all, Charsets.UTF_8)
                Regex("charset\\s*=\\s*[\"']?(gb2312|gbk|gb18030|big5|shift_jis|euc-kr|windows-125\\d|iso-8859-\\d+)", RegexOption.IGNORE_CASE)
                    .find(txt)?.let { m -> try { txt = String(all, Charset.forName(m.groupValues[1])) } catch (_: Exception) {} }
                txt
            }
        } catch (_: Exception) { "" }
    }

    private fun header(http: String, name: String): String {
        val end = http.indexOf("\r\n\r\n")
        val head = if (end > 0) http.substring(0, end) else http
        return Regex("^$name\\s*:\\s*(.*)$", setOf(RegexOption.IGNORE_CASE, RegexOption.MULTILINE)).find(head)?.groupValues?.get(1)?.trim() ?: ""
    }

    private fun tag(xml: String, name: String): String =
        Regex("<(?:\\w+:)?$name[^>]*>\\s*([^<]*?)\\s*</", RegexOption.IGNORE_CASE).find(xml)?.groupValues?.get(1)?.let { htmlDecode(it).trim() } ?: ""

    private fun htmlDecode(s: String): String =
        s.replace("&amp;", "&").replace("&lt;", "<").replace("&gt;", ">").replace("&quot;", "\"").replace("&#39;", "'").replace("&nbsp;", " ")

    private fun short(maker: String): String =
        trunc(Regex("(?i)[,.]?\\s*(inc|ltd|llc|co|corp|corporation|gmbh|s\\.?p\\.?a|limited|electronics|technology|technologies)\\.?\\b").replace(maker, "").trim(' ', ',', '.'), 20)

    private fun trunc(s: String, n: Int): String {
        val t = s.replace("\r", " ").replace("\n", " ").trim()
        return if (t.length <= n) t else t.substring(0, n) + "…"
    }
}
