package com.lutonsec.camfinder

import java.nio.charset.StandardCharsets

/**
 * Discovery for devices that aren't cameras: BACnet (building control), EtherNet/IP (PLCs), a real
 * mDNS/Bonjour reader (printers, TVs, Macs, NAS) and NetBIOS (Windows computer names). Only standard
 * "who is there" requests — nothing is changed on any device. Same parsers as the Windows app (Probes.cs).
 */
object Probes {
    private fun u(b: ByteArray, i: Int) = b[i].toInt() and 0xFF

    // ---- BACnet/IP Who-Is (UDP 47808, broadcast) ----
    fun buildBacnetWhoIs(): ByteArray = byteArrayOf(0x81.toByte(), 0x0B, 0x00, 0x0C, 0x01, 0x20, 0xFF.toByte(), 0xFF.toByte(), 0x00, 0xFF.toByte(), 0x10, 0x08)

    fun parseBacnetIAm(d: ByteArray, fromIp: String): Device? {
        if (d.size < 12 || u(d, 0) != 0x81) return null
        var i = if (u(d, 1) == 0x04) 10 else 4
        if (i + 2 > d.size || u(d, i) != 0x01) return null
        val ctl = u(d, i + 1); i += 2
        if (ctl and 0x20 != 0) { if (i + 3 > d.size) return null; i += 3 + u(d, i + 2) }
        if (ctl and 0x08 != 0) { if (i + 3 > d.size) return null; i += 3 + u(d, i + 2) }
        if (ctl and 0x20 != 0) i += 1
        if (i + 2 > d.size || u(d, i) != 0x10 || u(d, i + 1) != 0x00) return null
        i += 2
        if (i + 5 > d.size || u(d, i) != 0xC4) return null
        val oid = (u(d, i + 1).toLong() shl 24) or (u(d, i + 2).toLong() shl 16) or (u(d, i + 3).toLong() shl 8) or u(d, i + 4).toLong()
        val instance = oid and 0x3FFFFF
        i += 5
        var vendor = -1L
        for (n in 0 until 3) {
            if (i >= d.size) break
            val len = u(d, i) and 0x07; val tag = u(d, i) shr 4
            if (i + 1 + len > d.size) break
            var v = 0L; for (k in 0 until len) v = (v shl 8) or u(d, i + 1 + k).toLong()
            if (n == 2 && tag == 2) vendor = v
            i += 1 + len
        }
        val dev = Device(); dev.ip = fromIp; dev.source = "BACnet"; dev.type = "Building control"
        dev.name = "BACnet device $instance"
        val vn = bacnetVendor(vendor); if (vn.isNotEmpty()) dev.brand = vn
        return dev
    }

    fun bacnetVendor(id: Long): String = when (id) {
        2L -> "Trane"; 5L -> "Johnson Controls"; 7L -> "Siemens"; 8L -> "Delta Controls"; 10L -> "Schneider Electric"
        16L -> "Carrier"; 17L -> "Honeywell"; 18L -> "Alerton"; 24L -> "Automated Logic"; 35L -> "Reliable Controls"
        36L -> "Tridium"; 364L -> "Distech Controls"; else -> ""
    }

    // ---- EtherNet/IP List Identity (UDP 44818, broadcast) ----
    fun buildEipListIdentity(): ByteArray { val b = ByteArray(24); b[0] = 0x63; return b }

    fun parseEip(d: ByteArray, fromIp: String): Device? {
        if (d.size < 24 + 2 + 4 + 2 + 16 + 14 || u(d, 0) != 0x63 || u(d, 1) != 0) return null
        var i = 24
        val count = u(d, i) or (u(d, i + 1) shl 8); i += 2
        if (count < 1) return null
        val type = u(d, i) or (u(d, i + 1) shl 8); i += 4
        if (type != 0x0C) return null
        i += 2
        val ip = "${u(d, i + 4)}.${u(d, i + 5)}.${u(d, i + 6)}.${u(d, i + 7)}"
        i += 16
        val vendor = u(d, i) or (u(d, i + 1) shl 8); i += 2
        i += 2 + 2 + 2 + 2
        val serial = (u(d, i).toLong()) or (u(d, i + 1).toLong() shl 8) or (u(d, i + 2).toLong() shl 16) or (u(d, i + 3).toLong() shl 24); i += 4
        if (i >= d.size) return null
        var nl = u(d, i); i++
        if (i + nl > d.size) nl = d.size - i
        val name = String(d, i, nl, StandardCharsets.US_ASCII).trim()
        val dev = Device(); dev.ip = if (ip == "0.0.0.0") fromIp else ip; dev.source = "EtherNet/IP"; dev.type = "PLC/Industrial"
        dev.model = name; dev.serial = String.format("%08X", serial)
        dev.brand = when (vendor) { 1 -> "Allen-Bradley"; 47 -> "Omron"; 90 -> "HMS"; 108 -> "Beckhoff"; else -> "" }
        return dev
    }

    // ---- mDNS / Bonjour reader ----
    class Mdns {
        val services = ArrayList<String>()
        var instance = ""; var host = ""; var model = ""; var friendly = ""; var text = ""
    }

    fun parseMdns(d: ByteArray): Mdns? {
        if (d.size < 12) return null
        if (u(d, 2) and 0x80 == 0) return null      // a question, not an answer
        val qd = (u(d, 4) shl 8) or u(d, 5); val an = (u(d, 6) shl 8) or u(d, 7)
        val ns = (u(d, 8) shl 8) or u(d, 9); val ar = (u(d, 10) shl 8) or u(d, 11)
        val r = Mdns()
        val pos = intArrayOf(12)
        for (q in 0 until qd) { readName(d, pos); pos[0] += 4 }
        val sb = StringBuilder()
        for (k in 0 until an + ns + ar) {
            if (pos[0] + 10 > d.size) break
            val name = readName(d, pos)
            val i = pos[0]
            if (i + 10 > d.size) break
            val type = (u(d, i) shl 8) or u(d, i + 1)
            val rdl = (u(d, i + 8) shl 8) or u(d, i + 9)
            val rd = i + 10
            pos[0] = rd + rdl
            if (pos[0] > d.size) break
            sb.append(name).append(' ')
            when (type) {
                12 -> {
                    val p = intArrayOf(rd); val target = readName(d, p)
                    sb.append(target).append(' ')
                    addService(r, name); addService(r, target)
                    val inst = instanceOf(target)
                    if (inst.isNotEmpty() && !inst.startsWith("_") && (r.instance.isEmpty() || isPreferred(target))) r.instance = inst
                }
                33 -> if (rdl > 6) {
                    val p = intArrayOf(rd + 6); val host = readName(d, p)
                    if (r.host.isEmpty()) r.host = host
                    addService(r, name)
                }
                16 -> {
                    var p = rd
                    while (p < rd + rdl) {
                        val l = u(d, p); p++
                        if (p + l > rd + rdl) break
                        val kv = String(d, p, l, StandardCharsets.UTF_8); p += l
                        sb.append(kv).append(' ')
                        val eq = kv.indexOf('=')
                        if (eq <= 0) continue
                        val key = kv.substring(0, eq).lowercase(); val v = kv.substring(eq + 1).trim()
                        if (v.isEmpty()) continue
                        if (key in listOf("ty", "usb_mdl", "md", "model", "product") && r.model.isEmpty()) r.model = v.trim('(', ')')
                        if (key == "fn" && r.friendly.isEmpty()) r.friendly = v
                    }
                    addService(r, name)
                }
                1 -> if (r.host.isEmpty()) r.host = name
            }
        }
        r.text = sb.toString()
        return r
    }

    private fun isPreferred(full: String): Boolean {
        val f = full.lowercase()
        return f.contains("._ipp.") || f.contains("._googlecast.") || f.contains("._airplay.") || f.contains("._device-info.")
    }

    private fun addService(r: Mdns, name: String) {
        val parts = name.split('.')
        for (k in 0 until parts.size - 1)
            if (parts[k].startsWith("_") && (parts[k + 1] == "_tcp" || parts[k + 1] == "_udp")) {
                val s = parts[k] + "." + parts[k + 1]
                if (s != "_services._dns-sd" && s !in r.services) r.services.add(s)
            }
    }

    private fun instanceOf(full: String): String { val k = full.indexOf("._"); return if (k > 0) full.substring(0, k) else "" }

    private fun readName(d: ByteArray, pos: IntArray): String {
        val sb = StringBuilder()
        var p = pos[0]; var jumped = false; var guard = 0
        while (p < d.size && guard++ < 64) {
            val l = u(d, p)
            if (l == 0) { p++; break }
            if (l and 0xC0 == 0xC0) {
                if (p + 1 >= d.size) { p = d.size; break }
                val ptr = ((l and 0x3F) shl 8) or u(d, p + 1)
                if (!jumped) pos[0] = p + 2
                jumped = true; p = ptr; continue
            }
            p++
            if (p + l > d.size) { p = d.size; break }
            if (sb.isNotEmpty()) sb.append('.')
            sb.append(String(d, p, l, StandardCharsets.UTF_8))
            p += l
        }
        if (!jumped) pos[0] = p
        return sb.toString()
    }

    // ---- NetBIOS node status (UDP 137): the Windows computer name ----
    fun buildNetbiosStatus(): ByteArray {
        val b = ArrayList<Byte>()
        for (x in intArrayOf(0x13, 0x37, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x20, 0x43, 0x4B)) b.add(x.toByte())
        repeat(30) { b.add(0x41.toByte()) }
        for (x in intArrayOf(0, 0, 0x21, 0, 1)) b.add(x.toByte())
        return b.toByteArray()
    }

    fun parseNetbiosStatus(d: ByteArray): String {
        if (d.size < 57 || u(d, 0) != 0x13 || u(d, 1) != 0x37) return ""
        var i = 12
        while (i < d.size && u(d, i) != 0) { if (u(d, i) and 0xC0 == 0xC0) { i++; break }; i += u(d, i) + 1 }
        i += 1 + 2 + 2 + 4 + 2
        if (i >= d.size) return ""
        val n = u(d, i); i++
        for (k in 0 until n) {
            if (i + 18 > d.size) break
            val suffix = u(d, i + 15); val flags = (u(d, i + 16) shl 8) or u(d, i + 17)
            if (suffix == 0 && flags and 0x8000 == 0) return String(d, i, 15, StandardCharsets.US_ASCII).trim()
            i += 18
        }
        return ""
    }
}
