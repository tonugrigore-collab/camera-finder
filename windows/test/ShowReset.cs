using System;
using System.Windows.Forms;
using CamFinder;

// Harness: render the reset-help dialog for a sample camera so we can screenshot it.
class ShowReset
{
    [STAThread]
    static void Main(string[] args)
    {
        string brand = args.Length > 0 ? args[0] : "Dahua";
        var d = new Device {
            Ip = "192.168.1.108", Mac = "3C:EF:8C:11:22:33",
            Vendor = "Zhejiang Dahua Technology", Brand = brand,
            Model = "IPC-HDW3849H", Serial = "5J09ABCPAZ12345", HttpPort = 80
        };
        Application.EnableVisualStyles();
        Application.Run(new ResetHelpDialog(d));
    }
}
