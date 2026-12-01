using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;

namespace CamFinder
{
    /// <summary>
    /// ARP-based catch-all discovery (same subnet) plus the temporary-IP trick for reaching a camera
    /// that lives in a different IP range than the laptop.
    /// </summary>
    public static class Arp
    {
        /// <summary>SendARP one host. Returns its MAC string, or "" if no reply / off-subnet.</summary>
        public static string Resolve(IPAddress dest, IPAddress src)
        {
            try
            {
                byte[] mac = new byte[6];
                uint len = 6;
                int rc = Native.SendARP(NetUtil.IpToUint(dest), NetUtil.IpToUint(src), mac, ref len);
                if (rc == 0 && len >= 6) return NetUtil.FormatMac(mac);
            }
            catch { }
            return "";
        }

        /// <summary>
        /// Sweep every host in the interface's subnet with SendARP, in parallel. Any host that returns a MAC
        /// is alive. This finds devices that answer no discovery protocol at all — the true "find the IP" net.
        /// </summary>
        public static List<Device> Sweep(LocalNic nic, Func<bool> cancel = null, int workers = 64)
        {
            var found = new List<Device>();
            var hosts = new List<IPAddress>(NetUtil.SubnetHosts(nic.IpU, nic.MaskU));
            int next = -1;
            var threads = new List<Thread>();
            var gate = new object();

            ThreadStart body = delegate
            {
                while (true)
                {
                    if (cancel != null && cancel()) break;
                    int i = Interlocked.Increment(ref next);
                    if (i >= hosts.Count) break;
                    IPAddress h = hosts[i];
                    if (h.Equals(nic.Ip)) continue;
                    string mac = Resolve(h, nic.Ip);
                    if (mac.Length > 0)
                    {
                        var d = new Device { Ip = h.ToString(), Mac = mac, Source = "ARP" };
                        lock (gate) found.Add(d);
                    }
                }
            };

            int n = Math.Min(workers, Math.Max(1, hosts.Count));
            for (int t = 0; t < n; t++) { var th = new Thread(body); th.IsBackground = true; threads.Add(th); th.Start(); }
            foreach (var th in threads) th.Join();
            return found;
        }

        /// <summary>
        /// Find silent cameras on OTHER subnets without Npcap: for each common camera /24, temporarily add an
        /// IP in that subnet to the adapter, ARP-sweep it, then remove the temp IP. Catches cameras on the usual
        /// default ranges (192.168.0/1/2.x, 10.x…) even when the PC is on a different range. Needs admin.
        /// </summary>
        public static void ForeignSweep(LocalNic nic, IList<uint> networksHostOrder, Func<bool> cancel, Action<Device> onFound, int workers = 128)
        {
            IPAddress mask = IPAddress.Parse("255.255.255.0");
            byte[] own = nic.Ip.GetAddressBytes();
            uint ownNet = (uint)((own[0] << 24) | (own[1] << 16) | (own[2] << 8));
            foreach (uint net in networksHostOrder)
            {
                if (cancel != null && cancel()) return;
                if (net == ownNet) continue;                      // already covered by the normal same-subnet sweep
                byte a = (byte)((net >> 24) & 0xFF), b = (byte)((net >> 16) & 0xFF), c = (byte)((net >> 8) & 0xFF);
                IPAddress temp = new IPAddress(new byte[] { a, b, c, 252 });
                using (var t = TempIp.Add(nic, temp, mask))
                {
                    if (!t.Ok) continue;
                    int next = 0;
                    var threads = new List<Thread>();
                    ThreadStart body = delegate
                    {
                        while (true)
                        {
                            if (cancel != null && cancel()) break;
                            int i = Interlocked.Increment(ref next);
                            if (i > 254) break;
                            if (i == 252) continue;               // our own temp address
                            IPAddress h = new IPAddress(new byte[] { a, b, c, (byte)i });
                            string mac = Resolve(h, temp);
                            if (mac.Length > 0) onFound(new Device { Ip = h.ToString(), Mac = mac, Source = "ARP" });
                        }
                    };
                    int n = Math.Min(workers, 254);
                    for (int w = 0; w < n; w++) { var th = new Thread(body) { IsBackground = true }; threads.Add(th); th.Start(); }
                    foreach (var th in threads) th.Join();
                }
            }
        }

        /// <summary>
        /// A temporary secondary IP added to a NIC so an off-subnet camera becomes reachable. Dispose (or let
        /// the using-block end) to remove it immediately; Windows also drops it on reboot regardless.
        /// </summary>
        public sealed class TempIp : IDisposable
        {
            private uint _ctx;
            private bool _active;
            private bool _viaHelper;      // added by the elevated helper (app not running as admin)
            public IPAddress Address { get; private set; }
            public string Error { get; private set; }

            private TempIp() { }

            /// <summary>Add the temp IP. Needs admin: done directly when the app is elevated, otherwise through the
            /// on-demand admin helper (Windows asks once per session).</summary>
            public static TempIp Add(LocalNic nic, IPAddress address, IPAddress mask)
            {
                var t = new TempIp { Address = address };
                try
                {
                    if (Admin.IsElevated)
                    {
                        uint ctx; int code; string msg;
                        if (AddDirect(nic.Index, address, mask, out ctx, out code, out msg)) { t._ctx = ctx; t._active = true; }
                        else t.Error = msg;
                    }
                    else
                    {
                        var r = Admin.Call("ADDIP", nic.Index.ToString(), address.ToString(), mask.ToString());
                        if (r[0] == "OK") { t._ctx = uint.Parse(r[1]); t._active = true; t._viaHelper = true; }
                        else t.Error = r[r.Length - 1];
                    }
                }
                catch (Exception ex) { t.Error = ex.Message; }
                return t;
            }

            /// <summary>The raw AddIPAddress call (process must be elevated). Used directly and by the helper.</summary>
            internal static bool AddDirect(int ifIndex, IPAddress address, IPAddress mask, out uint ctx, out int code, out string message)
            {
                uint inst;
                uint rc = Native.AddIPAddress(NetUtil.IpToUint(address), NetUtil.IpToUint(mask), (uint)ifIndex, out ctx, out inst);
                code = (int)rc;
                if (rc == Native.NO_ERROR) { message = ""; return true; }
                if (rc == Native.ERROR_DUP_DOMAINNAME) message = "That IP is already on the adapter.";
                else if (rc == Native.ERROR_INVALID_HANDLE) message = "Needs administrator rights to add a temporary IP.";
                else message = "AddIPAddress failed (code " + rc + ").";
                return false;
            }

            public bool Ok { get { return _active; } }

            public void Dispose()
            {
                if (_active)
                {
                    try
                    {
                        if (_viaHelper) Admin.Call("DELIP", _ctx.ToString());
                        else Native.DeleteIPAddress(_ctx);
                    }
                    catch { }
                    _active = false;
                }
            }
        }

        /// <summary>
        /// Pick a free-looking temp address in the camera's subnet: same network as the camera, host part
        /// chosen away from .0/.1/.255 and away from the camera itself.
        /// </summary>
        public static IPAddress PickTempAddress(IPAddress cameraIp, IPAddress mask)
        {
            uint ip = NetUtil.IpToUint(cameraIp);
            uint m = NetUtil.IpToUint(mask);
            uint net = ip & m;
            // candidate host numbers to try, in big-endian host order
            int[] candidates = { 222, 223, 224, 199, 188, 111, 77, 66 };
            foreach (int c in candidates)
            {
                // build network + c in host order
                byte[] nb = NetUtil.UintToIp(net).GetAddressBytes();
                nb[3] = (byte)c;
                var cand = new IPAddress(nb);
                if (!cand.Equals(cameraIp)) return cand;
            }
            byte[] b = NetUtil.UintToIp(net).GetAddressBytes();
            b[3] = 250;
            return new IPAddress(b);
        }
    }
}
