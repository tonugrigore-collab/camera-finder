using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CamFinder
{
    /// <summary>
    /// Raw layer-2 ARP scanning via Npcap (wpcap.dll). Finds a camera on ANY subnet — even a silent one with
    /// a static IP in a range different from the PC — because ARP works on the wire regardless of IP subnet.
    /// Requires Npcap installed (WinPcap-API-compatible mode) and admin. Returns false (caller falls back) when
    /// Npcap isn't present.
    /// </summary>
    public static class Pcap
    {
        [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        static extern IntPtr pcap_open_live(string dev, int snaplen, int promisc, int to_ms, StringBuilder errbuf);
        [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int pcap_sendpacket(IntPtr p, byte[] buf, int size);
        [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int pcap_next_ex(IntPtr p, ref IntPtr hdr, ref IntPtr data);
        [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern void pcap_close(IntPtr p);

        /// <summary>True if Npcap (wpcap.dll) is installed and loadable.</summary>
        public static bool IsInstalled()
        {
            try { Marshal.PrelinkAll(typeof(Pcap)); return true; }   // throws if wpcap.dll can't be found
            catch { return false; }
        }

        public struct Range
        {
            public uint Start;   // first IP, host byte order (e.g. 192.168.0.0 = 0xC0A80000)
            public int Count;
            public Range(uint start, int count) { Start = start; Count = count; }
        }

        /// <summary>Send ARP requests for every IP in the ranges and collect replies for ~seconds.</summary>
        public static bool ArpScan(LocalNic nic, IList<Range> ranges, int seconds, Action<Device> onFound, Action<string> log)
        {
            if (nic == null || nic.MacBytes == null || nic.MacBytes.Length < 6 || string.IsNullOrEmpty(nic.Id)) return false;
            string dev = "\\Device\\NPF_" + nic.Id;
            var err = new StringBuilder(2048);
            IntPtr h;
            try { h = pcap_open_live(dev, 65536, 1, 100, err); }
            catch (DllNotFoundException) { return false; }
            catch (Exception ex) { if (log != null) log("Npcap: " + ex.Message); return false; }
            if (h == IntPtr.Zero) { if (log != null) log("Npcap open failed: " + err); return false; }

            bool running = true;
            byte[] myMac = nic.MacBytes;
            byte[] myIp = nic.Ip.GetAddressBytes();

            var rx = new Thread(() =>
            {
                IntPtr hdr = IntPtr.Zero, data = IntPtr.Zero;
                byte[] f = new byte[42];
                while (running)
                {
                    int rc;
                    try { rc = pcap_next_ex(h, ref hdr, ref data); } catch { break; }
                    if (rc == 1 && data != IntPtr.Zero)
                    {
                        try
                        {
                            Marshal.Copy(data, f, 0, 42);
                            if (f[12] == 0x08 && f[13] == 0x06 && f[20] == 0x00 && f[21] == 0x02)   // ARP reply
                            {
                                string mac = string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}",
                                    f[22], f[23], f[24], f[25], f[26], f[27]);
                                string ip = f[28] + "." + f[29] + "." + f[30] + "." + f[31];
                                onFound(new Device { Ip = ip, Mac = mac, Source = "ARP" });
                            }
                        }
                        catch { }
                    }
                    else if (rc < 0) break;
                }
            }) { IsBackground = true };
            rx.Start();

            byte[] frame = BuildArpTemplate(myMac, myIp);
            int burst = 0;
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            foreach (var rng in ranges)
            {
                for (int i = 0; i < rng.Count; i++)
                {
                    if (DateTime.UtcNow >= deadline) break;
                    uint ip = rng.Start + (uint)i;
                    frame[38] = (byte)((ip >> 24) & 0xFF);
                    frame[39] = (byte)((ip >> 16) & 0xFF);
                    frame[40] = (byte)((ip >> 8) & 0xFF);
                    frame[41] = (byte)(ip & 0xFF);
                    try { pcap_sendpacket(h, frame, frame.Length); } catch { }
                    if (++burst >= 256) { burst = 0; Thread.Sleep(1); }   // gentle throttle
                }
            }
            while (DateTime.UtcNow < deadline) Thread.Sleep(50);          // let late replies arrive
            running = false;
            try { rx.Join(1500); } catch { }
            try { pcap_close(h); } catch { }
            return true;
        }

        /// <summary>PROFINET DCP "Identify All": Siemens, Interroll and other PROFINET devices answer with their
        /// station name, model and IP — on any subnet, because it is plain Ethernet.</summary>
        public static bool DcpIdentify(LocalNic nic, int seconds, Action<Device> onFound, Action<string> log)
        {
            if (nic == null || nic.MacBytes == null || nic.MacBytes.Length < 6 || string.IsNullOrEmpty(nic.Id)) return false;
            var err = new StringBuilder(2048);
            IntPtr h;
            try { h = pcap_open_live("\\Device\\NPF_" + nic.Id, 65536, 1, 100, err); }
            catch (DllNotFoundException) { return false; }
            catch (Exception ex) { if (log != null) log("Npcap: " + ex.Message); return false; }
            if (h == IntPtr.Zero) return false;
            bool running = true;
            var rx = new Thread(() =>
            {
                IntPtr hdr = IntPtr.Zero, data = IntPtr.Zero;
                byte[] f = new byte[1600];
                while (running)
                {
                    int rc;
                    try { rc = pcap_next_ex(h, ref hdr, ref data); } catch { break; }
                    if (rc == 1 && data != IntPtr.Zero && hdr != IntPtr.Zero)
                    {
                        try
                        {
                            int cap = Marshal.ReadInt32(hdr, 8);            // pcap_pkthdr.caplen (after 8-byte timeval)
                            if (cap < 30 || cap > f.Length) continue;
                            Marshal.Copy(data, f, 0, cap);
                            var d = Probes.ParseDcp(f, cap);
                            if (d != null) onFound(d);
                        }
                        catch { }
                    }
                    else if (rc < 0) break;
                }
            }) { IsBackground = true };
            rx.Start();
            byte[] q = Probes.BuildDcpIdentify(nic.MacBytes);
            try { pcap_sendpacket(h, q, q.Length); Thread.Sleep(400); pcap_sendpacket(h, q, q.Length); } catch { }
            Thread.Sleep(seconds * 1000);
            running = false;
            try { rx.Join(1500); } catch { }
            try { pcap_close(h); } catch { }
            return true;
        }

        static byte[] BuildArpTemplate(byte[] myMac, byte[] myIp)
        {
            byte[] f = new byte[42];
            for (int i = 0; i < 6; i++) f[i] = 0xFF;            // dst = broadcast
            for (int i = 0; i < 6; i++) f[6 + i] = myMac[i];    // src mac
            f[12] = 0x08; f[13] = 0x06;                         // EtherType ARP
            f[14] = 0x00; f[15] = 0x01;                         // htype ethernet
            f[16] = 0x08; f[17] = 0x00;                         // ptype IPv4
            f[18] = 0x06; f[19] = 0x04;                         // hlen / plen
            f[20] = 0x00; f[21] = 0x01;                         // oper = request
            for (int i = 0; i < 6; i++) f[22 + i] = myMac[i];   // sender mac
            for (int i = 0; i < 4; i++) f[28 + i] = myIp[i];    // sender ip
            // target mac stays 0; target ip filled per send (offsets 38..41)
            return f;
        }
    }
}
