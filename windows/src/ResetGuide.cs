using System;
using System.Text;

namespace CamFinder
{
    /// <summary>Physical-reset reference for a brand/series: button location, exact steps, factory defaults.</summary>
    public class ResetInfo
    {
        public string Brand = "";
        public string DefaultIp = "";
        public string DefaultLogin = "";
        public string Button = "";
        public string[] Steps = new string[0];
        public string NoButton = "";     // what to do when there is no button / it won't default
    }

    /// <summary>
    /// Physical factory-reset procedures, matched by brand (and OEM family). These are consistent within a
    /// brand/series, not per exact model number — the model's label tells you the exact button spot.
    /// Sources are manufacturer support pages and reset references (see the chat that generated this).
    /// </summary>
    public static class ResetGuide
    {
        public static ResetInfo For(string brand, string model)
        {
            string b = (brand ?? "").Trim().ToLowerInvariant();
            string m = (model ?? "").ToLowerInvariant();

            if (b.Contains("hikvision") || b == "lts" || b == "hilook")
                return new ResetInfo {
                    Brand = "Hikvision (and Hik-OEM: LTS, HiLook)",
                    DefaultIp = "192.168.1.64", DefaultLogin = L.T("admin — set/activate a new password on first login"),
                    Button = L.T("Recessed RESET button: inside the housing on domes/turrets (open the cover), on the pigtail on some bullets, or on the board near the microSD slot."),
                    Steps = new[] {
                        L.T("Power the camera and let it finish booting."),
                        L.T("Press and hold RESET about 10-20 seconds until it reboots — this defaults most models."),
                        L.T("If it won't take, use Hikvision's full method: hold RESET for 90 seconds total;"),
                        L.T("   at the 30s mark unplug the network cable (keep holding), reconnect it at ~60s,"),
                        L.T("   keep holding to 90s, then release. The camera returns to the un-activated state."),
                        L.T("Reconnect, find it again, and set a new admin password.")
                    },
                    NoButton = L.T("No button at all is rare on Hikvision; if so, default it from the NVR's camera menu.")
                };

            if (b.Contains("dahua") || b.Contains("honeywell") || b.Contains("amcrest") ||
                b.Contains("lorex") || b.Contains("loryta") || m.StartsWith("hc3"))
            {
                string brandName = b.Contains("honeywell") ? "Honeywell 30/35 (Dahua-OEM)"
                                 : b.Contains("amcrest") ? "Amcrest (Dahua-OEM)"
                                 : b.Contains("lorex") ? "Lorex (Dahua-OEM)"
                                 : L.T("Dahua (and OEM: Amcrest, Lorex, Honeywell 30/35)");
                return new ResetInfo {
                    Brand = brandName,
                    DefaultIp = L.T("192.168.1.108  (Honeywell/Lorex: check the label — some ship DHCP)"),
                    DefaultLogin = L.T("admin — newer models set the password at first setup"),
                    Button = L.T("RESET button by form factor:\n") +
                             L.T("   • Box camera: on the back panel, marked RESET.\n") +
                             L.T("   • Bullet with bracket: on the reset WIRE of the pigtail.\n") +
                             L.T("   • Mini-bullet / dome / eyeball: INSIDE — open the cap/dome (eyeball: under the IR board).\n") +
                             L.T("   • Old IR box (HFW3300/3110): no button — short the BLUE (reset) and ORANGE (gnd) pigtail wires."),
                    Steps = new[] {
                        L.T("Power the camera (12V DC or PoE)."),
                        L.T("Press and hold RESET at least 10 seconds until the camera restarts."),
                        L.T("The PWR light (or IR block) blinks off and on — that's the reset."),
                        L.T("Reconnect, find it again, and set a new admin password.")
                    },
                    NoButton = L.T("Old IR box models: short the blue + orange pigtail wires for ~10s instead of a button.")
                };
            }

            if (b.Contains("axis"))
                return new ResetInfo {
                    Brand = "Axis",
                    DefaultIp = L.T("DHCP; falls back to 192.168.0.90"), DefaultLogin = L.T("set the root/admin password on first login"),
                    Button = L.T("The CONTROL button on the camera body/board."),
                    Steps = new[] {
                        L.T("Disconnect power (or pull the PoE/network cable)."),
                        L.T("Press and HOLD the Control button, and while holding it, reconnect power."),
                        L.T("Keep holding until the Status LED turns AMBER (up to 15 seconds), then release."),
                        L.T("Wait for the Status LED to turn GREEN (up to ~1 minute) — reset done."),
                        L.T("Reconnect and set the IP / root password.")
                    },
                    NoButton = ""
                };

            if (b.Contains("hanwha") || b.Contains("wisenet") || b.Contains("samsung") || b.Contains("techwin"))
                return new ResetInfo {
                    Brand = "Hanwha (Wisenet / Samsung Techwin)",
                    DefaultIp = L.T("DHCP; falls back to 192.168.1.100"), DefaultLogin = L.T("set credentials at first login"),
                    Button = L.T("Recessed RESET button (blue or white), usually on the board / under a cover."),
                    Steps = new[] {
                        L.T("Power the camera and let it finish booting (do NOT press during boot)."),
                        L.T("With it running, press and hold RESET for 5 seconds, then release."),
                        L.T("The camera reboots itself to factory defaults."),
                        L.T("Open its IP in a browser and set new credentials.")
                    },
                    NoButton = ""
                };

            if (b.Contains("uniview") || b == "unv" || b.Contains("univision"))
                return new ResetInfo {
                    Brand = "Uniview (UNV)",
                    DefaultIp = "192.168.1.13", DefaultLogin = L.T("admin / 123456  (newer models set password at setup)"),
                    Button = L.T("RESET button inside the housing, or on the pigtail (open the dome/cap to reach it)."),
                    Steps = new[] {
                        L.T("Power the camera and let it boot."),
                        L.T("Press and hold RESET about 15 seconds, until the camera reboots."),
                        L.T("Reconnect, find it again, and log in with admin / 123456 (or set a new password).")
                    },
                    NoButton = L.T("No button: default it from the Uniview NVR's camera menu, or EZStation.")
                };

            if (b.Contains("milesight"))
                return new ResetInfo {
                    Brand = "Milesight",
                    DefaultIp = L.T("DHCP; falls back to 192.168.5.190"), DefaultLogin = L.T("admin / ms1234"),
                    Button = L.T("RESET button on the board / pigtail."),
                    Steps = new[] {
                        L.T("Power the camera and let it boot."),
                        L.T("Press and hold RESET until it reboots (about 5-10 seconds)."),
                        L.T("Reconnect (your PC on 192.168.5.x if no DHCP) and log in admin / ms1234.")
                    },
                    NoButton = ""
                };

            if (b.Contains("ubiquiti") || b.Contains("unifi"))
                return new ResetInfo {
                    Brand = "Ubiquiti (UniFi Protect)",
                    DefaultIp = "DHCP", DefaultLogin = L.T("adopted in the UniFi Protect / controller app"),
                    Button = L.T("Recessed RESET button on the camera body/pigtail."),
                    Steps = new[] {
                        L.T("With the camera powered, press and hold RESET about 10 seconds."),
                        L.T("The LEDs cycle and it reboots to factory defaults."),
                        L.T("Re-adopt it in UniFi Protect.")
                    },
                    NoButton = ""
                };

            if (b.Contains("reolink"))
                return new ResetInfo {
                    Brand = "Reolink",
                    DefaultIp = "DHCP", DefaultLogin = L.T("admin — set/blank password depending on model"),
                    Button = L.T("Pinhole RESET on the body or pigtail (use a paperclip)."),
                    Steps = new[] {
                        L.T("With the camera powered, press and hold the pinhole RESET about 10 seconds."),
                        L.T("It reboots to factory defaults."),
                        L.T("Re-add it in the Reolink app / find its new IP.")
                    },
                    NoButton = ""
                };

            if (b.Contains("vivotek"))
                return new ResetInfo {
                    Brand = "Vivotek",
                    DefaultIp = L.T("DHCP (older models 169.254.x link-local)"), DefaultLogin = L.T("root — set password on first login"),
                    Button = L.T("RESTORE button on the board (distinct from RESET, which only reboots)."),
                    Steps = new[] {
                        L.T("With the camera powered, press and hold RESTORE a few seconds until it reboots."),
                        L.T("Use Vivotek's Shepherd / IW2 tool or DHCP to find its new IP.")
                    },
                    NoButton = ""
                };

            if (b.Contains("bosch"))
                return new ResetInfo {
                    Brand = "Bosch",
                    DefaultIp = L.T("DHCP (link-local 169.254.x if none)"), DefaultLogin = L.T("set service password on first login"),
                    Button = L.T("Many Bosch models have NO reset button — they default from the web UI / Configuration Manager."),
                    Steps = new[] {
                        L.T("Preferred: log in (or use Bosch Configuration Manager) → default from the menu."),
                        L.T("If the model has a hardware default button, hold it ~10 seconds while powered."),
                        L.T("Find it again with Configuration Manager or DHCP.")
                    },
                    NoButton = L.T("Bosch commonly resets via Configuration Manager rather than a button.")
                };

            if (b.Contains("avigilon"))
                return new ResetInfo {
                    Brand = "Avigilon",
                    DefaultIp = L.T("DHCP / link-local (zero-config)"), DefaultLogin = L.T("set on first connection in ACC / web"),
                    Button = L.T("Firmware-revert / reset button on the camera body."),
                    Steps = new[] {
                        L.T("Press and hold the reset button while applying power, keep holding until it reboots."),
                        L.T("Re-discover it in ACC or via DHCP.")
                    },
                    NoButton = ""
                };

            if (b.Contains("xiongmai") || b.Contains("xm"))
                return new ResetInfo {
                    Brand = "Xiongmai / generic OEM (Sofia)",
                    DefaultIp = L.T("192.168.1.10 (or DHCP)"), DefaultLogin = L.T("admin / (blank)"),
                    Button = L.T("Often NO button — many reset only from the NVR/DVR menu or a tiny board pad."),
                    Steps = new[] {
                        L.T("If there's a button/pad: hold it ~10 seconds while powered."),
                        L.T("Otherwise reset from the recorder's camera menu or the XMEye / DeviceManager tool."),
                        L.T("Default login is admin with a blank password.")
                    },
                    NoButton = L.T("Reset from the NVR camera menu or XMEye if there's no button.")
                };

            // Generic fallback — the universal physical procedure.
            return new ResetInfo {
                Brand = string.IsNullOrEmpty(brand) ? "Unknown — check the label" : brand,
                DefaultIp = L.T("check the camera's label / quick guide (often 192.168.1.x or DHCP)"),
                DefaultLogin = L.T("admin — set/confirm password on first login"),
                Button = L.T("Recessed RESET button: on the pigtail, under a rubber cover, inside the dome/bullet, or near the SD-card slot."),
                Steps = new[] {
                    L.T("Power the camera and let it boot."),
                    L.T("Press and hold RESET about 10-20 seconds, until the camera reboots."),
                    L.T("Reconnect, find it again, and set a new admin password."),
                    L.T("If there's no button, the camera may only reset from its NVR's camera menu.")
                },
                NoButton = L.T("Some OEM cameras reset only from the NVR/recorder menu.")
            };
        }

        /// <summary>Formatted physical-reset block for the help dialog.</summary>
        public static string PhysicalBlock(string brand, string model)
        {
            ResetInfo r = For(brand, model);
            var sb = new StringBuilder();
            sb.AppendLine(L.T("PHYSICAL RESET  —  ") + r.Brand);
            sb.AppendLine("Button:  " + r.Button);
            sb.AppendLine("Steps:");
            foreach (var s in r.Steps) sb.AppendLine("   " + (s.StartsWith("   ") ? s : "- " + s));
            sb.AppendLine(L.T("After reset  ->  default IP: ") + r.DefaultIp);
            sb.AppendLine("             login: " + r.DefaultLogin);
            return sb.ToString();
        }
    }
}
