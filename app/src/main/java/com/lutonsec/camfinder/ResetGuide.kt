package com.lutonsec.camfinder

/** Physical-reset reference per brand/series: button location, exact steps, factory defaults. */
class ResetInfo(
    val brand: String,
    val defaultIp: String,
    val defaultLogin: String,
    val button: String,
    val steps: List<String>,
    val noButton: String = ""
)

/**
 * Physical factory-reset procedures, matched by brand (and OEM family). Consistent within a brand/series,
 * not per exact model number — the model's label tells you the exact button spot.
 * Sources: manufacturer support pages and reset references.
 */
object ResetGuide {

    fun forBrand(brand: String?, model: String?): ResetInfo {
        val b = (brand ?: "").trim().lowercase()
        val m = (model ?: "").lowercase()

        if (b.contains("hikvision") || b == "lts" || b == "hilook")
            return ResetInfo(
                L.t("Hikvision (and Hik-OEM: LTS, HiLook)"),
                "192.168.1.64", L.t("admin — set/activate a new password on first login"),
                L.t("Recessed RESET button: inside the housing on domes/turrets (open the cover), on the pigtail on some bullets, or on the board near the microSD slot."),
                listOf(
                    L.t("Power the camera and let it finish booting."),
                    L.t("Press and hold RESET about 10-20 seconds until it reboots — this defaults most models."),
                    L.t("If it won't take, use Hikvision's full method: hold RESET for 90 seconds total;"),
                    L.t("   at the 30s mark unplug the network cable (keep holding), reconnect it at ~60s,"),
                    L.t("   keep holding to 90s, then release. The camera returns to the un-activated state."),
                    L.t("Reconnect, find it again, and set a new admin password.")
                ),
                L.t("No button at all is rare on Hikvision; if so, default it from the NVR's camera menu.")
            )

        if (b.contains("dahua") || b.contains("honeywell") || b.contains("amcrest") ||
            b.contains("lorex") || b.contains("loryta") || m.startsWith("hc3")) {
            val brandName = when {
                b.contains("honeywell") -> "Honeywell 30/35 (Dahua-OEM)"
                b.contains("amcrest") -> "Amcrest (Dahua-OEM)"
                b.contains("lorex") -> "Lorex (Dahua-OEM)"
                else -> L.t("Dahua (and OEM: Amcrest, Lorex, Honeywell 30/35)")
            }
            return ResetInfo(
                brandName,
                L.t("192.168.1.108  (Honeywell/Lorex: check the label — some ship DHCP)"),
                L.t("admin — newer models set the password at first setup"),
                L.t("RESET button by form factor:\n") +
                    L.t("   - Box camera: on the back panel, marked RESET.\n") +
                    L.t("   - Bullet with bracket: on the reset WIRE of the pigtail.\n") +
                    L.t("   - Mini-bullet / dome / eyeball: INSIDE — open the cap/dome (eyeball: under the IR board).\n") +
                    L.t("   - Old IR box (HFW3300/3110): no button — short the BLUE (reset) and ORANGE (gnd) pigtail wires."),
                listOf(
                    L.t("Power the camera (12V DC or PoE)."),
                    L.t("Press and hold RESET at least 10 seconds until the camera restarts."),
                    L.t("The PWR light (or IR block) blinks off and on — that's the reset."),
                    L.t("Reconnect, find it again, and set a new admin password.")
                ),
                L.t("Old IR box models: short the blue + orange pigtail wires for ~10s instead of a button.")
            )
        }

        if (b.contains("axis"))
            return ResetInfo(
                "Axis", L.t("DHCP; falls back to 192.168.0.90"), L.t("set the root/admin password on first login"),
                L.t("The CONTROL button on the camera body/board."),
                listOf(
                    L.t("Disconnect power (or pull the PoE/network cable)."),
                    L.t("Press and HOLD the Control button, and while holding it, reconnect power."),
                    L.t("Keep holding until the Status LED turns AMBER (up to 15 seconds), then release."),
                    L.t("Wait for the Status LED to turn GREEN (up to ~1 minute) — reset done."),
                    L.t("Reconnect and set the IP / root password.")
                )
            )

        if (b.contains("hanwha") || b.contains("wisenet") || b.contains("samsung") || b.contains("techwin"))
            return ResetInfo(
                L.t("Hanwha (Wisenet / Samsung Techwin)"),
                L.t("DHCP; falls back to 192.168.1.100"), L.t("set credentials at first login"),
                L.t("Recessed RESET button (blue or white), usually on the board / under a cover."),
                listOf(
                    L.t("Power the camera and let it finish booting (do NOT press during boot)."),
                    L.t("With it running, press and hold RESET for 5 seconds, then release."),
                    L.t("The camera reboots itself to factory defaults."),
                    L.t("Open its IP in a browser and set new credentials.")
                )
            )

        if (b.contains("uniview") || b == "unv" || b.contains("univision"))
            return ResetInfo(
                L.t("Uniview (UNV)"), "192.168.1.13", L.t("admin / 123456  (newer models set password at setup)"),
                L.t("RESET button inside the housing, or on the pigtail (open the dome/cap to reach it)."),
                listOf(
                    L.t("Power the camera and let it boot."),
                    L.t("Press and hold RESET about 15 seconds, until the camera reboots."),
                    L.t("Reconnect, find it again, and log in with admin / 123456 (or set a new password).")
                ),
                L.t("No button: default it from the Uniview NVR's camera menu, or EZStation.")
            )

        if (b.contains("milesight"))
            return ResetInfo(
                "Milesight", L.t("DHCP; falls back to 192.168.5.190"), L.t("admin / ms1234"),
                L.t("RESET button on the board / pigtail."),
                listOf(
                    L.t("Power the camera and let it boot."),
                    L.t("Press and hold RESET until it reboots (about 5-10 seconds)."),
                    L.t("Reconnect (your device on 192.168.5.x if no DHCP) and log in admin / ms1234.")
                )
            )

        if (b.contains("ubiquiti") || b.contains("unifi"))
            return ResetInfo(
                L.t("Ubiquiti (UniFi Protect)"), "DHCP", L.t("adopted in the UniFi Protect app"),
                L.t("Recessed RESET button on the camera body/pigtail."),
                listOf(
                    L.t("With the camera powered, press and hold RESET about 10 seconds."),
                    L.t("The LEDs cycle and it reboots to factory defaults."),
                    L.t("Re-adopt it in UniFi Protect.")
                )
            )

        if (b.contains("reolink"))
            return ResetInfo(
                "Reolink", "DHCP", L.t("admin — set/blank password depending on model"),
                L.t("Pinhole RESET on the body or pigtail (use a paperclip)."),
                listOf(
                    L.t("With the camera powered, press and hold the pinhole RESET about 10 seconds."),
                    L.t("It reboots to factory defaults."),
                    L.t("Re-add it in the Reolink app / find its new IP.")
                )
            )

        if (b.contains("vivotek"))
            return ResetInfo(
                "Vivotek", L.t("DHCP (older models 169.254.x link-local)"), L.t("root — set password on first login"),
                L.t("RESTORE button on the board (distinct from RESET, which only reboots)."),
                listOf(
                    L.t("With the camera powered, press and hold RESTORE a few seconds until it reboots."),
                    L.t("Use Vivotek's Shepherd / IW2 tool or DHCP to find its new IP.")
                )
            )

        if (b.contains("bosch"))
            return ResetInfo(
                "Bosch", L.t("DHCP (link-local 169.254.x if none)"), L.t("set service password on first login"),
                L.t("Many Bosch models have NO reset button — they default from the web UI / Configuration Manager."),
                listOf(
                    L.t("Preferred: log in (or use Bosch Configuration Manager) -> default from the menu."),
                    L.t("If the model has a hardware default button, hold it ~10 seconds while powered."),
                    L.t("Find it again with Configuration Manager or DHCP.")
                ),
                L.t("Bosch commonly resets via Configuration Manager rather than a button.")
            )

        if (b.contains("avigilon"))
            return ResetInfo(
                "Avigilon", L.t("DHCP / link-local (zero-config)"), L.t("set on first connection in ACC / web"),
                L.t("Firmware-revert / reset button on the camera body."),
                listOf(
                    L.t("Press and hold the reset button while applying power, keep holding until it reboots."),
                    L.t("Re-discover it in ACC or via DHCP.")
                )
            )

        if (b.contains("xiongmai") || b == "xm")
            return ResetInfo(
                L.t("Xiongmai / generic OEM (Sofia)"), L.t("192.168.1.10 (or DHCP)"), L.t("admin / (blank)"),
                L.t("Often NO button — many reset only from the NVR/DVR menu or a tiny board pad."),
                listOf(
                    L.t("If there's a button/pad: hold it ~10 seconds while powered."),
                    L.t("Otherwise reset from the recorder's camera menu or the XMEye / DeviceManager tool."),
                    L.t("Default login is admin with a blank password.")
                ),
                L.t("Reset from the NVR camera menu or XMEye if there's no button.")
            )

        return ResetInfo(
            if (brand.isNullOrEmpty()) L.t("Unknown — check the label") else brand,
            L.t("check the camera's label / quick guide (often 192.168.1.x or DHCP)"),
            L.t("admin — set/confirm password on first login"),
            L.t("Recessed RESET button: on the pigtail, under a rubber cover, inside the dome/bullet, or near the SD-card slot."),
            listOf(
                L.t("Power the camera and let it boot."),
                L.t("Press and hold RESET about 10-20 seconds, until the camera reboots."),
                L.t("Reconnect, find it again, and set a new admin password."),
                L.t("If there's no button, the camera may only reset from its NVR's camera menu.")
            ),
            L.t("Some OEM cameras reset only from the NVR/recorder menu.")
        )
    }

    fun physicalBlock(brand: String?, model: String?): String {
        val r = forBrand(brand, model)
        val sb = StringBuilder()
        sb.append(L.t("PHYSICAL RESET  —  ")).append(r.brand).append('\n')
        sb.append(L.t("Button:  ")).append(r.button).append('\n')
        sb.append(L.t("Steps:\n"))
        for (s in r.steps) sb.append(if (s.startsWith("   ")) s else "- $s").append('\n')
        sb.append(L.t("After reset  ->  default IP: ")).append(r.defaultIp).append('\n')
        sb.append("             login: ").append(r.defaultLogin).append('\n')
        return sb.toString()
    }
}
