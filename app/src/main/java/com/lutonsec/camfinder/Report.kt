package com.lutonsec.camfinder

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.Base64
import java.io.ByteArrayOutputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * Device report: pick columns and devices, build CSV (Excel) or a printable HTML report.
 * The HTML report can include a small snapshot of what each camera sees (HTTP snapshot URLs, with Digest/Basic).
 * Column and format choices are remembered while the app is open.
 */
object Report {
    const val SNAP = "Snapshot (HTML report only)"

    val COLS = listOf(SNAP, "IP", "Vendor (from MAC)", "Brand", "Type", "Model", "Name", "MAC",
                      "Web port", "Found by", "Status", "Serial", "Subnet mask", "Gateway")
    val colChecked = booleanArrayOf(true, true, true, true, false, true, true, true,
                                    false, false, false, false, false, false)
    var lastHtml = true

    fun value(d: Device, col: String): String = when (col) {
        "IP" -> d.ip
        "Vendor (from MAC)" -> d.vendor
        "Brand" -> d.brand
        "Type" -> d.type
        "Model" -> d.model
        "Name" -> d.name
        "MAC" -> d.mac
        "Web port" -> d.httpPort.toString()
        "Found by" -> d.source
        "Status" -> if (d.activated) "Active" else "Needs activation"
        "Serial" -> d.serial
        "Subnet mask" -> d.mask
        "Gateway" -> d.gateway
        else -> ""
    }

    fun ipSortKey(ip: String): Long = try { NetUtil.ipToInt(ip).toLong() and 0xFFFFFFFFL } catch (_: Exception) { Long.MAX_VALUE }

    fun fileName(html: Boolean): String =
        "CameraFinder-report-" + SimpleDateFormat("yyyyMMdd-HHmm", Locale.US).format(Date()) + if (html) ".html" else ".csv"

    // ---- CSV ----
    fun csv(cols: List<String>, devs: List<Device>): String {
        val sb = StringBuilder()
        sb.append(cols.joinToString(",") { csvCell(it) }).append("\r\n")
        for (d in devs) sb.append(cols.joinToString(",") { csvCell(value(d, it)) }).append("\r\n")
        return sb.toString()
    }

    private fun csvCell(s: String): String =
        if (s.contains(',') || s.contains('"') || s.contains('\n') || s.contains('\r')) "\"" + s.replace("\"", "\"\"") + "\"" else s

    // ---- HTML ----
    fun html(cols: List<String>, devs: List<Device>, snaps: Map<String, String>?): String {
        val sb = StringBuilder()
        sb.append("<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
        sb.append("<title>Camera Finder report</title><style>")
        sb.append("body{font-family:Segoe UI,Roboto,Arial,sans-serif;margin:24px;color:#1a1a1a}")
        sb.append("h1{font-size:19px;margin:0 0 2px}.sub{color:#666;font-size:12px;margin-bottom:16px}")
        sb.append("table{border-collapse:collapse;width:100%;font-size:12px}")
        sb.append("th,td{border:1px solid #ccc;padding:5px 8px;text-align:left;vertical-align:middle}")
        sb.append("th{background:#f2f4f7}tr:nth-child(even) td{background:#fafbfc}")
        sb.append("td.snap{width:210px;padding:4px}td.snap img{width:200px;display:block;border-radius:3px}")
        sb.append("td.nosnap{color:#999;text-align:center}")
        sb.append("tr{page-break-inside:avoid}@media print{body{margin:10px}}</style></head><body>")
        sb.append("<h1>Camera Finder — device report</h1>")
        val now = SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.US).format(Date())
        sb.append("<div class=\"sub\">").append(esc(now)).append(" · ").append(devs.size)
            .append(if (devs.size == 1) " device" else " devices").append("</div>")
        sb.append("<table><thead><tr>")
        for (c in cols) sb.append("<th>").append(esc(if (c == SNAP) "Snapshot" else c)).append("</th>")
        sb.append("</tr></thead><tbody>")
        for (d in devs) {
            sb.append("<tr>")
            for (c in cols) {
                if (c == SNAP) {
                    val b64 = snaps?.get(d.key)
                    if (b64 != null) sb.append("<td class=\"snap\"><img alt=\"").append(esc(d.ip))
                        .append("\" src=\"data:image/jpeg;base64,").append(b64).append("\"></td>")
                    else sb.append("<td class=\"snap nosnap\">—</td>")
                } else sb.append("<td>").append(esc(value(d, c))).append("</td>")
            }
            sb.append("</tr>")
        }
        sb.append("</tbody></table></body></html>")
        return sb.toString()
    }

    private fun esc(s: String) = s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;")

    // ---- Snapshots ----

    /** One small JPEG of what the camera sees, as base64 — or null if it gave nothing. */
    fun grabThumbBase64(d: Device, user: String, pass: String): String? {
        val port = if (d.httpPort > 0) d.httpPort else 80
        if (!portOpen(d.ip, port, 2000)) return null
        val deadline = System.currentTimeMillis() + 12000
        for (url in snapshotUrls(d)) {
            if (System.currentTimeMillis() > deadline) break
            val bytes = try { Http.getBytes(url, user, pass, 4000) } catch (_: Exception) { null } ?: continue
            val b64 = toThumbBase64(bytes, 320)
            if (b64 != null) return b64
        }
        return null
    }

    private fun snapshotUrls(d: Device): List<String> {
        val port = if (d.httpPort > 0) d.httpPort else 80
        val root = (if (port == 443) "https://" else "http://") + d.ip + (if (port == 80 || port == 443) "" else ":$port")
        val b = d.brand.lowercase()
        val dahua = listOf("dahua", "honeywell", "amcrest", "lorex", "alerton", "uniview").any { b.contains(it) }
        val l = ArrayList<String>()
        if (b.contains("hikvision")) l.add("$root/ISAPI/Streaming/channels/101/picture")
        if (dahua) l.add("$root/cgi-bin/snapshot.cgi?channel=1")
        if (b.contains("axis")) l.add("$root/axis-cgi/jpg/image.cgi")
        l.add("$root/onvifsnapshot/media_service/snapshot?channel=1&subtype=0")
        l.add("$root/cgi-bin/snapshot.cgi")
        l.add("$root/ISAPI/Streaming/channels/101/picture")
        l.add("$root/axis-cgi/jpg/image.cgi")
        l.add("$root/snapshot.jpg")
        l.add("$root/image/jpeg.cgi")
        l.add("$root/jpg/image.jpg")
        l.add("$root/tmpfs/auto.jpg")
        return l.distinct()
    }

    /** Decode (sampled, so a 4K frame doesn't eat memory), shrink to maxW, re-encode JPEG, base64. */
    private fun toThumbBase64(bytes: ByteArray, maxW: Int): String? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
        var sample = 1
        while (bounds.outWidth / (sample * 2) >= maxW) sample *= 2
        val bmp = BitmapFactory.decodeByteArray(bytes, 0, bytes.size, BitmapFactory.Options().apply { inSampleSize = sample })
            ?: return null
        val w = minOf(maxW, bmp.width)
        val h = maxOf(1, Math.round(bmp.height * (w.toDouble() / bmp.width)).toInt())
        val small = if (w == bmp.width) bmp else Bitmap.createScaledBitmap(bmp, w, h, true)
        val out = ByteArrayOutputStream()
        small.compress(Bitmap.CompressFormat.JPEG, 75, out)
        if (small !== bmp) small.recycle()
        bmp.recycle()
        return Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
    }

    private fun portOpen(ip: String, port: Int, ms: Int): Boolean =
        try { Socket().use { it.connect(InetSocketAddress(ip, port), ms); true } } catch (_: Exception) { false }
}
