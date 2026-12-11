using System;
using System.Net;
using CamFinder;

// Console harness to exercise the non-GUI logic on any platform (Linux/Mono included).
class Tests
{
    static int _fail = 0;
    static void Check(string name, bool ok) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + name); if (!ok) _fail++; }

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

        Console.WriteLine(_fail == 0 ? "ALL PASS" : (_fail + " FAILED"));
        return _fail == 0 ? 0 : 1;
    }
}
