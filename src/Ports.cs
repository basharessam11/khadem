// Khadem - TCP ports: is a port free, who holds it, and picking a port for a server without ever failing on "port in use"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Khadem
{
    public static class PortUtil
    {
        /// web ports tried (in this order) after the one in the settings
        public static readonly int[] WebPorts = { 80, 8080, 8000, 8081, 8888, 8008, 8090, 8800, 8880, 8082 };
        /// database ports tried after the one in the settings (33060 is MySQL's X protocol: never used)
        public static readonly int[] DbPorts = { 3306, 3307, 3308, 3309, 3310, 3311, 3312, 3316, 3317, 3318 };

        public static bool IsFree(int port)
        {
            var addrs = new List<IPAddress> { IPAddress.Loopback, IPAddress.Any };
            if (Socket.OSSupportsIPv6) { addrs.Add(IPAddress.IPv6Loopback); addrs.Add(IPAddress.IPv6Any); }
            foreach (var ip in addrs)
            {
                TcpListener l = null;
                try { l = new TcpListener(ip, port); l.ExclusiveAddressUse = true; l.Start(); }
                catch (SocketException ex)
                {
                    // IPv6 switched off on this PC: not a conflict
                    if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ex.SocketErrorCode == SocketError.AddressNotAvailable) continue;
                    return false;
                }
                catch { return false; }
                finally { if (l != null) try { l.Stop(); } catch { } }
            }
            return true;
        }

        public static bool IsListening(int port)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(IPAddress.Loopback, port, null, null);
                    bool ok = ar.AsyncWaitHandle.WaitOne(400);
                    if (ok) { c.EndConnect(ar); return true; }
                    return false;
                }
            }
            catch { return false; }
        }

        public static async Task<bool> WaitListening(int port, int timeoutMs, Func<bool> stillAlive)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (IsListening(port)) return true;
                if (stillAlive != null && !stillAlive()) return false;
                await Task.Delay(300).ConfigureAwait(false);
            }
            return false;
        }

        // ------------------------------------------------------------ who holds a port
        public class Holder
        {
            public int Pid;
            public string Name;   // process name, e.g. httpd
            public string Path;   // full exe path, when Windows tells us
            public override string ToString()
            {
                if (Pid == 4) return "Windows (IIS / HTTP.sys)";
                return (Name ?? "?") + (Path != null ? " — " + Path : "") + " (PID " + Pid + ")";
            }
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(int access, bool inherit, int pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        const int AF_INET = 2, AF_INET6 = 23, TCP_TABLE_OWNER_PID_LISTENER = 3;

        /// PIDs listening on a TCP port (IPv4 and IPv6)
        public static List<int> ListenerPids(int port)
        {
            var pids = new List<int>();
            foreach (int af in new[] { AF_INET, AF_INET6 })
            {
                int rowSize = af == AF_INET ? 24 : 56, portOfs = af == AF_INET ? 8 : 20, pidOfs = af == AF_INET ? 20 : 52;
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, TCP_TABLE_OWNER_PID_LISTENER, 0);
                if (size <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(size + 1024);
                try
                {
                    size += 1024;
                    if (GetExtendedTcpTable(buf, ref size, false, af, TCP_TABLE_OWNER_PID_LISTENER, 0) != 0) continue;
                    int n = Marshal.ReadInt32(buf);
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr row = IntPtr.Add(buf, 4 + i * rowSize);
                        int raw = Marshal.ReadInt32(row, portOfs);
                        int p = ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);
                        int pid = Marshal.ReadInt32(row, pidOfs);
                        if (p == port && !pids.Contains(pid)) pids.Add(pid);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return pids;
        }

        public static string ExePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref len) ? sb.ToString(0, len) : null;
            }
            finally { CloseHandle(h); }
        }

        public static Holder FindHolder(int port)
        {
            var pids = ListenerPids(port);
            if (pids.Count == 0) return null;
            int pid = pids[0];
            var h = new Holder { Pid = pid, Path = ExePath(pid) };
            try { using (var p = Process.GetProcessById(pid)) h.Name = p.ProcessName; } catch { }
            if (h.Name == null && h.Path != null) h.Name = System.IO.Path.GetFileNameWithoutExtension(h.Path);
            return h;
        }

        /// "name — path (PID n)" of the program listening on a port, or null
        public static string Owner(int port)
        {
            var h = FindHolder(port);
            return h == null ? null : h.ToString();
        }

        // ------------------------------------------------------------ freeing a port
        /// Closes the program that holds the port (never Windows itself or Khadem). true when the port is free afterwards.
        public static bool TryFree(int port, out string closed)
        {
            closed = null;
            int me = Process.GetCurrentProcess().Id;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var h = FindHolder(port);
                if (h == null) return IsFree(port);
                if (h.Pid <= 4 || h.Pid == me) return false;
                if (h.Path != null && Paths.IsInside(h.Path, windows)) return false;
                if (h.Name != null && h.Name.Equals("Khadem", StringComparison.OrdinalIgnoreCase)) return false;
                if (!KillTree(h.Pid)) return false;
                closed = (closed == null ? "" : closed + "، ") + h;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 5000 && !IsFree(port)) Thread.Sleep(250);
                if (IsFree(port)) return true;
            }
            return IsFree(port);
        }

        static bool KillTree(int pid)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/PID " + pid + " /T /F")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
                    p.WaitForExit(10000);
                }
            }
            catch { }
            try { using (var p = Process.GetProcessById(pid)) return p.WaitForExit(3000); }
            catch (ArgumentException) { return true; }   // gone
            catch { return false; }
        }

        // ------------------------------------------------------------ choosing a port
        /// The port a server should use: the preferred one if free; otherwise the first free one from the list;
        /// if all are taken, the program holding the preferred port is closed; if that's not possible (Windows itself,
        /// a service of another account), any free port in [rangeFrom, rangeTo]. note explains what happened (null if nothing).
        public static int Choose(int preferred, IEnumerable<int> candidates, int rangeFrom, int rangeTo, out string note)
        {
            note = null;
            // a server that just stopped (restart) may need a moment to let go of its port
            for (int i = 0; i < 6; i++)
            {
                if (IsFree(preferred)) return preferred;
                if (ListenerPids(preferred).Count > 0) break;
                Thread.Sleep(250);
            }
            if (IsFree(preferred)) return preferred;
            string holder = Owner(preferred);
            string why = "المنفذ " + preferred + " مستخدم" + (holder != null ? " من " + holder : "");
            foreach (int p in candidates)
            {
                if (p == preferred || p <= 0) continue;
                if (IsFree(p)) { note = why + " — هيشتغل على المنفذ " + p + " بدل منه."; return p; }
            }
            string closed;
            if (TryFree(preferred, out closed))
            {
                note = why + " وكل المنافذ البديلة مستخدمة — اتقفل " + closed + " علشان المنفذ " + preferred + " يفضى.";
                return preferred;
            }
            for (int p = rangeFrom; p <= rangeTo; p++)
                if (IsFree(p)) { note = why + " والمنافذ البديلة مستخدمة — هيشتغل على المنفذ " + p + "."; return p; }
            throw new Exception(why + "، ومفيش أي منفذ فاضي من " + rangeFrom + " لـ " + rangeTo + ".");
        }
    }
}
