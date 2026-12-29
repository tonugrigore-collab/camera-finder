package com.lutonsec.camfinder

/** One discovered device on the wire. */
class Device {
    var ip = ""
    var mac = ""
    var vendor = ""      // full IEEE name
    var brand = ""       // short brand for the list
    var model = ""
    var name = ""
    var serial = ""
    var httpPort = 80
    var mask = ""
    var gateway = ""
    var onvifXAddr = ""
    var activated = true // Hikvision: false = needs activation
    var source = ""      // ONVIF / SADP / Dahua / DVRIP / Xiongmai / ARP
    var type = ""        // Camera / Printer / Access control / … — DeviceTypes rules (devicetypes.json)
    var info = ""        // what the device told us about itself (web title, UPnP, SNMP, Bonjour) — for the type rules
    var upnpLocation = "" // UPnP description URL from the SSDP reply

    // Identity is the IP: every kept device has one, and it stays constant as later passes fill in the MAC —
    // so a camera first seen MAC-less (ONVIF, mDNS, SSDP) and later MAC-resolved updates its existing row
    // instead of spawning a duplicate.
    val key: String
        get() = keyOverride ?: if (ip.isNotEmpty()) "I:$ip" else "M:" + mac.uppercase()

    // Merged project rows: two different devices may share an IP (a conflict), so they get their own keys.
    var keyOverride: String? = null

    fun mergeFrom(o: Device) {
        if (ip.isEmpty()) ip = o.ip
        if (mac.isEmpty()) mac = o.mac
        if (model.isEmpty()) model = o.model
        if (name.isEmpty()) name = o.name
        if (serial.isEmpty()) serial = o.serial
        if (mask.isEmpty()) mask = o.mask
        if (gateway.isEmpty()) gateway = o.gateway
        if (onvifXAddr.isEmpty()) onvifXAddr = o.onvifXAddr
        if (upnpLocation.isEmpty()) upnpLocation = o.upnpLocation
        if (o.info.isNotEmpty() && !info.contains(o.info)) info = "$info ${o.info}".trim()
        if (!o.activated) activated = false
        if (o.source.isNotEmpty() && (source.isEmpty() || !source.contains(o.source)))
            source = if (source.isEmpty()) o.source else "$source+${o.source}"
        if (brand.isEmpty()) brand = o.brand
        if (type.isEmpty()) type = o.type
        if (o.heads > heads) heads = o.heads
        if (snapshotUris.isEmpty() && o.snapshotUris.isNotEmpty()) snapshotUris = o.snapshotUris
        if (streamUris.isEmpty() && o.streamUris.isNotEmpty()) streamUris = o.streamUris
    }

    // Filled by the password lookup (Details.fill): number of video heads/channels and, per head, the
    // camera-declared snapshot and RTSP addresses (ONVIF). Index 0 = head 1. Entries may be "".
    @Volatile var heads = 0
    @Volatile var snapshotUris: List<String> = emptyList()
    @Volatile var streamUris: List<String> = emptyList()
    // Credentials the camera rejected ("user\npass") — never retried (Hik/Dahua lock out after a few).
    @Volatile var authFailedCreds = ""
    // Credentials the lookup already ran with, so it isn't repeated needlessly.
    @Volatile var detailsCreds = ""

    fun fillVendorFromMac() {
        if (mac.isNotEmpty()) {
            vendor = Oui.vendor(mac)
            val sb = Oui.shortBrand(vendor)
            if (sb.isNotEmpty()) brand = sb        // OUI brand is authoritative when we have the MAC
        }
        if (brand.isEmpty()) brand = guessBrand()  // off-subnet (no MAC): fall back to protocol/model
    }

    private fun guessBrand(): String {
        val m = model.uppercase()
        if (m.startsWith("HC3")) return "Honeywell"
        if (m.startsWith("DS-")) return "Hikvision"
        return when {
            source.contains("SADP") -> "Hikvision"
            source.contains("Dahua") || source.contains("DVRIP") -> "Dahua"
            source.contains("Xiongmai") -> "Xiongmai"
            else -> ""
        }
    }
}
