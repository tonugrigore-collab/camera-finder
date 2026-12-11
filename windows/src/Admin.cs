using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CamFinder
{
    /// <summary>
    /// Administrator-only network changes, done on demand.
    ///
    /// The app itself runs as a normal user. The first time a feature needs admin rights (temporary IP to reach
    /// an off-subnet camera, Clone IP, Clone MAC, the DHCP server's address), Windows asks once and a small
    /// elevated copy of this app — the "helper" — starts in the background. It does only these jobs, only for the
    /// TotalCamFinder window that started it, and closes with the app (removing any temporary IPs it added).
    /// If the app is already running as administrator, the work is done directly with no helper.
    ///
    /// Wire: the app owns the named pipe (so no integrity-level tricks are needed), the helper connects to it,
    /// and each side checks the other's process id. One tab-separated line per request and per reply.
    /// </summary>
    public static class Admin
    {
        public const string HelperArg = "--admin-helper";

        private static readonly Lazy<bool> _elevated = new Lazy<bool>(() =>
        {
            try { using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                  return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
            catch { return false; }
        });
        /// <summary>True when this process already has admin rights (then no helper is used).</summary>
        public static bool IsElevated { get { return !ForceHelperForTests && _elevated.Value; } }
        /// <summary>Tests only: use the helper even when already elevated (CI runners are always admin).</summary>
        internal static bool ForceHelperForTests;

        // ---- app side --------------------------------------------------------------------------------

        private static readonly object _lk = new object();
        private static NamedPipeServerStream _pipe;
        private static StreamReader _r;
        private static StreamWriter _w;
        private static Process _helper;
        private static DateTime _declinedAt = DateTime.MinValue;

        /// <summary>Send one request to the helper (starting it if needed). Reply fields: [0] = "OK" or "ERR".</summary>
        public static string[] Call(params string[] parts)
        {
            lock (_lk)
            {
                string err;
                if (!EnsureHelper(out err)) return new[] { "ERR", err };
                try
                {
                    _w.WriteLine(Join(parts));
                    string line = _r.ReadLine();
                    if (line == null) { Close(); return new[] { "ERR", "The admin helper closed — try again." }; }
                    return Split(line);
                }
                catch (Exception ex) { Close(); return new[] { "ERR", "Admin helper: " + ex.Message }; }
            }
        }

        private static bool EnsureHelper(out string error)
        {
            error = null;
            if (_pipe != null && _pipe.IsConnected && _helper != null && !_helper.HasExited) return true;
            Close();
            // Don't ask again right away if the user just said No (a sweep would otherwise re-ask for every subnet).
            if ((DateTime.UtcNow - _declinedAt).TotalSeconds < 60)
            { error = "Needs administrator permission (Windows asked and it was declined)."; return false; }

            string name = "TotalCamFinder-" + Guid.NewGuid().ToString("N");
            _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try
            {
                _helper = Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                    HelperArg + " " + name + " " + Process.GetCurrentProcess().Id)
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            }
            catch (Win32Exception ex)
            {
                Close();
                if (ex.NativeErrorCode == 1223) { _declinedAt = DateTime.UtcNow; error = "Needs administrator permission — Windows asked and it was declined."; }
                else error = "Couldn't start the admin helper: " + ex.Message;
                return false;
            }
            if (_helper == null) { Close(); error = "Couldn't start the admin helper."; return false; }

            var ar = _pipe.BeginWaitForConnection(null, null);
            if (!ar.AsyncWaitHandle.WaitOne(20000)) { Close(); error = "The admin helper didn't answer."; return false; }
            try { _pipe.EndWaitForConnection(ar); } catch (Exception ex) { Close(); error = "Admin helper: " + ex.Message; return false; }

            uint pid;
            if (!GetNamedPipeClientProcessId(_pipe.SafePipeHandle.DangerousGetHandle(), out pid) || pid != (uint)_helper.Id)
            { Close(); error = "Admin helper check failed."; return false; }

            _r = new StreamReader(_pipe, new UTF8Encoding(false));
            _w = new StreamWriter(_pipe, new UTF8Encoding(false)) { AutoFlush = true };
            return true;
        }

        /// <summary>Stop the helper (it also stops by itself when the app exits).</summary>
        public static void Shutdown() { lock (_lk) Close(); }

        private static void Close()
        {
            try { if (_w != null) _w.Dispose(); } catch { }
            try { if (_r != null) _r.Dispose(); } catch { }
            try { if (_pipe != null) _pipe.Dispose(); } catch { }
            _w = null; _r = null; _pipe = null;
            _helper = null;   // it exits on its own once the pipe closes
        }

        // ---- helper side ----------------------------------------------------------------------------

        /// <summary>Entry point for the elevated helper process. Returns the process exit code.</summary>
        public static int RunHelper(string pipeName, int parentPid)
        {
            var added = new HashSet<uint>();                    // temp IPs this helper added and still owns
            Action cleanup = () =>
            {
                lock (added) { foreach (var ctx in added) { try { Native.DeleteIPAddress(ctx); } catch { } } added.Clear(); }
            };
            try
            {
                using (var c = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
                {
                    c.Connect(15000);
                    uint spid;
                    if (!GetNamedPipeServerProcessId(c.SafePipeHandle.DangerousGetHandle(), out spid) || spid != (uint)parentPid) return 2;

                    // If the app dies without closing the pipe, still clean up and exit.
                    new Thread(() =>
                    {
                        try { Process.GetProcessById(parentPid).WaitForExit(); } catch { }
                        cleanup(); Environment.Exit(0);
                    }) { IsBackground = true }.Start();

                    var r = new StreamReader(c, new UTF8Encoding(false));
                    var w = new StreamWriter(c, new UTF8Encoding(false)) { AutoFlush = true };
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        string[] reply;
                        try { reply = Handle(Split(line), added); }
                        catch (Exception ex) { reply = new[] { "ERR", ex.Message }; }
                        w.WriteLine(Join(reply));
                    }
                }
            }
            catch { }
            finally { cleanup(); }
            return 0;
        }

        private static string[] Handle(string[] a, HashSet<uint> added)
        {
            switch (a.Length > 0 ? a[0] : "")
            {
                case "PING": return new[] { "OK" };
                case "ADDIP":     // ADDIP ifIndex ip mask  ->  OK ctx | ERR code message
                {
                    uint ctx; int code; string msg;
                    if (Arp.TempIp.AddDirect(int.Parse(a[1]), IPAddress.Parse(a[2]), IPAddress.Parse(a[3]), out ctx, out code, out msg))
                    { lock (added) added.Add(ctx); return new[] { "OK", ctx.ToString() }; }
                    return new[] { "ERR", code.ToString(), msg };
                }
                case "DELIP":     // DELIP ctx
                {
                    uint ctx = uint.Parse(a[1]);
                    lock (added) { if (!added.Remove(ctx)) return new[] { "ERR", "Not a temporary IP added by TotalCamFinder." }; }
                    try { Native.DeleteIPAddress(ctx); } catch { }
                    return new[] { "OK" };
                }
                case "SETIP":     // SETIP nicId nicName ip mask gw
                    return Res(MacChanger.SetIpDirect(Nic(a[1], a[2]), a[3], a[4], a[5]));
                case "DHCP":      // DHCP nicId nicName
                    return Res(MacChanger.RestoreIpDirect(Nic(a[1], a[2])));
                case "SETMAC":    // SETMAC nicId nicName mac("" = restore original)
                    return Res(MacChanger.ApplyDirect(Nic(a[1], a[2]), a[3].Length == 0 ? null : a[3]));
            }
            return new[] { "ERR", "Unknown request." };
        }

        private static LocalNic Nic(string id, string name) { return new LocalNic { Id = id, Name = name }; }
        private static string[] Res(OpResult r) { return new[] { r.Ok ? "OK" : "ERR", r.Message ?? "" }; }

        /// <summary>Turn a helper reply into an OpResult (for MacChanger callers).</summary>
        public static OpResult ToResult(string[] reply)
        {
            string msg = reply.Length > 1 ? reply[reply.Length - 1] : "";
            return reply.Length > 0 && reply[0] == "OK" ? OpResult.Good(msg) : OpResult.Bad(msg.Length > 0 ? msg : "Failed.");
        }

        // ---- wire format: tab-separated, with \t \n \\ escaped ----

        private static string Join(string[] parts)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) sb.Append('\t');
                sb.Append((parts[i] ?? "").Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n"));
            }
            return sb.ToString();
        }

        private static string[] Split(string line)
        {
            var parts = line.Split('\t');
            for (int i = 0; i < parts.Length; i++)
            {
                var sb = new StringBuilder(); string p = parts[i];
                for (int j = 0; j < p.Length; j++)
                {
                    if (p[j] == '\\' && j + 1 < p.Length)
                    { char n = p[++j]; sb.Append(n == 't' ? '\t' : n == 'n' ? '\n' : n); }
                    else sb.Append(p[j]);
                }
                parts[i] = sb.ToString();
            }
            return parts;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);
    }
}
