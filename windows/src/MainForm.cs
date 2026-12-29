using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CamFinder
{
    public class MainForm : Form
    {
        private ComboBox _nic;
        private TextBox _pass, _port;
        private ComboBox _user;          // saved logins (user names only — passwords stay hidden)
        private Label _loginState;
        public const string Version = "v3.2.0 (2026-12-29)";   // bump each build so you can tell versions apart
        private CheckBox _arp;
        private Button _find, _open, _changeIp, _reset, _reboot, _copy, _help, _ping, _mac, _dhcp;
        private ListView _list;
        private TextBox _log;
        private ToolStripStatusLabel _status;
        private readonly Dictionary<string, ListViewItem> _rows = new Dictionary<string, ListViewItem>();
        private readonly Dictionary<string, Device> _devs = new Dictionary<string, Device>();
        private readonly HashSet<string> _localIps = new HashSet<string>();
        private readonly object _lock = new object();
        // Temporary IPs added so the browser can reach off-subnet cameras. Kept for the whole
        // session (one per subnet) so opening one camera no longer blocks opening the next; all
        // of them are removed automatically when the app closes.
        private readonly List<Arp.TempIp> _browserTemps = new List<Arp.TempIp>();
        private readonly HashSet<string> _browserTempNets = new HashSet<string>();
        private Thread _scanThread;
        private volatile bool _scanning;
        private volatile bool _cancel;
        private static string _demoShot;

        private void RunDemo()
        {
            Func<string, string, string, string, string, string, int, Device> D = (ip, mac, brand, vendor, model, serial, heads) =>
                new Device { Ip = ip, Mac = mac, Brand = brand, Vendor = vendor, Model = model, Serial = serial, Heads = heads,
                             Type = "Camera", Source = "ONVIF", Mask = "255.255.255.0", Gateway = "192.168.1.1" };
            var demo = new[] {
                D("192.168.1.64", "44:19:B6:3A:51:0C", "Hikvision", "Hangzhou Hikvision Digital Technology", "DS-2CD2387G2-LU", "DS-2CD2387G2-LU20231104AAWRK12345678", 1),
                D("192.168.1.65", "44:19:B6:3A:52:8F", "Hikvision", "Hangzhou Hikvision Digital Technology", "DS-2CD2347G2-LU", "DS-2CD2347G2-LU20230917AAWRL23456789", 1),
                D("192.168.1.90", "AC:CC:8E:A4:10:22", "Axis", "Axis Communications AB", "P3727-PLE", "ACCC8EA41022", 4),
                D("192.168.1.91", "AC:CC:8E:B2:7C:05", "Axis", "Axis Communications AB", "P3248-LVE", "ACCC8EB27C05", 1),
                D("192.168.1.108", "3C:EF:8C:61:0A:7B", "Dahua", "Zhejiang Dahua Technology", "IPC-HDW3849H-AS-PV", "8L0A61PAZ7B2C91", 1),
                D("192.168.1.120", "00:09:18:5D:22:E1", "Hanwha", "Hanwha Vision", "XNV-8081Z", "ZQ5D22E1T00119A", 1),
                D("192.168.1.200", "44:19:B6:11:0F:42", "Hikvision", "Hangzhou Hikvision Digital Technology", "DS-7616NXI-K2", "DS-7616NXI-K21620231201CCRRK98765432", 16),
            };
            // The screenshot shows a typical site: the PC on the cameras' network.
            var fake = new LocalNic { Name = "Ethernet", Ip = IPAddress.Parse("192.168.1.50"), Mask = IPAddress.Parse("255.255.255.0") };
            _nic.Items.Clear(); _nic.Items.Add(fake); _nic.SelectedIndex = 0;
            demo[6].Type = "NVR";
            Size = new Size(1366, 768);
            _user.Text = "admin"; SetPass("demopass1"); ShowLoggedIn("admin", false);
            foreach (var d in demo) Upsert(d);
            Log(L.T("Found 7 devices on 192.168.1.0/24 — model / serial read with the saved login."));
            SetStatus(L.T("Done. 7 device(s) found."));
            var t = new System.Windows.Forms.Timer { Interval = 2500 };
            t.Tick += (s, e) =>
            {
                t.Stop();
                try
                {
                    using (var bmp = new Bitmap(Width, Height))
                    {
                        DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                        bmp.Save(_demoShot, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                catch { }
                Close();
            };
            t.Start();
        }

        [STAThread]
        static int Main(string[] args)
        {
            // Elevated helper mode: started by the app itself (Windows asks once) to do admin-only network changes.
            if (args.Length == 3 && args[0] == Admin.HelperArg)
            {
                int parent;
                return int.TryParse(args[2], out parent) ? Admin.RunHelper(args[1], parent) : 1;
            }
            // The app runs as a normal user; features that need admin rights ask for them when used (see Admin).
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Store screenshots: "--demo shot.png" fills sample cameras, saves a picture of the window and exits.
            if (args.Length >= 2 && args[0] == "--demo") { _demoShot = args[1]; }
            if (args.Length == 3 && args[0] == "--demo") L.Force(args[2]);   // "--demo shot.png ro": picture in that language
            L.Init();
            Application.Run(new MainForm());
            return 0;
        }

        public MainForm()
        {
            Text = "TotalCamFinder  " + Version + L.T("  — all brands, one app");
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }   // the app's own icon in the title bar / taskbar
            Width = 1330; Height = 600; StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(820, 480);
            Font = new Font("Segoe UI", 9f);

            var top = new Panel { Dock = DockStyle.Top, Height = 72, Padding = new Padding(8) };
            // NOTE: top is added to the form AFTER _list (further below), so the Dock.Fill list does not
            // render underneath it. Docked siblings are laid out highest-z-order first, so the Fill control
            // must have the lowest z-order (be added first) to avoid overlapping the top bar.

            var lblNic = new Label { Text = L.T("Network adapter (the one on the camera switch):"), AutoSize = true, Location = new Point(10, 6) };
            _nic = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(10, 24), Width = 330 };
            top.Controls.Add(lblNic); top.Controls.Add(_nic);

            var lblU = new Label { Text = L.T("User"), AutoSize = true, Location = new Point(360, 6) };
            _user = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Location = new Point(360, 24), Width = 110 };
            var lblP = new Label { Text = L.T("Password"), AutoSize = true, Location = new Point(476, 6) };
            _pass = new TextBox { UseSystemPasswordChar = true, Location = new Point(476, 24), Width = 110 };
            var btnLogin = new Button { Text = L.T("Login"), Location = new Point(590, 22), Width = 82, Height = 27 };
            _loginState = new Label { AutoSize = true, Location = new Point(360, 51), ForeColor = Color.DimGray, Text = L.T("Not logged in") };
            top.Controls.Add(lblU); top.Controls.Add(_user); top.Controls.Add(lblP); top.Controls.Add(_pass);
            top.Controls.Add(btnLogin); top.Controls.Add(_loginState);
            btnLogin.Click += (s, e) => Login();
            _pass.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { Login(); e.SuppressKeyPress = true; } };
            _user.SelectionChangeCommitted += (s, e) =>
            {
                var li = _user.SelectedItem as LoginItem;
                if (li == null) return;
                SetPass(li.L.Password);
                Settings.Current.Use(li.L);
                ShowLoggedIn(li.L.User, true);
            };
            var forget = new ContextMenuStrip();
            forget.Items.Add(L.T("Forget this saved login"), null, (s, e) =>
            {
                var li = _user.SelectedItem as LoginItem;
                if (li == null) return;
                Settings.Current.Forget(li.L);
                SetPass("");
                FillLogins(null);
                _user.Text = li.L.User;
                _loginState.Text = L.T("Login forgotten — type a password and press Login");
            });
            _user.ContextMenuStrip = forget;
            _pass.TextChanged += (s, e) =>
            {
                if (_settingPass) return;
                _loginState.Text = L.T("Press Login to use and save this password"); _loginState.ForeColor = Color.DarkOrange;
            };
            FillLogins(Settings.Current.Last);
            if (Settings.Current.Last != null) { SetPass(Settings.Current.Last.Password); ShowLoggedIn(Settings.Current.Last.User, false); }
            else _user.Text = "admin";

            _arp = new CheckBox { Text = L.T("Deep ARP sweep"), Checked = true, AutoSize = true, Location = new Point(680, 26) };
            top.Controls.Add(_arp);

            _find = new Button { Text = L.T("🔍  Find Cameras"), Location = new Point(830, 18), Width = 130, Height = 34 };
            _find.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            _find.Click += (s, e) => OnFind();
            top.Controls.Add(_find);

            // Editable web port used by "Open in Browser" — fills from the selected device, override for an NVR on a custom port.
            var lblPort = new Label { Text = L.T("Web port"), AutoSize = true, Location = new Point(980, 6) };
            _port = new TextBox { Location = new Point(980, 24), Width = 72 };
            _port.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { OpenInBrowser(); e.SuppressKeyPress = true; } };
            top.Controls.Add(lblPort); top.Controls.Add(_port);

            var btnCheck = new Button { Text = L.T("Check IP free…"), Location = new Point(1065, 18), Width = 132, Height = 34 };
            btnCheck.Click += (s, e) =>
            {
                var d = Selected(); var n = SelectedNic();
                string pre = d != null ? d.Ip : (n != null ? n.Ip.ToString() : "");
                new IpCheckForm(() => SelectedNic(), pre).Show(this);
            };
            top.Controls.Add(btnCheck);

            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, MultiSelect = false, HideSelection = false };
            _list.Columns.Add("IP", 118);
            _list.Columns.Add(L.T("Vendor (from MAC)"), 165);
            _list.Columns.Add(L.T("Brand"), 82);
            _list.Columns.Add(L.T("Type"), 95);
            _list.Columns.Add(L.T("Model"), 120);
            _list.Columns.Add(L.T("Heads"), 48);
            _list.Columns.Add(L.T("Serial"), 150);
            _list.Columns.Add(L.T("Name"), 105);
            _list.Columns.Add("MAC", 125);
            _list.Columns.Add(L.T("Port"), 46);
            _list.Columns.Add(L.T("Found by"), 78);
            _list.Columns.Add(L.T("Status"), 80);
            _list.ItemActivate += (s, e) => { if (StoreLicense.Allowed) LiveSelected(); else OpenInBrowser(); };   // double-click or Enter
            _list.ColumnClick += SortByColumn;
            _list.SelectedIndexChanged += (s, e) => { var d = Selected(); if (_port != null) _port.Text = d != null ? d.HttpPort.ToString() : ""; };
            Controls.Add(_list);     // Fill added first (lowest z-order)...
            Controls.Add(top);       // ...then the top bar, so it reserves the top and the list sits below it

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 104, Padding = new Padding(8) };
            Controls.Add(bottom);

            // Bottom row, left to right (fits the window; nothing overlaps)
            int bx = 10;
            Func<string, int, Button> B = (t, w) => { var b = MakeBtn(bottom, t, bx, 8, w); bx += b.Width + 6; return b; };
            _open = B(L.T("Open in Browser"), 130); _open.Click += (s, e) => OpenInBrowser();
            _changeIp = B(L.T("Change IP…"), 110); _changeIp.Click += (s, e) => { if (Gate()) ChangeIp(); };
            _reset = B(L.T("Factory Reset…"), 120); _reset.Click += (s, e) => { if (Gate()) FactoryReset(); };
            _reboot = B(L.T("Reboot"), 76); _reboot.Click += (s, e) => { if (Gate()) Reboot(); };
            _copy = B(L.T("Copy IP"), 76); _copy.Click += (s, e) => CopyIp();
            _ping = B(L.T("Ping"), 70); _ping.Click += (s, e) => PingSelected();
            var btnLive = B(L.T("Live View"), 100); btnLive.Click += (s, e) => { if (Gate()) LiveSelected(); };
            _mac = B(L.T("Clone MAC/IP…"), 120); _mac.Click += (s, e) => { if (Gate()) CloneMac(); };
            _dhcp = B(L.T("DHCP server…"), 120); _dhcp.Click += (s, e) => { if (Gate()) ShowDhcp(); };
            var btnExport = B(L.T("Export…"), 86); btnExport.Click += (s, e) => { if (Gate()) Export(); };
            var btnProject = B(L.T("Project…"), 90); btnProject.Click += (s, e) => { if (Gate()) ShowProject(); };
            _help = B(L.T("Reset help"), 100); _help.Click += (s, e) => ResetHelp();
            // camera actions only for cameras, recorders, intercoms and access devices; others keep browser, copy IP and ping
            _list.SelectedIndexChanged += (s, e) =>
            {
                var d = Selected();
                bool cam = d == null || Details.LooksLikeCamera(d);
                _changeIp.Enabled = _reset.Enabled = _reboot.Enabled = btnLive.Enabled = _help.Enabled = cam;
            };

            _log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                                 Location = new Point(10, 44), Width = 920, Height = 50, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom,
                                 BackColor = Color.FromArgb(246, 246, 246) };
            bottom.Controls.Add(_log);

            var strip = new StatusStrip();
            _status = new ToolStripStatusLabel { Text = L.T("Ready. Pick your adapter and click Find Cameras.") };
            strip.Items.Add(_status);
            Controls.Add(strip);

            Load += (s, e) => PopulateNics();

            // Trial / full version (Microsoft Store). Read in the background; never blocks the window.
            _buy = new LinkLabel { AutoSize = true, Location = new Point(1206, 27), Visible = false, Text = L.T("Buy full version") };
            _buy.LinkClicked += (s, e) => BuyNow();
            top.Controls.Add(_buy);
            var more = new LinkLabel { AutoSize = true, Location = new Point(1206, 8), Text = L.T("More apps from us") };
            more.LinkClicked += (s, e) => MoreApps.Show(this, this);
            top.Controls.Add(more);
            var langLink = new LinkLabel { AutoSize = true, Location = new Point(1206, 46), Text = L.T("Language") };
            langLink.LinkClicked += (s, e) =>
            {
                var menu = new ContextMenuStrip();
                foreach (var lg in L.Langs)
                {
                    string code = lg[0];
                    var it = new ToolStripMenuItem(code == "" ? L.T("Automatic (Windows language)") : lg[1]) { Checked = L.Chosen == code };
                    it.Click += (s2, e2) =>
                    {
                        Settings.Current.Language = code; Settings.Current.Save();
                        if (MessageBox.Show(this, L.T("Restart TotalCamFinder now to change the language?"), L.T("Language"), MessageBoxButtons.YesNo) == DialogResult.Yes)
                            Application.Restart();
                    };
                    menu.Items.Add(it);
                }
                menu.Show(langLink, new Point(0, langLink.Height));
            };
            top.Controls.Add(langLink);
            Shown += (s, e) =>
            {
                if (_demoShot != null) { RunDemo(); return; }
                IntPtr h = Handle;
                new Thread(() =>
                {
                    StoreLicense.Refresh(h);
                    try { BeginInvoke((Action)ApplyLicense); } catch { }
                }) { IsBackground = true }.Start();
            };
        }

        private Button MakeBtn(Control parent, string text, int x, int y, int w)
        {
            var b = new Button { Text = text, Location = new Point(x, y), Width = w, Height = 30 };
            b.Width = Math.Max(w, TextRenderer.MeasureText(text, b.Font).Width + 18);   // longer languages
            parent.Controls.Add(b);
            return b;
        }

        // ---- UI helpers ----
        private void Ui(Action a) { if (IsDisposed) return; if (InvokeRequired) { try { BeginInvoke(a); } catch { } } else a(); }
        private void Log(string m) { Ui(() => { _log.AppendText(DateTime.Now.ToString("HH:mm:ss ") + m + "\r\n"); }); }
        private void SetStatus(string m) { Ui(() => _status.Text = m); }

        private void PopulateNics()
        {
            RefreshNics();
            // Keep the list current: a cable plugged in, an adapter getting its IP (or 169.254.x.x a minute later),
            // a temp IP added… Windows tells us, and opening the dropdown re-reads it too.
            var t = new System.Windows.Forms.Timer { Interval = 700 };
            t.Tick += (s, e) => { t.Stop(); if (!_nic.DroppedDown) RefreshNics(); };
            NetworkChange.NetworkAddressChanged += (s, e) => Ui(() => { t.Stop(); t.Start(); });
            NetworkChange.NetworkAvailabilityChanged += (s, e) => Ui(() => { t.Stop(); t.Start(); });
            _nic.DropDown += (s, e) => RefreshNics();
            Oui.EnsureLoaded();
            Log("TotalCamFinder " + Version + " started.");
            Log(Oui.Loaded ? L.T("Vendor database loaded.") : L.T("Vendor database not found (brand names limited)."));
        }

        // Re-read the adapters, keeping the one you picked (same adapter, and same IP when it still has it).
        private void RefreshNics()
        {
            var cur = _nic.SelectedItem as LocalNic;
            var nics = NetUtil.LocalNics();
            int pick = -1;
            if (cur != null)
            {
                pick = nics.FindIndex(n => n.Id == cur.Id && n.Ip != null && n.Ip.Equals(cur.Ip));
                if (pick < 0) pick = nics.FindIndex(n => n.Id == cur.Id && !n.NoIp);
                if (pick < 0) pick = nics.FindIndex(n => n.Id == cur.Id);
            }
            bool same = nics.Count == _nic.Items.Count;
            for (int i = 0; same && i < nics.Count; i++) same = nics[i].ToString() == _nic.Items[i].ToString();
            if (same) return;                                       // nothing changed — leave the box alone
            _nic.BeginUpdate();
            _nic.Items.Clear();
            foreach (var n in nics) _nic.Items.Add(n);
            if (nics.Count > 0) _nic.SelectedIndex = pick >= 0 ? pick : 0;
            _nic.EndUpdate();
        }

        private LocalNic SelectedNic() { return _nic.SelectedItem as LocalNic; }

        // ---- scanning ----
        // The Find button doubles as Stop while a scan is running, so it is never greyed out.
        private void OnFind()
        {
            if (_scanning) { _cancel = true; SetStatus(L.T("Stopping…")); return; }
            StartScan();
        }

        private void StartScan()
        {
            var nics = new List<LocalNic>();
            foreach (var o in _nic.Items) nics.Add((LocalNic)o);   // probe on every adapter
            if (nics.Count == 0) { MessageBox.Show(this, L.T("No connected network adapter found — plug the cable into the camera switch (or turn on Wi-Fi), then try again."), "TotalCamFinder"); return; }
            var cur = SelectedNic();
            if (cur != null && cur.NoIp)
                Log(cur.Name + L.T(" has no IP yet. Windows gives itself one (169.254.x.x) about a minute after the cable goes in — ") +
                    L.T("or start the DHCP server: it puts 192.168.1.1 on this adapter and hands cameras an IP."));
            _localIps.Clear();
            foreach (var n in nics) _localIps.Add(n.Ip.ToString());   // so we can drop the technician's own machine

            _scanning = true; _cancel = false;
            _find.Text = L.T("■  Stop");                                  // stays clickable; click again to cancel
            lock (_lock) { _rows.Clear(); _devs.Clear(); }
            Ui(() => _list.Items.Clear());
            SetStatus(L.T("Scanning…"));
            Log(L.T("Scan started on ") + nics.Count + " adapter(s).");
            if (!Pcap.IsInstalled()) Log(L.T("Tip: install Npcap (free) to find silent cameras on other subnets."));
            string scanUser = UserName(), scanPass = _pass.Text;   // for the model / serial lookup

            _scanThread = new Thread(() =>
            {
                try
                {
                    Discovery.ScanAll(nics, 5, Upsert, Log);
                    if (!_cancel && Pcap.IsInstalled())
                    {
                        // PROFINET (Siemens, Interroll and other industrial devices) — plain Ethernet, any subnet
                        SetStatus(L.T("Looking for PROFINET devices…"));
                        var dcp = new List<Thread>();
                        foreach (var nic in nics)
                        {
                            var n = nic;
                            var t = new Thread(() => { try { Pcap.DcpIdentify(n, 3, Upsert, Log); } catch { } }) { IsBackground = true };
                            dcp.Add(t); t.Start();
                        }
                        foreach (var t in dcp) t.Join(6000);
                    }
                    if (_arp.Checked && !_cancel)
                    {
                        SetStatus(L.T("ARP sweep across all subnets…"));
                        foreach (var nic in nics)
                        {
                            if (_cancel) break;
                            foreach (var d in Arp.Sweep(nic, () => _cancel)) Upsert(d);
                        }
                    }
                    if (_arp.Checked && !_cancel)
                    {
                        // Raw-ARP on EVERY wired adapter, not just the selected one — with several IPs, the
                        // camera's switch may be on an adapter other than the one picked in the dropdown.
                        bool npcap = Pcap.IsInstalled();
                        foreach (var nic in nics)
                        {
                            if (_cancel) break;
                            if (nic.MacBytes == null || nic.MacBytes.Length < 6) continue;
                            if (npcap)
                            {
                                SetStatus(L.T("Raw ARP sweep (Npcap) on ") + nic.Name + " …");
                                Log(L.T("Raw ARP (Npcap) on ") + nic.Name + "  [" + nic.Ip + "]");
                                Pcap.ArpScan(nic, RawArpRanges(), 6, Upsert, Log);
                            }
                            else
                            {
                                SetStatus(L.T("Off-subnet sweep on ") + nic.Name + " …");
                                Arp.ForeignSweep(nic, CommonSubnets(), () => _cancel, Upsert);
                            }
                        }
                    }
                    if (!_cancel) ResolveMissingMacs(nics);
                    if (!_cancel) { SetStatus(L.T("Identifying devices…")); FingerprintPass(); }
                    if (!_cancel && scanPass.Length > 0) { SetStatus(L.T("Reading model / serial / heads…")); DetailsPass(scanUser, scanPass, null); }
                }
                catch (Exception ex) { Log(L.T("Scan error: ") + ex.Message); }
                finally
                {
                    _scanning = false;
                    int n; lock (_lock) n = _devs.Count;
                    Ui(() => { _find.Text = L.T("🔍  Find Cameras"); _find.Enabled = true; });
                    SetStatus((_cancel ? "Stopped. " : "Done. ") + n + L.T(" device(s) found."));
                    Log((_cancel ? L.T("Scan stopped: ") : L.T("Scan complete: ")) + n + " device(s).");
                }
            }) { IsBackground = true };
            _scanThread.Start();
        }

        // For protocol hits that carry no MAC (e.g. ONVIF), fill MAC via ARP from whichever adapter shares
        // the device's subnet, so we can name the vendor. Covers every local subnet, not just the selected one.
        private void ResolveMissingMacs(List<LocalNic> nics)
        {
            List<Device> todo = new List<Device>();
            lock (_lock) foreach (var d in _devs.Values) if (string.IsNullOrEmpty(d.Mac)) todo.Add(d);
            foreach (var d in todo)
            {
                IPAddress ip; if (!IPAddress.TryParse(d.Ip, out ip)) continue;
                foreach (var nic in nics)
                {
                    if (!NetUtil.SameSubnet(nic, ip)) continue;    // SendARP only works on-subnet
                    string mac = Arp.Resolve(ip, nic.Ip);
                    if (!string.IsNullOrEmpty(mac)) { d.Mac = mac; d.FillVendorFromMac(); Ui(() => RenderRow(d)); break; }
                }
            }
        }

        // Identify each device (camera / printer / switch / PC / NAS) by port + SNMP fingerprinting, in parallel.
        // Password lookup: model, serial, number of heads and per-head picture/stream addresses (Details.Fill).
        // Only camera-like devices are asked; a rejected password is not retried (account lock-out safety).
        // Runs on a background thread. Pass a device list to limit it, or null for every camera found.
        internal void DetailsPass(string user, string pass, List<Device> only)
        {
            List<Device> all;
            if (only != null) all = new List<Device>(only);
            else lock (_lock) all = new List<Device>(_devs.Values);
            all.RemoveAll(d => !Details.LooksLikeCamera(d));
            int next = -1, rejected = 0;
            var threads = new List<Thread>();
            ThreadStart body = delegate
            {
                while (true)
                {
                    if (_cancel && only == null) break;
                    int i = Interlocked.Increment(ref next);
                    if (i >= all.Count) break;
                    var d = all[i];
                    try { Details.Fill(d, user, pass); } catch { }
                    if (d.AuthFailedCreds == user + "\n" + pass) Interlocked.Increment(ref rejected);
                    Ui(() => RenderRow(d));
                }
            };
            int n = Math.Min(8, Math.Max(1, all.Count));
            for (int t = 0; t < n; t++) { var th = new Thread(body) { IsBackground = true }; threads.Add(th); th.Start(); }
            foreach (var th in threads) th.Join();
            if (rejected > 0) Log(L.T("Password rejected by ") + rejected + L.T(" camera(s) — not retried, to avoid locking the account."));
        }

        private void FingerprintPass()
        {
            List<Device> all;
            lock (_lock) all = new List<Device>(_devs.Values);
            int next = -1;
            var threads = new List<Thread>();
            ThreadStart body = delegate
            {
                while (true)
                {
                    if (_cancel) break;
                    int i = Interlocked.Increment(ref next);
                    if (i >= all.Count) break;
                    var d = all[i];
                    try { var r = Fingerprint.Probe(d.Ip); Fingerprint.InferType(d, r); } catch { }
                    Ui(() => RenderRow(d));
                }
            };
            int n = Math.Min(16, Math.Max(1, all.Count));
            for (int t = 0; t < n; t++) { var th = new Thread(body) { IsBackground = true }; threads.Add(th); th.Start(); }
            foreach (var th in threads) th.Join();
        }

        private void Upsert(Device d)
        {
            if (d == null || string.IsNullOrEmpty(d.Ip)) return;
            if (_localIps.Contains(d.Ip)) return;   // skip this PC itself
            Device merged;
            lock (_lock)
            {
                if (_devs.TryGetValue(d.Key, out merged)) merged.MergeFrom(d);
                else { merged = d; _devs[d.Key] = merged; }
                merged.FillVendorFromMac();
            }
            Ui(() => RenderRow(merged));
        }

        private void RenderRow(Device d)
        {
            bool reachable = IsReachable(d);
            ListViewItem it;
            if (!_rows.TryGetValue(d.Key, out it))
            {
                it = new ListViewItem(d.Ip);
                for (int i = 0; i < 11; i++) it.SubItems.Add("");
                it.Tag = d.Key;
                _rows[d.Key] = it;
                _list.Items.Add(it);
            }
            it.SubItems[0].Text = d.Ip;
            it.SubItems[1].Text = d.Vendor;
            it.SubItems[2].Text = d.Brand;
            it.SubItems[3].Text = L.T(d.Type);
            it.SubItems[4].Text = d.Model;
            it.SubItems[5].Text = d.Heads > 0 ? d.Heads.ToString() : "";
            it.SubItems[6].Text = d.Serial;
            it.SubItems[7].Text = d.Name;
            it.SubItems[8].Text = d.Mac;
            it.SubItems[9].Text = d.HttpPort.ToString();
            it.SubItems[10].Text = d.Source;
            string creds = UserName() + "\n" + _pass.Text;
            it.SubItems[11].Text = reachable ? L.T("ready") : L.T("off-subnet");
            if (!string.IsNullOrEmpty(d.AuthFailedCreds) && d.AuthFailedCreds == creds) it.SubItems[11].Text = L.T("wrong password");
            it.BackColor = reachable ? Color.White : Color.FromArgb(255, 249, 214);
            if (!d.Activated) { it.SubItems[11].Text = L.T("INACTIVE"); it.BackColor = Color.FromArgb(255, 224, 224); }
        }

        private bool IsReachable(Device d)
        {
            IPAddress ip; if (!IPAddress.TryParse(d.Ip, out ip)) return false;
            foreach (var o in _nic.Items) if (NetUtil.SameSubnet((LocalNic)o, ip)) return true;
            return false;
        }

        private Device Selected()
        {
            if (_list.SelectedItems.Count == 0) return null;
            string key = _list.SelectedItems[0].Tag as string;
            Device d; lock (_lock) { _devs.TryGetValue(key, out d); } return d;
        }

        private void SortByColumn(object sender, ColumnClickEventArgs e)
        {
            _list.ListViewItemSorter = new ColSorter(e.Column);
            _list.Sort();
        }

        // ---- actions ----
        private void LiveSelected()
        {
            var d = Selected(); if (d == null) { Beep(); return; }
            try
            {
                var f = new LiveForm(d, SelectedNic(), UserName(), _pass.Text);   // in-app live view, no browser plug-in
                f.Show(this); f.Activate(); f.BringToFront();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, L.T("Couldn't open live view:\n") + ex.Message, L.T("Live View"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenInBrowser()
        {
            var d = Selected(); if (d == null) { Beep(); return; }
            int port = EffectivePort(d);
            string url = (port == 443 ? "https://" : "http://") + d.Ip +
                         ((port == 80 || port == 443) ? "" : ":" + port) + "/";
            string err;
            if (!EnsureReach(d, out err)) { MessageBox.Show(this, err, "TotalCamFinder", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            // Open on the port that actually answers: the reported/typed port first, then 80, 443, 8080, 8443.
            var tries = new List<int> { port };
            foreach (int q in new[] { 80, 443, 8080, 8443 }) if (!tries.Contains(q)) tries.Add(q);
            string ip = d.Ip;
            Log(L.T("Opening ") + ip + "...");
            new Thread(() =>
            {
                int ok = -1;
                foreach (int q in tries)
                {
                    try { using (var c = new System.Net.Sockets.TcpClient()) { if (c.ConnectAsync(ip, q).Wait(1200) && c.Connected) { ok = q; break; } } }
                    catch { }
                }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (ok < 0) { Log(ip + L.T(" didn't answer on web ports ") + string.Join(", ", tries) + L.T("; opening port ") + port + " anyway."); Launch(url); return; }
                        if (ok != d.HttpPort) { d.HttpPort = ok; RenderRow(d); }
                        Launch((ok == 443 ? "https://" : "http://") + ip + ((ok == 80 || ok == 443) ? "" : ":" + ok) + "/");
                    }));
                }
                catch { }
            }) { IsBackground = true }.Start();
        }

        // Make an off-subnet camera reachable by borrowing a temporary IP on the selected adapter. The temp IP
        // stays for the whole session (one per subnet) and is removed when you close the app — so there's no
        // blocking popup, and several off-subnet cameras can be opened (or snapshotted) one after another.
        // Returns false with a reason when it can't (no adapter picked, or Windows refused the temp IP).
        private bool EnsureReach(Device d, out string error)
        {
            error = null;
            if (IsReachable(d)) return true;
            var sel = SelectedNic();
            if (sel == null) { error = L.T("Pick the adapter connected to the camera switch first."); return false; }
            IPAddress camIp;
            if (!IPAddress.TryParse(d.Ip, out camIp)) { error = L.T("Not a valid IP: ") + d.Ip; return false; }
            IPAddress mask = ParseMaskOr(d.Mask, "255.255.255.0");
            string netKey = NetKey(camIp, mask);
            if (_browserTempNets.Contains(netKey)) return true;   // this subnet already has a temp IP

            IPAddress temp = Arp.PickTempAddress(camIp, mask);
            var t = Arp.TempIp.Add(sel, temp, mask);
            if (!t.Ok) { error = L.T("Could not add a temporary IP:\n") + t.Error; return false; }
            _browserTemps.Add(t);
            _browserTempNets.Add(netKey);
            Log(L.T("Added temporary IP ") + temp + " on " + sel.Name + L.T(" to reach ") + d.Ip + L.T(" — stays until you close the app"));
            SetStatus(L.T("Temporary IP ") + temp + L.T(" added to reach ") + d.Ip + L.T(". Removed when you close the app."));
            return true;
        }

        // Project: one report from several scans of the same site (cameras that can't all be online at once).
        // ---- trial / full version ----
        private LinkLabel _buy;

        private void ApplyLicense()
        {
            string st = StoreLicense.StatusText;
            Text = "TotalCamFinder  " + Version + L.T("  — all brands, one app") + (st.Length > 0 ? "   ·   " + st : "");
            _buy.Visible = StoreLicense.Current != StoreLicense.State.Full;
            if (StoreLicense.Current == StoreLicense.State.Free)
                Log(L.T("Free version: Find, Open in Browser, Ping, Copy IP and Reset help. Buy the full version to unlock everything."));
        }

        /// <summary>True when the feature may run; otherwise explains and offers the purchase.</summary>
        private bool Gate()
        {
            if (StoreLicense.Allowed) return true;
            string price = StoreLicense.Price.Length > 0 ? " (" + StoreLicense.Price + ")" : "";
            var r = MessageBox.Show(this,
                L.T("The free trial has ended.\n\nThe full version") + price + L.T(" is a one-time purchase and unlocks for good:\n") +
                L.T("  •  Change IP — every brand\n  •  Live View of every head\n  •  Reports (PDF / Excel / web) with pictures\n") +
                L.T("  •  Projects — scan a site in parts, one report\n  •  DHCP server, Clone MAC/IP\n  •  Factory reset and reboot\n\n") +
                L.T("Free forever: Find, Open in Browser, Ping, Copy IP, Reset help.\n\nBuy the full version now?"),
                L.T("TotalCamFinder full version"), MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r == DialogResult.Yes) BuyNow();
            return false;
        }

        private async void BuyNow()
        {
            string msg = await StoreLicense.Buy(Handle);
            if (msg == null)
            {
                ApplyLicense();
                MessageBox.Show(this, L.T("Thank you! TotalCamFinder is now the full version."), "TotalCamFinder");
            }
            else if (msg.Length > 0) MessageBox.Show(this, msg, "TotalCamFinder");
        }

        private void ShowProject()
        {
            string u = UserName(), p = _pass.Text;
            using (var f = new ProjectForm(() => { lock (_lock) return new List<Device>(_devs.Values); }, u, p,
                                           dev => { string e; return EnsureReach(dev, out e); },
                                           list => DetailsPass(u, p, list)))
                f.ShowDialog(this);
        }

        // Export a report: opens the picker (which columns, which devices, CSV or HTML). Pre-checks the rows
        // currently selected in the grid, or all of them if nothing is selected.
        private void Export()
        {
            List<Device> all;
            lock (_lock) all = new List<Device>(_devs.Values);
            if (all.Count == 0) { MessageBox.Show(this, L.T("Nothing to export yet — run Find first."), "TotalCamFinder"); return; }
            var pre = new List<Device>();
            foreach (ListViewItem it in _list.SelectedItems)
            {
                string k = it.Tag as string; Device d;
                if (k != null && _devs.TryGetValue(k, out d)) pre.Add(d);
            }
            string u = UserName(), p = _pass.Text;
            using (var f = new ExportForm(all, pre, u, p,
                                          dev => { string e; return EnsureReach(dev, out e); },
                                          list => DetailsPass(u, p, list)))
                f.ShowDialog(this);
        }

        // Network key (network address + mask): tells whether a camera's subnet already has a temp IP.
        private static string NetKey(IPAddress ip, IPAddress mask)
        {
            byte[] a = ip.GetAddressBytes(), m = mask.GetAddressBytes();
            var n = new byte[a.Length];
            for (int i = 0; i < n.Length && i < m.Length; i++) n[i] = (byte)(a[i] & m[i]);
            return new IPAddress(n) + "/" + mask;
        }

        // Remove every temporary IP we added for Open-in-Browser (called when the app closes).
        private void DropBrowserTemps()
        {
            foreach (var t in _browserTemps) { try { t.Dispose(); } catch { } }
            _browserTemps.Clear();
            _browserTempNets.Clear();
        }

        protected override void OnFormClosing(FormClosingEventArgs e) { DropBrowserTemps(); Admin.Shutdown(); base.OnFormClosing(e); }

        // Port for Open in Browser: the Web-port box if it holds a valid number, else the device's detected port.
        private int EffectivePort(Device d)
        {
            int p;
            if (_port != null && int.TryParse(_port.Text.Trim(), out p) && p > 0 && p <= 65535) return p;
            return d.HttpPort > 0 ? d.HttpPort : 80;
        }

        private void ChangeIp()
        {
            var d = Selected(); if (d == null) { Beep(); return; }
            using (var dlg = new ChangeIpDialog(d))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string ip = dlg.IpValue, mask = dlg.MaskValue, gw = dlg.GwValue;
                RunWithReach(d, "Change IP", () =>
                {
                    // each maker's own method first (Hikvision, Axis, Dahua/Honeywell…), then ONVIF for every other brand
                    return Details.SetIp(d, U(), P(), ip, mask, gw);
                });
            }
        }

        private void FactoryReset()
        {
            var d = Selected(); if (d == null) { Beep(); return; }
            using (var dlg = new ResetDialog(d.Ip))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                bool full = dlg.Full;
                RunWithReach(d, "Factory reset", () =>
                {
                    if (d.Brand == "Hikvision") { var r = Hik.FactoryReset(d, U(), P(), full); if (r.Ok) return r; return Onvif.FactoryReset(d, U(), P(), full); }
                    return Onvif.FactoryReset(d, U(), P(), full);
                });
            }
        }

        private void Reboot()
        {
            var d = Selected(); if (d == null) { Beep(); return; }
            if (MessageBox.Show(this, L.T("Reboot ") + d.Ip + "?", "TotalCamFinder", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            RunWithReach(d, "Reboot", () =>
            {
                if (d.Brand == "Hikvision") { var r = Hik.Reboot(d, U(), P()); if (r.Ok) return r; }
                return Onvif.Reboot(d, U(), P());
            });
        }

        private void CopyIp()
        {
            var d = Selected(); if (d == null) { Beep(); return; }
            try { Clipboard.SetText(d.Ip); SetStatus(L.T("Copied ") + d.Ip); } catch { }
        }

        private void ResetHelp()
        {
            var d = Selected(); if (d == null) { Beep(); return; }
            using (var dlg = new ResetHelpDialog(d)) dlg.ShowDialog(this);
        }

        private void PingSelected()
        {
            var d = Selected(); if (d == null) { Beep(); return; }
            int mode = AskPingMode(d.Ip);                  // 1 = 4 packets, 2 = continuous, 0 = cancelled
            if (mode == 0) return;
            new PingForm(d.Ip, mode == 2).Show(this);      // non-modal, so several pings can run while you work
        }

        // Small popup asked when Ping is pressed: 4 packets or continuous (-t).
        private int AskPingMode(string ip)
        {
            int result = 0;
            using (var f = new Form())
            {
                f.Text = L.T("Ping ") + ip;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = false; f.MaximizeBox = false; f.ShowInTaskbar = false;
                f.ClientSize = new Size(360, 128);
                f.Font = new Font("Segoe UI", 9f);
                f.Controls.Add(new Label { Text = L.T("How do you want to ping ") + ip + "?", AutoSize = true, Location = new Point(16, 20) });
                var four = new Button { Text = L.T("4 packets"), Location = new Point(16, 64), Width = 150, Height = 42 };
                var cont = new Button { Text = L.T("Continuous (-t)"), Location = new Point(194, 64), Width = 150, Height = 42 };
                four.Click += (s, e) => { result = 1; f.Close(); };
                cont.Click += (s, e) => { result = 2; f.Close(); };
                f.Controls.Add(four); f.Controls.Add(cont);
                f.ShowDialog(this);
            }
            return result;
        }

        private void CloneMac()
        {
            var nic = SelectedNic();
            if (nic == null) { Beep(); return; }
            var d = Selected();   // prefill from the selected device, if any
            string pMac = d != null ? d.Mac : "";
            string pIp = d != null ? d.Ip : "";
            string pMask = (d != null && !string.IsNullOrEmpty(d.Mask)) ? d.Mask : "255.255.255.0";
            using (var f = new MacForm(nic, pMac, pIp, pMask)) f.ShowDialog(this);
        }

        private void ShowDhcp()
        {
            var nic = SelectedNic();
            if (nic == null) { MessageBox.Show(this, L.T("Pick the adapter wired to the camera switch first (top-left)."), L.T("DHCP server")); return; }
            new DhcpForm(nic, Upsert, SetDhcpOn).Show(this);   // modeless: keeps handing out IPs while you work
        }

        // Light the DHCP button green while the server is running, so you can see it's on at a glance.
        private void SetDhcpOn(bool on)
        {
            Ui(() =>
            {
                if (on)
                {
                    _dhcp.FlatStyle = FlatStyle.Flat;
                    _dhcp.BackColor = Color.FromArgb(33, 160, 72);
                    _dhcp.ForeColor = Color.White;
                    _dhcp.Text = L.T("DHCP server ● ON");
                }
                else
                {
                    _dhcp.FlatStyle = FlatStyle.Standard;
                    _dhcp.UseVisualStyleBackColor = true;
                    _dhcp.BackColor = SystemColors.Control;
                    _dhcp.ForeColor = SystemColors.ControlText;
                    _dhcp.Text = L.T("DHCP server…");
                }
            });
        }

        // Ranges the Npcap raw-ARP sweep covers: all private camera space (192.168/16, 169.254/16) plus a few
        // common 10.x / 172.16.x /24s — catches a silent camera on a static IP in any of these ranges.
        private static List<Pcap.Range> RawArpRanges()
        {
            return new List<Pcap.Range>
            {
                new Pcap.Range(0xC0A80000u, 65536),  // 192.168.0.0/16
                new Pcap.Range(0xA9FE0000u, 65536),  // 169.254.0.0/16
                new Pcap.Range(0x0A000000u, 256),    // 10.0.0.0/24
                new Pcap.Range(0x0A000100u, 256),    // 10.0.1.0/24
                new Pcap.Range(0x0A010100u, 256),    // 10.1.1.0/24
                new Pcap.Range(0xAC100000u, 256),    // 172.16.0.0/24
            };
        }

        // Common camera /24s the no-Npcap off-subnet sweep borrows an IP in and ARP-scans (host-order networks).
        private static List<uint> CommonSubnets()
        {
            return new List<uint>
            {
                0xC0A80100u, // 192.168.1.0
                0xC0A80000u, // 192.168.0.0
                0xC0A80200u, // 192.168.2.0
                0xC0A86400u, // 192.168.100.0
                0x0A000000u, // 10.0.0.0
                0x0A000100u, // 10.0.1.0
                0xAC100000u, // 172.16.0.0
            };
        }

        /// <summary>Ensure the device is reachable (temp IP if off-subnet), run op on a worker, show the result.</summary>
        private void RunWithReach(Device d, string title, Func<OpResult> op)
        {
            if (string.IsNullOrEmpty(U())) { MessageBox.Show(this, L.T("Enter the camera's admin user and password first (top-right)."), title); return; }
            var sel = SelectedNic();
            SetStatus(title + " on " + d.Ip + " …");
            new Thread(() =>
            {
                Arp.TempIp temp = null;
                try
                {
                    if (!IsReachable(d) && sel != null)
                    {
                        IPAddress mask = ParseMaskOr(d.Mask, "255.255.255.0");
                        IPAddress t = Arp.PickTempAddress(IPAddress.Parse(d.Ip), mask);
                        temp = Arp.TempIp.Add(sel, t, mask);
                        if (temp.Ok) Log(L.T("Temp IP ") + t + L.T(" added to reach ") + d.Ip);
                        else Log(L.T("Temp IP failed: ") + temp.Error);
                    }
                    OpResult r = op();
                    Log(title + ": " + (r.Ok ? L.T("OK — ") : L.T("FAILED — ")) + r.Message);
                    Ui(() => MessageBox.Show(this, r.Message, title + (r.Ok ? L.T(" — done") : L.T(" — failed")),
                                             MessageBoxButtons.OK, r.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning));
                    SetStatus(title + ": " + (r.Ok ? L.T("done") : L.T("failed")));
                }
                catch (Exception ex) { Log(title + " error: " + ex.Message); }
                finally { if (temp != null) { temp.Dispose(); Log(L.T("Temp IP removed.")); } }
            }) { IsBackground = true }.Start();
        }

        private string U() { return SafeRead(() => UserName()); }

        // ---- saved logins ----

        private sealed class LoginItem
        {
            public SavedLogin L; public string Text;
            public override string ToString() { return Text; }
        }

        // The real user name: the list shows "admin (2)" when one name has several saved passwords.
        private bool _settingPass;
        private void SetPass(string p) { _settingPass = true; try { _pass.Text = p; } finally { _settingPass = false; } }

        private string UserName()
        {
            var li = _user.SelectedItem as LoginItem;
            if (li != null && _user.Text == li.Text) return li.L.User;
            return _user.Text.Trim();
        }

        private void FillLogins(SavedLogin select)
        {
            _user.Items.Clear();
            foreach (var l in Settings.Current.Logins)
            {
                var li = new LoginItem { L = l, Text = Settings.Current.Label(l) };
                _user.Items.Add(li);
                if (l == select) _user.SelectedItem = li;
            }
        }

        private void ShowLoggedIn(string user, bool lookUp)
        {
            _loginState.Text = L.T("✓ Logged in as ") + user + L.T("  (saved — right-click the name to forget it)");
            _loginState.ForeColor = Color.FromArgb(33, 130, 60);
            if (!lookUp) return;
            List<Device> found;
            lock (_lock) found = new List<Device>(_devs.Values);
            if (found.Count == 0 || _scanning) return;
            // Cameras already found: read model / serial / heads with this login now.
            string u = UserName(), p = _pass.Text;
            SetStatus(L.T("Logging in to the cameras found…"));
            new Thread(() => { DetailsPass(u, p, null); SetStatus(L.T("Login used on the cameras found.")); }) { IsBackground = true }.Start();
        }

        private void Login()
        {
            string u = UserName(), p = _pass.Text;
            if (u.Length == 0 || p.Length == 0) { _loginState.Text = L.T("Type the user name and password, then press Login"); _loginState.ForeColor = Color.Firebrick; return; }
            var l = Settings.Current.Remember(u, p);
            FillLogins(l);
            Log(L.T("Logged in as ") + u + " (saved).");
            ShowLoggedIn(u, true);
        }
        private string P() { return SafeRead(() => _pass.Text); }
        private string SafeRead(Func<string> f)
        {
            if (!InvokeRequired) return f();
            string v = ""; try { Invoke((Action)(() => v = f())); } catch { } return v;
        }

        private void Launch(string url) { try { Process.Start(url); Log(L.T("Opened ") + url); } catch (Exception ex) { MessageBox.Show(this, ex.Message, L.T("Open")); } }
        private void Beep() { SetStatus(L.T("Select a camera in the list first.")); System.Media.SystemSounds.Beep.Play(); }
        private static IPAddress ParseMaskOr(string s, string dflt) { IPAddress ip; return IPAddress.TryParse(string.IsNullOrEmpty(s) ? dflt : s, out ip) ? ip : IPAddress.Parse(dflt); }

        private class ColSorter : System.Collections.IComparer
        {
            private readonly int _c; public ColSorter(int c) { _c = c; }
            public int Compare(object a, object b)
            {
                string x = ((ListViewItem)a).SubItems[_c].Text, y = ((ListViewItem)b).SubItems[_c].Text;
                if (_c == 0) { IPAddress ia, ib; if (IPAddress.TryParse(x, out ia) && IPAddress.TryParse(y, out ib))
                    return string.Compare(Pad(x), Pad(y), StringComparison.Ordinal); }
                return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            }
            private static string Pad(string ip) { var p = ip.Split('.'); return p.Length == 4 ?
                string.Format("{0:000}.{1:000}.{2:000}.{3:000}", N(p[0]), N(p[1]), N(p[2]), N(p[3])) : ip; }
            private static int N(string s) { int v; return int.TryParse(s, out v) ? v : 0; }
        }
    }

    /// <summary>Dialog to enter a new static IP / mask / gateway.</summary>
    public class ChangeIpDialog : Form
    {
        private readonly TextBox _ip, _mask, _gw;
        public string IpValue { get { return _ip.Text.Trim(); } }
        public string MaskValue { get { return _mask.Text.Trim(); } }
        public string GwValue { get { return _gw.Text.Trim(); } }

        public ChangeIpDialog(Device d)
        {
            Text = L.T("Change IP — ") + d.Ip; Width = 340; Height = 220; FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent; MaximizeBox = false; MinimizeBox = false; Font = new Font("Segoe UI", 9f);
            Controls.Add(new Label { Text = L.T("New IP address"), AutoSize = true, Location = new Point(14, 14) });
            _ip = new TextBox { Location = new Point(140, 11), Width = 170, Text = d.Ip };
            Controls.Add(new Label { Text = L.T("Subnet mask"), AutoSize = true, Location = new Point(14, 46) });
            _mask = new TextBox { Location = new Point(140, 43), Width = 170, Text = string.IsNullOrEmpty(d.Mask) ? "255.255.255.0" : d.Mask };
            Controls.Add(new Label { Text = L.T("Gateway"), AutoSize = true, Location = new Point(14, 78) });
            _gw = new TextBox { Location = new Point(140, 75), Width = 170, Text = d.Gateway };
            Controls.Add(_ip); Controls.Add(_mask); Controls.Add(_gw);
            var note = new Label { Text = L.T("Needs the camera's admin login. Pushed over ONVIF\n(Hikvision uses its native path)."), AutoSize = true, Location = new Point(14, 104), ForeColor = Color.DimGray };
            Controls.Add(note);
            var ok = new Button { Text = L.T("Apply"), DialogResult = DialogResult.OK, Location = new Point(140, 140), Width = 80 };
            var cancel = new Button { Text = L.T("Cancel"), DialogResult = DialogResult.Cancel, Location = new Point(230, 140), Width = 80 };
            Controls.Add(ok); Controls.Add(cancel); AcceptButton = ok; CancelButton = cancel;
        }
    }

    /// <summary>Factory-reset confirm with full/basic choice.</summary>
    public class ResetDialog : Form
    {
        private readonly CheckBox _full;
        public bool Full { get { return _full.Checked; } }
        public ResetDialog(string ip)
        {
            Text = L.T("Factory reset — ") + ip; Width = 400; Height = 210; FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent; MaximizeBox = false; MinimizeBox = false; Font = new Font("Segoe UI", 9f);
            Controls.Add(new Label { Text = L.T("This resets the camera to factory defaults.\nNeeds the camera's current admin login."), AutoSize = true, Location = new Point(14, 14) });
            _full = new CheckBox { Text = L.T("Full reset — also wipes network settings AND the admin\npassword (camera goes back to its default IP)."), AutoSize = true, Location = new Point(14, 60) };
            Controls.Add(_full);
            Controls.Add(new Label { Text = L.T("Unchecked = basic reset: keeps the current IP, clears config."), AutoSize = true, Location = new Point(14, 104), ForeColor = Color.DimGray });
            var ok = new Button { Text = L.T("Reset"), DialogResult = DialogResult.OK, Location = new Point(200, 134), Width = 80 };
            var cancel = new Button { Text = L.T("Cancel"), DialogResult = DialogResult.Cancel, Location = new Point(290, 134), Width = 80 };
            Controls.Add(ok); Controls.Add(cancel); AcceptButton = cancel; CancelButton = cancel;
        }
    }

    /// <summary>
    /// Read-only helper for a camera you are locked out of. Shows the identifiers the manufacturer needs and
    /// the legitimate, manufacturer-supported reset routes per brand. No credentials are touched here.
    /// </summary>
    public class ResetHelpDialog : Form
    {
        public ResetHelpDialog(Device d)
        {
            Text = L.T("Reset help  (") + d.Ip + ")";
            Width = 660; Height = 580; StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; Font = new Font("Segoe UI", 9f);

            var box = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill, Font = new Font("Consolas", 9.5f),
                BackColor = Color.White, Text = BuildText(d)
            };
            var panel = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            var copy = new Button { Text = L.T("Copy serial/MAC/date"), Location = new Point(8, 8), Width = 170 };
            copy.Click += (s, e) => { try { Clipboard.SetText(IdBlock(d)); } catch { } };
            var close = new Button { Text = L.T("Close"), DialogResult = DialogResult.OK, Location = new Point(552, 8), Width = 80, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            panel.Controls.Add(copy); panel.Controls.Add(close);
            Controls.Add(box); Controls.Add(panel);
            AcceptButton = close;
            Shown += (s, e) => { try { box.SelectionStart = 0; box.SelectionLength = 0; } catch { } };
        }

        private static string IdBlock(Device d)
        {
            return "IP: " + d.Ip + "\r\nMAC: " + d.Mac + "\r\nModel: " + d.Model +
                   "\r\nSerial: " + d.Serial + "\r\nDate: " + DateTime.Now.ToString("yyyy-MM-dd");
        }

        private static string BuildText(Device d)
        {
            string brand = string.IsNullOrEmpty(d.Brand) ? "(unknown — check the label)" : d.Brand;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(L.T("Reset this camera — the physical button, and the no-password routes."));
            sb.AppendLine(L.T("No password cracking; these are the manufacturer-supported ways."));
            sb.AppendLine(new string('=', 66));
            sb.AppendLine(L.T("This device:"));
            sb.AppendLine(L.T("   IP     : ") + d.Ip);
            sb.AppendLine(L.T("   MAC    : ") + d.Mac);
            sb.AppendLine(L.T("   Vendor : ") + d.Vendor);
            sb.AppendLine(L.T("   Brand  : ") + brand);
            sb.AppendLine(L.T("   Model  : ") + d.Model);
            sb.AppendLine(L.T("   Serial : ") + d.Serial);
            sb.AppendLine(L.T("   Today  : ") + DateTime.Now.ToString("yyyy-MM-dd") + L.T("   (manufacturer reset codes are tied to this date)"));
            sb.AppendLine(new string('=', 66));
            sb.AppendLine();
            sb.Append(ResetGuide.PhysicalBlock(brand, d.Model));
            sb.AppendLine();
            sb.AppendLine(L.T("(Matched to the brand/series. The exact button spot is on the model's"));
            sb.AppendLine(L.T(" own label / quick-guide — the form factor decides where it hides.)"));
            sb.AppendLine();
            sb.AppendLine(new string('-', 66));
            sb.AppendLine(L.T("LOCKED OUT (no button, or it won't default) — manufacturer reset:"));
            if (brand == "Hikvision")
            {
                sb.AppendLine(L.T("  - Newer firmware: SADP -> 'Forgot Password' -> Export the XML/GUID"));
                sb.AppendLine(L.T("    file, send it to your Hik dealer/support the SAME day."));
                sb.AppendLine(L.T("  - Older firmware: give them the Serial + today's date above."));
                sb.AppendLine(L.T("  - They return a reset code valid for that date; enter it in SADP."));
            }
            else if (brand == "Dahua" || brand == "Honeywell" || brand == "Amcrest" || brand == "Lorex")
            {
                sb.AppendLine(L.T("  - Reset email / security questions set at activation: 'Forgot"));
                sb.AppendLine(L.T("    password' on the login page -> temporary code -> new password."));
                sb.AppendLine(L.T("  - Otherwise give Dahua support the Serial + today's date for a"));
                sb.AppendLine(L.T("    temporary password (ConfigTool shows the same serial)."));
            }
            else
            {
                sb.AppendLine(L.T("  - Most brands reset a forgotten password from the serial + date,"));
                sb.AppendLine(L.T("    or a reset email set at setup. Give support the Serial+MAC+date."));
                sb.AppendLine(L.T("  - ONVIF cameras: the physical button above is the sure route."));
            }
            sb.AppendLine();
            sb.AppendLine(L.T("Back in? Use this app's Change IP / Factory Reset / Reboot with the"));
            sb.AppendLine(L.T("new admin login."));
            return sb.ToString();
        }
    }

    /// <summary>Ping a device from inside the app — continuous or 4 packets — so you never open CMD.</summary>
    public class PingForm : Form
    {
        private readonly string _ip;
        private readonly TextBox _out;
        private readonly RadioButton _four, _cont;
        private readonly Button _startStop;
        private Thread _thread;
        private volatile bool _running;

        public PingForm(string ip, bool continuous)
        {
            _ip = ip;
            Text = L.T("Ping  ") + ip + (continuous ? "  (continuous)" : "");
            Width = 560; Height = 420; StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9f); MinimizeBox = true;

            var bar = new Panel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(8) };
            _four = new RadioButton { Text = L.T("4 packets"), Checked = !continuous, AutoSize = true, Location = new Point(10, 9) };
            _cont = new RadioButton { Text = L.T("Continuous"), Checked = continuous, AutoSize = true, Location = new Point(100, 9) };
            _startStop = new Button { Text = L.T("Start"), Location = new Point(440, 6), Width = 90, Height = 26,
                                      Anchor = AnchorStyles.Right | AnchorStyles.Top };
            _startStop.Click += (s, e) => Toggle();
            bar.Controls.Add(_four); bar.Controls.Add(_cont); bar.Controls.Add(_startStop);

            _out = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
                                 BackColor = Color.Black, ForeColor = Color.FromArgb(0, 230, 0),
                                 Font = new Font("Consolas", 10f), WordWrap = false };
            Controls.Add(_out); Controls.Add(bar);

            Shown += (s, e) => Start();                 // auto-start on open
            FormClosing += (s, e) => _running = false;
        }

        private void Toggle() { if (_running) Stop(); else Start(); }
        private void Stop() { _running = false; _startStop.Text = L.T("Start"); }

        private void Start()
        {
            if (_running) return;
            _running = true; _startStop.Text = L.T("Stop");
            Ui(() => _out.Clear());
            bool cont = _cont.Checked;
            _thread = new Thread(() =>
            {
                int sent = 0, recv = 0; long min = long.MaxValue, max = 0, total = 0;
                var ping = new Ping();
                byte[] buffer = new byte[32];
                Append("Pinging " + _ip + " with 32 bytes of data:");
                while (_running)
                {
                    try
                    {
                        PingReply r = ping.Send(_ip, 1000, buffer);
                        sent++;
                        if (r.Status == IPStatus.Success)
                        {
                            recv++; long t = r.RoundtripTime; total += t; if (t < min) min = t; if (t > max) max = t;
                            int ttl = (r.Options != null) ? r.Options.Ttl : 0;
                            Append(string.Format("Reply from {0}: bytes=32 time={1}ms TTL={2}", r.Address, t, ttl));
                        }
                        else Append("Request timed out  (" + r.Status + ")");
                    }
                    catch (Exception ex) { sent++; Append("Error: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }

                    if (!cont && sent >= 4) break;
                    for (int i = 0; i < 10 && _running; i++) Thread.Sleep(100);   // ~1s, but stops promptly
                }
                Append("");
                Append("Ping statistics for " + _ip + ":");
                int lost = sent - recv; int lossPct = sent > 0 ? lost * 100 / sent : 0;
                Append(string.Format("    Packets: Sent = {0}, Received = {1}, Lost = {2} ({3}% loss)", sent, recv, lost, lossPct));
                if (recv > 0)
                {
                    Append("Approximate round trip times:");
                    Append(string.Format("    Minimum = {0}ms, Maximum = {1}ms, Average = {2}ms", min, max, total / recv));
                }
                _running = false;
                Ui(() => { if (!IsDisposed) _startStop.Text = L.T("Start"); });
            }) { IsBackground = true };
            _thread.Start();
        }

        private void Append(string s) { Ui(() => { if (!IsDisposed) { _out.AppendText(s + "\r\n"); } }); }
        private void Ui(Action a) { if (IsDisposed) return; if (InvokeRequired) { try { BeginInvoke(a); } catch { } } else a(); }
    }

    /// <summary>Clone or change the selected adapter's MAC (e.g. to pass a managed switch's port security).</summary>
    public class MacForm : Form
    {
        private readonly LocalNic _nic;
        private readonly TextBox _mac, _ip, _ipmask, _gw;
        private readonly Label _status;

        public MacForm(LocalNic nic, string prefillMac, string prefillIp, string prefillMask)
        {
            _nic = nic;
            Text = L.T("Clone MAC / IP — ") + nic.Name;
            Width = 500; Height = 400; FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent; MaximizeBox = false; MinimizeBox = false; Font = new Font("Segoe UI", 9f);

            Controls.Add(new Label { Text = L.T("Adapter:") + "  " + nic.Name, AutoSize = true, Location = new Point(14, 12) });
            Controls.Add(new Label { Text = L.T("Current:") + "  " + nic.Mac + "    •    " + nic.Ip, AutoSize = true, Location = new Point(14, 34), ForeColor = Color.DimGray });

            // ---- MAC: pass switch port-security ----
            Controls.Add(new Label { Text = L.T("Clone MAC — match a camera/NVR MAC to pass switch port-security:"), AutoSize = true, Location = new Point(14, 62) });
            _mac = new TextBox { Location = new Point(14, 84), Width = 300, Text = Clean(prefillMac) };
            Controls.Add(_mac);
            var applyMac = new Button { Text = L.T("Apply MAC"), Location = new Point(324, 83), Width = 150 };
            applyMac.Click += (s, e) => Do(delegate { return MacChanger.SetMac(_nic, _mac.Text); });
            var restoreMac = new Button { Text = L.T("Restore MAC"), Location = new Point(14, 114), Width = 150 };
            restoreMac.Click += (s, e) => Do(delegate { return MacChanger.Restore(_nic); });
            Controls.Add(applyMac); Controls.Add(restoreMac);

            // ---- IP: get past a camera's IP-address filter ----
            Controls.Add(new Label { Text = L.T("Clone IP — make this PC use an IP the camera's IP-filter allows:"), AutoSize = true, Location = new Point(14, 156) });
            Controls.Add(new Label { Text = "IP", AutoSize = true, Location = new Point(14, 186) });
            _ip = new TextBox { Location = new Point(70, 183), Width = 150, Text = prefillIp ?? "" };
            Controls.Add(_ip);
            Controls.Add(new Label { Text = L.T("Mask"), AutoSize = true, Location = new Point(240, 186) });
            _ipmask = new TextBox { Location = new Point(290, 183), Width = 150, Text = string.IsNullOrEmpty(prefillMask) ? "255.255.255.0" : prefillMask };
            Controls.Add(_ipmask);
            Controls.Add(new Label { Text = L.T("Gateway"), AutoSize = true, Location = new Point(14, 218) });
            _gw = new TextBox { Location = new Point(70, 215), Width = 150, Text = "" };
            Controls.Add(new Label { Text = "(optional)", AutoSize = true, Location = new Point(228, 218), ForeColor = Color.DimGray });
            Controls.Add(_gw);
            var applyIp = new Button { Text = L.T("Apply IP"), Location = new Point(14, 250), Width = 150 };
            applyIp.Click += (s, e) => Do(delegate { return MacChanger.SetIp(_nic, _ip.Text, _ipmask.Text, _gw.Text); });
            var restoreIp = new Button { Text = L.T("Restore IP (DHCP)"), Location = new Point(174, 250), Width = 160 };
            restoreIp.Click += (s, e) => Do(delegate { return MacChanger.RestoreIp(_nic); });
            Controls.Add(applyIp); Controls.Add(restoreIp);

            var close = new Button { Text = L.T("Close"), DialogResult = DialogResult.Cancel, Location = new Point(394, 326), Width = 90, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            Controls.Add(close); CancelButton = close;

            _status = new Label { Text = L.T("Needs admin. MAC bounces the adapter; IP goes static until you Restore."), AutoSize = true, Location = new Point(14, 292), ForeColor = Color.DimGray, MaximumSize = new Size(470, 0) };
            Controls.Add(_status);
        }

        private void Do(Func<OpResult> op)
        {
            _status.Text = L.T("Working…"); Enabled = false;
            new Thread(() =>
            {
                OpResult r;
                try { r = op(); } catch (Exception ex) { r = OpResult.Bad(ex.Message); }
                try { BeginInvoke((Action)(() => { if (!IsDisposed) { Enabled = true; _status.Text = r.Message; } })); } catch { }
            }) { IsBackground = true }.Start();
        }

        private static string Clean(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") if (Uri.IsHexDigit(c)) sb.Append(char.ToUpperInvariant(c));
            return sb.ToString();
        }
    }

    /// <summary>
    /// Built-in DHCP server dialog. Turn it on and DHCP-default cameras (e.g. an unactivated Honeywell) lease an
    /// IP in your range, land on your subnet, and show up. Modeless, so it keeps serving while you work.
    /// Isolated camera switch only — never a live network that already has DHCP.
    /// </summary>
    public sealed class DhcpForm : Form
    {
        private readonly LocalNic _nic;
        private readonly Action<Device> _onLease;
        private readonly Action<bool> _onRunning;
        private readonly TextBox _srvIp, _mask, _poolA, _poolB, _log;
        private readonly Button _startStop;
        private DhcpServer _srv;
        private Arp.TempIp _temp;
        private bool _running;

        public DhcpForm(LocalNic nic, Action<Device> onLease, Action<bool> onRunning)
        {
            _nic = nic; _onLease = onLease; _onRunning = onRunning;
            Text = L.T("DHCP server — give cameras an IP");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(544, 436);

            Controls.Add(new Label { Text = L.T("Adapter:") + "  " + nic.Name, AutoSize = true, Location = new Point(14, 12) });
            Controls.Add(new Label
            {
                Text = L.T("⚠  Use ONLY on an isolated camera switch. Do NOT run this on a\r\nlive network that already has a router / DHCP — two servers clash."),
                AutoSize = true, Location = new Point(14, 36), ForeColor = Color.Firebrick
            });

            Controls.Add(new Label { Text = L.T("This PC / gateway IP"), AutoSize = true, Location = new Point(14, 88) });
            _srvIp = new TextBox { Text = "192.168.1.1", Location = new Point(200, 85), Width = 150 };
            Controls.Add(new Label { Text = L.T("Subnet mask"), AutoSize = true, Location = new Point(14, 120) });
            _mask = new TextBox { Text = "255.255.255.0", Location = new Point(200, 117), Width = 150 };
            Controls.Add(new Label { Text = L.T("Hand out from"), AutoSize = true, Location = new Point(14, 152) });
            _poolA = new TextBox { Text = "192.168.1.100", Location = new Point(200, 149), Width = 150 };
            Controls.Add(new Label { Text = L.T("Hand out to"), AutoSize = true, Location = new Point(14, 184) });
            _poolB = new TextBox { Text = "192.168.1.200", Location = new Point(200, 181), Width = 150 };
            Controls.Add(_srvIp); Controls.Add(_mask); Controls.Add(_poolA); Controls.Add(_poolB);
            var st = Settings.Current;   // last values used
            if (st.DhcpServer.Length > 0) _srvIp.Text = st.DhcpServer;
            if (st.DhcpMask.Length > 0) _mask.Text = st.DhcpMask;
            if (st.DhcpFrom.Length > 0) _poolA.Text = st.DhcpFrom;
            if (st.DhcpTo.Length > 0) _poolB.Text = st.DhcpTo;

            _startStop = new Button { Text = L.T("Start"), Location = new Point(372, 85), Width = 158, Height = 34 };
            _startStop.Click += delegate { Toggle(); };
            Controls.Add(_startStop);

            Controls.Add(new Label
            {
                Text = L.T("When a camera shows in the log it's on your subnet — close this, then use Open / Change IP."),
                AutoSize = true, Location = new Point(14, 216), ForeColor = Color.DimGray, MaximumSize = new Size(516, 0)
            });

            _log = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Location = new Point(14, 252), Size = new Size(516, 168),
                Font = new Font(FontFamily.GenericMonospace, 8.5f), BackColor = Color.White
            };
            Controls.Add(_log);
        }

        private void Toggle()
        {
            if (_running) { StopServer(); return; }
            IPAddress srv, mask, a, b;
            if (!IPAddress.TryParse(_srvIp.Text.Trim(), out srv) || !IPAddress.TryParse(_mask.Text.Trim(), out mask)
                || !IPAddress.TryParse(_poolA.Text.Trim(), out a) || !IPAddress.TryParse(_poolB.Text.Trim(), out b))
            { AppendLog("Check the IP / mask / pool values."); return; }
            Settings.Current.RememberDhcp(_srvIp.Text.Trim(), _mask.Text.Trim(), _poolA.Text.Trim(), _poolB.Text.Trim());

            _temp = Arp.TempIp.Add(_nic, srv, mask);
            if (_temp.Ok) AppendLog("Added " + srv + " to " + _nic.Name + ".");
            else AppendLog("Couldn't add " + srv + " to the adapter (" + _temp.Error + "). Serving anyway.");

            _srv = new DhcpServer();
            bool ok = _srv.Start(srv, mask, a, b, d => _onLease(d), AppendLog);
            if (!ok) { try { if (_temp != null) _temp.Dispose(); } catch { } _temp = null; _srv = null; return; }
            _running = true; Fields(false);
            _startStop.Text = L.T("Stop");
            _startStop.FlatStyle = FlatStyle.Flat; _startStop.BackColor = Color.FromArgb(33, 160, 72); _startStop.ForeColor = Color.White;
            if (_onRunning != null) _onRunning(true);
        }

        private void StopServer()
        {
            try { if (_srv != null) _srv.Stop(); } catch { }
            try { if (_temp != null) _temp.Dispose(); } catch { }
            _srv = null; _temp = null;
            bool was = _running;
            if (_running) AppendLog("Stopped.");
            _running = false; _startStop.Text = L.T("Start"); Fields(true);
            _startStop.FlatStyle = FlatStyle.Standard; _startStop.UseVisualStyleBackColor = true;
            _startStop.BackColor = SystemColors.Control; _startStop.ForeColor = SystemColors.ControlText;
            if (was && _onRunning != null) _onRunning(false);
        }

        private void Fields(bool on) { _srvIp.Enabled = _mask.Enabled = _poolA.Enabled = _poolB.Enabled = on; }

        private void AppendLog(string s)
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)(() => AppendLog(s))); return; }
                _log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + "\r\n");
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e) { StopServer(); base.OnFormClosing(e); }
    }

    /// <summary>
    /// "Is this IP free?" — ARP-probe an address (and ping it) to see whether a device already uses it, before
    /// you assign it to a camera or your PC. ARP is primary because many cameras ignore ping. Works off-subnet
    /// too by briefly borrowing a temporary IP in the target's range.
    /// </summary>
    public sealed class IpCheckForm : Form
    {
        private readonly Func<LocalNic> _nic;
        private readonly TextBox _ip;
        private readonly Label _result;
        private readonly Button _check;

        public IpCheckForm(Func<LocalNic> nic, string prefill)
        {
            _nic = nic;
            Text = L.T("Is this IP free?");
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(392, 156);
            Font = new Font("Segoe UI", 9f);

            Controls.Add(new Label { Text = L.T("IP address:"), AutoSize = true, Location = new Point(14, 18) });
            _ip = new TextBox { Location = new Point(96, 15), Width = 150, Text = prefill ?? "" };
            _ip.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { Run(); e.SuppressKeyPress = true; } };
            Controls.Add(_ip);
            _check = new Button { Text = L.T("Check"), Location = new Point(258, 14), Width = 110, Height = 27 };
            _check.Click += (s, e) => Run();
            Controls.Add(_check);

            _result = new Label { Text = L.T("Uses the adapter picked in the main window. Checks by ARP (plus ping), since many cameras ignore ping."),
                                  Location = new Point(14, 58), Size = new Size(364, 84), ForeColor = Color.DimGray };
            Controls.Add(_result);
        }

        private void Run()
        {
            IPAddress ip;
            if (!IPAddress.TryParse(_ip.Text.Trim(), out ip)) { Say("Enter a valid IP address.", Color.Firebrick); return; }
            _check.Enabled = false; Say("Checking " + ip + " …", Color.DimGray);
            LocalNic nic = _nic != null ? _nic() : null;
            new Thread(() =>
            {
                string mac = ArpProbe(nic, ip);
                bool ping = mac.Length == 0 && Pingable(ip);
                string msg; Color col;
                if (mac.Length > 0) { msg = ip + L.T("  is IN USE\r\n") + mac + "   " + Oui.Vendor(mac); col = Color.Firebrick; }
                else if (ping) { msg = ip + L.T("  is IN USE  (answered ping)"); col = Color.Firebrick; }
                else { msg = ip + L.T("  looks FREE — nothing answered.\r\n(A device that's switched off wouldn't answer either.)"); col = Color.FromArgb(33, 160, 72); }
                try { BeginInvoke((Action)(() => { Say(msg, col); _check.Enabled = true; })); } catch { }
            }) { IsBackground = true }.Start();
        }

        private static string ArpProbe(LocalNic nic, IPAddress ip)
        {
            if (nic == null) return "";
            try
            {
                bool onsubnet = (NetUtil.IpToUint(ip) & nic.MaskU) == (nic.IpU & nic.MaskU);
                if (onsubnet) return Arp.Resolve(ip, nic.Ip);
                IPAddress mask = IPAddress.Parse("255.255.255.0");
                IPAddress temp = Arp.PickTempAddress(ip, mask);
                using (var t = Arp.TempIp.Add(nic, temp, mask))
                {
                    if (!t.Ok) return "";
                    return Arp.Resolve(ip, temp);
                }
            }
            catch { return ""; }
        }

        private static bool Pingable(IPAddress ip)
        {
            try { using (var p = new System.Net.NetworkInformation.Ping()) return p.Send(ip, 800).Status == System.Net.NetworkInformation.IPStatus.Success; }
            catch { return false; }
        }

        private void Say(string s, Color c) { _result.ForeColor = c; _result.Text = s; }
    }
}
