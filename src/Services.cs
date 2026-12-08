// Khadem - projects, config generation and the service manager (Nginx + PHP-CGI pools + MariaDB/MySQL)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Khadem
{
    // ------------------------------------------------------------ job object
    /// Every server process goes into a job that is killed when Khadem exits or crashes,
    /// so no orphan nginx/php/mysqld processes are left behind.
    public static class Jobs
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint len);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);

        [StructLayout(LayoutKind.Sequential)]
        struct BASIC { public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass; }
        [StructLayout(LayoutKind.Sequential)]
        struct IO { public ulong a, b, c, d, e, f; }
        [StructLayout(LayoutKind.Sequential)]
        struct EXTENDED { public BASIC Basic; public IO Io; public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed; }

        static IntPtr job = IntPtr.Zero;
        static readonly object sync = new object();

        public static void Add(Process p)
        {
            try
            {
                lock (sync)
                {
                    if (job == IntPtr.Zero)
                    {
                        job = CreateJobObject(IntPtr.Zero, null);
                        var info = new EXTENDED();
                        info.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                        int len = Marshal.SizeOf(typeof(EXTENDED));
                        IntPtr ptr = Marshal.AllocHGlobal(len);
                        Marshal.StructureToPtr(info, ptr, false);
                        SetInformationJobObject(job, 9, ptr, (uint)len);
                        Marshal.FreeHGlobal(ptr);
                    }
                }
                AssignProcessToJobObject(job, p.Handle);
            }
            catch { }
        }
    }

    // --------------------------------------------------------------- projects
    public class Project
    {
        public string Name, Dir, DocRoot, Type, Host, Php, PhpOverride, Problem;
        public bool Valid { get { return Problem == null; } }
        public string Url { get { return "http://" + Host + (Settings.C.HttpPort == 80 ? "" : ":" + Settings.C.HttpPort) + "/"; } }
        public string Upstream { get { return "php_" + (Php ?? "none").Replace('.', '_'); } }
    }

    public static class Projects
    {
        public static List<Project> Scan()
        {
            var c = Settings.C;
            var list = new List<Project>();
            if (!Directory.Exists(c.Www)) return list;
            var hosts = new HashSet<string>();
            foreach (var dir in Directory.GetDirectories(c.Www).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(dir);
                if (name.StartsWith(".")) continue;
                var p = new Project { Name = name, Dir = dir, DocRoot = dir, Type = "PHP" };

                if (File.Exists(Path.Combine(dir, "artisan")) && Directory.Exists(Path.Combine(dir, "public")))
                { p.Type = "Laravel"; p.DocRoot = Path.Combine(dir, "public"); }
                else if (File.Exists(Path.Combine(dir, "public", "index.php")) && !File.Exists(Path.Combine(dir, "index.php")))
                { p.Type = "PHP (public)"; p.DocRoot = Path.Combine(dir, "public"); }
                else if (File.Exists(Path.Combine(dir, "wp-config.php")) || File.Exists(Path.Combine(dir, "wp-config-sample.php")))
                { p.Type = "WordPress"; }
                else if (File.Exists(Path.Combine(dir, "index.html")) && !HasPhpFiles(dir))
                { p.Type = "HTML"; }

                if (!Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9_.-]{0,62}$"))
                    p.Problem = "اسم المجلد لازم يكون حروف إنجليزي وأرقام و - بس (بدون مسافات أو حروف عربي)";
                else
                {
                    p.Host = name.ToLowerInvariant().Replace('_', '-') + ".localhost";
                    if (!hosts.Add(p.Host)) p.Problem = "في مشروع تاني بنفس الاسم";
                }
                if (p.Problem == null && !Paths.IsAscii(dir))
                    p.Problem = "مسار مجلد المشاريع فيه حروف غير إنجليزية — Nginx مش بيدعمها";

                string ov;
                if (c.ProjectPhp.TryGetValue(name, out ov) && Installer.IsInstalled(Comp.Php, ov)) p.PhpOverride = ov;
                p.Php = p.PhpOverride ?? c.DefaultPhp;
                list.Add(p);
            }
            return list;
        }

        // a hidden (locked) project can't be listed by Khadem itself: treat it as PHP, which also serves index.html
        static bool HasPhpFiles(string dir)
        {
            try { return Directory.EnumerateFiles(dir, "*.php").Any(); }
            catch (UnauthorizedAccessException) { return true; }
            catch (IOException) { return true; }
        }

        /// true while the projects are locked and hidden (Khadem itself can't open them either)
        public static bool Hidden { get { return HiddenLock.IsHidden(Settings.C.Www); } }

        /// Folders that must stay writable while the projects folder is locked.
        public static List<string> WritableDirs()
        {
            var result = new List<string>();
            var rel = (Settings.C.WritableDirs ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                                                    .Select(s => s.Trim().Replace('/', '\\')).Where(s => s.Length > 0).ToList();
            foreach (var p in Scan())
                foreach (var r in rel)
                {
                    string d = Path.Combine(p.Dir, r);
                    if (Directory.Exists(d)) result.Add(d);
                }
            return result;
        }
    }

    // ------------------------------------------------------- config writer
    public static class ConfigGen
    {
        static readonly string[] Extensions =
        {
            "bz2", "curl", "fileinfo", "gd", "gd2", "gettext", "gmp", "intl", "mbstring", "exif", "mysqli", "mysql",
            "openssl", "pdo_mysql", "pdo_sqlite", "sqlite3", "sodium", "soap", "sockets", "xsl", "zip", "ftp"
        };

        public static string PhpDir(string ver) { return Paths.VersionDir(Comp.Php, ver); }

        public static string PhpCustomFile(string ver)
        {
            string f = Path.Combine(Paths.PhpCustomDir, Ver.Branch(ver) + ".ini");
            if (!File.Exists(f))
            {
                try
                {
                    using (AppLock.Open(Paths.ConfigDir))
                        FileUtil.WriteUtf8NoBom(f,
                            "; إعدادات PHP " + Ver.Branch(ver) + " الخاصة بيك — بتتضاف لآخر php.ini عند كل تشغيل\r\n" +
                            "; أمثلة:\r\n;memory_limit = 1024M\r\n;extension=php_pgsql.dll\r\n;zend_extension=php_opcache.dll\r\n");
                }
                catch { }
            }
            return f;
        }

        /// the generated php.ini of a version (outside bin\, so bin\ can stay locked)
        public static string PhpIni(string ver) { return Path.Combine(Paths.PhpIniDir(ver), "php.ini"); }

        public static void WritePhpIni(string ver)
        {
            string dir = PhpDir(ver);
            if (!Directory.Exists(dir)) return;
            Directory.CreateDirectory(Paths.PhpIniDir(ver));
            var sb = new StringBuilder();
            foreach (var name in new[] { "php.ini-development", "php.ini-production", "php.ini-recommended", "php.ini-dist" })
            {
                string f = Path.Combine(dir, name);
                if (File.Exists(f)) { sb.Append(File.ReadAllText(f)); break; }
            }
            string tmp = Paths.Fwd(Paths.Tmp);
            sb.AppendLine();
            sb.AppendLine("; ================= Khadem (generated on every start — edit config/php/" + Ver.Branch(ver) + ".ini instead) =================");
            sb.AppendLine("[PHP]");
            sb.AppendLine("extension_dir = \"" + Paths.Fwd(Path.Combine(dir, "ext")) + "\"");
            sb.AppendLine("memory_limit = 512M");
            sb.AppendLine("upload_max_filesize = 512M");
            sb.AppendLine("post_max_size = 512M");
            sb.AppendLine("max_execution_time = 300");
            sb.AppendLine("max_input_time = 300");
            sb.AppendLine("max_input_vars = 5000");
            sb.AppendLine("realpath_cache_size = 4096K");
            sb.AppendLine("cgi.fix_pathinfo = 1");
            sb.AppendLine("date.timezone = \"" + (Settings.C.Timezone ?? "UTC") + "\"");
            sb.AppendLine("session.save_path = \"" + tmp + "/sessions\"");
            sb.AppendLine("upload_tmp_dir = \"" + tmp + "/uploads\"");
            sb.AppendLine("sys_temp_dir = \"" + tmp + "\"");
            sb.AppendLine("error_log = \"" + Paths.Fwd(Path.Combine(Paths.Logs, "php-" + ver + ".log")) + "\"");
            // PHP 8.5+ always has OPcache. Two copies of the same PHP version from different folders (another Khadem,
            // XAMPP...) would share one OPcache memory and the second dies with "Opcode handlers are unusable due to ASLR":
            // each installation gets its own cache, and a worker that still can't attach falls back to a file cache.
            Directory.CreateDirectory(Path.Combine(Paths.Tmp, "opcache"));
            sb.AppendLine("opcache.cache_id = \"khadem-" + Instance.Id(Paths.Root) + "\"");
            sb.AppendLine("opcache.file_cache = \"" + tmp + "/opcache\"");
            sb.AppendLine("opcache.file_cache_fallback = 1");
            if (File.Exists(Paths.CaCert))
            {
                sb.AppendLine("curl.cainfo = \"" + Paths.Fwd(Paths.CaCert) + "\"");
                sb.AppendLine("openssl.cafile = \"" + Paths.Fwd(Paths.CaCert) + "\"");
            }
            foreach (var e in Extensions)
            {
                if (e == "gd2" && File.Exists(Path.Combine(dir, "ext", "php_gd.dll"))) continue;
                if (File.Exists(Path.Combine(dir, "ext", "php_" + e + ".dll"))) sb.AppendLine("extension=php_" + e + ".dll");
            }
            string custom = PhpCustomFile(ver);
            if (File.Exists(custom))
            {
                sb.AppendLine();
                sb.AppendLine("; ----- custom (config/php/" + Ver.Branch(ver) + ".ini) -----");
                sb.AppendLine(File.ReadAllText(custom));
            }
            FileUtil.WriteUtf8NoBom(PhpIni(ver), sb.ToString());
        }

        /// PHP version used for the localhost dashboard and phpMyAdmin.
        public static string ToolsPhp(IEnumerable<string> candidates = null)
        {
            var list = (candidates ?? Installer.Installed(Comp.Php)).OrderByDescending(v => v, Comparer<string>.Create(Ver.Compare)).ToList();
            if (list.Count == 0) return null;
            string want = Settings.C.PmaPhpConstraint;
            Func<string, bool> runs = v => VcRuntime.Problem(Catalog.Find(Comp.Php, v)) == null;
            return list.FirstOrDefault(v => Ver.Satisfies(v, want) && runs(v)) ?? list.FirstOrDefault(runs) ?? list[0];
        }

        public static void WritePmaConfig()
        {
            if (!Directory.Exists(Paths.Pma)) return;
            var c = Settings.C;
            var sb = new StringBuilder();
            sb.AppendLine("<?php");
            sb.AppendLine("// Generated by Khadem. Login with the database user (root) and its password.");
            sb.AppendLine("$cfg['blowfish_secret'] = '" + c.PmaSecret + "';");
            sb.AppendLine("$i = 0;");
            sb.AppendLine("$i++;");
            sb.AppendLine("$cfg['Servers'][$i]['auth_type'] = 'cookie';");
            sb.AppendLine("$cfg['Servers'][$i]['host'] = '127.0.0.1';");
            sb.AppendLine("$cfg['Servers'][$i]['port'] = '" + c.DbPort + "';");
            sb.AppendLine("$cfg['Servers'][$i]['compress'] = false;");
            sb.AppendLine("$cfg['Servers'][$i]['AllowNoPassword'] = true;");
            sb.AppendLine("$cfg['TempDir'] = '" + Paths.Fwd(Path.Combine(Paths.Tmp, "pma")) + "';");
            sb.AppendLine("$cfg['UploadDir'] = '';");
            sb.AppendLine("$cfg['SaveDir'] = '';");
            sb.AppendLine("$cfg['DefaultLang'] = 'ar';");
            sb.AppendLine("$cfg['VersionCheck'] = false;");
            sb.AppendLine("$cfg['SendErrorReports'] = 'never';");
            sb.AppendLine("$cfg['ExecTimeLimit'] = 600;");
            string file = Path.Combine(Paths.Pma, "config.inc.php");
            if (File.Exists(file) && File.ReadAllText(file) == sb.ToString()) return;
            using (AppLock.Open(Paths.Apps))
                FileUtil.WriteUtf8NoBom(file, sb.ToString());
        }

        static string PhpLocation(string upstream)
        {
            return
                "        location ~ [^/]\\.php(/|$) {\n" +
                "            fastcgi_split_path_info ^(.+?\\.php)(/.*)$;\n" +
                "            if (!-f $document_root$fastcgi_script_name) { return 404; }\n" +
                "            fastcgi_param HTTP_PROXY \"\";\n" +
                "            fastcgi_pass " + upstream + ";\n" +
                "            fastcgi_index index.php;\n" +
                "            include fastcgi_params;\n" +
                "            fastcgi_param SCRIPT_FILENAME $document_root$fastcgi_script_name;\n" +
                "            fastcgi_param PATH_INFO $fastcgi_path_info;\n" +
                "        }\n";
        }

        static string Indent(string block)
        {
            return string.Join("\n", block.TrimEnd('\n').Split('\n').Select(l => "    " + l)) + "\n";
        }

        static string PhpMissing(string ver)
        {
            return "        location ~ [^/]\\.php(/|$) { default_type text/plain; return 503 \"PHP " + (ver ?? "") + " is not running. Open Khadem to see why.\"; }\n";
        }

        public static void WriteNginxConf(List<Project> projects, Dictionary<string, List<int>> pools, bool ipv6)
        {
            var c = Settings.C;
            string listen = "        listen 127.0.0.1:" + c.HttpPort + "{0};\n" + (ipv6 ? "        listen [::1]:" + c.HttpPort + "{0};\n" : "");
            var sb = new StringBuilder();
            sb.Append("# Generated by Khadem on every start — do not edit.\n");
            sb.Append("worker_processes 1;\nerror_log logs/error.log warn;\npid logs/nginx.pid;\n\nevents { worker_connections 1024; }\n\nhttp {\n");
            sb.Append("    include mime.types;\n    default_type application/octet-stream;\n    sendfile off;\n    keepalive_timeout 65;\n");
            sb.Append("    client_max_body_size 512M;\n    server_names_hash_bucket_size 128;\n    access_log off;\n    charset utf-8;\n");
            sb.Append("    fastcgi_buffers 16 16k;\n    fastcgi_buffer_size 32k;\n    fastcgi_read_timeout 600;\n\n");

            foreach (var kv in pools)
            {
                sb.Append("    upstream php_" + kv.Key.Replace('.', '_') + " {\n");
                foreach (var port in kv.Value) sb.Append("        server 127.0.0.1:" + port + ";\n");
                sb.Append("    }\n");
            }

            // start page (runtime\dashboard) + phpMyAdmin (apps\phpmyadmin, read-only)
            string tools = ToolsPhp(pools.Keys);
            sb.Append("\n    server {\n");
            sb.Append(string.Format(listen, " default_server"));
            sb.Append("        server_name localhost 127.0.0.1 phpmyadmin.localhost;\n");
            sb.Append("        root \"" + Paths.Fwd(Paths.Dashboard) + "\";\n");
            sb.Append("        index index.html;\n");
            sb.Append("        location = /phpmyadmin { return 301 /phpmyadmin/; }\n");
            sb.Append("        location ^~ /phpmyadmin/ {\n");
            sb.Append("            root \"" + Paths.Fwd(Paths.Apps) + "\";\n");
            sb.Append("            index index.php;\n");
            sb.Append("            location ~ ^/phpmyadmin/(libraries|templates|src|sql|vendor|setup|config)/ { deny all; }\n");
            sb.Append("            location ~ /\\.(?!well-known) { deny all; }\n");
            if (tools != null && pools.ContainsKey(tools)) sb.Append(Indent(PhpLocation("php_" + tools.Replace('.', '_'))));
            else sb.Append(Indent(PhpMissing(tools)));
            sb.Append("        }\n");
            sb.Append("        location ~ /\\.(?!well-known) { deny all; }\n");
            sb.Append("    }\n");

            foreach (var p in projects.Where(x => x.Valid))
            {
                sb.Append("\n    # project: " + p.Name + " (" + p.Type + ", PHP " + (p.Php ?? "-") + ")\n");
                sb.Append("    server {\n");
                sb.Append(string.Format(listen, ""));
                sb.Append("        server_name " + p.Host + " *." + p.Host + ";\n");
                sb.Append("        root \"" + Paths.Fwd(p.DocRoot) + "\";\n");
                sb.Append("        index index.php index.html index.htm;\n");
                if (p.Type != "Laravel") sb.Append("        autoindex on;\n");
                sb.Append("        location / { try_files $uri $uri/ /index.php?$query_string; }\n");
                sb.Append("        location ~ /\\.(?!well-known) { deny all; }\n");
                if (p.Php != null && pools.ContainsKey(p.Php)) sb.Append(PhpLocation(p.Upstream));
                else sb.Append(PhpMissing(p.Php));
                sb.Append("    }\n");
            }
            sb.Append("}\n");
            FileUtil.WriteUtf8NoBom(Path.Combine(Paths.NginxPrefix, "conf", "nginx.conf"), sb.ToString());
        }

        public static string DbDataDir(string engine, string ver)
        {
            return Path.Combine(Paths.DbData, engine + "-" + Ver.Branch(ver));
        }

        public static string WriteMyIni(string engine, string ver)
        {
            var c = Settings.C;
            string baseDir = Paths.VersionDir(engine, ver);
            string data = DbDataDir(engine, ver);
            var sb = new StringBuilder();
            sb.AppendLine("# Generated by Khadem");
            sb.AppendLine("[mysqld]");
            sb.AppendLine("basedir=\"" + Paths.Fwd(baseDir) + "\"");
            sb.AppendLine("datadir=\"" + Paths.Fwd(data) + "\"");
            sb.AppendLine("port=" + c.DbPort);
            sb.AppendLine("bind-address=127.0.0.1");
            sb.AppendLine("character-set-server=utf8mb4");
            sb.AppendLine("collation-server=utf8mb4_unicode_ci");
            sb.AppendLine("max_allowed_packet=256M");
            sb.AppendLine("innodb_buffer_pool_size=256M");
            sb.AppendLine("log-error=\"" + Paths.Fwd(Path.Combine(Paths.Logs, engine + "-" + Ver.Branch(ver) + ".err")) + "\"");
            if (engine == Comp.MySql)
            {
                if (Ver.AtLeast(ver, "8.0.0")) sb.AppendLine("mysqlx=OFF");
                if (Ver.Branch(ver) == "8.0") sb.AppendLine("default_authentication_plugin=mysql_native_password");
            }
            sb.AppendLine();
            sb.AppendLine("[client]");
            sb.AppendLine("port=" + c.DbPort);
            sb.AppendLine("default-character-set=utf8mb4");
            string path = Path.Combine(Paths.Runtime, "my-" + engine + ".ini");
            File.WriteAllText(path, sb.ToString(), Encoding.ASCII);
            return path;
        }

        public static void WriteDashboard(List<Project> projects)
        {
            var c = Settings.C;
            string port = c.HttpPort == 80 ? "" : ":" + c.HttpPort;
            var sb = new StringBuilder();
            sb.Append("<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>خادم — مشاريعي</title>");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><style>");
            sb.Append("body{font-family:'Segoe UI',Tahoma,sans-serif;background:#f1f5f9;color:#0f172a;margin:0}header{background:#0f172a;color:#fff;padding:22px 32px}");
            sb.Append("h1{margin:0;font-size:24px}header p{margin:6px 0 0;color:#94a3b8}main{max-width:980px;margin:24px auto;padding:0 16px}");
            sb.Append(".grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(280px,1fr));gap:14px}.card{background:#fff;border:1px solid #e2e8f0;border-radius:12px;padding:16px}");
            sb.Append(".card a{color:#2563eb;text-decoration:none;font-weight:600;font-size:17px}.muted{color:#64748b;font-size:13px;margin-top:6px}");
            sb.Append(".tag{display:inline-block;background:#eff6ff;color:#1d4ed8;border-radius:6px;padding:2px 8px;font-size:12px;margin-left:6px}");
            sb.Append(".bar{display:flex;gap:10px;margin-bottom:18px}.btn{background:#2563eb;color:#fff;padding:10px 16px;border-radius:8px;text-decoration:none}</style></head><body>");
            sb.Append("<header><h1>خادم — السيرفر المحلي بتاعك</h1><p>PHP " + Esc(c.DefaultPhp ?? "-") + " · " + Esc(Comp.Title(c.DbEngine ?? "")) + " " + Esc(c.DbVersion ?? "") + " (المنفذ " + c.DbPort + ") · Nginx " + Esc(c.ActiveNginx ?? "-") + "</p></header><main>");
            sb.Append("<div class=\"bar\"><a class=\"btn\" href=\"/phpmyadmin/\">phpMyAdmin</a></div><div class=\"grid\">");
            foreach (var p in projects)
            {
                sb.Append("<div class=\"card\">");
                if (p.Valid) sb.Append("<a href=\"" + Esc(p.Url) + "\">" + Esc(p.Name) + "</a>");
                else sb.Append("<b>" + Esc(p.Name) + "</b>");
                sb.Append("<div class=\"muted\"><span class=\"tag\">" + Esc(p.Type) + "</span>PHP " + Esc(p.Php ?? "-") + "</div>");
                if (!p.Valid) sb.Append("<div class=\"muted\" style=\"color:#dc2626\">" + Esc(p.Problem) + "</div>");
                else sb.Append("<div class=\"muted\">" + Esc(p.Host + port) + "</div>");
                sb.Append("</div>");
            }
            if (projects.Count == 0) sb.Append("<div class=\"card\">لسه مفيش مشاريع — حط فولدر المشروع جوه مجلد www أو اعمل مشروع جديد من البرنامج.</div>");
            sb.Append("</div></main></body></html>");
            Directory.CreateDirectory(Paths.Dashboard);
            FileUtil.WriteUtf8NoBom(Path.Combine(Paths.Dashboard, "index.html"), sb.ToString());
        }

        static string Esc(string s) { return System.Net.WebUtility.HtmlEncode(s ?? ""); }
    }

    // ---------------------------------------------------- managed process
    public class ManagedProcess
    {
        public readonly string Name;
        readonly ProcessStartInfo psi;
        Process proc;
        volatile bool stopping;
        int quickCrashes;
        DateTime lastStart;
        public bool AutoRestart = true;
        public event Action<ManagedProcess, int> Crashed;

        /// runs under the hidden server account (hidden mode)
        public readonly bool AsServer;

        public ManagedProcess(string name, string exe, string args, string workDir, IDictionary<string, string> env)
        {
            Name = name;
            psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir };
            if (env != null) foreach (var kv in env) psi.EnvironmentVariables[kv.Key] = kv.Value;
            AsServer = ServerAccount.Active;
            if (AsServer) ServerAccount.Apply(psi);
        }

        public bool Running { get { try { return proc != null && !proc.HasExited; } catch { return false; } } }
        public int Pid { get { try { return proc == null ? 0 : proc.Id; } catch { return 0; } } }
        public Process Process { get { return proc; } }

        public void Start()
        {
            stopping = false;
            proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.Exited += OnExited;
            try { proc.Start(); }
            catch (Exception ex) { if (AsServer) throw ServerAccount.Explain(ex); throw; }
            Jobs.Add(proc);
            lastStart = DateTime.Now;
        }

        void OnExited(object sender, EventArgs e)
        {
            if (stopping) return;
            int code = 0;
            try { code = ((Process)sender).ExitCode; } catch { }
            if (!AutoRestart) { var h0 = Crashed; if (h0 != null) h0(this, code); return; }
            if ((DateTime.Now - lastStart).TotalSeconds < 5) quickCrashes++; else quickCrashes = 0;
            if (quickCrashes >= 4)
            {
                var h = Crashed; if (h != null) h(this, code);
                return;
            }
            Thread.Sleep(250);
            if (stopping) return;
            try { Start(); } catch (Exception ex) { Log.Error(Name + ": " + ex.Message); }
        }

        public void MarkStopping() { stopping = true; }

        public void Stop(int graceMs)
        {
            stopping = true;
            if (!Running) return;
            try { if (graceMs > 0 && proc.WaitForExit(graceMs)) return; } catch { }
            try { ProcUtil.KillTree(proc.Id, AsServer); } catch { }
            try { if (!proc.WaitForExit(3000)) proc.Kill(); } catch { }
            try { proc.WaitForExit(2000); } catch { }
        }
    }

    // ------------------------------------------------------ service manager
    public class ServiceManager
    {
        public static readonly ServiceManager I = new ServiceManager();

        public event Action Changed;
        /// Asked (on the UI thread) before copying databases from an older branch: (from, to) => yes/no
        public Func<string, string, bool> AskCopyData;

        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        ManagedProcess nginx;
        ManagedProcess db;
        string dbEngine, dbVersion;
        readonly Dictionary<string, List<ManagedProcess>> pools = new Dictionary<string, List<ManagedProcess>>();

        public string WebError, DbError;
        /// Partial problems from the last start (e.g. one PHP version could not run). The UI shows and clears it.
        public string LastWarning;
        public bool WebRunning { get { return nginx != null && nginx.Running; } }
        public bool DbRunning { get { return db != null && db.Running; } }
        public int PhpWorkersRunning { get { lock (pools) return pools.Values.SelectMany(l => l).Count(p => p.Running); } }
        public List<string> PhpVersionsRunning { get { lock (pools) return pools.Where(kv => kv.Value.Any(p => p.Running)).Select(kv => kv.Key).ToList(); } }
        public string RunningDb { get { return DbRunning ? Comp.Title(dbEngine) + " " + dbVersion : null; } }

        void Notify() { var h = Changed; if (h != null) try { h(); } catch { } }

        // ---------------------------------------------------------- web
        public async Task StartWeb()
        {
            await gate.WaitAsync();
            try { await StartWebCore(); }
            finally { gate.Release(); Notify(); }
        }

        public async Task StopWeb()
        {
            await gate.WaitAsync();
            try { await StopWebCore(); }
            finally { gate.Release(); Notify(); }
        }

        public async Task RestartWeb()
        {
            await gate.WaitAsync();
            try { await StopWebCore(); await StartWebCore(); }
            finally { gate.Release(); Notify(); }
        }

        public async Task RestartWebIfRunning()
        {
            if (WebRunning) await RestartWeb();
            else ConfigGen.WriteDashboard(Projects.Scan());
        }

        async Task StartWebCore()
        {
            WebError = null;
            var c = Settings.C;
            if (WebRunning) return;
            if (string.IsNullOrEmpty(c.ActiveNginx) || !Installer.IsInstalled(Comp.Nginx, c.ActiveNginx))
                throw new Exception("Nginx مش متثبت — ثبّته من صفحة الإصدارات.");
            if (!Paths.IsAscii(Paths.Root))
                throw new Exception("مسار البرنامج فيه حروف عربي أو رموز: " + Paths.Root + "\nانقل فولدر البرنامج لمسار إنجليزي زي C:\\Khadem");
            // port taken (XAMPP, Skype, IIS...): another port, or close what holds it — never an error
            string portNote = null;
            int webPort = await Task.Run(() => { string n; int chosen = PortUtil.Choose(c.HttpPort, PortUtil.WebPorts, 8100, 8999, out n); portNote = n; return chosen; });
            if (webPort != c.HttpPort)
            {
                c.HttpPort = webPort;   // kept, so the links stay the same next time
                Settings.Save();
            }
            if (portNote != null) Log.Info("ملحوظة: " + portNote + (webPort != 80 ? " الروابط بقت زي http://اسم-المشروع.localhost:" + webPort : ""));

            var projects = Projects.Scan();
            var versions = new List<string>();
            foreach (var p in projects.Where(p => p.Valid && p.Php != null)) if (!versions.Contains(p.Php)) versions.Add(p.Php);
            string tools = ConfigGen.ToolsPhp();
            if (tools != null && !versions.Contains(tools)) versions.Add(tools);
            if (c.DefaultPhp != null && Installer.IsInstalled(Comp.Php, c.DefaultPhp) && !versions.Contains(c.DefaultPhp)) versions.Add(c.DefaultPhp);
            versions = versions.Where(v => Installer.IsInstalled(Comp.Php, v)).ToList();

            // PHP-CGI pools
            int nextPort = 9100;
            var portMap = new Dictionary<string, List<int>>();
            foreach (var v in versions)
            {
                ConfigGen.WritePhpIni(v);
                string dir = ConfigGen.PhpDir(v);
                string ini = ConfigGen.PhpIni(v);
                // sanity check first: shows missing DLL / bad extension problems clearly
                var check = await ProcUtil.Run(Path.Combine(dir, "php.exe"), "-c \"" + ini + "\" -v", dir, 15000,
                                               new Dictionary<string, string> { { "PHPRC", Paths.PhpIniDir(v) } }, null, ServerAccount.Active);
                if (check.ExitCode != 0)
                {
                    bool vc = check.ExitCode == -1073741515 || check.Output.Contains("is not compatible with this PHP build");
                    string hint = vc ? " — محتاج تثبيت/تحديث Microsoft Visual C++ Redistributable (x64) من: " + VcRuntime.DownloadUrl : "";
                    string msg = "PHP " + v + " مش بيشتغل (كود " + check.ExitCode + ")" + hint;
                    Log.Error(msg + "\n" + check.Output.Trim());
                    LastWarning = (LastWarning == null ? "" : LastWarning + "\n\n") + msg;
                    continue;
                }
                string warn = string.Join(" | ", check.Output.Split('\n').Where(l => l.Contains("Warning") || l.Contains("Unable to load")).Select(l => l.Trim()));
                if (warn.Length > 0) Log.Warn("PHP " + v + ": " + warn);

                var ports = new List<int>();
                var list = new List<ManagedProcess>();
                for (int i = 0; i < Math.Max(1, c.PhpWorkers); i++)
                {
                    while (!PortUtil.IsFree(nextPort)) nextPort++;
                    int port = nextPort++;
                    var env = new Dictionary<string, string> { { "PHP_FCGI_MAX_REQUESTS", "0" }, { "PHPRC", Paths.PhpIniDir(v) } };
                    var mp = new ManagedProcess("php-cgi " + v + " :" + port, Path.Combine(dir, "php-cgi.exe"),
                                                "-b 127.0.0.1:" + port + " -c \"" + ini + "\"", dir, env);
                    mp.Crashed += (m, code) => { Log.Error(m.Name + " وقف أكتر من مرة (كود " + code + ")"); Notify(); };
                    mp.Start();
                    list.Add(mp);
                    ports.Add(port);
                }
                lock (pools) pools[v] = list;
                portMap[v] = ports;
                Log.Info("PHP " + v + " شغال (" + ports.Count + " عمليات على المنافذ " + ports.First() + "-" + ports.Last() + ")");
            }

            // Nginx
            string ngDir = Paths.VersionDir(Comp.Nginx, c.ActiveNginx);
            string ngExe = Path.Combine(ngDir, "nginx.exe");
            foreach (var f in new[] { "mime.types", "fastcgi_params" })
                File.Copy(Path.Combine(ngDir, "conf", f), Path.Combine(Paths.NginxPrefix, "conf", f), true);
            Directory.CreateDirectory(Path.Combine(Paths.NginxPrefix, "logs"));
            Directory.CreateDirectory(Path.Combine(Paths.NginxPrefix, "temp"));
            ConfigGen.WriteDashboard(projects);
            string prefixArg = "-p \"" + Paths.Fwd(Paths.NginxPrefix) + "/\" -c conf/nginx.conf";

            ProcUtil.Result test = null;
            foreach (bool ipv6 in new[] { true, false })
            {
                ConfigGen.WriteNginxConf(projects, portMap, ipv6);
                test = await ProcUtil.Run(ngExe, prefixArg + " -t", ngDir, 15000, null, null, ServerAccount.Active);
                if (test.ExitCode == 0) break;
            }
            if (test.ExitCode != 0)
            {
                await StopPools();
                throw new Exception("إعدادات Nginx فيها مشكلة:\n" + test.Output.Trim());
            }

            nginx = new ManagedProcess("nginx", ngExe, prefixArg, ngDir, null);
            nginx.AutoRestart = false;
            nginx.Crashed += (m, code) => { Log.Error("Nginx وقف فجأة (كود " + code + ") — راجع " + Path.Combine(Paths.NginxPrefix, "logs", "error.log")); Notify(); };
            nginx.Start();
            bool up = await PortUtil.WaitListening(c.HttpPort, 8000, () => nginx.Running);
            if (!up)
            {
                string err = ReadTail(Path.Combine(Paths.NginxPrefix, "logs", "error.log"), 6);
                nginx.Stop(0);
                await StopPools();
                throw new Exception("Nginx ما اشتغلش.\n" + err);
            }
            Log.Info("سيرفر الويب شغال على http://localhost" + (c.HttpPort == 80 ? "" : ":" + c.HttpPort) + "/  (" + projects.Count(p => p.Valid) + " مشروع)");
        }

        async Task StopWebCore()
        {
            if (nginx != null)
            {
                var c = Settings.C;
                string ngDir = Path.GetDirectoryName(nginx.Process.StartInfo.FileName);
                nginx.MarkStopping();
                if (nginx.Running)
                {
                    try { await ProcUtil.Run(nginx.Process.StartInfo.FileName, "-p \"" + Paths.Fwd(Paths.NginxPrefix) + "/\" -c conf/nginx.conf -s stop", ngDir, 8000, null, null, nginx.AsServer); }
                    catch (Exception ex) { Log.Warn("Nginx: " + ex.Message); }
                }
                await Task.Run(() => nginx.Stop(4000));
                nginx = null;
                Log.Info("تم إيقاف سيرفر الويب");
            }
            await StopPools();
        }

        async Task StopPools()
        {
            List<ManagedProcess> all;
            lock (pools) { all = pools.Values.SelectMany(l => l).ToList(); pools.Clear(); }
            if (all.Count == 0) return;
            await Task.Run(() => Parallel.ForEach(all, p => p.Stop(0)));
        }

        // ----------------------------------------------------------- db
        public async Task StartDb()
        {
            await gate.WaitAsync();
            try { await StartDbCore(); }
            finally { gate.Release(); Notify(); }
        }

        public async Task StopDb()
        {
            await gate.WaitAsync();
            try { await StopDbCore(); }
            finally { gate.Release(); Notify(); }
        }

        async Task StartDbCore()
        {
            DbError = null;
            if (DbRunning) return;
            var c = Settings.C;
            string engine = c.DbEngine, ver = c.DbVersion;
            if (string.IsNullOrEmpty(engine) || !Installer.IsInstalled(engine, ver))
                throw new Exception("مفيش قاعدة بيانات متثبتة — ثبّت MariaDB أو MySQL من صفحة الإصدارات.");
            if (!Paths.IsAscii(Paths.Root))
                throw new Exception("مسار البرنامج فيه حروف غير إنجليزية — انقله لمسار زي C:\\Khadem");
            // port taken (another MySQL, e.g. XAMPP's service): another port, or close what holds it — never an error
            string portNote = null;
            int dbPort = await Task.Run(() => { string n; int chosen = PortUtil.Choose(c.DbPort, PortUtil.DbPorts, 3321, 3999, out n); portNote = n; return chosen; });
            if (dbPort != c.DbPort)
            {
                c.DbPort = dbPort;      // kept, so DB_PORT in .env files stays right
                Settings.Save();
                try { ConfigGen.WritePmaConfig(); } catch (Exception ex) { Log.Warn("phpMyAdmin: " + ex.Message); }
            }
            if (portNote != null) Log.Info("ملحوظة: قاعدة البيانات — " + portNote + " في مشاريع Laravel خلي DB_PORT=" + dbPort + " في ملف .env");

            string data = ConfigGen.DbDataDir(engine, ver);
            string ini = ConfigGen.WriteMyIni(engine, ver);
            string exe = Installer.DbServerExe(engine, ver);
            bool upgraded = false;
            bool fresh = false;

            if (!Directory.Exists(Path.Combine(data, "mysql")) && Directory.Exists(data) && Directory.EnumerateFileSystemEntries(data).Any())
                throw new Exception("مجلد قاعدة البيانات ناقص جداول النظام (mysql) — غالباً اتمسح منه ملفات:\n" + data +
                                    "\nلو فيه بيانات مهمة خد منه نسخة، وبعدين انقله أو امسحه علشان يتعمل من جديد.");
            if (!Directory.Exists(Path.Combine(data, "mysql")))
            {
                // offer to bring databases over from an older branch of the same engine
                string older = Directory.Exists(Paths.DbData)
                    ? Directory.GetDirectories(Paths.DbData, engine + "-*")
                        .Select(Path.GetFileName)
                        .Where(n => Directory.Exists(Path.Combine(Paths.DbData, n, "mysql")))
                        .Select(n => n.Substring(engine.Length + 1))
                        .Where(b => Ver.Compare(b, Ver.Branch(ver)) < 0)
                        .OrderByDescending(b => b, Comparer<string>.Create(Ver.Compare)).FirstOrDefault()
                    : null;
                var ask = AskCopyData;
                if (older != null && ask != null && ask(engine + " " + older, engine + " " + Ver.Branch(ver)))
                {
                    Log.Info("نسخ قواعد البيانات من " + engine + "-" + older + " ...");
                    await Task.Run(() => FileUtil.CopyDir(Path.Combine(Paths.DbData, engine + "-" + older), data, null));
                    upgraded = true;
                }
                else
                {
                    await InitDb(engine, ver, data, ini);
                    fresh = true;
                }
            }

            db = new ManagedProcess(Comp.Title(engine), exe, "--defaults-file=\"" + ini + "\"", Path.GetDirectoryName(exe), null);
            db.AutoRestart = false;
            db.Crashed += (m, code) => { Log.Error(m.Name + " وقف فجأة (كود " + code + ") — راجع " + Path.Combine(Paths.Logs, engine + "-" + Ver.Branch(ver) + ".err")); Notify(); };
            db.Start();
            dbEngine = engine; dbVersion = ver;
            bool up = await PortUtil.WaitListening(c.DbPort, upgraded ? 300000 : 90000, () => db.Running);
            if (!up)
            {
                string err = ReadTail(Path.Combine(Paths.Logs, engine + "-" + Ver.Branch(ver) + ".err"), 8);
                db.Stop(0); db = null;
                throw new Exception(Comp.Title(engine) + " ما اشتغلش.\n" + err);
            }

            if (fresh && engine == Comp.MySql && !string.IsNullOrEmpty(c.DbRootPassword))
                await SetRootPasswordCore("", c.DbRootPassword);
            if (upgraded && engine == Comp.MariaDb)
            {
                string up2 = Installer.DbTool(engine, ver, "mariadb-upgrade.exe", "mysql_upgrade.exe");
                if (up2 != null)
                {
                    string cnf = WriteClientCnf(c.DbRootPassword);
                    try
                    {
                        var r = await ProcUtil.Run(up2, "--defaults-extra-file=\"" + cnf + "\" --force", null, 600000, null, null, ServerAccount.Active);
                        Log.Info("ترقية جداول النظام: " + (r.ExitCode == 0 ? "تمت" : "فيها مشكلة — " + r.Output.Trim()));
                    }
                    finally { try { File.Delete(cnf); } catch { } }
                }
            }
            Log.Info(Comp.Title(engine) + " " + ver + " شغالة على المنفذ " + c.DbPort);
        }

        async Task InitDb(string engine, string ver, string data, string ini)
        {
            var c = Settings.C;
            Log.Info("تجهيز مجلد قواعد البيانات لأول مرة (" + Comp.Title(engine) + " " + Ver.Branch(ver) + ") ...");
            Directory.CreateDirectory(Paths.DbData);
            if (Directory.Exists(data) && !Directory.EnumerateFileSystemEntries(data).Any()) Directory.Delete(data);
            ProcUtil.Result r;
            if (engine == Comp.MariaDb)
            {
                string tool = Installer.DbTool(engine, ver, "mariadb-install-db.exe", "mysql_install_db.exe");
                if (tool == null) throw new Exception("أداة التهيئة mysql_install_db مش موجودة في MariaDB " + ver);
                string pw = c.DbRootPassword;
                string args = "--datadir=\"" + data + "\" --port=" + c.DbPort + (string.IsNullOrEmpty(pw) ? "" : " --password=\"" + pw.Replace("\"", "\\\"") + "\"");
                r = await ProcUtil.Run(tool, args, null, 300000, null, null, ServerAccount.Active);
            }
            else
            {
                string exe = Installer.DbServerExe(engine, ver);
                r = await ProcUtil.Run(exe, "--defaults-file=\"" + ini + "\" --initialize-insecure --console", null, 600000, null, null, ServerAccount.Active);
            }
            if (r.ExitCode != 0 || !Directory.Exists(Path.Combine(data, "mysql")))
            {
                try { if (Directory.Exists(data)) FileUtil.DeleteDir(data); } catch { }
                throw new Exception("فشل تجهيز قاعدة البيانات:\n" + Tail(r.Output, 10));
            }
            Log.Info("تم تجهيز قاعدة البيانات — المستخدم: root" + (string.IsNullOrEmpty(c.DbRootPassword) ? " (بدون كلمة مرور، تقدر تحددها من الإعدادات)" : ""));
        }

        async Task StopDbCore()
        {
            if (db == null) return;
            db.MarkStopping();
            if (db.Running)
            {
                string admin = Installer.DbTool(dbEngine, dbVersion, "mariadb-admin.exe", "mysqladmin.exe");
                if (admin != null)
                {
                    string cnf = WriteClientCnf(Settings.C.DbRootPassword);
                    int grace = 30000;
                    try
                    {
                        var r = await ProcUtil.Run(admin, "--defaults-extra-file=\"" + cnf + "\" shutdown", null, 20000);
                        if (r.ExitCode != 0)
                        {
                            grace = 3000;
                            Log.Warn("تعذر الإيقاف الآمن لقاعدة البيانات (كلمة مرور root المحفوظة مش مطابقة؟) — هيتم الإيقاف بالقوة");
                        }
                    }
                    finally { try { File.Delete(cnf); } catch { } }
                    var d0 = db;
                    await Task.Run(() => d0.Stop(grace));
                }
                var d = db;
                if (d != null && d.Running) await Task.Run(() => d.Stop(0));
            }
            else db.Stop(0);
            db = null;
            Log.Info("تم إيقاف قاعدة البيانات");
        }

        public async Task SetRootPassword(string oldPw, string newPw)
        {
            await gate.WaitAsync();
            try { await SetRootPasswordCore(oldPw, newPw); }
            finally { gate.Release(); }
        }

        async Task SetRootPasswordCore(string oldPw, string newPw)
        {
            if (!DbRunning) throw new Exception("شغّل قاعدة البيانات الأول.");
            string client = Installer.DbTool(dbEngine, dbVersion, "mariadb.exe", "mysql.exe");
            if (client == null) throw new Exception("برنامج mysql.exe مش موجود.");
            string q = (newPw ?? "").Replace("\\", "\\\\").Replace("'", "\\'");
            var sql = new StringBuilder();
            foreach (var host in new[] { "localhost", "127.0.0.1", "::1" })
                sql.Append("ALTER USER IF EXISTS 'root'@'" + host + "' IDENTIFIED BY '" + q + "';\n");
            sql.Append("FLUSH PRIVILEGES;\n");
            string cnf = WriteClientCnf(oldPw);
            try
            {
                var r = await ProcUtil.Run(client, "--defaults-extra-file=\"" + cnf + "\"", null, 30000, null, sql.ToString());
                if (r.ExitCode != 0) throw new Exception("فشل تغيير كلمة مرور root:\n" + r.Output.Trim());
            }
            finally { try { File.Delete(cnf); } catch { } }
            Settings.C.DbRootPassword = newPw;
            Settings.Save();
            Log.Info("تم تغيير كلمة مرور root لقاعدة البيانات");
        }

        static string WriteClientCnf(string pw)
        {
            string f = Path.Combine(Paths.Tmp, "client-" + Guid.NewGuid().ToString("N") + ".cnf");
            string esc = (pw ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
            File.WriteAllText(f, "[client]\r\nuser=root\r\npassword=\"" + esc + "\"\r\nhost=127.0.0.1\r\nport=" + Settings.C.DbPort + "\r\n", new UTF8Encoding(false));
            return f;
        }

        // ----------------------------------------------------------- all
        public async Task StartAll()
        {
            Exception first = null;
            try { await StartWeb(); } catch (Exception ex) { WebError = ex.Message; first = first ?? ex; Log.Error(ex.Message); }
            try { await StartDb(); } catch (Exception ex) { DbError = ex.Message; first = first ?? ex; Log.Error(ex.Message); }
            Notify();
            if (first != null) throw first;
        }

        public async Task StopAll()
        {
            try { await StopWeb(); } catch (Exception ex) { Log.Error(ex.Message); }
            try { await StopDb(); } catch (Exception ex) { Log.Error(ex.Message); }
        }

        static string ReadTail(string file, int lines)
        {
            try
            {
                if (!File.Exists(file)) return "";
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    return Tail(sr.ReadToEnd(), lines);
            }
            catch { return ""; }
        }

        static string Tail(string text, int lines)
        {
            var arr = (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToArray();
            return string.Join("\n", arr.Skip(Math.Max(0, arr.Length - lines)));
        }
    }

    // ------------------------------------------------------------ terminal
    public static class Terminal
    {
        public static Dictionary<string, string> Env(string phpVersion)
        {
            var c = Settings.C;
            var parts = new List<string>();
            string php = phpVersion ?? c.DefaultPhp;
            if (php != null && Installer.IsInstalled(Comp.Php, php)) parts.Add(ConfigGen.PhpDir(php));
            if (File.Exists(Path.Combine(Paths.ComposerDir, "composer.bat"))) parts.Add(Paths.ComposerDir);
            if (c.DbEngine != null && Installer.IsInstalled(c.DbEngine, c.DbVersion)) parts.Add(Path.Combine(Paths.VersionDir(c.DbEngine, c.DbVersion), "bin"));
            string path = string.Join(";", parts) + ";" + Environment.GetEnvironmentVariable("PATH");
            var env = new Dictionary<string, string> { { "PATH", path } };
            if (php != null)
            {
                if (!File.Exists(ConfigGen.PhpIni(php))) { try { ConfigGen.WritePhpIni(php); } catch { } }
                env["PHPRC"] = Paths.PhpIniDir(php);
            }
            return env;
        }

        public static void Open(string workDir, string phpVersion, string command)
        {
            var psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                WorkingDirectory = Directory.Exists(workDir) ? workDir : Settings.C.Www,
                Arguments = "/K title Khadem terminal && echo Khadem terminal: php, composer and mysql are ready. && php -v" + (string.IsNullOrEmpty(command) ? "" : " && " + command)
            };
            foreach (var kv in Env(phpVersion)) psi.EnvironmentVariables[kv.Key] = kv.Value;
            Process.Start(psi);
        }
    }
}
