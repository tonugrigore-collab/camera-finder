package com.lutonsec.camfinder

import java.net.InetSocketAddress
import java.net.Socket
import java.net.URLEncoder
import java.util.Calendar
import java.util.TimeZone

/**
 * Uses the camera password to read Model, Serial, number of heads (video channels) and, per head, the
 * camera's own snapshot and RTSP addresses.
 *
 * ONVIF is the universal path (any ONVIF camera: Hanwha, Avigilon, Bosch, Vivotek, Uniview, Dahua,
 * Honeywell, Hikvision…). Native paths run first for brands that often switch ONVIF off or keep it on
 * separate users: Hikvision (ISAPI), Dahua family (CGI), Axis (VAPIX), Uniview (LAPI), Hanwha (SUNAPI).
 *
 * Lock-out safety: Hikvision/Dahua lock an account after a few wrong passwords, so the first rejection
 * stops all further logins to that camera with those credentials (Device.authFailedCreds).
 */
object Details {
    const val MAX_HEADS = 16

    fun looksLikeCamera(d: Device): Boolean {
        val t = d.type.lowercase()
        if (t.contains("camera") || t.contains("nvr") || t.contains("dvr")) return true
        if (d.onvifXAddr.isNotEmpty()) return true
        val s = d.source
        if (s.contains("ONVIF") || s.contains("SADP") || s.contains("Dahua") || s.contains("DVRIP") || s.contains("Xiongmai")) return true
        return brandKind(d).isNotEmpty()
    }

    fun brandKind(d: Device): String {
        val b = (d.brand + " " + d.vendor).lowercase()
        return when {
            b.contains("hikvision") || b.contains("hilook") || b.contains("ezviz") -> "hik"
            b.contains("axis") -> "axis"
            b.contains("dahua") || b.contains("honeywell") || b.contains("amcrest") || b.contains("lorex") || b.contains("alerton") -> "dahua"
            b.contains("uniview") -> "uniview"
            b.contains("hanwha") || b.contains("wisenet") || b.contains("samsung techwin") -> "hanwha"
            else -> ""
        }
    }

    fun creds(user: String, pass: String) = "$user\n$pass"

    /** Fill model / serial / heads / per-head URIs. Safe to call repeatedly (skips repeats). */
    fun fill(d: Device, user: String, pass: String) {
        if (user.isEmpty()) return
        val c = creds(user, pass)
        if (d.authFailedCreds == c || d.detailsCreds == c) return
        d.detailsCreds = c
        if (!portOpen(d.ip, httpPort(d), 1500)) return

        val kind = brandKind(d)
        val native = try {
            when (kind) {
                "hik" -> hikFill(d, user, pass)
                "dahua" -> dahuaFill(d, user, pass)
                "axis" -> axisFill(d, user, pass)
                "uniview" -> univiewFill(d, user, pass)
                "hanwha" -> hanwhaFill(d, user, pass)
                else -> 0
            }
        } catch (_: Exception) { 0 }
        if (native == -1) { d.authFailedCreds = c; return }

        // Hikvision, Dahua and Axis native APIs already gave everything (Axis ONVIF needs separate ONVIF
        // users, Hik often has ONVIF off) — don't spend extra logins on ONVIF there.
        val skipOnvif = native == 1 && (kind == "hik" || kind == "dahua" || kind == "axis")
        if (!skipOnvif) {
            val ov = try { onvifFill(d, user, pass) } catch (_: Exception) { 0 }
            if (ov == -1 && native != 1) { d.authFailedCreds = c; return }
        }
        if (d.heads == 0 && (d.model.isNotEmpty() || d.serial.isNotEmpty())) d.heads = 1
    }

    // ---- per-head addresses used by the report ----

    fun headSnapshotUrls(d: Device, h: Int): List<String> {
        val l = ArrayList<String>()
        d.snapshotUris.getOrNull(h - 1)?.let { if (it.isNotEmpty()) l.add(it) }
        val b = base(d)
        when (brandKind(d)) {
            "hik" -> l.add("$b/ISAPI/Streaming/channels/${h}01/picture")
            "dahua" -> l.add("$b/cgi-bin/snapshot.cgi?channel=$h")
            "axis" -> l.add("$b/axis-cgi/jpg/image.cgi?camera=$h")
            "uniview" -> l.add("$b/LAPI/V1.0/Channels/${h - 1}/Media/Video/Streams/0/Snapshot")
            "hanwha" -> l.add("$b/stw-cgi/video.cgi?msubmenu=snapshot&action=view&Channel=${h - 1}")
        }
        return l
    }

    // ---- native APIs ----

    private fun hikFill(d: Device, u: String, p: String): Int {
        val (st, r) = get(d, "/ISAPI/System/deviceInfo", u, p)
        if (st == 401) return -1
        if (st != 200) return 0
        tag(r, "model").let { if (it.isNotEmpty()) d.model = it }
        tag(r, "serialNumber").let { if (it.isNotEmpty()) d.serial = it }
        val type = tag(r, "deviceType").uppercase()
        var n = 0
        if (type.contains("NVR") || type.contains("DVR")) {
            d.type = if (type.contains("DVR")) "DVR" else "NVR"
            val (s2, r2) = get(d, "/ISAPI/ContentMgmt/InputProxy/channels", u, p)
            if (s2 == 200) n = Regex("<InputProxyChannel[\\s>]").findAll(r2).count()
        }
        if (n == 0) {
            val (s3, r3) = get(d, "/ISAPI/System/Video/inputs/channels", u, p)
            if (s3 == 200) n = Regex("<VideoInputChannel[\\s>]").findAll(r3).count()
        }
        d.heads = maxOf(d.heads, maxOf(1, n))
        return 1
    }

    private fun dahuaFill(d: Device, u: String, p: String): Int {
        val (st, r) = get(d, "/cgi-bin/magicBox.cgi?action=getSerialNo", u, p)
        if (st == 401) return -1
        if (st != 200) return 0
        kv(r, "sn").let { if (it.isNotEmpty()) d.serial = it }
        val (s2, r2) = get(d, "/cgi-bin/magicBox.cgi?action=getDeviceType", u, p)
        if (s2 == 200) kv(r2, "type").let { if (it.isNotEmpty()) d.model = it }
        val (s3, r3) = get(d, "/cgi-bin/devVideoInput.cgi?action=getCollect", u, p)
        val n = if (s3 == 200) kv(r3, "result").toIntOrNull() ?: 0 else 0
        d.heads = maxOf(d.heads, maxOf(1, n))
        return 1
    }

    private fun axisFill(d: Device, u: String, p: String): Int {
        val (st, r) = get(d, "/axis-cgi/param.cgi?action=list&group=root.Brand,root.Properties.System", u, p)
        if (st == 401) return -1
        if (st != 200 || !r.contains("root.")) return 0
        val m = kv(r, "root.Brand.ProdNbr").ifEmpty { kv(r, "root.Brand.ProdShortName") }
        if (m.isNotEmpty()) d.model = m
        kv(r, "root.Properties.System.SerialNumber").let { if (it.isNotEmpty()) d.serial = it }
        if (d.brand.isEmpty()) d.brand = "Axis"
        val (s2, r2) = get(d, "/axis-cgi/param.cgi?action=list&group=root.ImageSource", u, p)
        val n = if (s2 == 200) Regex("root\\.ImageSource\\.I(\\d+)\\.").findAll(r2).map { it.groupValues[1] }.toSet().size else 0
        d.heads = maxOf(d.heads, maxOf(1, n))
        return 1
    }

    private fun univiewFill(d: Device, u: String, p: String): Int {
        val (st, r) = get(d, "/LAPI/V1.0/System/DeviceInfo", u, p)
        if (st == 401) return -1
        if (st != 200) return 0
        val m = jsonStr(r, "DeviceModel"); if (m.isNotEmpty()) d.model = m
        val sn = jsonStr(r, "SerialNumber"); if (sn.isNotEmpty()) d.serial = sn
        return if (m.isNotEmpty() || sn.isNotEmpty()) 1 else 0
    }

    private fun hanwhaFill(d: Device, u: String, p: String): Int {
        val (st, r) = get(d, "/stw-cgi/system.cgi?msubmenu=deviceinfo&action=view", u, p)
        if (st == 401) return -1
        if (st != 200) return 0
        val m = kv(r, "Model"); if (m.isNotEmpty()) d.model = m
        val sn = kv(r, "SerialNumber"); if (sn.isNotEmpty()) d.serial = sn
        return if (m.isNotEmpty() || sn.isNotEmpty()) 1 else 0
    }

    // ---- ONVIF (universal) ----

    private fun onvifFill(d: Device, user: String, pass: String): Int {
        val devUrl = if (d.onvifXAddr.isNotEmpty()) rehost(d.onvifXAddr, d) else base(d) + "/onvif/device_service"

        // 1) camera clock — no login; also tells us ONVIF is there at all
        var (st, r) = Onvif.soap(devUrl, "", "", 0L, "<tds:GetSystemDateAndTime/>")
        if (st != 200) return 0
        val off = cameraUtcMs(r)?.let { it - System.currentTimeMillis() } ?: 0L

        // 2) model / serial / maker
        Onvif.soap(devUrl, user, pass, off, "<tds:GetDeviceInformation/>").let { st = it.first; r = it.second }
        if (isAuthFail(r, st)) return -1
        if (st == 200) {
            if (d.model.isEmpty()) d.model = tag(r, "Model")
            if (d.serial.isEmpty()) d.serial = tag(r, "SerialNumber")
            val man = tag(r, "Manufacturer")
            if (d.brand.isEmpty() && man.isNotEmpty()) d.brand = shortBrand(man)
        }

        // 3) media service address
        Onvif.soap(devUrl, user, pass, off, "<tds:GetCapabilities><tds:Category>Media</tds:Category></tds:GetCapabilities>")
            .let { st = it.first; r = it.second }
        val mm = Regex("<(?:\\w+:)?Media\\b[^>]*>.*?<(?:\\w+:)?XAddr>\\s*(.*?)\\s*</", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE)).find(r)
            ?: return 1
        val mediaUrl = rehost(unescape(mm.groupValues[1]), d)

        // 4) profiles → one per video source = one per head
        Onvif.soap(mediaUrl, user, pass, off, "<trt:GetProfiles/>").let { st = it.first; r = it.second }
        if (st != 200) return 1
        val heads = ArrayList<String>()
        val seen = HashSet<String>()
        for (pm in Regex("<(?:\\w+:)?Profiles\\b([^>]*)>(.*?)</(?:\\w+:)?Profiles>", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE)).findAll(r)) {
            val tok = Regex("token=\"([^\"]+)\"").find(pm.groupValues[1])?.groupValues?.get(1) ?: continue
            val src = tag(pm.groupValues[2], "SourceToken")
            if (src.isEmpty()) continue
            if (seen.add(src)) heads.add(tok)
        }
        if (heads.isEmpty()) return 1
        d.heads = maxOf(d.heads, heads.size)

        val snaps = ArrayList<String>(); val streams = ArrayList<String>()
        for ((i, tok) in heads.withIndex()) {
            if (i >= MAX_HEADS) break
            var su = ""; var ru = ""
            try {
                val (s1, r1) = Onvif.soap(mediaUrl, user, pass, off, "<trt:GetSnapshotUri><trt:ProfileToken>${xml(tok)}</trt:ProfileToken></trt:GetSnapshotUri>")
                if (s1 == 200) su = rehost(unescape(tag(r1, "Uri")), d)
            } catch (_: Exception) {}
            try {
                val (s2, r2) = Onvif.soap(mediaUrl, user, pass, off,
                    "<trt:GetStreamUri><trt:StreamSetup><tt:Stream>RTP-Unicast</tt:Stream><tt:Transport><tt:Protocol>RTSP</tt:Protocol></tt:Transport></trt:StreamSetup>" +
                    "<trt:ProfileToken>${xml(tok)}</trt:ProfileToken></trt:GetStreamUri>")
                if (s2 == 200) ru = rehost(unescape(tag(r2, "Uri")), d)
            } catch (_: Exception) {}
            snaps.add(su); streams.add(ru)
        }
        d.snapshotUris = snaps; d.streamUris = streams
        return 1
    }

    private fun isAuthFail(r: String, st: Int): Boolean =
        st == 401 || (st >= 400 && Regex("NotAuthorized|not authorized|authority failure|Sender not Authorized", RegexOption.IGNORE_CASE).containsMatchIn(r))

    fun cameraUtc(r: String): Long? = cameraUtcMs(r)

    private fun cameraUtcMs(r: String): Long? {
        val b = Regex("<(?:\\w+:)?UTCDateTime>(.*?)</(?:\\w+:)?UTCDateTime>", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE)).find(r)
            ?: return null
        val x = b.groupValues[1]
        val y = tag(x, "Year").toIntOrNull() ?: return null
        val mo = tag(x, "Month").toIntOrNull() ?: return null
        val da = tag(x, "Day").toIntOrNull() ?: return null
        val cal = Calendar.getInstance(TimeZone.getTimeZone("UTC"))
        cal.clear()
        cal.set(y, mo - 1, da, tag(x, "Hour").toIntOrNull() ?: 0, tag(x, "Minute").toIntOrNull() ?: 0, tag(x, "Second").toIntOrNull() ?: 0)
        return cal.timeInMillis
    }

    private fun shortBrand(man: String): String {
        val m = man.lowercase()
        return when {
            m.contains("hikvision") -> "Hikvision"; m.contains("dahua") -> "Dahua"; m.contains("axis") -> "Axis"
            m.contains("hanwha") || m.contains("samsung") -> "Hanwha"; m.contains("uniview") -> "Uniview"
            m.contains("avigilon") -> "Avigilon"; m.contains("bosch") -> "Bosch"; m.contains("vivotek") -> "Vivotek"
            m.contains("honeywell") -> "Honeywell"
            else -> man.trim()
        }
    }

    // ---- helpers ----

    private fun httpPort(d: Device) = if (d.httpPort > 0) d.httpPort else 80

    private fun base(d: Device): String {
        val port = httpPort(d)
        return (if (port == 443) "https://" else "http://") + d.ip + (if (port == 80 || port == 443) "" else ":$port")
    }

    private fun get(d: Device, path: String, u: String, p: String): Pair<Int, String> =
        try { Http.send("GET", base(d) + path, u, p, null, null, 6000) } catch (_: Exception) { 0 to "" }

    // Cameras sometimes report a stale IP or a hostname — always talk to the IP we found.
    fun rehost(url: String, d: Device): String {
        if (url.isEmpty()) return ""
        return Regex("^(\\w+://)(?:[^@/]*@)?(\\[[^\\]]*\\]|[^/:?]+)").replace(url) { it.groupValues[1] + d.ip }
    }

    private fun portOpen(ip: String, port: Int, ms: Int): Boolean =
        try { Socket().use { it.connect(InetSocketAddress(ip, port), ms); true } } catch (_: Exception) { false }

    private fun tag(xml: String, local: String): String =
        Regex("<(?:\\w+:)?$local(?:\\s[^>]*)?>(.*?)</(?:\\w+:)?$local>", setOf(RegexOption.IGNORE_CASE, RegexOption.DOT_MATCHES_ALL))
            .find(xml)?.groupValues?.get(1)?.trim() ?: ""

    private fun kv(text: String, key: String): String =
        Regex("(?m)^\\s*" + Regex.escape(key) + "\\s*=\\s*(.*?)\\s*$").find(text)?.groupValues?.get(1) ?: ""

    private fun jsonStr(js: String, key: String): String =
        Regex("\"" + Regex.escape(key) + "\"\\s*:\\s*\"([^\"]*)\"").find(js)?.groupValues?.get(1) ?: ""

    private fun unescape(s: String) = s.replace("&amp;", "&").replace("&lt;", "<").replace("&gt;", ">").replace("&quot;", "\"").replace("&apos;", "'")
    private fun xml(s: String) = s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;")

    @Suppress("unused") private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")
}
