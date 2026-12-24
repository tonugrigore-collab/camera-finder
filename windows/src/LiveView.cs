using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace CamFinder
{
    /// <summary>
    /// In-app live view for cameras, so you don't need the browser's old ActiveX/NPAPI plug-in. It pulls the
    /// picture over plain HTTP with your login: an MJPEG stream when the camera offers one (smooth), otherwise
    /// it polls the JPEG snapshot URL a few times a second. Works for Hikvision, Dahua/Honeywell/Amcrest/Lorex,
    /// Axis, Uniview and many generics; nothing to decode natively, so it runs anywhere the app does.
    /// </summary>
    public static class LiveView
    {
        public struct Src { public bool Mjpeg; public string Url; public Src(bool m, string u) { Mjpeg = m; Url = u; } }

        static LiveView() { try { ServicePointManager.DefaultConnectionLimit = 64; } catch { } }   // don't cap at 2/host

        public static List<Src> Candidates(Device d)
        {
            int port = d.HttpPort > 0 ? d.HttpPort : 80;
            string root = "http://" + d.Ip + (port == 80 ? "" : ":" + port);
            string b = (d.Brand ?? "").ToLowerInvariant();
            bool dahua = b.Contains("dahua") || b.Contains("honeywell") || b.Contains("amcrest") ||
                         b.Contains("lorex") || b.Contains("alerton") || b.Contains("uniview");
            var L = new List<Src>();

            // MJPEG streams first (smooth) — fall back automatically if the sub-stream isn't MJPEG.
            if (b.Contains("hikvision")) L.Add(new Src(true, root + "/ISAPI/Streaming/channels/102/httpPreview"));
            if (b.Contains("axis"))      L.Add(new Src(true, root + "/axis-cgi/mjpg/video.cgi"));
            if (dahua)                   L.Add(new Src(true, root + "/cgi-bin/mjpg/video.cgi?channel=1&subtype=1"));

            // JPEG snapshots (polled) — the universal, always-works path.
            if (b.Contains("hikvision")) L.Add(new Src(false, root + "/ISAPI/Streaming/channels/101/picture"));
            if (dahua)                   L.Add(new Src(false, root + "/cgi-bin/snapshot.cgi?channel=1"));
            if (b.Contains("axis"))      L.Add(new Src(false, root + "/axis-cgi/jpg/image.cgi"));

            // Generic fallbacks tried for any brand.
            L.Add(new Src(false, root + "/onvifsnapshot/media_service/snapshot?channel=1&subtype=0"));
            L.Add(new Src(false, root + "/cgi-bin/snapshot.cgi"));
            L.Add(new Src(false, root + "/snapshot.jpg"));
            L.Add(new Src(false, root + "/image/jpeg.cgi"));
            L.Add(new Src(false, root + "/jpg/image.jpg"));
            L.Add(new Src(false, root + "/tmpfs/auto.jpg"));
            return L;
        }

        public static HttpWebRequest Build(string url, string user, string pass, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = false;   // don't pool/reuse — a lingering connection starves the next viewer
            req.UserAgent = "TotalCamFinder";
            if (!string.IsNullOrEmpty(user))
            {
                var cache = new CredentialCache();
                var nc = new NetworkCredential(user, pass);
                try { cache.Add(new Uri(url), "Digest", nc); } catch { }
                try { cache.Add(new Uri(url), "Basic", nc); } catch { }
                req.Credentials = cache;
                req.PreAuthenticate = true;
            }
            return req;
        }

        /// <summary>GET one JPEG snapshot. Returns an independent Bitmap, or null on any failure / non-image.</summary>
        public static Image TrySnapshot(string url, string user, string pass)
        {
            int st; return TrySnapshot(url, user, pass, out st);
        }

        /// <summary>Same, and reports the HTTP status (401 = the camera rejected the password).</summary>
        public static Image TrySnapshot(string url, string user, string pass, out int status)
        {
            status = 0;
            try
            {
                var req = Build(url, user, pass, 4000);
                HttpWebResponse r0;
                try { r0 = (HttpWebResponse)req.GetResponse(); }
                catch (WebException wex)
                {
                    var hr = wex.Response as HttpWebResponse;
                    if (hr != null) { status = (int)hr.StatusCode; hr.Close(); }
                    return null;
                }
                using (var resp = r0)
                {
                    status = (int)resp.StatusCode;
                    if ((int)resp.StatusCode != 200) return null;
                    string ct = (resp.ContentType ?? "").ToLowerInvariant();
                    if (ct.Contains("multipart") || ct.Contains("text") || ct.Contains("html")) return null;
                    using (var s = resp.GetResponseStream())
                    using (var ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192]; int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                        if (ms.Length < 128) return null;
                        ms.Position = 0;
                        return Decode(ms);
                    }
                }
            }
            catch { return null; }
        }

        /// <summary>Decode a JPEG into an independent Bitmap (so the backing stream can be freed safely).</summary>
        public static Image Decode(Stream s)
        {
            using (var im = Image.FromStream(s)) return new Bitmap(im);
        }
    }

    /// <summary>Locates the bundled ffmpeg.exe and builds candidate RTSP URLs. ffmpeg decodes the camera's
    /// H.264/H.265 stream into smooth MJPEG the viewer already knows how to show.</summary>
    public static class Ff
    {
        public static string FindExe()
        {
            try
            {
                string dir = Path.GetDirectoryName(Application.ExecutablePath) ?? ".";
                string p = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(p)) return p;
                p = Path.Combine(dir, "ffmpeg", "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
            return null;
        }

        public static List<string> RtspUrls(Device d, string user, string pass, bool sub)
        {
            string cred = string.IsNullOrEmpty(user) ? "" : (Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(pass ?? "") + "@");
            string pre = "rtsp://" + cred + d.Ip + ":554";
            string b = (d.Brand ?? "").ToLowerInvariant();
            bool dahua = b.Contains("dahua") || b.Contains("honeywell") || b.Contains("amcrest") || b.Contains("lorex") || b.Contains("alerton");
            string hik = "/Streaming/Channels/10" + (sub ? "2" : "1");
            string dh = "/cam/realmonitor?channel=1&subtype=" + (sub ? "1" : "0");
            var L = new List<string>();
            if (b.Contains("hikvision")) L.Add(pre + hik);
            if (dahua) L.Add(pre + dh);
            if (b.Contains("axis")) L.Add(pre + "/axis-media/media.amp" + (sub ? "?streamprofile=sub" : ""));
            if (b.Contains("uniview")) { L.Add(pre + (sub ? "/media/video2" : "/media/video1")); L.Add(pre + "/unicast/c1/s" + (sub ? "1" : "0") + "/live"); }
            // Common / ONVIF-ish paths for any brand (the requested stream first).
            L.Add(pre + hik);
            L.Add(pre + dh);
            L.Add(pre + (sub ? "/live/sub" : "/live"));
            L.Add(pre + "/profile" + (sub ? "2" : "1") + "/media.smp");
            L.Add(pre + "/onvif" + (sub ? "2" : "1"));
            // Last resort: the other stream, so something always plays.
            L.Add(pre + "/Streaming/Channels/10" + (sub ? "1" : "2"));
            L.Add(pre + "/cam/realmonitor?channel=1&subtype=" + (sub ? "0" : "1"));
            var seen = new HashSet<string>(); var outl = new List<string>();
            foreach (var u in L) if (seen.Add(u)) outl.Add(u);
            return outl;
        }
    }

    /// <summary>Viewer window: live picture, Pause, Save JPG, and Fullscreen (double-click the image, or F11; Esc exits).</summary>
    public sealed class LiveForm : Form
    {
        private readonly Device _dev;
        private readonly LocalNic _nic;
        private readonly string _user, _pass;
        private Arp.TempIp _temp;
        private HttpWebRequest _req;
        private Process _proc;
        private string _srcLabel = "";
        private readonly object _flock = new object();
        private Image _latest;              // newest decoded frame waiting to be drawn
        private volatile bool _posted;      // a draw is already queued on the UI thread
        private volatile bool _switch;      // user toggled Main/Sub — restart the source
        private bool _useSub = true;        // sub-stream by default (smooth); Main for full detail
        private Button _stream;
        private readonly PictureBox _pic;
        private readonly Panel _bar;
        private readonly Label _status;
        private readonly Button _pause, _save, _full;
        private volatile bool _run = true, _paused = false;
        private Thread _worker;
        private bool _fullscreen;
        private Rectangle _savedBounds;
        private FormBorderStyle _savedStyle;
        private FormWindowState _savedState;
        private int _frames, _fps;
        private DateTime _fpsT = DateTime.UtcNow;

        public LiveForm(Device d, LocalNic nic, string user, string pass)
        {
            _dev = d; _nic = nic; _user = user; _pass = pass;
            Text = L.T("Live  —  ") + d.Ip + (string.IsNullOrEmpty(d.Brand) ? "" : "   (" + d.Brand + ")");
            Width = 900; Height = 620; StartPosition = FormStartPosition.CenterScreen; BackColor = Color.Black; TopMost = true;
            Font = new Font("Segoe UI", 9f);

            _bar = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = SystemColors.Control };
            _pause = new Button { Text = L.T("Pause"), Location = new Point(8, 5), Width = 84, Height = 26 };
            _save = new Button { Text = L.T("Save JPG"), Location = new Point(100, 5), Width = 92, Height = 26 };
            _full = new Button { Text = L.T("Fullscreen"), Location = new Point(200, 5), Width = 92, Height = 26 };
            _stream = new Button { Text = L.T("Sub stream"), Location = new Point(298, 5), Width = 110, Height = 26 };
            _status = new Label { Text = L.T("Connecting…"), AutoSize = true, Location = new Point(418, 10), ForeColor = Color.DimGray };
            _pause.Click += (s, e) => { _paused = !_paused; _pause.Text = _paused ? L.T("Resume") : L.T("Pause"); };
            _save.Click += (s, e) => SaveFrame();
            _full.Click += (s, e) => ToggleFull();
            _stream.Click += (s, e) => ToggleStream();
            _bar.Controls.Add(_pause); _bar.Controls.Add(_save); _bar.Controls.Add(_full); _bar.Controls.Add(_stream); _bar.Controls.Add(_status);

            _pic = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
            _pic.DoubleClick += (s, e) => ToggleFull();

            Controls.Add(_pic);    // Fill added before the top bar (z-order)
            Controls.Add(_bar);

            KeyPreview = true;
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape && _fullscreen) ToggleFull();
                else if (e.KeyCode == Keys.F11) ToggleFull();
            };

        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_worker == null) { _worker = new Thread(Work) { IsBackground = true }; _worker.Start(); }
            var t = new System.Windows.Forms.Timer { Interval = 1200 };   // pop to front, then stop being always-on-top
            t.Tick += (s, ev) => { t.Stop(); t.Dispose(); if (!_fullscreen) { try { TopMost = false; } catch { } } };
            t.Start();
        }

        private void Work()
        {
            // Off-subnet camera (PC in a different IP range): borrow a temporary IP in the camera's range for the
            // whole session, so the HTTP video can actually route. Needs admin (same as the browser's off-subnet path).
            IPAddress camIp;
            if (_nic != null && IPAddress.TryParse(_dev.Ip, out camIp))
            {
                bool onSubnet = (NetUtil.IpToUint(camIp) & _nic.MaskU) == (_nic.IpU & _nic.MaskU);
                if (!onSubnet)
                {
                    IPAddress mask = IPAddress.Parse("255.255.255.0");
                    byte[] cb = camIp.GetAddressBytes();
                    // Try several host numbers — a just-released address is still settling on reopen, so never reuse the
                    // same one. A different source IP each time also sidesteps cameras that allow only one client.
                    int[] hosts = { 221, 222, 223, 224, 231, 232, 233, 199, 188, 177, 166, 155 };
                    string why = "";
                    foreach (int h in hosts)
                    {
                        if (!_run) return;
                        if (h == cb[3]) continue;
                        var tip = Arp.TempIp.Add(_nic, new IPAddress(new byte[] { cb[0], cb[1], cb[2], (byte)h }), mask);
                        if (tip.Ok) { _temp = tip; break; }
                        why = tip.Error ?? "";
                        if (why.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0) break;   // user said No — don't keep asking
                    }
                    if (_temp == null || !_temp.Ok)
                    {
                        Status(L.T("Camera is on another subnet and a temporary IP couldn't be added") + (why.Length > 0 ? " (" + why + ")" : "") +
                               L.T(". Allow the admin prompt, or put your PC in the camera's range."));
                        return;
                    }
                    Status(L.T("Camera is on another subnet — added temporary IP ") + _temp.Address + L.T(" to reach it. Connecting…"));
                    Thread.Sleep(250);   // let the new IP settle before the first request
                }
            }

            // Stream loop: ffmpeg (Main or Sub per the toggle) first, snapshot/MJPEG-over-HTTP as the fallback.
            string ff = Ff.FindExe();
            while (_run)
            {
                _switch = false;
                bool played = false;

                if (ff != null)
                {
                    foreach (var rtsp in Ff.RtspUrls(_dev, _user, _pass, _useSub))
                    {
                        if (!_run || _switch) break;
                        Status(L.T("Connecting (") + (_useSub ? "sub" : "main") + " stream)…");
                        if (StreamFfmpeg(ff, rtsp)) { played = true; break; }   // streamed until it dropped / switched / closed
                        if (!_run) return;
                    }
                }
                if (_switch) continue;                         // user toggled Main/Sub — re-pick
                if (!_run) return;
                if (played) { Thread.Sleep(400); continue; }   // stream dropped — reconnect same mode

                if (!RunHttpFallback())                        // ffmpeg absent, or no RTSP URL played
                {
                    Status(L.T("No live stream found. Check the password, or turn on ONVIF / HTTP video on the camera."));
                    return;
                }
                if (_switch) continue;
                if (!_run) return;
                Thread.Sleep(400);
            }
        }

        // Snapshot / MJPEG over HTTP. Returns false only when no source was found (so Work can report it).
        private bool RunHttpFallback()
        {
            LiveView.Src? active = null;
            foreach (var c in LiveView.Candidates(_dev))
            {
                if (!_run || _switch) return true;
                if (c.Mjpeg) { if (ProbeMjpeg(c.Url)) { active = c; break; } }
                else { var im = LiveView.TrySnapshot(c.Url, _user, _pass); if (im != null) { Frame(im); active = c; break; } }
            }
            if (active == null) return false;
            var src = active.Value;
            while (_run && !_switch)
            {
                try { if (src.Mjpeg) StreamMjpeg(src.Url); else SnapshotLoop(src.Url); } catch { }
                if (_run && !_switch) Thread.Sleep(400);
            }
            return true;
        }

        // Run ffmpeg to decode the camera's H.264/H.265 RTSP stream to MJPEG on stdout, and show those frames.
        // Returns true once it has produced frames (then blocks until the stream drops); false if this URL never played.
        private bool StreamFfmpeg(string ffmpeg, string rtsp)
        {
            Process p = null;
            bool gotFrame = false;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = "-nostdin -loglevel error -fflags nobuffer -flags low_delay -rtsp_transport tcp -i \"" + rtsp + "\" -an -vf scale=min(1280\\,iw):-2 -f mjpeg -q:v 6 -r 25 pipe:1",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                p = Process.Start(psi);
                _proc = p;
                new Thread(() => { try { p.StandardError.ReadToEnd(); } catch { } }) { IsBackground = true }.Start();   // drain stderr

                DateTime start = DateTime.UtcNow;
                var wd = new Thread(() =>   // if no frame within 6s this URL is wrong — kill so Read unblocks and we try the next
                {
                    while (_run && !gotFrame && (DateTime.UtcNow - start).TotalSeconds < 6) Thread.Sleep(100);
                    if (!gotFrame) { try { if (p != null && !p.HasExited) p.Kill(); } catch { } }
                }) { IsBackground = true };
                wd.Start();

                var stdout = p.StandardOutput.BaseStream;
                var buf = new List<byte>(1 << 20);
                byte[] tmp = new byte[32768];
                _srcLabel = _useSub ? "H.264 sub" : "H.264 main";
                while (_run && !_switch)
                {
                    int n = stdout.Read(tmp, 0, tmp.Length);
                    if (n <= 0) break;
                    for (int i = 0; i < n; i++) buf.Add(tmp[i]);
                    while (true)
                    {
                        int soi = Find(buf, 0xFF, 0xD8, 0);
                        if (soi < 0) { if (buf.Count > 2) buf.RemoveRange(0, buf.Count - 1); break; }
                        int eoi = Find(buf, 0xFF, 0xD9, soi + 2);
                        if (eoi < 0) { if (soi > 0) buf.RemoveRange(0, soi); break; }
                        int len = eoi + 2 - soi;
                        byte[] jpg = new byte[len]; buf.CopyTo(soi, jpg, 0, len);
                        buf.RemoveRange(0, eoi + 2);
                        gotFrame = true;
                        if (!_paused) { try { using (var ms = new MemoryStream(jpg)) Frame(LiveView.Decode(ms)); } catch { } }
                    }
                    if (buf.Count > (6 << 20)) buf.Clear();
                }
                return gotFrame;
            }
            catch { return gotFrame; }
            finally
            {
                try { if (p != null && !p.HasExited) p.Kill(); } catch { }
                try { if (p != null) p.Dispose(); } catch { }
                if (_proc == p) _proc = null;
            }
        }

        private bool ProbeMjpeg(string url)
        {
            try
            {
                var req = LiveView.Build(url, _user, _pass, 4000);
                _req = req;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    string ct = (resp.ContentType ?? "").ToLowerInvariant();
                    return (int)resp.StatusCode == 200 && ct.Contains("multipart");
                }
            }
            catch { return false; }
        }

        private void StreamMjpeg(string url)
        {
            var req = LiveView.Build(url, _user, _pass, 15000);
            _req = req;
            _srcLabel = "MJPEG";
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var s = resp.GetResponseStream())
            {
                var buf = new List<byte>(1 << 20);
                byte[] tmp = new byte[16384];
                while (_run && !_switch)
                {
                    int n = s.Read(tmp, 0, tmp.Length);
                    if (n <= 0) break;
                    for (int i = 0; i < n; i++) buf.Add(tmp[i]);
                    while (true)
                    {
                        int soi = Find(buf, 0xFF, 0xD8, 0);
                        if (soi < 0) { if (buf.Count > 2) buf.RemoveRange(0, buf.Count - 1); break; }
                        int eoi = Find(buf, 0xFF, 0xD9, soi + 2);
                        if (eoi < 0) { if (soi > 0) buf.RemoveRange(0, soi); break; }
                        int len = eoi + 2 - soi;
                        byte[] jpg = new byte[len]; buf.CopyTo(soi, jpg, 0, len);
                        buf.RemoveRange(0, eoi + 2);
                        if (!_paused)
                        {
                            try { using (var ms = new MemoryStream(jpg)) Frame(LiveView.Decode(ms)); } catch { }
                        }
                    }
                    if (buf.Count > (4 << 20)) buf.Clear();   // runaway guard
                }
            }
        }

        private void SnapshotLoop(string url)
        {
            _srcLabel = "snapshot";
            while (_run && !_switch)
            {
                if (!_paused)
                {
                    var im = LiveView.TrySnapshot(url, _user, _pass);
                    if (im != null) Frame(im); else break;
                }
                Thread.Sleep(150);
            }
        }

        private static int Find(List<byte> b, byte a, byte c, int from)
        {
            for (int i = Math.Max(0, from); i < b.Count - 1; i++) if (b[i] == a && b[i + 1] == c) return i;
            return -1;
        }

        private void Frame(Image img)
        {
            _frames++;
            var now = DateTime.UtcNow;
            if ((now - _fpsT).TotalMilliseconds >= 1000) { _fps = _frames; _frames = 0; _fpsT = now; }

            Image drop;
            lock (_flock) { drop = _latest; _latest = img; }          // keep only the newest frame
            if (drop != null) { try { drop.Dispose(); } catch { } }   // a frame we never got to draw — discard it

            if (_posted || IsDisposed) return;                        // a draw is already queued; don't pile up
            _posted = true;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    _posted = false;
                    Image show;
                    lock (_flock) { show = _latest; _latest = null; }
                    if (show == null) return;
                    if (IsDisposed) { show.Dispose(); return; }
                    var old = _pic.Image; _pic.Image = show; if (old != null) old.Dispose();
                    _status.ForeColor = Color.DimGray;
                    _status.Text = show.Width + "×" + show.Height + "    " + _fps + " fps" + (string.IsNullOrEmpty(_srcLabel) ? "" : "    " + _srcLabel);
                }));
            }
            catch { _posted = false; }
        }

        private void Status(string s)
        {
            try { if (!IsDisposed) BeginInvoke((Action)(() => { _status.ForeColor = Color.Firebrick; _status.Text = s; })); }
            catch { }
        }

        private void SaveFrame()
        {
            var im = _pic.Image; if (im == null) return;
            using (var sfd = new SaveFileDialog { Filter = "JPEG image|*.jpg", FileName = _dev.Ip.Replace('.', '_') + ".jpg" })
                if (sfd.ShowDialog(this) == DialogResult.OK)
                    try { im.Save(sfd.FileName, System.Drawing.Imaging.ImageFormat.Jpeg); } catch { }
        }

        private void ToggleStream()
        {
            _useSub = !_useSub;
            _stream.Text = _useSub ? L.T("Sub stream") : L.T("Main stream");
            Status(_useSub ? L.T("Switching to sub stream (smooth)…") : L.T("Switching to main stream (sharper, heavier)…"));
            _switch = true;                                   // the Work loop re-picks for the new choice
            try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }   // unblock ffmpeg read now
            try { if (_req != null) _req.Abort(); } catch { }                         // unblock an HTTP read now
        }

        private void ToggleFull()
        {
            _fullscreen = !_fullscreen;
            if (_fullscreen)
            {
                _savedBounds = Bounds; _savedStyle = FormBorderStyle; _savedState = WindowState;
                _bar.Visible = false;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.FromControl(this).Bounds;
                TopMost = true;
            }
            else
            {
                TopMost = false;
                _bar.Visible = true;
                FormBorderStyle = _savedStyle;
                WindowState = _savedState;
                Bounds = _savedBounds;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _run = false;
            try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }   // stop ffmpeg
            try { if (_req != null) _req.Abort(); } catch { }        // unblock the streaming read so the connection frees now
            try { if (_worker != null) _worker.Join(800); } catch { }
            try { if (_temp != null) _temp.Dispose(); } catch { }   // drop the temporary IP
            try { lock (_flock) { if (_latest != null) { _latest.Dispose(); _latest = null; } } } catch { }
            base.OnFormClosing(e);
        }
    }
}
