using System;
using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.Win32;

namespace CamFinder
{
    /// <summary>
    /// Change or restore a NIC's MAC address — e.g. clone a camera/NVR's MAC to get onto a port-secured
    /// managed-switch port. Writes the NetworkAddress value in the adapter's driver key and bounces the
    /// adapter so it takes effect. Needs administrator rights.
    /// </summary>
    public static class MacChanger
    {
        const string ClassRoot = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

        public static OpResult SetMac(LocalNic nic, string macText)
        {
            string mac = CleanHex(macText);
            if (mac.Length != 12) return OpResult.Bad("Enter a 12-hex-digit MAC, e.g. 001122AABBCC.");
            return Apply(nic, mac);
        }

        public static OpResult Restore(LocalNic nic) { return Apply(nic, null); }

        /// <summary>
        /// Set the adapter's IPv4 to a chosen static address — "clone" an IP the camera's IP-filter allows so the
        /// camera accepts your PC again. Replaces the primary IP (so outgoing traffic really uses it). RestoreIp
        /// puts the adapter back on DHCP. Needs administrator rights.
        /// </summary>
        public static OpResult SetIp(LocalNic nic, string ipText, string maskText, string gwText)
        {
            IPAddress ip, mask;
            if (!IPAddress.TryParse((ipText ?? "").Trim(), out ip)) return OpResult.Bad("Enter a valid IP, e.g. 192.168.1.50.");
            if (!IPAddress.TryParse((maskText ?? "").Trim(), out mask)) mask = IPAddress.Parse("255.255.255.0");
            try
            {
                string args = "interface ip set address name=\"" + nic.Name + "\" static " + ip + " " + mask;
                string gw = (gwText ?? "").Trim();
                IPAddress g;
                if (gw.Length > 0 && IPAddress.TryParse(gw, out g)) args += " " + g + " 1";
                int rc = Run("netsh", args);
                if (rc != 0) return OpResult.Bad("Couldn't set the IP (netsh code " + rc + "). Run the app as administrator.");
                return OpResult.Good("This PC is now " + ip + ". A camera whose IP filter allows " + ip + " will accept you — open it, then clear the filter. Use 'Restore IP' when done.");
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        public static OpResult RestoreIp(LocalNic nic)
        {
            try
            {
                Run("netsh", "interface ip set address name=\"" + nic.Name + "\" source=dhcp");
                Run("netsh", "interface ip set dnsservers name=\"" + nic.Name + "\" source=dhcp");
                return OpResult.Good("Adapter back to automatic (DHCP).");
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
        }

        static OpResult Apply(LocalNic nic, string macOrNull)
        {
            try
            {
                string sub = FindSubkey(nic);
                if (sub == null) return OpResult.Bad("Couldn't find the adapter's driver key (run as administrator).");
                using (var k = Registry.LocalMachine.OpenSubKey(ClassRoot + "\\" + sub, true))
                {
                    if (k == null) return OpResult.Bad("Access denied — run the app as administrator.");
                    if (macOrNull == null) k.DeleteValue("NetworkAddress", false);
                    else k.SetValue("NetworkAddress", macOrNull, RegistryValueKind.String);
                }
                string reset = Bounce(nic.Name);
                return OpResult.Good((macOrNull == null ? "Restored the original MAC. " : "MAC set to " + Pretty(macOrNull) + ". ") + reset);
            }
            catch (Exception ex) { return OpResult.Bad(ex.Message); }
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

        static string Bounce(string friendlyName)
        {
            try
            {
                Run("netsh", "interface set interface name=\"" + friendlyName + "\" admin=disabled");
                System.Threading.Thread.Sleep(1500);
                Run("netsh", "interface set interface name=\"" + friendlyName + "\" admin=enabled");
                return "Adapter reset — the new address is live.";
            }
            catch { return "Now disable then enable the adapter (or unplug/replug) for it to take effect."; }
        }

        static int Run(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
            using (var p = Process.Start(psi)) { if (p != null) { p.WaitForExit(8000); return p.HasExited ? p.ExitCode : 0; } }
            return -1;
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
