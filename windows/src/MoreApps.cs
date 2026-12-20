using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CamFinder
{
    /// "More apps from us": the shared list of our apps (the same apps.json every app reads).
    /// Only the list is downloaded; nothing about the user or the network is sent. This app is left out.
    static class MoreApps
    {
        const string UrlJson = "https://totalnotes.pages.dev/apps.json";
        const string Self = "totalcamfinder";

        [DataContract] class Root { [DataMember(Name = "apps")] public List<Entry> Apps; }
        [DataContract] class Entry
        {
            [DataMember(Name = "id")] public string Id;
            [DataMember(Name = "name")] public string Name;
            [DataMember(Name = "line")] public Dictionary<string, string> Line;
            [DataMember(Name = "ms")] public string Ms;
            [DataMember(Name = "play")] public string Play;
            [DataMember(Name = "web")] public string Web;
        }

        public static void Show(IWin32Window owner, Control ui)
        {
            new Thread(() =>
            {
                List<Entry> apps = null;
                try { apps = Load(); } catch { }
                try { ui.BeginInvoke((Action)(() => ShowList(owner, apps))); } catch { }
            }) { IsBackground = true }.Start();
        }

        static List<Entry> Load()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            byte[] data;
            using (var wc = new WebClient()) data = wc.DownloadData(UrlJson);
            var s = new DataContractJsonSerializer(typeof(Root), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
            Root r;
            using (var ms = new MemoryStream(data)) r = (Root)s.ReadObject(ms);
            var outList = new List<Entry>();
            if (r != null && r.Apps != null)
                foreach (var e in r.Apps) if (e != null && e.Id != Self && !string.IsNullOrEmpty(e.Name)) outList.Add(e);
            return outList;
        }

        static string LineOf(Entry e)
        {
            if (e.Line == null) return "";
            string v;
            string lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            if (e.Line.TryGetValue(lang, out v) && !string.IsNullOrEmpty(v)) return v;
            return e.Line.TryGetValue("en", out v) ? v ?? "" : "";
        }

        static void ShowList(IWin32Window owner, List<Entry> apps)
        {
            if (apps == null || apps.Count == 0)
            {
                MessageBox.Show(owner, "Couldn't load the list. Check the internet and try again.", "More apps from us");
                return;
            }
            using (var f = new Form { Text = "More apps from us", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                                      StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(460, 40 + apps.Count * 58), ShowInTaskbar = false })
            {
                int y = 12;
                foreach (var e in apps)
                {
                    var entry = e;
                    var link = new LinkLabel { Text = e.Name, AutoSize = true, Location = new Point(14, y), Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10f, FontStyle.Bold) };
                    link.LinkClicked += (s, a) => Open(entry);
                    var line = new Label { Text = LineOf(e), AutoSize = false, Location = new Point(14, y + 22), Size = new Size(430, 30) };
                    f.Controls.Add(link); f.Controls.Add(line);
                    y += 58;
                }
                var close = new Button { Text = "Close", DialogResult = DialogResult.OK, Location = new Point(370, y), Width = 76 };
                f.Controls.Add(close); f.AcceptButton = close; f.CancelButton = close;
                f.ClientSize = new Size(460, y + 36);
                f.ShowDialog(owner);
            }
        }

        static void Open(Entry e)
        {
            var tries = new List<string>();
            if (!string.IsNullOrEmpty(e.Ms)) { tries.Add("ms-windows-store://pdp/?productid=" + e.Ms); tries.Add("https://apps.microsoft.com/detail/" + e.Ms); }
            if (!string.IsNullOrEmpty(e.Web)) tries.Add(e.Web);
            if (!string.IsNullOrEmpty(e.Play)) tries.Add("https://play.google.com/store/apps/details?id=" + e.Play);
            foreach (var u in tries)
            {
                try { Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); return; } catch { }
            }
        }
    }
}
