using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace CamFinder
{
    /// <summary>A usable local IPv4 interface (the one plugged into the camera switch, usually).</summary>
    public class LocalNic
    {
        public string Name;         // friendly name
        public string Description;
        public string Mac;
        public IPAddress Ip;
        public IPAddress Mask;
        public int Index;           // IPv4 interface index, used for AddIPAddress
        public string Id;           // adapter GUID {XXXX…} — Npcap device name + registry match
        public byte[] MacBytes;     // raw 6-byte MAC, for building ARP frames
        public bool NoIp;           // connected, but Windows hasn't given it an IPv4 address yet
        public uint IpU { get { return NetUtil.IpToUint(Ip); } }
        public uint MaskU { get { return NetUtil.IpToUint(Mask); } }
        public override string ToString()
        {
            if (NoIp) return (Name ?? "nic") + "  [no IP yet — the DHCP server can still use it]";
            return (Name ?? "nic") + "  [" + (Ip != null ? Ip.ToString() : "?") + "]";
        }
    }

    public static class NetUtil
    {
        /// <summary>IPv4 -> uint in network byte order (identical to Winsock inet_addr), which is what
        /// SendARP / AddIPAddress expect.</summary>
        public static uint IpToUint(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();          // b[0] is the first octet
            return (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24));
        }

        public static uint IpToUint(string ip) { return IpToUint(IPAddress.Parse(ip)); }

        public static IPAddress UintToIp(uint v)
        {
            return new IPAddress(new byte[] { (byte)(v & 0xFF), (byte)((v >> 8) & 0xFF),
                                              (byte)((v >> 16) & 0xFF), (byte)((v >> 24) & 0xFF) });
        }

        /// <summary>All up, non-loopback IPv4 interfaces with an address and mask.</summary>
        public static List<LocalNic> LocalNics()
        {
            var list = new List<LocalNic>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                IPInterfaceProperties props;
                try { props = ni.GetIPProperties(); } catch { continue; }
                int idx = -1;
                try { idx = props.GetIPv4Properties().Index; } catch { continue; }
                bool any = false;
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(ua.Address)) continue;
                    IPAddress mask = null;
                    try { mask = ua.IPv4Mask; } catch { }
                    if (mask == null || mask.Equals(IPAddress.Any)) mask = IPAddress.Parse("255.255.255.0");
                    list.Add(new LocalNic
                    {
                        Name = ni.Name,
                        Description = ni.Description,
                        Mac = FormatMac(ni.GetPhysicalAddress().GetAddressBytes()),
                        MacBytes = ni.GetPhysicalAddress().GetAddressBytes(),
                        Id = ni.Id,
                        Ip = ua.Address,
                        Mask = mask,
                        Index = idx
                    });
                    any = true;
                }
                // Cable in but no IPv4 yet (a bare camera switch has no DHCP: Windows waits about a minute, then
                // gives itself 169.254.x.x). List it anyway so the DHCP server / temp IP can still use it.
                if (!any)
                    list.Add(new LocalNic
                    {
                        Name = ni.Name,
                        Description = ni.Description,
                        Mac = FormatMac(ni.GetPhysicalAddress().GetAddressBytes()),
                        MacBytes = ni.GetPhysicalAddress().GetAddressBytes(),
                        Id = ni.Id,
                        Ip = IPAddress.Any,                          // 0.0.0.0 — matches no camera subnet
                        Mask = IPAddress.Parse("255.255.255.255"),
                        Index = idx,
                        NoIp = true
                    });
            }
            return list;
        }

        public static string FormatMac(byte[] b)
        {
            if (b == null || b.Length < 6) return "";
            return string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}", b[0], b[1], b[2], b[3], b[4], b[5]);
        }

        public static uint Network(uint ip, uint mask) { return ip & mask; }

        public static bool SameSubnet(IPAddress a, IPAddress b, IPAddress mask)
        {
            uint m = IpToUint(mask);
            return (IpToUint(a) & m) == (IpToUint(b) & m);
        }

        public static bool SameSubnet(LocalNic nic, IPAddress ip)
        {
            return (IpToUint(ip) & nic.MaskU) == (nic.IpU & nic.MaskU);
        }

        /// <summary>Broadcast address for an interface (for directed broadcasts).</summary>
        public static IPAddress Broadcast(LocalNic nic)
        {
            uint net = nic.IpU & nic.MaskU;
            uint bcast = net | ~nic.MaskU;
            return UintToIp(bcast);
        }

        /// <summary>Enumerate usable host IPs in the subnet of an interface (skips network + broadcast).
        /// Capped so a huge mask (e.g. /8) can't spin forever during an ARP sweep.</summary>
        public static IEnumerable<IPAddress> SubnetHosts(uint ipNetOrder, uint maskNetOrder, int cap = 1024)
        {
            // Work in big-endian host order for easy incrementing. Mask the IP down to the network address
            // first, so callers may pass either the network address or any host IP on the subnet.
            uint net = ToHost(ipNetOrder & maskNetOrder);
            uint mask = ToHost(maskNetOrder);
            uint hostCount = ~mask;                 // number of addresses - 1
            if (hostCount > (uint)cap) hostCount = (uint)cap;
            for (uint i = 1; i < hostCount; i++)    // skip .0 (network); stop before broadcast
            {
                uint be = net + i;
                yield return UintToIp(ToNet(be));
            }
        }

        // Convert between the network-byte-order uint we store and a big-endian host uint for math.
        private static uint ToHost(uint netOrder)
        {
            return ((netOrder & 0x000000FF) << 24) | ((netOrder & 0x0000FF00) << 8) |
                   ((netOrder & 0x00FF0000) >> 8)  | ((netOrder & 0xFF000000) >> 24);
        }
        private static uint ToNet(uint hostOrder) { return ToHost(hostOrder); } // symmetric byte-swap
    }
}
