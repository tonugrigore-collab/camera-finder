package com.lutonsec.camfinder

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject

/**
 * Decides what a device IS from the shared rule list (assets/devicetypes.json — the Windows app embeds the
 * same file). Rules are tried top to bottom; the first rule with any match wins.
 */
object DeviceTypes {
    class Rule(val type: String, val src: List<String>, val model: List<String>, val text: List<String>,
               val vendor: List<String>, val ports: List<Int>, val privMac: Boolean, val snmp: Boolean, val anyPort: Boolean)

    @Volatile private var rules: List<Rule> = emptyList()

    fun init(ctx: Context) {
        if (rules.isNotEmpty()) return
        rules = try {
            load(ctx.assets.open("devicetypes.json").bufferedReader(Charsets.UTF_8).use { it.readText() })
        } catch (_: Exception) { emptyList() }
    }

    fun load(json: String): List<Rule> {
        val arr = JSONObject(json).getJSONArray("rules")
        fun strs(o: JSONObject, k: String): List<String> {
            val a: JSONArray = o.optJSONArray(k) ?: return emptyList()
            return List(a.length()) { a.getString(it) }
        }
        fun ints(o: JSONObject, k: String): List<Int> {
            val a: JSONArray = o.optJSONArray(k) ?: return emptyList()
            return List(a.length()) { a.getInt(it) }
        }
        return List(arr.length()) {
            val o = arr.getJSONObject(it)
            Rule(o.getString("type"), strs(o, "src"), strs(o, "model"), strs(o, "text"), strs(o, "vendor"), ints(o, "ports"),
                o.optBoolean("privmac"), o.optBoolean("snmp"), o.optBoolean("anyport"))
        }
    }

    /** A random "private" MAC (phones and laptops hide their real one): second hex digit 2, 6, A or E. */
    fun isPrivateMac(mac: String): Boolean = mac.length >= 2 && mac[1].uppercaseChar() in "26AE"

    fun classify(d: Device, open: Set<Int>, snmpAnswered: Boolean): String {
        val src = d.source
        val model = d.model.uppercase()
        val vendor = " " + d.vendor.lowercase() + " "
        val text = " " + listOf(d.name, d.model, d.brand, d.info).joinToString(" ").lowercase() + " "
        val b = d.brand + " " + d.vendor
        // model-number rules are for Hikvision / Dahua / Axis numbering only
        val modelOk = src.contains("SADP") || src.contains("Dahua") || src.contains("DVRIP") || src.contains("ONVIF") ||
            b.contains("Hikvision", true) || b.contains("Dahua", true) || b.contains("Axis", true)
        for (r in rules) {
            if (r.src.any { src.contains(it) }) return r.type
            if (modelOk && model.isNotEmpty() && r.model.any { model.startsWith(it) }) return r.type
            if (r.text.any { text.contains(it) }) return r.type
            if (vendor.isNotBlank() && r.vendor.any { vendor.contains(it) }) return r.type
            if (r.ports.any { it in open }) return r.type
            if (r.privMac && isPrivateMac(d.mac)) return r.type
            if (r.snmp && snmpAnswered) return r.type
            if (r.anyPort && open.isNotEmpty()) return r.type
        }
        return "?"
    }
}
