using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CamFinder
{
    /// <summary>
    /// Export a device report: pick which columns and which devices, then save as PDF, CSV (Excel) or a
    /// printable HTML page. PDF and HTML can include a small snapshot of what each camera head sees.
    /// With a password typed in, model / serial / heads are read from the cameras first.
    /// Column and format choices are remembered for the session.
    /// </summary>
    public class ExportForm : Form
    {
        public const string SnapCol = "Snapshot (PDF / HTML only)";

        // All exportable columns, in report order, with their default-checked state.
        private static readonly string[] ColNames =
            { SnapCol, "IP", "Vendor (from MAC)", "Brand", "Type", "Model", "Heads", "Serial", "Name", "MAC",
              "Web port", "Found by", "Status", "Subnet mask", "Gateway", "Notes" };

        // Remembered across opens within the session.
        private static bool[] _colChecked = { true, true, false, true, false, true, true, true, false, true,
                                              false, false, false, false, false, true };
        private static int _lastFormat = 0; // 0 = PDF, 1 = CSV, 2 = HTML

        private readonly List<Device> _all;
        private readonly string _user, _pass;
        private readonly Func<Device, bool> _ensureReach;
        private readonly Action<List<Device>> _runDetails;
        private readonly CheckedListBox _cols = new CheckedListBox();
        private readonly CheckedListBox _devs = new CheckedListBox();
        private readonly ComboBox _fmt = new ComboBox();
        private readonly Label _status = new Label();
        private readonly Button _export, _cancel, _selAll, _selNone;
        private volatile bool _abort;
        private readonly ReportData _project;   // set when exporting a saved project (pictures/serials already saved)

        public ExportForm(List<Device> all, List<Device> preselected, string user, string pass,
                          Func<Device, bool> ensureReach, Action<List<Device>> runDetails, ReportData project = null)
        {
            _all = all.OrderBy(d => d.Ip, new IpComparer()).ToList();
            _user = user ?? ""; _pass = pass ?? ""; _ensureReach = ensureReach; _runDetails = runDetails;
            _project = project;

            Text = project != null ? L.T("Export project report") : L.T("Export report");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false; MaximizeBox = false;
            ClientSize = new Size(640, 470);
            Font = new Font("Segoe UI", 9f);

            // ---- Columns picker ----
            var colLbl = new Label { Text = L.T("Columns to include:"), Location = new Point(14, 12), AutoSize = true };
            _cols.Location = new Point(14, 34); _cols.Size = new Size(250, 300); _cols.CheckOnClick = true;
            _cols.IntegralHeight = false;
            for (int i = 0; i < ColNames.Length; i++) _cols.Items.Add(L.T(ColNames[i]), _colChecked[i]);

            // ---- Devices picker ----
            var devLbl = new Label { Text = L.T("Devices to include:"), Location = new Point(286, 12), AutoSize = true };
            _devs.Location = new Point(286, 34); _devs.Size = new Size(340, 300); _devs.CheckOnClick = true;
            _devs.IntegralHeight = false;
            var preKeys = new HashSet<string>((preselected ?? new List<Device>()).Select(d => d.Key));
            bool anyPre = preKeys.Count > 0;
            foreach (var d in _all)
            {
                string label = d.Ip.PadRight(16) + " " + ShortLabel(d);
                _devs.Items.Add(new DevItem(d, label), anyPre ? preKeys.Contains(d.Key) : true);
            }

            _selAll = new Button { Text = L.T("All"), Location = new Point(286, 340), Width = 70, Height = 26 };
            _selNone = new Button { Text = L.T("None"), Location = new Point(362, 340), Width = 70, Height = 26 };
            _selAll.Click += (s, e) => SetAllDevs(true);
            _selNone.Click += (s, e) => SetAllDevs(false);

            // ---- Format ----
            var fmtLbl = new Label { Text = L.T("Format:"), Location = new Point(14, 348), AutoSize = true };
            _fmt.Location = new Point(70, 344); _fmt.Width = 190; _fmt.DropDownStyle = ComboBoxStyle.DropDownList;
            _fmt.Items.Add(L.T("PDF report"));
            _fmt.Items.Add(L.T("CSV (opens in Excel)"));
            _fmt.Items.Add(L.T("HTML page (web browser)"));
            _fmt.SelectedIndex = _lastFormat;

            _status.Location = new Point(14, 386); _status.Size = new Size(610, 24);
            _status.Text = project != null
                ? "Uses the model / serial / pictures saved in the project — the cameras don't need to be online."
                : "Model / serial / snapshots use the User / Password at the top of the main window.";
            _status.ForeColor = Color.DimGray;

            // ---- Buttons ----
            _export = new Button { Text = L.T("Export…"), Location = new Point(428, 420), Width = 100, Height = 32 };
            _cancel = new Button { Text = L.T("Cancel"), Location = new Point(536, 420), Width = 90, Height = 32 };
            _export.Click += (s, e) => DoExport();
            _cancel.Click += (s, e) => { _abort = true; DialogResult = DialogResult.Cancel; Close(); };
            AcceptButton = _export; CancelButton = _cancel;

            Controls.AddRange(new Control[] { colLbl, _cols, devLbl, _devs, _selAll, _selNone, fmtLbl, _fmt, _status, _export, _cancel });
        }

        private void SetAllDevs(bool on) { for (int i = 0; i < _devs.Items.Count; i++) _devs.SetItemChecked(i, on); }

        private void DoExport()
        {
            var cols = new List<string>();
            for (int i = 0; i < ColNames.Length; i++) { _colChecked[i] = _cols.GetItemChecked(i); if (_colChecked[i]) cols.Add(ColNames[i]); }

            var devs = new List<Device>();
            for (int i = 0; i < _devs.Items.Count; i++) if (_devs.GetItemChecked(i)) devs.Add(((DevItem)_devs.Items[i]).Dev);
            if (devs.Count == 0) { MessageBox.Show(this, L.T("Pick at least one device."), L.T("Export")); return; }

            _lastFormat = _fmt.SelectedIndex;
            int fmt = _lastFormat;                                  // 0 PDF, 1 CSV, 2 HTML
            bool snap = fmt != 1 && cols.Contains(SnapCol);
            if (fmt == 1) cols.Remove(SnapCol);                     // a CSV is text only — no pictures
            var noteSrc = _project ?? new ReportData();
            if (cols.Contains("Notes") && !devs.Any(d => !string.IsNullOrEmpty(noteSrc.NoteOf(d)))) cols.Remove("Notes");   // only when there are notes
            if (cols.Count == 0) { MessageBox.Show(this, L.T("Pick at least one column."), L.T("Export")); return; }

            string path;
            using (var sfd = new SaveFileDialog())
            {
                string ext = fmt == 0 ? "pdf" : fmt == 1 ? "csv" : "html";
                sfd.Filter = fmt == 0 ? L.T("PDF report") + " (*.pdf)|*.pdf" : fmt == 1 ? "CSV (Excel) (*.csv)|*.csv" : L.T("HTML page") + " (*.html)|*.html";
                sfd.FileName = "TotalCamFinder-report-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + "." + ext;
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                path = sfd.FileName;
            }

            // A saved project already has everything — no need to reach the cameras.
            if (_project != null) { Write(path, fmt, cols, devs, _project); return; }

            // Ask the cameras for model / serial / heads first (needs the password), then grab pictures.
            var cams = devs.Where(Details.LooksLikeCamera).ToList();
            bool lookup = _pass.Length > 0 && cams.Count > 0;
            if (!lookup && !snap) { Write(path, fmt, cols, devs, new ReportData()); return; }

            // Off-subnet cameras: borrow a temp IP for their subnet (same as Open in Browser) — on the UI thread.
            if (_ensureReach != null) foreach (var d in cams) { try { _ensureReach(d); } catch { } }

            SetBusy(true);
            _status.ForeColor = SystemColors.ControlText;
            _status.Text = lookup ? L.T("Reading model / serial / heads…") : L.T("Grabbing pictures…");
            string user = _user, pass = _pass;
            var snaps = new ConcurrentDictionary<string, List<string>>();
            var work = new Thread(() =>
            {
                try
                {
                    if (lookup && _runDetails != null) _runDetails(cams);
                    if (snap && !_abort)
                    {
                        int done = 0;
                        Ui(() => _status.Text = L.T("Grabbing pictures 0/") + cams.Count + "…");
                        var opts = new ParallelOptions { MaxDegreeOfParallelism = 6 };
                        Parallel.ForEach(cams, opts, d =>
                        {
                            if (_abort) return;
                            List<string> list = null;
                            try { list = GrabThumbs(d, user, pass); } catch { }
                            if (list != null && list.Count > 0) snaps[d.Key] = list;
                            int n = Interlocked.Increment(ref done);
                            Ui(() => _status.Text = L.T("Grabbing pictures ") + n + "/" + cams.Count + "…");
                        });
                    }
                }
                catch { }
                if (_abort) return;
                Ui(() =>
                {
                    _status.Text = snap ? L.T("Got pictures from ") + snaps.Count + " of " + cams.Count + L.T(" cameras. Writing report…") : L.T("Writing report…");
                    Write(path, fmt, cols, devs, new ReportData { SnapOf = d => { List<string> l; return snaps.TryGetValue(d.Key, out l) ? l : null; } });
                });
            }) { IsBackground = true, Name = "export" };
            work.Start();
        }

        private void Write(string path, int fmt, List<string> cols, List<Device> devs, ReportData data)
        {
            try
            {
                if (fmt == 0) File.WriteAllBytes(path, PdfReport.Build(cols, devs, data));
                else if (fmt == 1) File.WriteAllText(path, BuildCsv(cols, devs, data), new UTF8Encoding(true)); // BOM so Excel reads UTF-8
                else File.WriteAllText(path, BuildHtml(cols, devs, data), Encoding.UTF8);
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
                DialogResult = DialogResult.OK; Close();
            }
            catch (Exception ex)
            {
                SetBusy(false);
                MessageBox.Show(this, L.T("Could not write the file:\n") + ex.Message, L.T("Export"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void SetBusy(bool busy)
        {
            _export.Enabled = !busy; _cols.Enabled = !busy; _devs.Enabled = !busy;
            _fmt.Enabled = !busy; _selAll.Enabled = !busy; _selNone.Enabled = !busy;
            UseWaitCursor = busy;
        }

        private void Ui(Action a)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); } catch { }
        }

        // ---- Snapshot grabbing -----------------------------------------------------------------

        /// <summary>One small JPEG (base64) per head — entries are null for a head that gave no picture.
        /// Empty list when the camera gave nothing at all. Per head: the camera's own snapshot address
        /// (ONVIF / native API), then known snapshot paths, then one frame from RTSP via the bundled ffmpeg.</summary>
        internal static List<string> GrabThumbs(Device d, string user, string pass)
        {
            var res = new List<string>();
            if (!string.IsNullOrEmpty(d.AuthFailedCreds) && d.AuthFailedCreds == user + "\n" + pass) return res;  // don't lock the account
            int port = d.HttpPort > 0 ? d.HttpPort : 80;
            bool http = PortOpen(d.Ip, port, 2000);
            string ff = Ff.FindExe();
            bool rtsp = ff != null && PortOpen(d.Ip, 554, 1500);
            if (!http && !rtsp) return res;

            int heads = Math.Min(Details.MaxHeads, Math.Max(1, d.Heads));
            var deadline = DateTime.UtcNow.AddSeconds(20 + 8 * heads);
            bool any = false;
            string creds = user + "\n" + pass;
            for (int h = 1; h <= heads; h++)
            {
                Image im = null;
                if (http)
                {
                    var urls = Details.HeadSnapshotUrls(d, h);
                    if (h == 1) foreach (var c in LiveView.Candidates(d)) if (!c.Mjpeg) urls.Add(c.Url);
                    foreach (var url in urls.Distinct())
                    {
                        if (DateTime.UtcNow > deadline) break;
                        int st;
                        im = LiveView.TrySnapshot(url, user, pass, out st);
                        if (im != null) break;
                        // The camera said "wrong password": stop now — more tries could lock the account.
                        if (st == 401 && !string.IsNullOrEmpty(user)) { d.AuthFailedCreds = creds; return any ? res : new List<string>(); }
                    }
                }
                if (im == null && rtsp)
                {
                    var urls = Details.HeadStreamUrls(d, h, user, pass);
                    if (h == 1) urls.AddRange(Ff.RtspUrls(d, user, pass, true));
                    int tries = 0;
                    foreach (var u in urls.Distinct())
                    {
                        if (++tries > 3 || DateTime.UtcNow > deadline) break;
                        im = FfOne(ff, u, 8000);
                        if (im != null) break;
                    }
                }
                if (im != null) { using (im) res.Add(ToThumbBase64(im, 320)); any = true; }
                else res.Add(null);
            }
            return any ? res : new List<string>();
        }

        // Back-compat helper (single picture) — first head.
        internal static string GrabThumbBase64(Device d, string user, string pass)
        {
            var l = GrabThumbs(d, user, pass);
            foreach (var s in l) if (s != null) return s;
            return null;
        }

        private static Image FfOne(string ff, string url, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo(ff,
                    L.T("-nostdin -loglevel error -rtsp_transport tcp -i \"") + url + L.T("\" -frames:v 1 -an ") +
                    L.T("-vf scale=min(640\\,iw):-2 -f image2 -c:v mjpeg -q:v 5 pipe:1"))
                { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                using (var p = Process.Start(psi))
                {
                    var ms = new MemoryStream();
                    var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
                    p.ErrorDataReceived += (s, e) => { };
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return null; }
                    try { copy.Wait(1500); } catch { }
                    if (ms.Length < 128) return null;
                    ms.Position = 0;
                    return LiveView.Decode(ms);
                }
            }
            catch { return null; }
        }

        private static bool PortOpen(string ip, int port, int ms)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(ip, port, null, null);
                    bool ok = ar.AsyncWaitHandle.WaitOne(ms) && c.Connected;
                    try { c.EndConnect(ar); } catch { }
                    return ok;
                }
            }
            catch { return false; }
        }

        internal static string ToThumbBase64(Image im, int maxW)
        {
            int w = Math.Min(maxW, im.Width);
            int h = Math.Max(1, (int)Math.Round(im.Height * (double)w / im.Width));
            using (var bmp = new Bitmap(w, h))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(im, 0, 0, w, h);
                }
                var enc = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
                var ps = new EncoderParameters(1);
                ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 75L);
                using (var ms = new MemoryStream()) { bmp.Save(ms, enc, ps); return Convert.ToBase64String(ms.ToArray()); }
            }
        }

        // ---- Report builders -------------------------------------------------------------------

        private static string BuildCsv(List<string> cols, List<Device> devs) { return BuildCsv(cols, devs, new ReportData()); }

        private static string BuildCsv(List<string> cols, List<Device> devs, ReportData data)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", cols.Select(c => Csv(L.T(c == SnapCol ? "Snapshot" : c)))));
            foreach (var d in devs)
                sb.AppendLine(string.Join(",", cols.Select(c => Csv(data.Cell(d, c)))));
            return sb.ToString();
        }

        private static string BuildHtml(List<string> cols, List<Device> devs, IDictionary<string, List<string>> snaps)
        {
            return BuildHtml(cols, devs, new ReportData { SnapOf = d => { List<string> l; return snaps != null && snaps.TryGetValue(d.Key, out l) ? l : null; } });
        }

        private static string BuildHtml(List<string> cols, List<Device> devs, ReportData data)
        {
            var sb = new StringBuilder();
            sb.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>TotalCamFinder report</title><style>");
            sb.Append("body{font-family:Segoe UI,Arial,sans-serif;margin:28px;color:#1a1a1a}");
            sb.Append("h1{font-size:19px;margin:0 0 2px}.sub{color:#666;font-size:12px;margin-bottom:16px}");
            sb.Append("table{border-collapse:collapse;width:100%;font-size:12px}");
            sb.Append("th,td{border:1px solid #ccc;padding:5px 8px;text-align:left;vertical-align:middle}");
            sb.Append("th{background:#f2f4f7}tr:nth-child(even) td{background:#fafbfc}");
            sb.Append("td.snap{width:210px;padding:4px}td.snap img{width:200px;display:block;border-radius:3px}");
            sb.Append("td.snap .grid{display:flex;flex-wrap:wrap;gap:4px;width:204px}td.snap .grid img,td.snap .grid .none{width:98px}");
            sb.Append("td.snap .grid .none{height:55px;background:#eee;color:#999;font-size:11px;display:flex;align-items:center;justify-content:center;border-radius:3px}");
            sb.Append("td.nosnap{color:#999;text-align:center}");
            sb.Append("tr.conflict td{background:#ffd6d6 !important}tr.changed td{background:#fff4cc !important}");
            sb.Append("tr{page-break-inside:avoid}@media print{body{margin:10px}}</style></head><body>");
            sb.Append("<h1>" + Html(data.Title) + "</h1>");
            sb.Append("<div class=\"sub\">" + Html(DateTime.Now.ToString("yyyy-MM-dd HH:mm")) + " · " + devs.Count + " " + (devs.Count == 1 ? L.T("device") : L.T("devices")) +
                      (string.IsNullOrEmpty(data.Subtitle) ? "" : " · " + Html(data.Subtitle)) + "</div>");
            sb.Append("<table><thead><tr>");
            foreach (var c in cols) sb.Append("<th>" + Html(L.T(c == SnapCol ? "Snapshot" : c)) + "</th>");
            sb.Append("</tr></thead><tbody>");
            foreach (var d in devs)
            {
                sb.Append(data.IsConflict(d) ? "<tr class=\"conflict\">" : data.IsChanged(d) ? "<tr class=\"changed\">" : "<tr>");
                foreach (var c in cols)
                {
                    if (c == SnapCol)
                    {
                        List<string> list = data.SnapOf(d);
                        if (list == null || list.Count == 0 || !list.Exists(x => x != null))
                            sb.Append("<td class=\"snap nosnap\">—</td>");
                        else if (list.Count == 1)
                            sb.Append("<td class=\"snap\"><img alt=\"" + Html(d.Ip) + "\" src=\"data:image/jpeg;base64," + list[0] + "\"></td>");
                        else
                        {
                            sb.Append("<td class=\"snap\"><div class=\"grid\">");
                            for (int i = 0; i < list.Count; i++)
                                sb.Append(list[i] != null
                                    ? "<img alt=\"head " + (i + 1) + "\" title=\"Head " + (i + 1) + "\" src=\"data:image/jpeg;base64," + list[i] + "\">"
                                    : "<div class=\"none\">head " + (i + 1) + " —</div>");
                            sb.Append("</div></td>");
                        }
                    }
                    else sb.Append("<td>" + Html(data.Cell(d, c)) + "</td>");
                }
                sb.Append("</tr>");
            }
            sb.Append("</tbody></table></body></html>");
            return sb.ToString();
        }

        internal static string Val(Device d, string col)
        {
            switch (col)
            {
                case "IP": return d.Ip;
                case "Vendor (from MAC)": return d.Vendor;
                case "Brand": return d.Brand;
                case "Type": return L.T(d.Type);
                case "Model": return d.Model;
                case "Heads": return d.Heads > 0 ? d.Heads.ToString(CultureInfo.InvariantCulture) : "";
                case "Serial": return d.Serial;
                case "Name": return d.Name;
                case "MAC": return d.Mac;
                case "Web port": return d.HttpPort.ToString(CultureInfo.InvariantCulture);
                case "Found by": return d.Source;
                case "Status":
                    if (!d.Activated) return L.T("Needs activation");
                    if (!string.IsNullOrEmpty(d.AuthFailedCreds) && d.AuthFailedCreds == d.DetailsCreds) return L.T("Password rejected");
                    return L.T("Active");
                case "Subnet mask": return d.Mask;
                case "Gateway": return d.Gateway;
            }
            return "";
        }

        private static string ShortLabel(Device d)
        {
            string b = !string.IsNullOrEmpty(d.Brand) ? d.Brand : d.Vendor;
            return (b + (string.IsNullOrEmpty(d.Model) ? "" : " " + d.Model)).Trim();
        }

        private static string Csv(string s)
        {
            if (s == null) s = "";
            if (s.IndexOf(',') >= 0 || s.IndexOf('"') >= 0 || s.IndexOf('\n') >= 0 || s.IndexOf('\r') >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private static string Html(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        private class DevItem
        {
            public readonly Device Dev; private readonly string _label;
            public DevItem(Device d, string label) { Dev = d; _label = label; }
            public override string ToString() { return _label; }
        }

        internal class IpComparer : IComparer<string>
        {
            public int Compare(string a, string b)
            {
                IPAddress ia, ib;
                bool oka = IPAddress.TryParse(a, out ia), okb = IPAddress.TryParse(b, out ib);
                if (oka && okb)
                {
                    byte[] x = ia.GetAddressBytes(), y = ib.GetAddressBytes();
                    for (int i = 0; i < Math.Min(x.Length, y.Length); i++) { int c = x[i].CompareTo(y[i]); if (c != 0) return c; }
                    return x.Length.CompareTo(y.Length);
                }
                return string.Compare(a, b, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>What a report is built from besides the device list: title, pictures, notes and highlights.
    /// Live export: pictures just grabbed. Project export: what was saved with each part.</summary>
    public class ReportData
    {
        public string Title = L.T("TotalCamFinder — device report");
        public string Subtitle = "";
        public Func<Device, List<string>> SnapOf = d => null;
        public Func<Device, string> NoteOf = d => "";
        public Func<Device, bool> IsConflict = d => false;   // red: same IP, different devices
        public Func<Device, bool> IsChanged = d => false;    // yellow: IP changed between parts

        public string Cell(Device d, string col) { return col == "Notes" ? (NoteOf(d) ?? "") : ExportForm.Val(d, col); }
    }
}
