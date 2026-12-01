using System;
using System.Runtime.InteropServices;

namespace CamFinder
{
    /// <summary>
    /// P/Invoke into iphlpapi.dll. Used for:
    ///  - SendARP: force an ARP resolution so we can tell if a host is alive and read its MAC (same subnet only).
    ///  - AddIPAddress / DeleteIPAddress: add a *temporary* secondary IP to a NIC so we can reach a camera
    ///    that sits in a different IP range than our laptop. The temp IP vanishes on reboot and we also
    ///    delete it ourselves the moment we are done.
    /// </summary>
    internal static class Native
    {
        // DestIP and SrcIP are IPv4 addresses in network byte order (same layout as inet_addr / NetUtil.IpToUint).
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        public static extern int SendARP(uint DestIP, uint SrcIP, byte[] pMacAddr, ref uint PhyAddrLen);

        // Address and IpMask are in network byte order. IfIndex is the interface index (NetworkInterface IPv4 Index).
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        public static extern uint AddIPAddress(uint Address, uint IpMask, uint IfIndex,
                                               out uint NTEContext, out uint NTEInstance);

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        public static extern uint DeleteIPAddress(uint NTEContext);

        public const uint NO_ERROR = 0;
        public const uint ERROR_DUP_DOMAINNAME = 1221; // address already present
        public const uint ERROR_INVALID_HANDLE = 6;    // caller is not administrator
    }
}
