package com.lutonsec.camfinder

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.pdf.PdfDocument
import android.util.Base64
import java.io.ByteArrayOutputStream
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * Device report: pick columns and devices, build a PDF, CSV (Excel) or HTML page.
 * PDF and HTML can include a small snapshot of what each camera head sees (HTTP snapshot URLs with
 * Digest/Basic — the camera's own ONVIF address first, then each brand's native one).
 * Column and format choices are remembered while the app is open.
 */
/** Extra data for a merged project report: title, notes column, red (IP conflict) and yellow (IP changed) rows. */
class ReportExtras(val title: String, val subtitle: String, val notes: Map<String, String>,
                   val conflict: Set<String>, val changed: Set<String>)

object Report {
    const val NOTES = "Notes"
    private var cur: ReportExtras? = null      // set for the duration of one (synchronized) write

    const val SNAP = "Snapshot (PDF / HTML only)"

    val COLS = listOf(SNAP, "IP", "Vendor (from MAC)", "Brand", "Type", "Model", "Heads", "Serial", "Name", "MAC",
                      "Web port", "Found by", "Status", "Subnet mask", "Gateway")
    val colChecked = booleanArrayOf(true, true, false, true, false, true, true, true, false, true,
                                    false, false, false, false, false)
    var lastFormat = 0   // 0 = PDF, 1 = CSV, 2 = HTML

    fun value(d: Device, col: String): String = when (col) {
        "IP" -> d.ip
        "Vendor (from MAC)" -> d.vendor
        "Brand" -> d.brand
        "Type" -> L.t(d.type)
        "Model" -> d.model
        "Heads" -> if (d.heads > 0) d.heads.toString() else ""
        "Serial" -> d.serial
        "Name" -> d.name
        "MAC" -> d.mac
        "Web port" -> d.httpPort.toString()
        "Found by" -> d.source
        "Status" -> when {
            !d.activated -> L.t("Needs activation")
            d.authFailedCreds.isNotEmpty() && d.authFailedCreds == d.detailsCreds -> L.t("Password rejected")
            else -> L.t("Active")
        }
        "Subnet mask" -> d.mask
        "Gateway" -> d.gateway
        NOTES -> cur?.notes?.get(d.key) ?: ""
        else -> ""
    }

    fun ipSortKey(ip: String): Long = try { NetUtil.ipToInt(ip).toLong() and 0xFFFFFFFFL } catch (_: Exception) { Long.MAX_VALUE }

    fun fileName(fmt: Int): String =
        "TotalCamFinder-report-" + SimpleDateFormat("yyyyMMdd-HHmm", Locale.US).format(Date()) +
            when (fmt) { 0 -> ".pdf"; 1 -> ".csv"; else -> ".html" }

    private fun header(c: String) = L.t(if (c == SNAP) "Snapshot" else c)

    // ---- CSV ----
    @Synchronized fun csv(cols: List<String>, devs: List<Device>, ex: ReportExtras? = null): String {
        cur = ex
        val sb = StringBuilder()
        sb.append(cols.joinToString(",") { csvCell(header(it)) }).append("\r\n")
        for (d in devs) sb.append(cols.joinToString(",") { csvCell(value(d, it)) }).append("\r\n")
        return sb.toString()
    }

    private fun csvCell(s: String): String =
        if (s.contains(',') || s.contains('"') || s.contains('\n') || s.contains('\r')) "\"" + s.replace("\"", "\"\"") + "\"" else s

    // ---- HTML ----
    @Synchronized fun html(cols: List<String>, devs: List<Device>, snaps: Map<String, List<String?>>?, ex: ReportExtras? = null): String {
        cur = ex
        val sb = StringBuilder()
        sb.append("<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
        sb.append("<title>TotalCamFinder report</title><style>")
        sb.append("body{font-family:Segoe UI,Roboto,Arial,sans-serif;margin:24px;color:#1a1a1a}")
        sb.append("h1{font-size:19px;margin:0 0 2px}.sub{color:#666;font-size:12px;margin-bottom:16px}")
        sb.append("table{border-collapse:collapse;width:100%;font-size:12px}")
        sb.append("th,td{border:1px solid #ccc;padding:5px 8px;text-align:left;vertical-align:middle}")
        sb.append("th{background:#f2f4f7}tr:nth-child(even) td{background:#fafbfc}")
        sb.append("td.snap{width:210px;padding:4px}td.snap img{width:200px;display:block;border-radius:3px}")
        sb.append("td.snap .grid{display:flex;flex-wrap:wrap;gap:4px;width:204px}td.snap .grid img,td.snap .grid .none{width:98px}")
        sb.append("td.snap .grid .none{height:55px;background:#eee;color:#999;font-size:11px;display:flex;align-items:center;justify-content:center;border-radius:3px}")
        sb.append("td.nosnap{color:#999;text-align:center}")
        sb.append("tr.conflict td{background:#ffd6d6!important}tr.changed td{background:#fff4cc!important}")
        sb.append("tr{page-break-inside:avoid}@media print{body{margin:10px}}</style></head><body>")
        sb.append("<h1>").append(esc(ex?.title ?: L.t("TotalCamFinder — device report"))).append("</h1>")
        val now = SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.US).format(Date())
        sb.append("<div class=\"sub\">").append(esc(now)).append(" · ")
            .append(if (ex != null && ex.subtitle.isNotEmpty()) esc(ex.subtitle) + " · " else "").append(devs.size)
            .append(" " + if (devs.size == 1) L.t("device") else L.t("devices")).append("</div>")
        sb.append("<table><thead><tr>")
        for (c in cols) sb.append("<th>").append(esc(header(c))).append("</th>")
        sb.append("</tr></thead><tbody>")
        for (d in devs) {
            sb.append(when { ex?.conflict?.contains(d.key) == true -> "<tr class=\"conflict\">"
                             ex?.changed?.contains(d.key) == true -> "<tr class=\"changed\">"; else -> "<tr>" })
            for (c in cols) {
                if (c == SNAP) {
                    val list = snaps?.get(d.key)
                    when {
                        list == null || list.isEmpty() -> sb.append("<td class=\"snap nosnap\">—</td>")
                        list.size == 1 -> sb.append("<td class=\"snap\"><img alt=\"").append(esc(d.ip))
                            .append("\" src=\"data:image/jpeg;base64,").append(list[0]).append("\"></td>")
                        else -> {
                            sb.append("<td class=\"snap\"><div class=\"grid\">")
                            for ((i, b64) in list.withIndex())
                                if (b64 != null) sb.append("<img alt=\"head ${i + 1}\" src=\"data:image/jpeg;base64,").append(b64).append("\">")
                                else sb.append("<div class=\"none\">head ${i + 1} —</div>")
                            sb.append("</div></td>")
                        }
                    }
                } else sb.append("<td>").append(esc(value(d, c))).append("</td>")
            }
            sb.append("</tr>")
        }
        sb.append("</tbody></table></body></html>")
        return sb.toString()
    }

    private fun esc(s: String) = s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;")

    // ---- PDF (Android's built-in PdfDocument) ----

    @Synchronized fun writePdf(cols: List<String>, devs: List<Device>, snaps: Map<String, List<String?>>?, out: OutputStream,
                              ex: ReportExtras? = null) {
        cur = ex
        val pw = 792f; val ph = 612f; val m = 36f                     // Letter landscape, ½" margins
        val fs = 8.5f; val lh = 10.5f; val padX = 4f; val padY = 4f
        val thumbW = 120f; val thumbMaxH = 90f; val multiW = 58f; val gap = 4f; val footer = 18f

        val reg = Paint(Paint.ANTI_ALIAS_FLAG).apply { textSize = fs; typeface = Typeface.SANS_SERIF; color = Color.BLACK }
        val bold = Paint(reg).apply { typeface = Typeface.create(Typeface.SANS_SERIF, Typeface.BOLD) }
        val fill = Paint().apply { style = Paint.Style.FILL }
        val line = Paint().apply { style = Paint.Style.STROKE; strokeWidth = 0.5f; color = Color.rgb(199, 199, 199) }
        val imgPaint = Paint(Paint.FILTER_BITMAP_FLAG or Paint.ANTI_ALIAS_FLAG)

        // pictures
        val snapCol = cols.contains(SNAP)
        val devImgs = HashMap<String, List<Bitmap?>>()
        var anyMulti = false
        if (snapCol && snaps != null) for (d in devs) {
            val list = snaps[d.key] ?: continue
            if (list.isEmpty()) continue
            val row = list.map { b64 ->
                b64?.let { try { val by = Base64.decode(it, Base64.NO_WRAP); BitmapFactory.decodeByteArray(by, 0, by.size) } catch (_: Exception) { null } }
            }
            if (row.any { it != null }) { devImgs[d.key] = row; if (row.size > 1) anyMulti = true }
        }

        // column widths: short columns keep their full width; only the longest are capped and wrap
        val nc = cols.size
        val widths = FloatArray(nc)
        val avail = pw - 2 * m
        val snapW = if (anyMulti) 2 * multiW + gap + 2 * padX else thumbW + 2 * padX
        var textNatural = 0f; var fixedW = 0f
        for (i in 0 until nc) {
            if (cols[i] == SNAP) { widths[i] = snapW; fixedW += snapW; continue }
            var w = bold.measureText(header(cols[i]))
            for (d in devs) w = maxOf(w, reg.measureText(value(d, cols[i])))
            widths[i] = maxOf(28f, w + 2 * padX + 1f)
            textNatural += widths[i]
        }
        val textAvail = avail - fixedW
        if (textNatural > textAvail) {
            var lo = 36f; var hi = 0f
            for (i in 0 until nc) if (cols[i] != SNAP) hi = maxOf(hi, widths[i])
            repeat(40) {
                val mid = (lo + hi) / 2f
                var sum = 0f
                for (i in 0 until nc) if (cols[i] != SNAP) sum += minOf(widths[i], mid)
                if (sum > textAvail) hi = mid else lo = mid
            }
            for (i in 0 until nc) if (cols[i] != SNAP) widths[i] = minOf(widths[i], lo)
        } else if (textNatural > 0) {
            val scale = textAvail / textNatural
            for (i in 0 until nc) if (cols[i] != SNAP) widths[i] *= scale
        }

        fun wrap(s: String, maxW: Float, p: Paint): List<String> {
            val out2 = ArrayList<String>()
            for (para in s.replace("\r", "").split('\n')) {
                var ln = ""
                for (word in para.split(' ')) {
                    val cand = if (ln.isEmpty()) word else "$ln $word"
                    if (p.measureText(cand) <= maxW) { ln = cand; continue }
                    if (ln.isNotEmpty()) { out2.add(ln); ln = "" }
                    var w = word
                    while (p.measureText(w) > maxW && w.length > 1) {
                        var n = w.length - 1
                        while (n > 1 && p.measureText(w.substring(0, n)) > maxW) n--
                        out2.add(w.substring(0, n)); w = w.substring(n)
                    }
                    ln = w
                }
                out2.add(ln)
            }
            return if (out2.isEmpty()) listOf("") else out2
        }

        fun aspect(b: Bitmap?) = if (b == null || b.width == 0) 9f / 16f else b.height.toFloat() / b.width
        fun snapHeight(key: String): Float {
            val row = devImgs[key] ?: return lh
            if (row.size == 1) return minOf(thumbMaxH, thumbW * aspect(row[0]))
            var th = 0f
            for (b in row) th = maxOf(th, multiW * aspect(b))
            th = minOf(th, multiW)
            val rows = (row.size + 1) / 2
            return rows * th + (rows - 1) * gap
        }

        val hdrLines = Array(nc) { wrap(header(cols[it]), widths[it] - 2 * padX, bold) }
        val hdrH = (hdrLines.maxOf { it.size } * lh) + 2 * padY
        val rowLines = ArrayList<Array<List<String>?>>()
        val rowH = ArrayList<Float>()
        for (d in devs) {
            val lines = arrayOfNulls<List<String>>(nc)
            var h = lh
            for (i in 0 until nc) {
                if (cols[i] == SNAP) { h = maxOf(h, snapHeight(d.key)); continue }
                val l = wrap(value(d, cols[i]), widths[i] - 2 * padX, reg)
                lines[i] = l; h = maxOf(h, l.size * lh)
            }
            rowLines.add(lines); rowH.add(h + 2 * padY)
        }

        // pagination
        val titleH = 34f
        val pages = ArrayList<List<Int>>()
        var cur = ArrayList<Int>()
        var y = m + titleH + hdrH
        val bottom = ph - m - footer
        for (r in devs.indices) {
            if (y + rowH[r] > bottom && cur.isNotEmpty()) { pages.add(cur); cur = ArrayList(); y = m + hdrH }
            cur.add(r); y += rowH[r]
        }
        pages.add(cur)

        val date = SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.US).format(Date())
        val doc = PdfDocument()
        try {
            for ((p, rows) in pages.withIndex()) {
                val page = doc.startPage(PdfDocument.PageInfo.Builder(pw.toInt(), ph.toInt(), p + 1).create())
                val c: Canvas = page.canvas
                var top = m
                if (p == 0) {
                    c.drawText(ex?.title ?: L.t("TotalCamFinder — device report"), m, top + 15f, Paint(bold).apply { textSize = 15f })
                    c.drawText("$date  ·  " + (if (ex != null && ex.subtitle.isNotEmpty()) ex.subtitle + "  ·  " else "") + "${devs.size} " + (if (devs.size == 1) L.t("device") else L.t("devices")), m, top + 28f,
                        Paint(reg).apply { textSize = 9f; color = Color.rgb(102, 102, 102) })
                    top += titleH
                }
                // header row
                fill.color = Color.rgb(240, 240, 240)
                c.drawRect(m, top, m + avail, top + hdrH, fill)
                var x = m
                for (i in 0 until nc) {
                    c.drawRect(x, top, x + widths[i], top + hdrH, line)
                    var by = top + padY + fs
                    for (ln in hdrLines[i]) { c.drawText(ln, x + padX, by, bold); by += lh }
                    x += widths[i]
                }
                top += hdrH
                // rows
                for ((z, r) in rows.withIndex()) {
                    val d = devs[r]; val h = rowH[r]
                    when {
                        ex?.conflict?.contains(d.key) == true -> { fill.color = Color.rgb(255, 214, 214); c.drawRect(m, top, m + avail, top + h, fill) }
                        ex?.changed?.contains(d.key) == true -> { fill.color = Color.rgb(255, 244, 204); c.drawRect(m, top, m + avail, top + h, fill) }
                        z % 2 == 1 -> { fill.color = Color.rgb(251, 251, 251); c.drawRect(m, top, m + avail, top + h, fill) }
                    }
                    x = m
                    for (i in 0 until nc) {
                        c.drawRect(x, top, x + widths[i], top + h, line)
                        if (cols[i] == SNAP) {
                            val row = devImgs[d.key]
                            val innerH = h - 2 * padY
                            if (row == null) {
                                val dash = "—"
                                c.drawText(dash, x + (widths[i] - reg.measureText(dash)) / 2f, top + h / 2f + fs / 2f - 1f,
                                    Paint(reg).apply { color = Color.rgb(153, 153, 153) })
                            } else if (row.size == 1) {
                                val b = row[0]!!
                                var iw = thumbW; var ih = thumbW * aspect(b)
                                if (ih > thumbMaxH) { iw = iw * thumbMaxH / ih; ih = thumbMaxH }
                                val ix = x + padX + (widths[i] - 2 * padX - iw) / 2f
                                val iy = top + padY + (innerH - ih) / 2f
                                c.drawBitmap(b, null, RectF(ix, iy, ix + iw, iy + ih), imgPaint)
                            } else {
                                val th = snapHeight(d.key)
                                val nRows = (row.size + 1) / 2
                                val cellH = (th - (nRows - 1) * gap) / nRows
                                val y0 = top + padY + (innerH - th) / 2f
                                for ((k, b) in row.withIndex()) {
                                    val cx = x + padX + (k % 2) * (multiW + gap)
                                    val cy = y0 + (k / 2) * (cellH + gap)
                                    if (b == null) {
                                        fill.color = Color.rgb(235, 235, 235)
                                        c.drawRect(cx, cy, cx + multiW, cy + cellH, fill)
                                        val t = L.t("head {0} —", k + 1)
                                        val sp = Paint(reg).apply { textSize = 7f; color = Color.rgb(140, 140, 140) }
                                        c.drawText(t, cx + (multiW - sp.measureText(t)) / 2f, cy + cellH / 2f + 2.5f, sp)
                                        continue
                                    }
                                    var iw = multiW; var ih = multiW * aspect(b)
                                    if (ih > cellH) { iw = iw * cellH / ih; ih = cellH }
                                    val ix = cx + (multiW - iw) / 2f; val iy = cy + (cellH - ih) / 2f
                                    c.drawBitmap(b, null, RectF(ix, iy, ix + iw, iy + ih), imgPaint)
                                }
                            }
                        } else {
                            val lines = rowLines[r][i] ?: emptyList()
                            val block = lines.size * lh
                            var by = top + padY + (h - 2 * padY - block) / 2f + fs
                            for (ln in lines) { c.drawText(ln, x + padX, by, reg); by += lh }
                        }
                        x += widths[i]
                    }
                    top += h
                }
                val foot = L.t("TotalCamFinder report  ·  page {0} of {1}", p + 1, pages.size)
                val fp = Paint(reg).apply { textSize = 8f; color = Color.rgb(128, 128, 128) }
                c.drawText(foot, pw - m - fp.measureText(foot), ph - m + 4f, fp)
                doc.finishPage(page)
            }
            doc.writeTo(out)
        } finally {
            doc.close()
            for (row in devImgs.values) for (b in row) b?.recycle()
        }
    }

    // ---- Snapshots ----

    /** One small JPEG (base64) per head — null entries for a head that gave no picture; empty list when the
     *  camera gave nothing. Stops at the first "wrong password" answer so the account can't get locked. */
    fun grabThumbs(d: Device, user: String, pass: String): List<String?> {
        val creds = Details.creds(user, pass)
        if (d.authFailedCreds.isNotEmpty() && d.authFailedCreds == creds) return emptyList()
        val port = if (d.httpPort > 0) d.httpPort else 80
        if (!portOpen(d.ip, port, 2000)) return emptyList()
        val heads = d.heads.coerceIn(1, Details.MAX_HEADS)
        val deadline = System.currentTimeMillis() + 20000 + 8000L * heads
        val res = ArrayList<String?>()
        var any = false
        for (h in 1..heads) {
            var b64: String? = null
            val urls = Details.headSnapshotUrls(d, h).toMutableList()
            if (h == 1) urls.addAll(snapshotUrls(d))
            for (url in urls.distinct()) {
                if (System.currentTimeMillis() > deadline) break
                val (st, bytes) = try { Http.fetchBytes(url, user, pass, 4000) } catch (_: Exception) { 0 to null }
                if (bytes != null) { b64 = toThumbBase64(bytes, 320); if (b64 != null) break }
                if (st == 401 && user.isNotEmpty()) { d.authFailedCreds = creds; return if (any) res else emptyList() }
            }
            res.add(b64)
            if (b64 != null) any = true
        }
        return if (any) res else emptyList()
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
