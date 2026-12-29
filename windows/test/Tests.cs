using System;
using System.Net;
using CamFinder;

// Console harness to exercise the non-GUI logic on any platform (Linux/Mono included).
class Tests
{
    static int _fail = 0;
    static void Check(string name, bool ok) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + name); if (!ok) _fail++; }

    static byte[] DnsName(string n)
    {
        var b = new System.Collections.Generic.List<byte>();
        // labels split on "." except inside the instance (which has no dots here)
        foreach (var l in n.Split('.')) { b.Add((byte)l.Length); b.AddRange(System.Text.Encoding.UTF8.GetBytes(l)); }
        b.Add(0); return b.ToArray();
    }
    static void DnsRec(System.Collections.Generic.List<byte> m, string name, int type, byte[] rdata)
    {
        m.AddRange(DnsName(name));
        m.AddRange(new byte[] { 0, (byte)type, 0x80, 1, 0, 0, 0, 120, (byte)(rdata.Length >> 8), (byte)rdata.Length });
        m.AddRange(rdata);
    }

    static int Main()
    {
        Console.WriteLine("TotalCamFinder core tests");

        // IpToUint is network byte order: 1.2.3.4 -> bytes 01 02 03 04 -> uint 0x04030201 on LE
        uint u = NetUtil.IpToUint(IPAddress.Parse("1.2.3.4"));
        Check("IpToUint 1.2.3.4 == 0x04030201", u == 0x04030201u);
        Check("UintToIp round trip", NetUtil.UintToIp(u).ToString() == "1.2.3.4");

        // same subnet math
        var mask = IPAddress.Parse("255.255.255.0");
        Check("same subnet .10/.64", NetUtil.SameSubnet(IPAddress.Parse("192.168.1.10"), IPAddress.Parse("192.168.1.64"), mask));
        Check("diff subnet .1.x/.2.x", !NetUtil.SameSubnet(IPAddress.Parse("192.168.1.10"), IPAddress.Parse("192.168.2.64"), mask));

        // subnet host enumeration for a /24 yields 253 usable hosts (.1..=.254 minus nothing extra, cap big)
        int count = 0; IPAddress first = null, last = null;
        uint net = NetUtil.IpToUint(IPAddress.Parse("192.168.1.0"));
        uint m24 = NetUtil.IpToUint(mask);
        foreach (var h in NetUtil.SubnetHosts(net, m24)) { if (first == null) first = h; last = h; count++; }
        Check("/24 host count == 254", count == 254);
        Check("/24 first == .1", first != null && first.ToString() == "192.168.1.1");
        Check("/24 last == .254", last != null && last.ToString() == "192.168.1.254");

        // SubnetHosts must start at the network address even when handed a host IP (ARP-sweep bug guard)
        int c2 = 0; IPAddress f2 = null;
        foreach (var h in NetUtil.SubnetHosts(NetUtil.IpToUint(IPAddress.Parse("192.168.1.50")), m24)) { if (f2 == null) f2 = h; c2++; }
        Check("sweep from host IP still starts at .1", f2 != null && f2.ToString() == "192.168.1.1" && c2 == 254);

        // temp-ip picker stays in subnet and avoids the camera
        var cam = IPAddress.Parse("192.168.1.64");
        var temp = Arp.PickTempAddress(cam, mask);
        Check("temp in camera subnet", NetUtil.SameSubnet(temp, cam, mask));
        Check("temp != camera", !temp.Equals(cam));

        // OUI lookup (loads oui.txt beside the test exe, or embedded)
        Oui.EnsureLoaded();
        string hik = Oui.Vendor("44:19:B6:11:22:33"); // 4419B6 is Hikvision
        Console.WriteLine("    4419B6 -> '" + hik + "'");
        Check("OUI loads something", Oui.Loaded);

        // brand shortener
        Check("short Hikvision", Oui.ShortBrand("Hangzhou Hikvision Digital Technology") == "Hikvision");
        Check("short Dahua", Oui.ShortBrand("Zhejiang Dahua Technology") == "Dahua");
        Check("short Honeywell", Oui.ShortBrand("Honeywell International") == "Honeywell");

        // discovery packet builders produce the right signatures
        byte[] dhip = Discovery.BuildDahuaDhipProbe();
        Check("DHIP probe starts 20 00 00 00 'DHIP'", dhip.Length > 8 && dhip[0]==0x20 && dhip[4]=='D' && dhip[5]=='H' && dhip[6]=='I' && dhip[7]=='P');
        byte[] xm = Discovery.BuildXiongmaiProbe();
        Check("Xiongmai probe is 20 bytes, msg 1530", xm.Length == 20 && xm[0]==0xFF && xm[14]==0xFA && xm[15]==0x05);
        string onvif = Discovery.BuildOnvifProbe();
        Check("ONVIF probe is WS-Discovery Probe", onvif.Contains("Probe") && onvif.Contains("discovery"));
        string sadp = Discovery.BuildSadpProbe();
        Check("SADP probe is inquiry XML", sadp.Contains("<Probe>") && sadp.Contains("inquiry"));


        // ---- other devices: BACnet, EtherNet/IP, PROFINET, Bonjour, NetBIOS, device types ----
        byte[] iam = { 0x81, 0x0B, 0x00, 0x14, 0x01, 0x00, 0x10, 0x00, 0xC4, 0x02, 0x00, 0x30, 0x39, 0x22, 0x05, 0xC4, 0x91, 0x00, 0x21, 0x05 };
        var bd = Probes.ParseBacnetIAm(iam, "10.0.0.5");
        Check("BACnet I-Am -> device 12345, Johnson Controls", bd != null && bd.Name == "BACnet device 12345" && bd.Brand == "Johnson Controls" && bd.Type == "Building control");
        Check("BACnet Who-Is is 12 bytes", Probes.BuildBacnetWhoIs().Length == 12);

        var eip = new System.Collections.Generic.List<byte>();
        eip.AddRange(new byte[] { 0x63, 0x00, 0x30, 0x00 }); eip.AddRange(new byte[20]);
        eip.AddRange(new byte[] { 0x01, 0x00, 0x0C, 0x00, 0x2C, 0x00, 0x01, 0x00 });
        eip.AddRange(new byte[] { 0x00, 0x02, 0xAF, 0x12, 192, 168, 1, 10, 0, 0, 0, 0, 0, 0, 0, 0 });
        eip.AddRange(new byte[] { 0x01, 0x00, 0x0E, 0x00, 0x36, 0x00, 0x14, 0x0B, 0x60, 0x00, 0x78, 0x56, 0x34, 0x12 });
        string pn = "1769-L33ER/A LOGIX5333ER"; eip.Add((byte)pn.Length); eip.AddRange(System.Text.Encoding.ASCII.GetBytes(pn)); eip.Add(3);
        var ed = Probes.ParseEip(eip.ToArray(), "192.168.1.10");
        Check("EtherNet/IP identity -> Allen-Bradley PLC", ed != null && ed.Model == pn && ed.Brand == "Allen-Bradley" && ed.Ip == "192.168.1.10" && ed.Serial == "12345678");

        var dcp = new System.Collections.Generic.List<byte>();
        dcp.AddRange(new byte[] { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x00, 0x1B, 0x1B, 0x11, 0x22, 0x33, 0x88, 0x92, 0xFE, 0xFF, 0x05, 0x01, 0x54, 0x43, 0x46, 0x01, 0x00, 0x00, 0x00, 48 });
        dcp.AddRange(new byte[] { 0x02, 0x01, 0x00, 11, 0x00, 0x00 }); dcp.AddRange(System.Text.Encoding.ASCII.GetBytes("Interroll")); dcp.Add(0);
        dcp.AddRange(new byte[] { 0x02, 0x02, 0x00, 10, 0x00, 0x00 }); dcp.AddRange(System.Text.Encoding.ASCII.GetBytes("c8-mc-01"));
        dcp.AddRange(new byte[] { 0x01, 0x02, 0x00, 14, 0x00, 0x01, 192, 168, 0, 10, 255, 255, 255, 0, 192, 168, 0, 1 });
        var dd = Probes.ParseDcp(dcp.ToArray(), dcp.Count);
        Check("PROFINET DCP -> name, model, IP", dd != null && dd.Name == "c8-mc-01" && dd.Model == "Interroll" && dd.Ip == "192.168.0.10" && dd.Mask == "255.255.255.0" && dd.Gateway == "192.168.0.1" && dd.Mac == "00:1B:1B:11:22:33");
        byte[] dq = Probes.BuildDcpIdentify(new byte[] { 2, 0, 0, 0, 0, 1 });
        Check("DCP identify frame", dq.Length == 60 && dq[12] == 0x88 && dq[13] == 0x92 && dq[14] == 0xFE && dq[15] == 0xFE);

        var md = new System.Collections.Generic.List<byte>();
        md.AddRange(new byte[] { 0, 0, 0x84, 0x00, 0, 0, 0, 1, 0, 0, 0, 2 });
        string inst = "Brother HL-L2350DW series._ipp._tcp.local";
        DnsRec(md, "_ipp._tcp.local", 12, DnsName(inst));
        var srv = new System.Collections.Generic.List<byte> { 0, 0, 0, 0, 0x02, 0x77 }; srv.AddRange(DnsName("BRW1234.local"));
        DnsRec(md, inst, 33, srv.ToArray());
        var txt = new System.Collections.Generic.List<byte>();
        foreach (var kv in new[] { "ty=Brother HL-L2350DW series", "rp=ipp/print" }) { txt.Add((byte)kv.Length); txt.AddRange(System.Text.Encoding.ASCII.GetBytes(kv)); }
        DnsRec(md, inst, 16, txt.ToArray());
        var mi = Probes.ParseMdns(md.ToArray());
        Check("Bonjour printer -> name, host, model, service", mi != null && mi.Instance == "Brother HL-L2350DW series" && mi.Host == "BRW1234.local" && mi.Model == "Brother HL-L2350DW series" && mi.Services.Contains("_ipp._tcp"));

        var nb = new System.Collections.Generic.List<byte> { 0x13, 0x37, 0x84, 0x00, 0, 0, 0, 1, 0, 0, 0, 0, 0x20 };
        for (int k = 0; k < 32; k++) nb.Add(0x41);
        nb.AddRange(new byte[] { 0, 0, 0x21, 0, 1, 0, 0, 0, 0, 0, 37, 2 });
        nb.AddRange(System.Text.Encoding.ASCII.GetBytes("WORKGROUP      ")); nb.AddRange(new byte[] { 0x00, 0x84, 0x00 });
        nb.AddRange(System.Text.Encoding.ASCII.GetBytes("OFFICE-PC      ")); nb.AddRange(new byte[] { 0x00, 0x04, 0x00 });
        Check("NetBIOS status -> computer name", Probes.ParseNetbiosStatus(nb.ToArray()) == "OFFICE-PC");
        Check("NetBIOS query is 50 bytes", Probes.BuildNetbiosStatus().Length == 50);

        Check("device rules loaded", DeviceTypes.Rules.Count > 30);
        Func<Device, int[], string> ty = (dv, ports) => DeviceTypes.Classify(dv, ports, false);
        Check("Kostal MAC (Interroll MultiControl) -> PLC/Industrial", ty(new Device { Vendor = "Kostal Industrie Elektrik GmbH" }, new int[0]) == "PLC/Industrial");
        Check("Hikvision DS-K2604T -> Access control", ty(new Device { Source = "SADP", Model = "DS-K2604T" }, new int[0]) == "Access control");
        Check("Hikvision DS-KD8003 -> Intercom", ty(new Device { Source = "SADP", Model = "DS-KD8003-IME1" }, new int[0]) == "Intercom");
        Check("Hikvision DS-7608NI -> NVR/DVR", ty(new Device { Source = "SADP", Model = "DS-7608NI-K2" }, new int[0]) == "NVR/DVR");
        Check("Hikvision DS-2CD -> Camera", ty(new Device { Source = "SADP", Model = "DS-2CD2143G2-I" }, new int[0]) == "Camera");
        Check("Kantech KT-400 web page -> Access control", ty(new Device { Info = "title Kantech KT-400" }, new[] { 80 }) == "Access control");
        Check("Brother + 9100 -> Printer", ty(new Device { Vendor = "Brother Industries, Ltd." }, new[] { 80, 9100 }) == "Printer");
        Check("Chromecast port -> TV/Media", ty(new Device { }, new[] { 8009 }) == "TV/Media");
        Check("private MAC -> phone/laptop", ty(new Device { Mac = "DA:A1:19:00:00:01" }, new int[0]) == "Phone/laptop (private MAC)");
        Check("SMB port -> Computer", ty(new Device { }, new[] { 445 }) == "Computer");
        Check("FAAC MAC -> Gate/Barrier", ty(new Device { Vendor = "FAAC S.p.A." }, new[] { 80 }) == "Gate/Barrier");
        Check("Model ARC from a non-camera maker is not an alarm panel", ty(new Device { Model = "ARC-1000", Vendor = "Cisco Systems" }, new int[0]) == "Network (switch/router/Wi-Fi)");

        Console.WriteLine(_fail == 0 ? "ALL PASS" : (_fail + " FAILED"));
        return _fail == 0 ? 0 : 1;
    }
}
