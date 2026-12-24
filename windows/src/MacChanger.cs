using System;
using System.Management;
using System.Net;
using System.Text;
using Microsoft.Win32;

namespace CamFinder
{
    /// <summary>
    /// Change or restore a NIC's MAC address — e.g. clone a camera/NVR's MAC to get onto a port-secured
    /// managed-switch port — and "clone" an IP (set the PC to a static IP a camera's IP filter allows).
    /// Needs administrator rights: done directly when the app is elevated, otherwise through the on-demand
    /// admin helper (see Admin). Uses Windows' own management interface (WMI) — no netsh or other programs.
    /// </summary>
    public static class MacChanger
    {
        const string ClassRoot = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

        // ---- public API (validates, then runs directly or via the helper) ----

        public static OpResult SetMac(LocalNic nic, string macText)
        {
            string mac = CleanHex(macText);
            if (mac.Length != 12) return OpResult.Bad(L.T("Enter a 12-hex-digit MAC, e.g. 001122AABBCC."));
            return Admin.IsElevated ? ApplyDirect(nic, mac) : Admin.ToResult(Admin.Call("SETMAC", nic.Id, nic.Name, mac));
        }

        public static OpResult Restore(LocalNic nic)
        {
            return Admin.IsElevated ? ApplyDirect(nic, null) : Admin.ToResult(Admin.Call("SETMAC", nic.Id, nic.Name, ""));
        }

        /// <summary>
        /// Set the adapter's IPv4 to a chosen static address — "clone" an IP the camera's IP-filter allows so the
        /// camera accepts your PC again. Replaces the primary IP (so outgoing traffic really uses it). RestoreIp
        /// puts the adapter back on DHCP.
        /// </summary>
        public static OpResult SetIp(LocalNic nic, string ipText, string maskText, string gwText)
        {
            IPAddress ip;
            if (!IPAddress.TryParse((ipText ?? "").Trim(), out ip)) return OpResult.Bad(L.T("Enter a valid IP, e.g. 192.168.1.50."));
            return Admin.IsElevated ? SetIpDirect(nic, ipText, maskText, gwText)
                                    : Admin.ToResult(Admin.Call("SETIP", nic.Id, nic.Name, ipText ?? "", maskText ?? "", gwText ?? ""));
        }

        public static OpResult RestoreIp(LocalNic nic)
        {
            return Admin.IsElevated ? RestoreIpDirect(nic) : Admin.ToResult(Admin.Call("DHCP", nic.Id, nic.Name));
        }

        // ---- the actual work (elevated process only) ----

        internal static OpResult SetIpDirect(LocalNic nic, string ipText, string maskText, string gwText)
        {
            IPAddress ip, mask, gw = null;
            if (!IPAddress.TryParse((ipText ?? "").Trim(), out ip)) return OpResult.Bad(L.T("Enter a valid IP, e.g. 192.168.1.50."));
            if (!IPAddress.TryParse((maskText ?? "").Trim(), out mask)) mask = IPAddress.Parse("255.255.255.0");
            string g = (gwText ?? "").Trim();
            if (g.Length > 0) IPAddress.TryParse(g, out gw);
            try
            {
                using (var cfg = AdapterConfig(nic))
                {
                    if (cfg == null) return OpResult.Bad(L.T("Couldn't find the adapter's IP settings."));
                    uint rc = Invoke(cfg, "EnableStatic", "IPAddress", new[] { ip.ToString() }, "SubnetMask", new[] { mask.ToString() });
                    if (rc > 1) return OpResult.Bad(L.T("Couldn't set the IP: ") + WmiError(rc));
                    if (gw != null) Invoke(cfg, "SetGateways", "DefaultIPGateway", new[] { gw.ToString() }, "GatewayCostMetric", new ushort[] { 1 });
                }
                return OpResult.Good(L.T("This PC is now ") + ip + L.T(". A camera whose IP filter allows ") + ip + L.T(" will accept you — open it, then clear the filter. Use 'Restore IP' when done."));
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        internal static OpResult RestoreIpDirect(LocalNic nic)
        {
            try
            {
                using (var cfg = AdapterConfig(nic))
                {
                    if (cfg == null) return OpResult.Bad(L.T("Couldn't find the adapter's IP settings."));
                    uint rc = Invoke(cfg, "EnableDHCP");
                    if (rc > 1) return OpResult.Bad(L.T("Couldn't switch back to automatic: ") + WmiError(rc));
                    Invoke(cfg, "SetDNSServerSearchOrder", "DNSServerSearchOrder", null);   // DNS from DHCP too
                }
                return OpResult.Good(L.T("Adapter back to automatic (DHCP)."));
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        internal static OpResult ApplyDirect(LocalNic nic, string macOrNull)
        {
            try
            {
                string sub = FindSubkey(nic);
                if (sub == null) return OpResult.Bad(L.T("Couldn't find the adapter's driver key."));
                using (var k = Registry.LocalMachine.OpenSubKey(ClassRoot + "\\" + sub, true))
                {
                    if (k == null) return OpResult.Bad(L.T("Access denied to the adapter's settings."));
                    if (macOrNull == null) k.DeleteValue("NetworkAddress", false);
                    else k.SetValue("NetworkAddress", macOrNull, RegistryValueKind.String);
                }
                string reset = Bounce(nic);
                return OpResult.Good((macOrNull == null ? L.T("Restored the original MAC. ") : L.T("MAC set to ") + Pretty(macOrNull) + ". ") + reset);
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        // ---- helpers ----

        internal static ManagementObject AdapterConfig(LocalNic nic)
        {
            string id = (nic.Id ?? "").Replace("'", "");
            using (var s = new ManagementObjectSearcher("SELECT * FROM Win32_NetworkAdapterConfiguration WHERE SettingID = '" + id + "'"))
                foreach (ManagementObject o in s.Get()) return o;
            return null;
        }

        // Invoke a WMI method with named parameters ("name", value, "name", value…). Returns ReturnValue.
        static uint Invoke(ManagementObject o, string method, params object[] nameValues)
        {
            ManagementBaseObject inp = nameValues.Length > 0 ? o.GetMethodParameters(method) : null;
            for (int i = 0; i + 1 < nameValues.Length; i += 2) inp[(string)nameValues[i]] = nameValues[i + 1];
            using (var outp = o.InvokeMethod(method, inp, null))
            {
                if (outp == null) return 0;
                object rv = outp["ReturnValue"];
                return rv == null ? 0 : Convert.ToUInt32(rv);
            }
        }

        static string WmiError(uint rc)
        {
            switch (rc)
            {
                case 66: return "invalid subnet mask.";
                case 67: return "error while applying the IP.";
                case 70: return "invalid IP address.";
                case 71: return "invalid gateway.";
                case 84: return "the adapter is disabled or has IP turned off — enable it (and plug the cable in) first.";
                case 91: return "access denied.";
                default: return "Windows error " + rc + ".";
            }
        }

        static string FindSubkey(LocalNic nic)
        {
            using (var root = Registry.LocalMachine.OpenSubKey(ClassRoot))
            {
                if (root == null) return null;
                foreach (var name in root.GetSubKeyNames())
                {
                    if (name.Length != 4) continue;            // 0000..nnnn
                    using (var k = root.OpenSubKey(name))
                    {
                        if (k == null) continue;
                        object guid = k.GetValue("NetCfgInstanceId");
                        if (guid != null && string.Equals(guid.ToString(), nic.Id, StringComparison.OrdinalIgnoreCase))
                            return name;
                    }
                }
            }
            return null;
        }

        // Disable + enable the adapter so a new MAC takes effect (WMI Win32_NetworkAdapter).
        static string Bounce(LocalNic nic)
        {
            try
            {
                string id = (nic.Id ?? "").Replace("'", "");
                using (var s = new ManagementObjectSearcher("SELECT * FROM Win32_NetworkAdapter WHERE GUID = '" + id + "'"))
                    foreach (ManagementObject a in s.Get())
                        using (a)
                        {
                            a.InvokeMethod("Disable", null);
                            System.Threading.Thread.Sleep(1500);
                            a.InvokeMethod("Enable", null);
                            return "Adapter reset — the new address is live.";
                        }
            }
            catch { }
            return "Now disable then enable the adapter (or unplug/replug) for it to take effect.";
        }

        static string CleanHex(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") if (Uri.IsHexDigit(c)) sb.Append(char.ToUpperInvariant(c));
            return sb.ToString();
        }

        static string Pretty(string hex12)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 12; i += 2) { if (i > 0) sb.Append(':'); sb.Append(hex12.Substring(i, 2)); }
            return sb.ToString();
        }
    }
}
