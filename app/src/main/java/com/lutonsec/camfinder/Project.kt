package com.lutonsec.camfinder

import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/**
 * A project = one site scanned in parts (a PoE switch that can't power every camera at once, cameras moved
 * between ports…). Each part keeps its own copy of the devices + pictures, so the final report works with
 * those cameras unplugged. Merging: same MAC = one record (newest values win, IP change noted); MAC-less
 * devices match by IP; two different devices on the same IP = IP conflict. Saved as JSON (*.cfproject, same as Windows),
 * the same logic as the Windows app.
 */
class Project(val file: File) {
    val name: String get() = file.nameWithoutExtension
    val parts = ArrayList<ProjectPart>()

    fun nextPartLabel() = L.t("Part {0}", parts.size + 1)

    fun save() {
        val o = JSONObject().put("Format", 1).put("Name", name)
        val ps = JSONArray()
        for (p in parts) {
            val devs = JSONArray()
            for (d in p.devices) devs.put(d.toJson())
            ps.put(JSONObject().put("Label", p.label).put("Added", p.added).put("Devices", devs))
        }
        o.put("Parts", ps)
        val tmp = File(file.path + ".tmp")
        tmp.writeText(o.toString(), Charsets.UTF_8)
        if (!tmp.renameTo(file)) { file.delete(); tmp.renameTo(file) }
    }

    fun merge(): List<MergedDevice> {
        val list = ArrayList<MergedDevice>()
        val byMac = HashMap<String, MergedDevice>()
        for (part in parts) for (pd in part.devices) {
            val mac = normMac(pd.mac); val ip = pd.ip
            var m: MergedDevice? = null
            if (mac.isNotEmpty()) {
                m = byMac[mac]
                if (m == null) {
                    m = list.firstOrNull { normMac(it.dev.mac).isEmpty() && it.dev.ip == ip }
                    if (m != null) byMac[mac] = m
                }
            } else if (ip.isNotEmpty()) m = list.firstOrNull { it.dev.ip == ip }

            if (m == null) {
                m = MergedDevice(); list.add(m)
                if (mac.isNotEmpty()) byMac[mac] = m
            } else if (ip.isNotEmpty() && m.dev.ip.isNotEmpty() && ip != m.dev.ip) {
                m.notes.add(L.t("IP changed: {0} ({1}) → {2} ({3})", m.dev.ip, m.lastPart, ip, part.label))
                m.ipChanged = true
            }
            m.apply(pd, part.label)
        }
        for (g in list.filter { it.dev.ip.isNotEmpty() }.groupBy { it.dev.ip }.values.filter { it.size > 1 })
            for (m in g) {
                m.conflict = true
                val others = g.filter { it !== m }.joinToString(", ") { if (it.dev.mac.isNotEmpty()) "MAC ${it.dev.mac}" else "another device" }
                m.notes.add(0, L.t("SAME IP as {0} — IP conflict", others))
            }
        for (m in list) if (m.passwordRejected) m.notes.add(L.t("Password was rejected — no model / serial / pictures"))
        for ((i, m) in list.withIndex()) m.dev.keyOverride = "P:$i"
        return list
    }

    companion object {
        const val EXT = "cfproject"     // same project files as the Windows app

        fun dir(filesDir: File) = File(filesDir, "projects").apply { mkdirs() }

        fun create(filesDir: File, name: String): Project {
            val safe = name.trim().replace(Regex("[\\\\/:*?\"<>|]"), "_").ifEmpty { "Project" }
            val p = Project(File(dir(filesDir), "$safe.$EXT")); p.save(); return p
        }

        fun load(f: File): Project {
            val p = Project(f)
            val o = JSONObject(f.readText(Charsets.UTF_8))
            val ps = o.optJSONArray("Parts") ?: JSONArray()
            for (i in 0 until ps.length()) {
                val po = ps.getJSONObject(i)
                val part = ProjectPart(po.optString("Label"), po.optString("Added"))
                val ds = po.optJSONArray("Devices") ?: JSONArray()
                for (k in 0 until ds.length()) part.devices.add(ProjectDevice.fromJson(ds.getJSONObject(k)))
                p.parts.add(part)
            }
            return p
        }

        fun list(filesDir: File): List<File> =
            (dir(filesDir).listFiles { f -> f.extension == EXT } ?: emptyArray()).sortedByDescending { it.lastModified() }

        fun normMac(mac: String): String {
            val h = mac.filter { it.isLetterOrDigit() && it.uppercaseChar() in "0123456789ABCDEF" }.uppercase()
            return if (h.length == 12) h else ""
        }

        fun prettyMac(mac: String): String {
            val h = normMac(mac); if (h.isEmpty()) return mac
            return h.chunked(2).joinToString(":")
        }
    }
}

class ProjectPart(val label: String, val added: String) {
    val devices = ArrayList<ProjectDevice>()
    override fun toString() = "$label  —  ${devices.size} device${if (devices.size == 1) "" else "s"}  ·  $added"
}

/** A device as saved in a part (a copy — independent of the live list). Same field names as the Windows file. */
class ProjectDevice {
    var ip = ""; var mac = ""; var vendor = ""; var brand = ""; var type = ""; var model = ""; var name = ""
    var serial = ""; var heads = 0; var mask = ""; var gateway = ""; var httpPort = 80; var source = ""
    var activated = true; var passwordRejected = false
    var snapshots: List<String?>? = null      // base64 JPEG per head

    fun toJson(): JSONObject {
        val o = JSONObject().put("Ip", ip).put("Mac", mac).put("Vendor", vendor).put("Brand", brand).put("Type", type)
            .put("Model", model).put("Name", name).put("Serial", serial).put("Heads", heads).put("Mask", mask)
            .put("Gateway", gateway).put("HttpPort", httpPort).put("Source", source).put("Activated", activated)
            .put("PasswordRejected", passwordRejected)
        snapshots?.let { s -> o.put("Snapshots", JSONArray().apply { for (x in s) put(x ?: JSONObject.NULL) }) }
        return o
    }

    companion object {
        fun from(d: Device, snaps: List<String?>?) = ProjectDevice().apply {
            ip = d.ip; mac = d.mac; vendor = d.vendor; brand = d.brand; type = d.type; model = d.model; name = d.name
            serial = d.serial; heads = d.heads; mask = d.mask; gateway = d.gateway; httpPort = d.httpPort; source = d.source
            activated = d.activated
            passwordRejected = d.authFailedCreds.isNotEmpty() && d.authFailedCreds == d.detailsCreds
            snapshots = if (snaps != null && snaps.any { it != null }) ArrayList(snaps) else null
        }

        fun fromJson(o: JSONObject) = ProjectDevice().apply {
            ip = o.optString("Ip"); mac = o.optString("Mac"); vendor = o.optString("Vendor"); brand = o.optString("Brand")
            type = o.optString("Type"); model = o.optString("Model"); name = o.optString("Name"); serial = o.optString("Serial")
            heads = o.optInt("Heads"); mask = o.optString("Mask"); gateway = o.optString("Gateway")
            httpPort = o.optInt("HttpPort", 80); source = o.optString("Source"); activated = o.optBoolean("Activated", true)
            passwordRejected = o.optBoolean("PasswordRejected")
            o.optJSONArray("Snapshots")?.let { a -> snapshots = (0 until a.length()).map { if (a.isNull(it)) null else a.getString(it) } }
        }
    }
}

class MergedDevice {
    val dev = Device()
    var snapshots: List<String?>? = null
    val parts = ArrayList<String>()
    val notes = ArrayList<String>()
    var conflict = false; var ipChanged = false; var passwordRejected = false
    var lastPart = ""

    fun apply(p: ProjectDevice, part: String) {
        fun pick(cur: String, nw: String) = if (nw.isEmpty()) cur else nw
        dev.ip = pick(dev.ip, p.ip); dev.mac = pick(dev.mac, Project.prettyMac(p.mac))
        dev.vendor = pick(dev.vendor, p.vendor); dev.brand = pick(dev.brand, p.brand); dev.type = pick(dev.type, p.type)
        dev.model = pick(dev.model, p.model); dev.name = pick(dev.name, p.name); dev.serial = pick(dev.serial, p.serial)
        dev.mask = pick(dev.mask, p.mask); dev.gateway = pick(dev.gateway, p.gateway); dev.source = pick(dev.source, p.source)
        if (p.heads > 0) dev.heads = p.heads
        if (p.httpPort > 0) dev.httpPort = p.httpPort
        dev.activated = p.activated
        passwordRejected = p.passwordRejected
        p.snapshots?.let { if (it.any { s -> s != null }) snapshots = it }
        if (!parts.contains(part)) parts.add(part)
        lastPart = part
    }

    val noteText: String get() = notes.joinToString("; ")
}
