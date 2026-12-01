using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace CamFinder
{
    /// <summary>
    /// A tiny DHCP server. Unactivated Dahua/Honeywell cameras default to DHCP; with no DHCP on the switch they
    /// fall back to APIPA and go invisible. Turn this on and they lease an IP in your range, land on your subnet,
    /// and show up — then you can open/activate them. Use ONLY on an isolated camera switch. Needs admin (port 67).
    /// </summary>
    public sealed class DhcpServer : IDisposable
    {
        private Socket _sock;
        private Thread _thread;
        private volatile bool _running;
        private readonly object _gate = new object();
        private readonly Dictionary<string, uint> _leases = new Dictionary<string, uint>();   // mac -> ip (host order)
        private uint _serverIp, _mask, _poolStart, _poolEnd;
        private Action<Device> _onLease;
        private Action<string> _log;

        public bool Start(IPAddress serverIp, IPAddress mask, IPAddress poolStart, IPAddress poolEnd,
                          Action<Device> onLease, Action<string> log)
        {
            _onLease = onLease; _log = log ?? delegate { };
            _serverIp = Host(serverIp); _mask = Host(mask); _poolStart = Host(poolStart); _poolEnd = Host(poolEnd);
            try
            {
                _sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _sock.EnableBroadcast = true;
                _sock.Bind(new IPEndPoint(IPAddress.Any, 67));
            }
            catch (Exception ex) { _log("DHCP couldn't open port 67: " + ex.Message + " (another DHCP server or tool may be using it — close it and try again)"); return false; }
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
            _log("DHCP server up — handing out " + poolStart + " … " + poolEnd + " (gateway " + serverIp + ").");
            return true;
        }

        private void Loop()
        {
            byte[] buf = new byte[1024];
            EndPoint any = new IPEndPoint(IPAddress.Any, 0);
            try { _sock.ReceiveTimeout = 500; } catch { }
            while (_running)
            {
                int n;
                try { n = _sock.ReceiveFrom(buf, ref any); }
                catch (SocketException) { continue; }
                catch { break; }
                if (n >= 240) { try { Handle(buf, n); } catch { } }
            }
        }

        private void Handle(byte[] p, int n)
        {
            if (p[0] != 1) return;   // only BOOTREQUEST
            if (!(p[236] == 0x63 && p[237] == 0x82 && p[238] == 0x53 && p[239] == 0x63)) return;   // magic cookie
            int msgType = 0; uint requested = 0;
            int i = 240;
            while (i < n)
            {
                byte opt = p[i++];
                if (opt == 255) break;
                if (opt == 0) continue;
                if (i >= n) break;
                int len = p[i++];
                if (i + len > n) break;
                if (opt == 53 && len == 1) msgType = p[i];
                else if (opt == 50 && len == 4) requested = (uint)((p[i] << 24) | (p[i + 1] << 16) | (p[i + 2] << 8) | p[i + 3]);
                i += len;
            }
            if (msgType != 1 && msgType != 3) return;   // DISCOVER / REQUEST only

            string mac = Mac(p, 28);
            _log((msgType == 1 ? "DISCOVER" : "REQUEST") + "  ← " + mac);   // the camera is talking to us
            uint ip = LeaseFor(mac, requested);
            byte type = (byte)(msgType == 1 ? 2 : 5);   // OFFER / ACK
            byte[] reply = BuildReply(p, ip, type);
            try { _sock.SendTo(reply, new IPEndPoint(IPAddress.Broadcast, 68)); } catch { }
            if (msgType == 3)
            {
                _log("Leased " + HostIp(ip) + " to " + mac);
                if (_onLease != null) _onLease(new Device { Ip = HostIp(ip), Mac = mac, Source = "DHCP" });
            }
        }

        private uint LeaseFor(string mac, uint requested)
        {
            lock (_gate)
            {
                uint ip;
                if (_leases.TryGetValue(mac, out ip)) return ip;
                if (requested >= _poolStart && requested <= _poolEnd && !InUse(requested)) { _leases[mac] = requested; return requested; }
                for (uint cand = _poolStart; cand <= _poolEnd; cand++)
                    if (!InUse(cand)) { _leases[mac] = cand; return cand; }
                return _poolStart;   // pool exhausted
            }
        }
        private bool InUse(uint ip) { foreach (var v in _leases.Values) if (v == ip) return true; return false; }

        private byte[] BuildReply(byte[] req, uint yiaddr, byte type)
        {
            byte[] r = new byte[300];
            r[0] = 2; r[1] = 1; r[2] = 6; r[3] = 0;
            Array.Copy(req, 4, r, 4, 4);                 // xid
            r[10] = req[10]; r[11] = req[11];            // flags
            PutIp(r, 16, yiaddr);                        // yiaddr
            PutIp(r, 20, _serverIp);                     // siaddr
            Array.Copy(req, 24, r, 24, 4);               // giaddr
            Array.Copy(req, 28, r, 28, 16);              // chaddr
            r[236] = 0x63; r[237] = 0x82; r[238] = 0x53; r[239] = 0x63;
            int i = 240;
            r[i++] = 53; r[i++] = 1; r[i++] = type;                               // message type
            r[i++] = 54; r[i++] = 4; PutIp(r, i, _serverIp); i += 4;              // server id
            r[i++] = 51; r[i++] = 4; r[i++] = 0; r[i++] = 1; r[i++] = 0x51; r[i++] = 0x80;  // lease 86400s
            r[i++] = 1; r[i++] = 4; PutIp(r, i, _mask); i += 4;                   // subnet mask
            r[i++] = 3; r[i++] = 4; PutIp(r, i, _serverIp); i += 4;               // router
            r[i++] = 6; r[i++] = 4; PutIp(r, i, _serverIp); i += 4;               // DNS
            r[i++] = 255;                                                         // end
            byte[] outp = new byte[Math.Max(300, i)];
            Array.Copy(r, outp, i);
            return outp;
        }

        private static void PutIp(byte[] b, int off, uint hostOrder)
        {
            b[off] = (byte)((hostOrder >> 24) & 0xFF); b[off + 1] = (byte)((hostOrder >> 16) & 0xFF);
            b[off + 2] = (byte)((hostOrder >> 8) & 0xFF); b[off + 3] = (byte)(hostOrder & 0xFF);
        }
        private static uint Host(IPAddress ip) { byte[] b = ip.GetAddressBytes(); return (uint)((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3]); }
        private static string HostIp(uint v) { return ((v >> 24) & 0xFF) + "." + ((v >> 16) & 0xFF) + "." + ((v >> 8) & 0xFF) + "." + (v & 0xFF); }
        private static string Mac(byte[] p, int off)
        {
            return string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}", p[off], p[off + 1], p[off + 2], p[off + 3], p[off + 4], p[off + 5]);
        }

        public void Stop() { _running = false; try { if (_sock != null) _sock.Close(); } catch { } }
        public void Dispose() { Stop(); }
    }
}
