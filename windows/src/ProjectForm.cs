using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CamFinder
{
    /// <summary>
    /// Project window: build one report from several scans of the same site.
    /// Find → "Add current scan as a part" → swap cables / power other cameras → Find → add again → … → Export.
    /// Each part saves model / serial / pictures at the moment it's added (those cameras may be off later).
    /// </summary>
    public class ProjectForm : Form
    {
        private static Project _p;     // the open project stays open for the whole session

        private readonly Func<List<Device>> _currentScan;
        private readonly string _user, _pass;
        private readonly Func<Device, bool> _ensureReach;
        private readonly Action<List<Device>> _runDetails;

        private readonly Label _name = new Label();
        private readonly ListBox _parts = new ListBox();
        private readonly ListView _merged = new ListView();
        private readonly Label _summary = new Label();
        private readonly Label _status = new Label();
        private readonly CheckBox _takePics = new CheckBox();
        private readonly Button _new, _open, _add, _remove, _export, _close;
        private volatile bool _closing;
        private bool _busy;

        public ProjectForm(Func<List<Device>> currentScan, string user, string pass,
                           Func<Device, bool> ensureReach, Action<List<Device>> runDetails)
        {
            _currentScan = currentScan; _user = user ?? ""; _pass = pass ?? "";
            _ensureReach = ensureReach; _runDetails = runDetails;

            Text = L.T("Project — one report from several scans");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ClientSize = new Size(1000, 610);
            MinimumSize = new Size(900, 500);
            Font = new Font("Segoe UI", 9f);

            var projLbl = new Label { Text = "Project:", Location = new Point(14, 16), AutoSize = true };
            _name.Location = new Point(70, 14); _name.AutoSize = true;
            _name.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            _new = new Button { Text = L.T("New project…"), Location = new Point(760, 10), Size = new Size(110, 30), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            _open = new Button { Text = L.T("Open project…"), Location = new Point(876, 10), Size = new Size(110, 30), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            _new.Click += (s, e) => NewProject();
            _open.Click += (s, e) => OpenProject();

            // ---- left: parts ----
            var partsLbl = new Label { Text = L.T("Parts (each scan you added):"), Location = new Point(14, 54), AutoSize = true };
            _parts.Location = new Point(14, 74); _parts.Size = new Size(340, 360);
            _parts.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Bottom;
            _parts.IntegralHeight = false;
            _add = new Button { Text = L.T("➕  Add current scan as a part"), Location = new Point(14, 442), Size = new Size(340, 36), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            _add.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            _add.Click += (s, e) => AddScan();
            _remove = new Button { Text = L.T("Remove selected part"), Location = new Point(14, 484), Size = new Size(160, 28), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            _remove.Click += (s, e) => RemovePart();
            _takePics.Text = L.T("Read model / serial and take pictures now (uses the password)");
            _takePics.Location = new Point(14, 518); _takePics.Size = new Size(345, 36); _takePics.Checked = true;
            _takePics.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;

            // ---- right: merged devices ----
            var mergedLbl = new Label
            {
                Text = L.T("All devices, merged (red = same IP on two devices · yellow = IP changed between parts):"),
                Location = new Point(370, 54), AutoSize = true
            };
            _merged.Location = new Point(370, 74); _merged.Size = new Size(616, 404);
            _merged.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            _merged.View = View.Details; _merged.FullRowSelect = true; _merged.GridLines = true;
            foreach (var c in new[] { "IP:105", "Brand:75", "Model:105", "Heads:46", "Serial:120", "MAC:118", "Parts:85", "Notes:300" })
            {
                var kv = c.Split(':'); _merged.Columns.Add(kv[0], int.Parse(kv[1]));
            }
            _summary.Location = new Point(370, 486); _summary.Size = new Size(616, 40);
            _summary.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _summary.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);

            _status.Location = new Point(14, 570); _status.Size = new Size(720, 30);
            _status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _status.ForeColor = Color.DimGray;
            _export = new Button { Text = L.T("Export one report…"), Location = new Point(750, 564), Size = new Size(140, 34), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            _export.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            _export.Click += (s, e) => ExportReport();
            _close = new Button { Text = L.T("Close"), Location = new Point(896, 564), Size = new Size(90, 34), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            _close.Click += (s, e) => Close();
            CancelButton = _close;

            Controls.AddRange(new Control[] { projLbl, _name, _new, _open, partsLbl, _parts, _add, _remove, _takePics,
                                              mergedLbl, _merged, _summary, _status, _export, _close });
            FormClosing += (s, e) =>
            {
                if (_busy) { e.Cancel = true; Status(L.T("Still reading the cameras — wait for it to finish, then close.")); return; }
                _closing = true;
            };
            // Reopen the last project after an app restart (it's saved on every change).
            if (_p == null && Settings.Current.LastProject.Length > 0 && System.IO.File.Exists(Settings.Current.LastProject))
                try { _p = Project.Load(Settings.Current.LastProject); Status(L.T("Reopened your last project.")); } catch { }
            RefreshView();
        }

        private static void Remember() { if (_p != null) { Settings.Current.LastProject = _p.Path; Settings.Current.Save(); } }

        // ---- project file ----

        private bool NewProject()
        {
            using (var sfd = new SaveFileDialog())
            {
                sfd.Title = L.T("New project — name it after the site");
                sfd.Filter = "TotalCamFinder project (*" + Project.Extension + ")|*" + Project.Extension;
                sfd.FileName = "Site " + DateTime.Now.ToString("yyyy-MM-dd") + Project.Extension;
                if (sfd.ShowDialog(this) != DialogResult.OK) return false;
                try { _p = Project.Create(sfd.FileName); }
                catch (Exception ex) { MessageBox.Show(this, L.T("Couldn't create the project:\n") + ex.Message, L.T("Project")); return false; }
            }
            Remember();
            RefreshView();
            Status(L.T("New project created. Run Find, then add the scan as a part."));
            return true;
        }

        private void OpenProject()
        {
            using (var ofd = new OpenFileDialog())
            {
                ofd.Filter = "TotalCamFinder project (*" + Project.Extension + ")|*" + Project.Extension;
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                try { _p = Project.Load(ofd.FileName); }
                catch (Exception ex) { MessageBox.Show(this, L.T("Couldn't open the project:\n") + ex.Message, L.T("Project")); return; }
            }
            Remember();
            RefreshView();
            Status(L.T("Opened. You can add more parts or export the report."));
        }

        private bool Save()
        {
            try { _p.Save(); return true; }
            catch (Exception ex) { MessageBox.Show(this, L.T("Couldn't save the project:\n") + ex.Message, L.T("Project")); return false; }
        }

        // ---- parts ----

        private void AddScan()
        {
            if (_p == null && !NewProject()) return;
            var devs = _currentScan();
            if (devs.Count == 0) { MessageBox.Show(this, L.T("Nothing found yet — run Find in the main window first, then add it here."), L.T("Project")); return; }
            string label = _p.NextPartLabel();

            bool grab = _takePics.Checked && _pass.Length > 0;
            if (!grab)
            {
                AddPart(label, devs, null);
                Status(_takePics.Checked ? label + L.T(" added — no password typed, so without model / serial / pictures.")
                                         : label + " added.");
                return;
            }

            // Read model / serial and take pictures NOW: these cameras may be unplugged before the report is made.
            var cams = devs.Where(Details.LooksLikeCamera).ToList();
            if (_ensureReach != null) foreach (var d in cams) { try { _ensureReach(d); } catch { } }
            SetBusy(true);
            Status(L.T("Reading model / serial from ") + cams.Count + " camera(s)…");
            string user = _user, pass = _pass;
            var pics = new ConcurrentDictionary<Device, List<string>>();
            new Thread(() =>
            {
                try
                {
                    if (_runDetails != null && cams.Count > 0) _runDetails(cams);
                    int done = 0;
                    Ui(() => Status(L.T("Taking pictures 0/") + cams.Count + "…"));
                    Parallel.ForEach(cams, new ParallelOptions { MaxDegreeOfParallelism = 6 }, d =>
                    {
                        if (_closing) return;
                        try { var l = ExportForm.GrabThumbs(d, user, pass); if (l != null && l.Count > 0) pics[d] = l; } catch { }
                        int n = Interlocked.Increment(ref done);
                        Ui(() => Status(L.T("Taking pictures ") + n + "/" + cams.Count + "…"));
                    });
                }
                catch { }
                Ui(() =>
                {
                    SetBusy(false);
                    AddPart(label, devs, pics);
                    Status(label + " added: " + devs.Count + L.T(" device(s), pictures from ") + pics.Count + " of " + cams.Count + " camera(s).");
                });
            }) { IsBackground = true, Name = "project-add" }.Start();
        }

        private void AddPart(string label, List<Device> devs, IDictionary<Device, List<string>> pics)
        {
            var part = new ProjectPart { Label = label, Added = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
            foreach (var d in devs)
            {
                List<string> l = null;
                if (pics != null) pics.TryGetValue(d, out l);
                part.Devices.Add(ProjectDevice.From(d, l));
            }
            _p.Parts.Add(part);
            if (Save()) RefreshView();
            else _p.Parts.Remove(part);
        }

        private void RemovePart()
        {
            var part = _parts.SelectedItem as ProjectPart;
            if (part == null || _p == null) { Status(L.T("Select a part on the left first.")); return; }
            if (MessageBox.Show(this, L.T("Remove ") + part.Label + " (" + part.Devices.Count + L.T(" devices) from the project?"),
                                L.T("Project"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _p.Parts.Remove(part);
            if (Save()) { RefreshView(); Status(part.Label + " removed."); }
            else _p.Parts.Add(part);
        }

        // ---- merged view ----

        private void RefreshView()
        {
            bool has = _p != null;
            _name.Text = has ? _p.Name : L.T("(none yet — click 'Add current scan' or 'New project')");
            _parts.Items.Clear();
            _merged.Items.Clear();
            _export.Enabled = has && _p.Parts.Count > 0;
            _remove.Enabled = has && _p.Parts.Count > 0;
            if (!has) { _summary.Text = ""; return; }
            foreach (var part in _p.Parts) _parts.Items.Add(part);

            var merged = _p.Merge().OrderBy(m => m.Dev.Ip, new ExportForm.IpComparer()).ToList();
            _merged.BeginUpdate();
            foreach (var m in merged)
            {
                var it = new ListViewItem(m.Dev.Ip);
                it.SubItems.Add(m.Dev.Brand);
                it.SubItems.Add(m.Dev.Model);
                it.SubItems.Add(m.Dev.Heads > 0 ? m.Dev.Heads.ToString() : "");
                it.SubItems.Add(m.Dev.Serial);
                it.SubItems.Add(m.Dev.Mac);
                it.SubItems.Add(string.Join(", ", m.Parts.ToArray()));
                it.SubItems.Add(m.NoteText);
                if (m.Conflict) it.BackColor = Color.FromArgb(255, 214, 214);
                else if (m.IpChanged) it.BackColor = Color.FromArgb(255, 244, 204);
                _merged.Items.Add(it);
            }
            _merged.EndUpdate();

            int conflicts = merged.Count(m => m.Conflict), changed = merged.Count(m => m.IpChanged && !m.Conflict);
            int cams = merged.Count(m => Details.LooksLikeCamera(m.Dev));
            _summary.ForeColor = conflicts > 0 ? Color.FromArgb(180, 0, 0) : SystemColors.ControlText;
            _summary.Text = merged.Count + L.T(" device(s) from ") + _p.Parts.Count + " part(s)" + (cams > 0 ? " — " + cams + " camera(s)" : "") +
                            (conflicts > 0 ? "   ·   " + conflicts + " with a duplicate IP (red)" : "   ·   no IP conflicts") +
                            (changed > 0 ? "   ·   " + changed + " changed IP between parts (yellow)" : "");
        }

        private void ExportReport()
        {
            if (_p == null || _p.Parts.Count == 0) return;
            var merged = _p.Merge();
            var map = new Dictionary<Device, MergedDevice>();
            foreach (var m in merged) map[m.Dev] = m;
            var data = new ReportData
            {
                Title = L.T("TotalCamFinder — ") + _p.Name,
                Subtitle = _p.Parts.Count + " part" + (_p.Parts.Count == 1 ? "" : "s"),
                SnapOf = d => map[d].Snapshots,
                NoteOf = d => map[d].NoteText,
                IsConflict = d => map[d].Conflict,
                IsChanged = d => map[d].IpChanged
            };
            using (var f = new ExportForm(merged.Select(m => m.Dev).ToList(), null, "", "", null, null, data)) f.ShowDialog(this);
        }

        // ---- helpers ----

        private void SetBusy(bool busy)
        {
            _busy = busy; _close.Enabled = !busy;
            _add.Enabled = !busy; _remove.Enabled = !busy && _p != null && _p.Parts.Count > 0;
            _new.Enabled = !busy; _open.Enabled = !busy; _export.Enabled = !busy && _p != null && _p.Parts.Count > 0;
            UseWaitCursor = busy;
        }

        private void Status(string s) { _status.Text = s; }

        private void Ui(Action a) { try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); } catch { } }
    }
}
