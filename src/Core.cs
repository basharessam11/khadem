// Khadem - core helpers (paths, logging, versions, json, http, zip, processes)
// Language level: C# 5 (compiled with the csc.exe that ships with .NET Framework 4.8)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: System.Reflection.AssemblyTitle("Khadem")]
[assembly: System.Reflection.AssemblyProduct("Khadem - Local PHP Server")]
[assembly: System.Reflection.AssemblyVersion("1.2.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.2.1.0")]

namespace Khadem
{
    public static class AppInfo
    {
        public const string Name = "Khadem";
        public const string ArabicName = "خادم";
        public const string Version = "1.2.1";
        public const string UserAgent = "Khadem/1.2 (Windows; local PHP dev server)";
    }

    // ------------------------------------------------------------------ paths
    public static class Paths
    {
        public static string Root;

        /// The folder the running exe lives in.
        public static string ExeDir { get { return Normalize(AppDomain.CurrentDomain.BaseDirectory); } }

        public static void Init() { Init(ExeDir); }

        public static void Init(string root)
        {
            Root = Normalize(root);
            foreach (var d in new[] { Bin, ConfigDir, Apps, DbData, Runtime, Logs, Downloads, Tmp, Cache, NginxPrefix, PhpIniRoot, Dashboard,
                                       Path.Combine(NginxPrefix, "conf"), Path.Combine(NginxPrefix, "logs"), Path.Combine(NginxPrefix, "temp"),
                                       Path.Combine(Tmp, "sessions"), Path.Combine(Tmp, "uploads"), Path.Combine(Tmp, "pma"), PhpCustomDir })
            {
                if (Directory.Exists(d)) continue;
                try { Directory.CreateDirectory(d); }
                catch (UnauthorizedAccessException)
                {
                    // the program folder is locked: open the parent just long enough to add the missing folder
                    using (AppLock.Open(Root, Bin, Apps, ConfigDir)) Directory.CreateDirectory(d);
                }
            }
        }

        /// Full path without a trailing slash — except for a drive root, which keeps it ("C:\"), so
        /// Path.Combine never produces drive-relative paths like "C:bin".
        public static string Normalize(string dir)
        {
            string full = Path.GetFullPath(dir);
            string root = Path.GetPathRoot(full);
            if (full.Length > root.Length) full = full.TrimEnd('\\', '/');
            return full;
        }

        public static bool SamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try { return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        public static bool IsInside(string path, string folder)
        {
            try
            {
                string p = Normalize(path).TrimEnd('\\') + "\\", f = Normalize(folder).TrimEnd('\\') + "\\";
                return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public const string ExeName = "Khadem.exe";
        public static string Exe { get { return Path.Combine(Root, ExeName); } }
        public static string Bin { get { return Path.Combine(Root, "bin"); } }
        public static string ConfigDir { get { return Path.Combine(Root, "config"); } }
        public static string ConfigFile { get { return Path.Combine(ConfigDir, "settings.json"); } }
        public static string PhpCustomDir { get { return Path.Combine(ConfigDir, "php"); } }
        public static string Apps { get { return Path.Combine(Root, "apps"); } }
        public static string Pma { get { return Path.Combine(Apps, "phpmyadmin"); } }
        public static string DbData { get { return Path.Combine(Root, "data"); } }
        public static string Runtime { get { return Path.Combine(Root, "runtime"); } }
        public static string Logs { get { return Path.Combine(Root, "logs"); } }
        public static string Downloads { get { return Path.Combine(Runtime, "downloads"); } }
        public static string Tmp { get { return Path.Combine(Runtime, "tmp"); } }
        public static string Cache { get { return Path.Combine(Runtime, "cache"); } }
        public static string NginxPrefix { get { return Path.Combine(Runtime, "nginx"); } }
        /// generated php.ini files live outside bin\ so the program files can stay locked
        public static string PhpIniRoot { get { return Path.Combine(Runtime, "php"); } }
        public static string PhpIniDir(string ver) { return Path.Combine(PhpIniRoot, ver); }
        /// the localhost start page (generated on every start)
        public static string Dashboard { get { return Path.Combine(Runtime, "dashboard"); } }
        public static string ComposerDir { get { return Path.Combine(Bin, "composer"); } }
        public static string CaCert { get { return Path.Combine(Bin, "cacert.pem"); } }
        public static string DefaultWww { get { return Path.Combine(Root, "www"); } }

        public static string ComponentDir(string comp) { return Path.Combine(Bin, comp); }
        public static string VersionDir(string comp, string ver) { return Path.Combine(Bin, comp, ver); }

        public static string Fwd(string p) { return p.Replace('\\', '/'); }

        public static bool IsAscii(string s)
        {
            foreach (char ch in s) if (ch > 127) return false;
            return true;
        }
    }

    // ---------------------------------------------------------------- logging
    public static class Log
    {
        public static event Action<string> Message;
        static readonly object sync = new object();

        public static void Info(string msg) { Write("", msg); }
        public static void Error(string msg) { Write("خطأ: ", msg); }
        public static void Warn(string msg) { Write("تنبيه: ", msg); }

        static void Write(string prefix, string msg)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + prefix + msg;
            lock (sync)
            {
                try { File.AppendAllText(Path.Combine(Paths.Logs, "khadem.log"), DateTime.Now.ToString("yyyy-MM-dd ") + line + Environment.NewLine, Encoding.UTF8); }
                catch { }
            }
            var h = Message;
            if (h != null) h(line);
        }
    }

    // --------------------------------------------------------------- versions
    public static class Ver
    {
        public static int[] Parse(string v)
        {
            var m = Regex.Match(v ?? "", @"^\d+(\.\d+)*");
            if (!m.Success) return new int[0];
            return m.Value.Split('.').Select(int.Parse).ToArray();
        }

        public static int Compare(string a, string b)
        {
            var x = Parse(a); var y = Parse(b);
            int n = Math.Max(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                int xi = i < x.Length ? x[i] : 0, yi = i < y.Length ? y[i] : 0;
                if (xi != yi) return xi.CompareTo(yi);
            }
            return 0;
        }

        public static string Branch(string v)
        {
            var p = Parse(v);
            return p.Length >= 2 ? p[0] + "." + p[1] : (v ?? "");
        }

        public static bool AtLeast(string v, string min) { return Compare(v, min) >= 0; }

        // very small constraint parser: ">=7.2,<8.4"
        public static bool Satisfies(string v, string constraint)
        {
            if (string.IsNullOrEmpty(constraint)) return true;
            foreach (var raw in constraint.Split(','))
            {
                var c = raw.Trim();
                var m = Regex.Match(c, @"^(>=|<=|>|<|=)?\s*([\d.]+)$");
                if (!m.Success) continue;
                int cmp = Compare(v, m.Groups[2].Value);
                switch (m.Groups[1].Value)
                {
                    case ">=": if (cmp < 0) return false; break;
                    case "<=": if (cmp > 0) return false; break;
                    case ">": if (cmp <= 0) return false; break;
                    case "<": if (cmp >= 0) return false; break;
                    default: if (cmp != 0) return false; break;
                }
            }
            return true;
        }
    }

    // ------------------------------------------------------------------- json
    public static class Json
    {
        public static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        }

        public static object Parse(string s) { return Serializer().DeserializeObject(s); }

        public static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }

        public static object Get(object o, string key)
        {
            var d = o as Dictionary<string, object>;
            if (d == null) return null;
            object v;
            return d.TryGetValue(key, out v) ? v : null;
        }

        public static string Str(object o, string key)
        {
            var v = Get(o, key);
            return v == null ? null : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        public static IEnumerable<object> Arr(object o)
        {
            var a = o as object[];
            if (a != null) return a;
            var l = o as System.Collections.ArrayList;
            if (l != null) return l.Cast<object>();
            return new object[0];
        }

        public static string Serialize(object o) { return Pretty(Serializer().Serialize(o)); }

        public static T Deserialize<T>(string s) { return Serializer().Deserialize<T>(s); }

        static string Pretty(string json)
        {
            var sb = new StringBuilder();
            int indent = 0; bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < json.Length) { sb.Append(json[++i]); }
                    else if (c == '"') inStr = false;
                    continue;
                }
                switch (c)
                {
                    case '"': inStr = true; sb.Append(c); break;
                    case '{': case '[':
                        sb.Append(c); indent++; sb.Append("\r\n").Append(' ', indent * 2); break;
                    case '}': case ']':
                        indent--; sb.Append("\r\n").Append(' ', indent * 2).Append(c); break;
                    case ',': sb.Append(c).Append("\r\n").Append(' ', indent * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------- http
    public class DownloadProgress
    {
        public long Received;
        public long Total;
        public double BytesPerSecond;
    }

    public static class Net
    {
        static HttpClient client;
        static readonly object sync = new object();

        public static void InitTls()
        {
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
            ServicePointManager.DefaultConnectionLimit = 8;
        }

        public static HttpClient Client
        {
            get
            {
                lock (sync)
                {
                    if (client == null)
                    {
                        var h = new HttpClientHandler { AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
                        client = new HttpClient(h);
                        client.Timeout = TimeSpan.FromHours(2);
                        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
                    }
                    return client;
                }
            }
        }

        public static async Task<string> GetString(string url, CancellationToken ct, string userAgent = null)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(45));
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (userAgent != null) req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                using (var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                        throw new Exception("HTTP " + (int)resp.StatusCode + " — " + url);
                    return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
        }

        public static async Task<string> TryGetString(string url, CancellationToken ct)
        {
            try { return await GetString(url, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; return null; }
            catch { return null; }
        }

        public static async Task Download(string url, string dest, IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            string part = dest + ".part";
            using (var resp = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                    throw new WebException("HTTP " + (int)resp.StatusCode + " — " + url);
                long total = resp.Content.Headers.ContentLength ?? -1;
                using (var input = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    var buf = new byte[1 << 16];
                    long got = 0; var sw = Stopwatch.StartNew(); long lastReport = 0;
                    while (true)
                    {
                        int n = await input.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                        if (n <= 0) break;
                        await output.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                        got += n;
                        if (progress != null && sw.ElapsedMilliseconds - lastReport > 250)
                        {
                            lastReport = sw.ElapsedMilliseconds;
                            progress.Report(new DownloadProgress { Received = got, Total = total, BytesPerSecond = got / Math.Max(0.001, sw.Elapsed.TotalSeconds) });
                        }
                    }
                    if (total > 0 && got != total) throw new IOException("التحميل لم يكتمل (" + got + " من " + total + " بايت)");
                    if (progress != null) progress.Report(new DownloadProgress { Received = got, Total = total > 0 ? total : got });
                }
            }
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(part, dest);
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 0) return "?";
            // Arabic units: an English "GB" after the number flips to the wrong side inside Arabic text
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0") + " كيلو";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " ميجا";
            return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " جيجا";
        }
    }

    // ---------------------------------------------------------------- files
    public static class FileUtil
    {
        public static string Sha256(string file)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        /// Extracts a zip and, if the archive has one top-level folder, moves its contents up.
        public static void ExtractFlatten(string zip, string targetDir, Action<int, int> progress)
        {
            string tmp = targetDir + ".extracting";
            if (Directory.Exists(tmp)) DeleteDir(tmp);
            Directory.CreateDirectory(tmp);
            string root = Path.GetFullPath(tmp).TrimEnd('\\') + "\\";
            using (var za = ZipFile.OpenRead(zip))
            {
                int i = 0, n = za.Entries.Count;
                foreach (var e in za.Entries)
                {
                    i++;
                    string dest = Path.GetFullPath(Path.Combine(tmp, e.FullName.Replace('/', '\\')));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // zip-slip guard
                    if (string.IsNullOrEmpty(e.Name)) { Directory.CreateDirectory(dest); }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        e.ExtractToFile(dest, true);
                    }
                    if (progress != null && (i % 200 == 0 || i == n)) progress(i, n);
                }
            }
            var dirs = Directory.GetDirectories(tmp);
            var files = Directory.GetFiles(tmp);
            string src = (files.Length == 0 && dirs.Length == 1) ? dirs[0] : tmp;
            if (Directory.Exists(targetDir)) DeleteDir(targetDir);
            Directory.CreateDirectory(Path.GetDirectoryName(targetDir));
            Directory.Move(src, targetDir);
            if (src != tmp && Directory.Exists(tmp)) DeleteDir(tmp);
        }

        public static void DeleteDir(string dir)
        {
            if (!Directory.Exists(dir)) return;
            // clear read-only flags first
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            }
            for (int attempt = 0; ; attempt++)
            {
                try { Directory.Delete(dir, true); return; }
                catch (IOException) { if (attempt >= 4) throw; Thread.Sleep(400); }
                catch (UnauthorizedAccessException) { if (attempt >= 4) throw; Thread.Sleep(400); }
            }
        }

        public static void CopyDir(string src, string dst, Action<string> onFile)
        {
            Directory.CreateDirectory(dst);
            foreach (var d in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(d.Replace(src, dst));
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                File.Copy(f, f.Replace(src, dst), true);
                if (onFile != null) onFile(f);
            }
        }

        public static long FreeSpace(string path)
        {
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))).AvailableFreeSpace; }
            catch { return long.MaxValue; }
        }

        public static void WriteUtf8NoBom(string path, string text)
        {
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
    }

    // ------------------------------------------------------------ processes
    public static class ProcUtil
    {
        public class Result { public int ExitCode; public string Output; }

        /// asServer: run under the hidden server account (hidden mode)
        public static Task<Result> Run(string exe, string args, string workDir, int timeoutMs, IDictionary<string, string> env = null, string stdin = null, bool asServer = false)
        {
            return Task.Run(() =>
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = stdin != null,
                    WorkingDirectory = workDir ?? Path.GetDirectoryName(exe),
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                if (env != null) foreach (var kv in env) psi.EnvironmentVariables[kv.Key] = kv.Value;
                if (asServer) ServerAccount.Apply(psi);
                var sb = new StringBuilder();
                using (var p = new Process { StartInfo = psi })
                {
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    try { p.Start(); }
                    catch (Exception ex) { if (asServer) throw ServerAccount.Explain(ex); throw; }
                    Jobs.Add(p);
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (stdin != null) { p.StandardInput.Write(stdin); p.StandardInput.Close(); }
                    if (!p.WaitForExit(timeoutMs))
                    {
                        KillTree(p.Id, asServer);
                        return new Result { ExitCode = -999, Output = sb.ToString() + "\n[انتهت المهلة]" };
                    }
                    p.WaitForExit();
                    return new Result { ExitCode = p.ExitCode, Output = sb.ToString() };
                }
            });
        }

        public static void KillTree(int pid) { KillTree(pid, false); }

        /// asServer: the process belongs to the hidden server account, so only that account may end it
        public static void KillTree(int pid, bool asServer)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/PID " + pid + " /T /F")
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory
                };
                if (asServer) ServerAccount.Apply(psi);
                using (var p = Process.Start(psi)) p.WaitForExit(8000);
            }
            catch { }
        }

        /// Kills leftover server processes that live under our bin folder (after a crash).
        public static int KillOrphans()
        {
            int killed = KillOwnOrphans();
            if (ServerAccount.Configured && File.Exists(Paths.Exe))
            {
                // leftovers of the hidden server account can only be ended by that account
                string err;
                int n = ServerAccount.RunHelper("kill", new[] { Paths.Bin }, 30000, out err);
                if (n > 0 && n < 200) killed += n;
            }
            return killed;
        }

        static int KillOwnOrphans()
        {
            int killed = 0;
            string bin = Paths.Bin.ToLowerInvariant() + "\\";
            foreach (var name in new[] { "nginx", "php-cgi", "mysqld", "mariadbd" })
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        string path = p.MainModule.FileName.ToLowerInvariant();
                        if (path.StartsWith(bin)) { p.Kill(); killed++; }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            return killed;
        }

        public static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("تعذر فتح " + url + ": " + ex.Message); }
        }

        public static void OpenFolder(string dir)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex.Message); }
        }

        public static void OpenInEditor(string file)
        {
            try { Process.Start(new ProcessStartInfo("notepad.exe", "\"" + file + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex.Message); }
        }
    }

    // ----------------------------------------------------------- time zones
    public static class TimeZones
    {
        static readonly Dictionary<string, string> map = new Dictionary<string, string>
        {
            {"Egypt Standard Time", "Africa/Cairo"}, {"Arab Standard Time", "Asia/Riyadh"}, {"Arabian Standard Time", "Asia/Dubai"},
            {"Arabic Standard Time", "Asia/Baghdad"}, {"Jordan Standard Time", "Asia/Amman"}, {"Syria Standard Time", "Asia/Damascus"},
            {"Middle East Standard Time", "Asia/Beirut"}, {"Morocco Standard Time", "Africa/Casablanca"}, {"Libya Standard Time", "Africa/Tripoli"},
            {"Sudan Standard Time", "Africa/Khartoum"}, {"W. Central Africa Standard Time", "Africa/Algiers"}, {"Turkey Standard Time", "Europe/Istanbul"},
            {"Israel Standard Time", "Asia/Jerusalem"}, {"West Bank Standard Time", "Asia/Hebron"}, {"Iran Standard Time", "Asia/Tehran"},
            {"GMT Standard Time", "Europe/London"}, {"W. Europe Standard Time", "Europe/Berlin"}, {"Romance Standard Time", "Europe/Paris"},
            {"Central Europe Standard Time", "Europe/Budapest"}, {"E. Europe Standard Time", "Europe/Chisinau"}, {"Russian Standard Time", "Europe/Moscow"},
            {"Eastern Standard Time", "America/New_York"}, {"Central Standard Time", "America/Chicago"}, {"Mountain Standard Time", "America/Denver"},
            {"Pacific Standard Time", "America/Los_Angeles"}, {"India Standard Time", "Asia/Kolkata"}, {"Pakistan Standard Time", "Asia/Karachi"},
            {"China Standard Time", "Asia/Shanghai"}, {"Tokyo Standard Time", "Asia/Tokyo"}, {"AUS Eastern Standard Time", "Australia/Sydney"},
            {"UTC", "UTC"}, {"Greenwich Standard Time", "Atlantic/Reykjavik"}, {"South Africa Standard Time", "Africa/Johannesburg"}
        };

        public static string Guess()
        {
            string v;
            return map.TryGetValue(TimeZoneInfo.Local.Id, out v) ? v : "UTC";
        }
    }
}

namespace Khadem
{
    // --------------------------------------------------- start with Windows
    /// Per-user startup entry (HKCU\...\Run) — no admin rights needed. Launches Khadem with --tray:
    /// servers start in the background, the window stays locked behind the password.
    public static class AutoStart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static string ValueName = "Khadem";

        public static string Command(string exe) { return "\"" + exe + "\" --tray"; }

        /// The installed Khadem.exe (not a setup copy that happens to be running).
        public static string ExePath
        {
            get { return File.Exists(Paths.Exe) ? Paths.Exe : System.Reflection.Assembly.GetEntryAssembly().Location; }
        }

        public static bool IsEnabled()
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue(ValueName) != null;
        }

        public static string Current()
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                return key == null ? null : key.GetValue(ValueName) as string;
        }

        public static void Apply(bool on)
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on)
                {
                    string cmd = Command(ExePath);
                    if ((key.GetValue(ValueName) as string) != cmd) key.SetValue(ValueName, cmd);
                }
                else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName);
            }
        }
    }
}
