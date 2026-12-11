using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using CamFinder;

/// Runs on the Windows CI machine: exercises the on-demand admin helper for real
/// (adds/removes an actual temporary IP through it) and its safety checks.
class HelperTest
{
    static int fails = 0;
    static void Ck(string what, bool ok) { Console.WriteLine((ok ? "PASS" : "FAIL") + "  " + what); if (!ok) fails++; }

    static bool HasIp(string ip)
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            foreach (var u in ni.GetIPProperties().UnicastAddresses)
                if (u.Address.ToString() == ip) return true;
        return false;
    }
    static bool WaitIp(string ip, bool present)
    {
        for (int i = 0; i < 40; i++) { if (HasIp(ip) == present) return true; Thread.Sleep(250); }
        return false;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == Admin.HelperArg) return Admin.RunHelper(args[1], int.Parse(args[2]));   // helper mode

        Admin.ForceHelperForTests = true;
        var nic = NetUtil.LocalNics().FirstOrDefault(n => n.Ip != null && n.Index > 0);
        Ck("found a network adapter (" + (nic != null ? nic.Name + " " + nic.Ip : "none") + ")", nic != null);
        if (nic == null) return 1;

        Ck("helper answers PING", Admin.Call("PING")[0] == "OK");

        string tip = "10.250.250.250";
        var t = Arp.TempIp.Add(nic, IPAddress.Parse(tip), IPAddress.Parse("255.255.255.255"));
        Ck("temporary IP added through the helper (" + (t.Ok ? "ok" : t.Error) + ")", t.Ok);
        Ck("Windows shows the temporary IP on the adapter", WaitIp(tip, true));
        t.Dispose();
        Ck("temporary IP removed through the helper", WaitIp(tip, false));

        var r = Admin.Call("DELIP", "12345");
        Ck("helper refuses to remove an IP it didn't add", r[0] == "ERR");
        Ck("helper refuses unknown requests", Admin.Call("FORMAT", "C:")[0] == "ERR");

        // MAC/IP code path: the WMI lookup of the adapter's settings works (read-only — don't touch the CI network)
        using (var cfg = MacChanger.AdapterConfig(nic)) Ck("WMI finds the adapter's IP settings (replaces netsh)", cfg != null);
        Admin.Shutdown();

        // A helper started for ANOTHER window must refuse to serve this one.
        string name = "TotalCamFinder-test-" + Guid.NewGuid().ToString("N");
        using (var srv = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            int notMe = Process.GetCurrentProcess().Id == 4 ? 8 : 4;    // the System process: certainly not us
            var p = Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
                        Admin.HelperArg + " " + name + " " + notMe) { UseShellExecute = false });
            var ar = srv.BeginWaitForConnection(null, null);
            ar.AsyncWaitHandle.WaitOne(15000);
            bool exited = p.WaitForExit(15000);
            Ck("helper started for another window refuses and exits (code " + (exited ? p.ExitCode.ToString() : "still running") + ")", exited && p.ExitCode == 2);
            if (!exited) try { p.Kill(); } catch { }
        }

        Console.WriteLine(fails == 0 ? "\nALL GOOD" : "\n" + fails + " FAILED");
        return fails == 0 ? 0 : 1;
    }
}
