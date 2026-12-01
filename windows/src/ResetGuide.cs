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
                    DefaultIp = "192.168.1.64", DefaultLogin = "admin — set/activate a new password on first login",
                    Button = "Recessed RESET button: inside the housing on domes/turrets (open the cover), on the pigtail on some bullets, or on the board near the microSD slot.",
                    Steps = new[] {
                        "Power the camera and let it finish booting.",
                        "Press and hold RESET about 10-20 seconds until it reboots — this defaults most models.",
                        "If it won't take, use Hikvision's full method: hold RESET for 90 seconds total;",
                        "   at the 30s mark unplug the network cable (keep holding), reconnect it at ~60s,",
                        "   keep holding to 90s, then release. The camera returns to the un-activated state.",
                        "Reconnect, find it again, and set a new admin password."
                    },
                    NoButton = "No button at all is rare on Hikvision; if so, default it from the NVR's camera menu."
                };

            if (b.Contains("dahua") || b.Contains("honeywell") || b.Contains("amcrest") ||
                b.Contains("lorex") || b.Contains("loryta") || m.StartsWith("hc3"))
            {
                string brandName = b.Contains("honeywell") ? "Honeywell 30/35 (Dahua-OEM)"
                                 : b.Contains("amcrest") ? "Amcrest (Dahua-OEM)"
                                 : b.Contains("lorex") ? "Lorex (Dahua-OEM)"
                                 : "Dahua (and OEM: Amcrest, Lorex, Honeywell 30/35)";
                return new ResetInfo {
                    Brand = brandName,
                    DefaultIp = "192.168.1.108  (Honeywell/Lorex: check the label — some ship DHCP)",
                    DefaultLogin = "admin — newer models set the password at first setup",
                    Button = "RESET button by form factor:\n" +
                             "   • Box camera: on the back panel, marked RESET.\n" +
                             "   • Bullet with bracket: on the reset WIRE of the pigtail.\n" +
                             "   • Mini-bullet / dome / eyeball: INSIDE — open the cap/dome (eyeball: under the IR board).\n" +
                             "   • Old IR box (HFW3300/3110): no button — short the BLUE (reset) and ORANGE (gnd) pigtail wires.",
                    Steps = new[] {
                        "Power the camera (12V DC or PoE).",
                        "Press and hold RESET at least 10 seconds until the camera restarts.",
                        "The PWR light (or IR block) blinks off and on — that's the reset.",
                        "Reconnect, find it again, and set a new admin password."
                    },
                    NoButton = "Old IR box models: short the blue + orange pigtail wires for ~10s instead of a button."
                };
            }

            if (b.Contains("axis"))
                return new ResetInfo {
                    Brand = "Axis",
                    DefaultIp = "DHCP; falls back to 192.168.0.90", DefaultLogin = "set the root/admin password on first login",
                    Button = "The CONTROL button on the camera body/board.",
                    Steps = new[] {
                        "Disconnect power (or pull the PoE/network cable).",
                        "Press and HOLD the Control button, and while holding it, reconnect power.",
                        "Keep holding until the Status LED turns AMBER (up to 15 seconds), then release.",
                        "Wait for the Status LED to turn GREEN (up to ~1 minute) — reset done.",
                        "Reconnect and set the IP / root password."
                    },
                    NoButton = ""
                };

            if (b.Contains("hanwha") || b.Contains("wisenet") || b.Contains("samsung") || b.Contains("techwin"))
                return new ResetInfo {
                    Brand = "Hanwha (Wisenet / Samsung Techwin)",
                    DefaultIp = "DHCP; falls back to 192.168.1.100", DefaultLogin = "set credentials at first login",
                    Button = "Recessed RESET button (blue or white), usually on the board / under a cover.",
                    Steps = new[] {
                        "Power the camera and let it finish booting (do NOT press during boot).",
                        "With it running, press and hold RESET for 5 seconds, then release.",
                        "The camera reboots itself to factory defaults.",
                        "Open its IP in a browser and set new credentials."
                    },
                    NoButton = ""
                };

            if (b.Contains("uniview") || b == "unv" || b.Contains("univision"))
                return new ResetInfo {
                    Brand = "Uniview (UNV)",
                    DefaultIp = "192.168.1.13", DefaultLogin = "admin / 123456  (newer models set password at setup)",
                    Button = "RESET button inside the housing, or on the pigtail (open the dome/cap to reach it).",
                    Steps = new[] {
                        "Power the camera and let it boot.",
                        "Press and hold RESET about 15 seconds, until the camera reboots.",
                        "Reconnect, find it again, and log in with admin / 123456 (or set a new password)."
                    },
                    NoButton = "No button: default it from the Uniview NVR's camera menu, or EZStation."
                };

            if (b.Contains("milesight"))
                return new ResetInfo {
                    Brand = "Milesight",
                    DefaultIp = "DHCP; falls back to 192.168.5.190", DefaultLogin = "admin / ms1234",
                    Button = "RESET button on the board / pigtail.",
                    Steps = new[] {
                        "Power the camera and let it boot.",
                        "Press and hold RESET until it reboots (about 5-10 seconds).",
                        "Reconnect (your PC on 192.168.5.x if no DHCP) and log in admin / ms1234."
                    },
                    NoButton = ""
                };

            if (b.Contains("ubiquiti") || b.Contains("unifi"))
                return new ResetInfo {
                    Brand = "Ubiquiti (UniFi Protect)",
                    DefaultIp = "DHCP", DefaultLogin = "adopted in the UniFi Protect / controller app",
                    Button = "Recessed RESET button on the camera body/pigtail.",
                    Steps = new[] {
                        "With the camera powered, press and hold RESET about 10 seconds.",
                        "The LEDs cycle and it reboots to factory defaults.",
                        "Re-adopt it in UniFi Protect."
                    },
                    NoButton = ""
                };

            if (b.Contains("reolink"))
                return new ResetInfo {
                    Brand = "Reolink",
                    DefaultIp = "DHCP", DefaultLogin = "admin — set/blank password depending on model",
                    Button = "Pinhole RESET on the body or pigtail (use a paperclip).",
                    Steps = new[] {
                        "With the camera powered, press and hold the pinhole RESET about 10 seconds.",
                        "It reboots to factory defaults.",
                        "Re-add it in the Reolink app / find its new IP."
                    },
                    NoButton = ""
                };

            if (b.Contains("vivotek"))
                return new ResetInfo {
                    Brand = "Vivotek",
                    DefaultIp = "DHCP (older models 169.254.x link-local)", DefaultLogin = "root — set password on first login",
                    Button = "RESTORE button on the board (distinct from RESET, which only reboots).",
                    Steps = new[] {
                        "With the camera powered, press and hold RESTORE a few seconds until it reboots.",
                        "Use Vivotek's Shepherd / IW2 tool or DHCP to find its new IP."
                    },
                    NoButton = ""
                };

            if (b.Contains("bosch"))
                return new ResetInfo {
                    Brand = "Bosch",
                    DefaultIp = "DHCP (link-local 169.254.x if none)", DefaultLogin = "set service password on first login",
                    Button = "Many Bosch models have NO reset button — they default from the web UI / Configuration Manager.",
                    Steps = new[] {
                        "Preferred: log in (or use Bosch Configuration Manager) → default from the menu.",
                        "If the model has a hardware default button, hold it ~10 seconds while powered.",
                        "Find it again with Configuration Manager or DHCP."
                    },
                    NoButton = "Bosch commonly resets via Configuration Manager rather than a button."
                };

            if (b.Contains("avigilon"))
                return new ResetInfo {
                    Brand = "Avigilon",
                    DefaultIp = "DHCP / link-local (zero-config)", DefaultLogin = "set on first connection in ACC / web",
                    Button = "Firmware-revert / reset button on the camera body.",
                    Steps = new[] {
                        "Press and hold the reset button while applying power, keep holding until it reboots.",
                        "Re-discover it in ACC or via DHCP."
                    },
                    NoButton = ""
                };

            if (b.Contains("xiongmai") || b.Contains("xm"))
                return new ResetInfo {
                    Brand = "Xiongmai / generic OEM (Sofia)",
                    DefaultIp = "192.168.1.10 (or DHCP)", DefaultLogin = "admin / (blank)",
                    Button = "Often NO button — many reset only from the NVR/DVR menu or a tiny board pad.",
                    Steps = new[] {
                        "If there's a button/pad: hold it ~10 seconds while powered.",
                        "Otherwise reset from the recorder's camera menu or the XMEye / DeviceManager tool.",
                        "Default login is admin with a blank password."
                    },
                    NoButton = "Reset from the NVR camera menu or XMEye if there's no button."
                };

            // Generic fallback — the universal physical procedure.
            return new ResetInfo {
                Brand = string.IsNullOrEmpty(brand) ? "Unknown — check the label" : brand,
                DefaultIp = "check the camera's label / quick guide (often 192.168.1.x or DHCP)",
                DefaultLogin = "admin — set/confirm password on first login",
                Button = "Recessed RESET button: on the pigtail, under a rubber cover, inside the dome/bullet, or near the SD-card slot.",
                Steps = new[] {
                    "Power the camera and let it boot.",
                    "Press and hold RESET about 10-20 seconds, until the camera reboots.",
                    "Reconnect, find it again, and set a new admin password.",
                    "If there's no button, the camera may only reset from its NVR's camera menu."
                },
                NoButton = "Some OEM cameras reset only from the NVR/recorder menu."
            };
        }

        /// <summary>Formatted physical-reset block for the help dialog.</summary>
        public static string PhysicalBlock(string brand, string model)
        {
            ResetInfo r = For(brand, model);
            var sb = new StringBuilder();
            sb.AppendLine("PHYSICAL RESET  —  " + r.Brand);
            sb.AppendLine("Button:  " + r.Button);
            sb.AppendLine("Steps:");
            foreach (var s in r.Steps) sb.AppendLine("   " + (s.StartsWith("   ") ? s : "- " + s));
            sb.AppendLine("After reset  ->  default IP: " + r.DefaultIp);
            sb.AppendLine("             login: " + r.DefaultLogin);
            return sb.ToString();
        }
    }
}
