// End-to-end test of Khadem's engine (no UI): real downloads, real servers, real HTTP requests.
// Build: tests\run-tests.ps1   (runs in tests\env, uses ports 8088 / 3307 so it never clashes with anything)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Khadem
{
    static class SelfTest
    {
        static int failures;
        // the hidden-account part needs Windows administrator approval (UAC) three times: opt-in
        static readonly bool hidden = Environment.GetEnvironmentVariable("KHADEM_TEST_HIDDEN") == "1";

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + what);
            if (!ok) failures++;
        }

        static async Task<string> Get(string host, string path)
        {
            using (var h = new HttpClient())
            {
                h.Timeout = TimeSpan.FromSeconds(30);
                var req = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + Settings.C.HttpPort + path);
                req.Headers.Host = host;
                var resp = await h.SendAsync(req);
                return (int)resp.StatusCode + " " + await resp.Content.ReadAsStringAsync();
            }
        }

        static bool Blocked(Action a)
        {
            try { a(); return false; }
            catch (UnauthorizedAccessException) { return true; }
            catch (IOException) { return true; }
        }

        static int Main(string[] args)
        {
            // this exe also stands in for Khadem.exe: the same helper modes
            if (args.Length > 0 && args[0] == "--elevated") return Elevated.Handle(args);
            if (args.Length > 0 && args[0] == "--as-server") return ServerHelper.Handle(args);
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Jobs.SetErrorMode(0x0001 | 0x0002 | 0x8000);
            Paths.Init();
            Net.InitTls();
            Log.Message += l => Console.WriteLine("        log> " + l.Replace("\n", "\n             "));
            try { Run(args).GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.WriteLine("CRASH: " + ex); failures++; }
            try { ServiceManager.I.StopAll().GetAwaiter().GetResult(); } catch { }
            try { if (AppLock.Locked) AppLock.UnlockAll(); } catch { }
            Console.WriteLine(failures == 0 ? "\nALL TESTS PASSED" : "\n" + failures + " TEST(S) FAILED");
            return failures == 0 ? 0 : 1;
        }

        static async Task Run(string[] args)
        {
            var ct = CancellationToken.None;
            var prog = new OpProgress { Status = s => { }, Percent = p => { } };

            Console.WriteLine("== paths");
            Check(Paths.Normalize(@"C:\") == @"C:\" && Path.Combine(Paths.Normalize(@"C:\"), "bin") == @"C:\bin", "drive root keeps its slash (no more C:bin)");
            Check(Paths.Normalize(@"C:\Khadem\") == @"C:\Khadem", "trailing slash trimmed");

            Settings.Load();
            Installer.Reconcile();
            var c = Settings.C;
            if (AppLock.Locked) AppLock.UnlockAll();
            c.HttpPort = 8088; c.DbPort = 3307; c.PhpWorkers = 2; c.ProjectPhp.Clear(); c.AutoStartServices = true; c.HideProjects = false;
            Settings.Save();

            Console.WriteLine("== password hashing");
            PasswordUtil.Set(c, "secret-123");
            Check(PasswordUtil.Verify(c, "secret-123"), "correct password verifies");
            Check(!PasswordUtil.Verify(c, "secret-124"), "wrong password rejected");
            string keep = c.DbRootPassword; c.DbRootPassword = "x"; Check(c.DbRootPassword == "x" && c.DbRootPasswordEnc != "x", "DPAPI round-trip"); c.DbRootPassword = keep;
            Settings.Save();
            Check(!File.ReadAllText(Paths.ConfigFile).Contains("secret-123"), "settings.json has no plain password");

            Console.WriteLine("== start with Windows");
            AutoStart.ValueName = "KhademSelfTest";
            AutoStart.Apply(true);
            string cmd = AutoStart.Current();
            Check(AutoStart.IsEnabled() && cmd != null && cmd.EndsWith("--tray"), "startup entry written: " + cmd);
            AutoStart.Apply(false);
            Check(!AutoStart.IsEnabled(), "startup entry removed");

            Console.WriteLine("== catalogs");
            foreach (var comp in Comp.All)
            {
                var list = await Catalog.Fetch(comp, ct);
                var latest = Catalog.Latest(comp);
                Console.WriteLine("  " + Comp.Title(comp).PadRight(11) + list.Count + " versions, branches: " +
                    string.Join(" ", list.Select(p => p.Branch).Distinct().Take(8)) + " | latest stable: " + (latest == null ? "-" : latest.Version + " " + latest.Label));
                Check(list.Count > 0, comp + " catalog not empty");
            }
            Check(Catalog.Cached(Comp.Php).Any(p => p.Version.StartsWith("5.6.")), "old PHP 5.6 available");
            var mdbLatest = Catalog.Latest(Comp.MariaDb);
            var mdbNewestAny = Catalog.Cached(Comp.MariaDb).First();
            Console.WriteLine("  MariaDB newest listed: " + mdbNewestAny.Version + " (" + mdbNewestAny.Label + ")  -> latest stable: " + mdbLatest.Version);
            Check(!mdbLatest.IsPreRelease && (!mdbNewestAny.IsPreRelease || mdbNewestAny.Version != mdbLatest.Version), "latest MariaDB is a stable release, not RC");

            Console.WriteLine("== latest-of-everything plan");
            var plan = Installer.LatestPlan();
            foreach (var it in plan) Console.WriteLine("  " + (Comp.Title(it.Component) + (it.ForPma ? " (pma)" : "")).PadRight(16) + it.Package.Version.PadRight(10) + " have=" + (it.Have ?? "-") + "  " + it.Note);
            Check(plan.Any(i => i.Component == Comp.Php && !i.ForPma) && plan.Any(i => i.Component == Comp.Nginx) && plan.Any(i => i.Component == Comp.MariaDb)
                  && plan.Any(i => i.Component == Comp.MySql) && plan.Any(i => i.Component == Comp.Pma) && plan.Any(i => i.Component == Comp.Composer), "plan covers every component");
            Check(plan.All(i => !i.Package.IsPreRelease), "plan has no RC / beta versions");
            var pmaRow = plan.First(i => i.Component == Comp.Pma);
            var phpRow = plan.First(i => i.Component == Comp.Php && !i.ForPma);
            var compatRow = plan.FirstOrDefault(i => i.ForPma);
            Check(Ver.Satisfies(phpRow.Package.Version, pmaRow.Package.Requires) || (compatRow != null && Ver.Satisfies(compatRow.Package.Version, pmaRow.Package.Requires)),
                  "phpMyAdmin gets a PHP it supports (" + pmaRow.Package.Requires + ")");

            // an older PHP already installed (to see "remove old versions" and the patch-update flow)
            var php85 = Catalog.Cached(Comp.Php).Where(p => p.Current && p.Branch != phpRow.Package.Branch && (compatRow == null || p.Branch != compatRow.Package.Branch) && VcRuntime.Problem(p) == null)
                                .OrderByDescending(p => p.Version, Comparer<string>.Create(Ver.Compare)).FirstOrDefault();
            PackageInfo phpOld = php85 == null ? null : Catalog.Cached(Comp.Php).Where(p => p.Branch == php85.Branch && Ver.Compare(p.Version, php85.Version) < 0)
                                .OrderByDescending(p => p.Version, Comparer<string>.Create(Ver.Compare)).FirstOrDefault();
            if (phpOld != null && !Installer.IsInstalled(Comp.Php, phpOld.Version)) { await Installer.Install(phpOld, prog, ct); }

            Console.WriteLine("== install latest of everything (one click)");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var problems = await Installer.InstallLatest(plan, true, prog, ct);
            Console.WriteLine("  took " + sw.Elapsed.TotalSeconds.ToString("0") + "s; problems: " + (problems.Count == 0 ? "none" : string.Join(" | ", problems)));
            Check(problems.Count == 0, "no problems");
            Check(c.DefaultPhp == phpRow.Package.Version, "default PHP is the newest: " + c.DefaultPhp);
            Check(c.ActiveNginx == plan.First(i => i.Component == Comp.Nginx).Package.Version, "Nginx in use is the newest: " + c.ActiveNginx);
            Check(c.DbEngine == Comp.MariaDb && c.DbVersion == plan.First(i => i.Component == Comp.MariaDb).Package.Version, "database in use: MariaDB " + c.DbVersion);
            var mysqlRow = plan.First(i => i.Component == Comp.MySql);
            Check(Installer.IsInstalled(Comp.MySql, mysqlRow.Package.Version), "MySQL " + mysqlRow.Package.Version + " installed too");
            if (compatRow != null) Check(Installer.IsInstalled(Comp.Php, compatRow.Package.Version), "PHP " + compatRow.Package.Version + " for phpMyAdmin installed");
            if (phpOld != null) Check(!Installer.IsInstalled(Comp.Php, phpOld.Version), "old PHP " + phpOld.Version + " removed");
            Check(File.ReadAllText(ConfigGen.PhpIni(c.DefaultPhp)).Contains("extension=php_pdo_mysql.dll"), "php.ini (in runtime) enables pdo_mysql");
            Check(!File.Exists(Path.Combine(ConfigGen.PhpDir(c.DefaultPhp), "php.ini")), "nothing generated inside bin\\");
            Check(File.Exists(Path.Combine(Paths.Pma, "config.inc.php")), "phpMyAdmin configured");
            Check(ServiceManager.I.WebRunning && ServiceManager.I.DbRunning, "services started after install");
            Check(Installer.LatestPlan().All(i => i.AlreadyInstalled), "running the plan again finds nothing to install");

            await PortTests();

            Console.WriteLine("== projects");
            string demo = Path.Combine(c.Www, "demo");
            Directory.CreateDirectory(demo);
            File.WriteAllText(Path.Combine(demo, "index.php"),
                "<?php echo 'PHP=' . PHP_VERSION . ';';\n" +
                "try { $pdo = new PDO('mysql:host=127.0.0.1;port=" + c.DbPort + "', 'root', getenv('NOPE') ?: (file_exists(__DIR__.'/pw.txt') ? trim(file_get_contents(__DIR__.'/pw.txt')) : ''));\n" +
                "  echo 'DB=' . $pdo->query('select version()')->fetchColumn() . ';'; } catch (Exception $e) { echo 'DBERR=' . $e->getMessage(); }\n" +
                "echo 'EXT=' . implode(',', array_intersect(['curl','mbstring','openssl','pdo_mysql','intl','gd','zip','fileinfo'], get_loaded_extensions()));\n");
            string lara = Path.Combine(c.Www, "lara-sim");
            Directory.CreateDirectory(Path.Combine(lara, "public"));
            Directory.CreateDirectory(Path.Combine(lara, "storage", "logs"));
            File.WriteAllText(Path.Combine(lara, "artisan"), "<?php // fake");
            File.WriteAllText(Path.Combine(lara, "public", "index.php"), "<?php echo 'LARAVEL-FRONT uri=' . $_SERVER['REQUEST_URI'];\nfile_put_contents(__DIR__.'/../storage/logs/hit.log', date('c').\"\\n\", FILE_APPEND);");
            var projects = Projects.Scan();
            Check(projects.Any(p => p.Name == "lara-sim" && p.Type == "Laravel" && p.DocRoot.EndsWith("public")), "Laravel project detected, root=public");
            await ServiceManager.I.RestartWeb();
            Check(ServiceManager.I.PhpWorkersRunning >= 2, "php-cgi pool running (" + ServiceManager.I.PhpWorkersRunning + ")");

            string r = await Get("demo.localhost", "/");
            Console.WriteLine("  demo => " + r);
            Check(r.StartsWith("200") && r.Contains("PHP=" + c.DefaultPhp) && r.Contains("DB="), "demo site runs PHP and reaches the database");
            Check(r.Contains("pdo_mysql") && r.Contains("curl") && r.Contains("openssl"), "key extensions loaded");
            r = await Get("lara-sim.localhost", "/users/5?x=1");
            Check(r.StartsWith("200") && r.Contains("LARAVEL-FRONT uri=/users/5?x=1"), "Laravel-style routing through public/index.php");
            r = await Get("localhost", "/");
            Check(r.StartsWith("200") && r.Contains("lara-sim"), "start page lists projects");
            r = await Get("localhost", "/phpmyadmin/");
            Check(r.StartsWith("200") && r.Contains("phpMyAdmin"), "phpMyAdmin login page");
            r = await Get("localhost", "/phpmyadmin");
            Check(r.StartsWith("200") || r.StartsWith("301"), "/phpmyadmin without slash works");
            r = await Get("localhost", "/phpmyadmin/config.inc.php");
            Check(!r.Contains("blowfish"), "phpMyAdmin config source not exposed");
            r = await Get("localhost", "/phpmyadmin/libraries/");
            Check(r.StartsWith("403"), "phpMyAdmin internals denied");

            Console.WriteLine("== database root password");
            await ServiceManager.I.SetRootPassword(c.DbRootPassword, "Db-Pass'1");
            File.WriteAllText(Path.Combine(demo, "pw.txt"), "Db-Pass'1");
            r = await Get("demo.localhost", "/");
            Check(r.Contains("DB="), "PHP connects with the new root password");
            File.WriteAllText(Path.Combine(demo, "pw.txt"), "wrong");
            r = await Get("demo.localhost", "/");
            Check(r.Contains("DBERR="), "wrong DB password refused");
            File.WriteAllText(Path.Combine(demo, "pw.txt"), "Db-Pass'1");

            Console.WriteLine("== lock the whole program + projects");
            // stand-in for the installed exe so its lock can be tested too
            File.Copy(System.Reflection.Assembly.GetEntryAssembly().Location, Paths.Exe, true);
            AppLock.LockAll();
            Check(AppLock.Locked && AppLock.FullyLocked && c.FilesLocked, "everything reports locked");
            Check(Blocked(() => File.WriteAllText(Path.Combine(demo, "hack.php"), "x")), "projects: new file blocked");
            Check(Blocked(() => File.WriteAllText(Path.Combine(demo, "index.php"), "x")), "projects: editing blocked");
            Check(Blocked(() => File.Delete(Path.Combine(demo, "index.php"))) && File.Exists(Path.Combine(demo, "index.php")), "projects: deleting blocked");
            Check(Blocked(() => Directory.Delete(lara, true)) && File.Exists(Path.Combine(lara, "artisan")), "projects: deleting a project blocked");
            // (the delete attempt above may empty storage/ — it is writable by design — so the app recreates its folders)
            bool storageOk = true;
            try { Directory.CreateDirectory(Path.Combine(lara, "storage", "logs")); File.WriteAllText(Path.Combine(lara, "storage", "logs", "t.txt"), "x"); File.Delete(Path.Combine(lara, "storage", "logs", "t.txt")); } catch { storageOk = false; }
            Check(storageOk, "projects: storage/ stays writable");
            string phpDir = ConfigGen.PhpDir(c.DefaultPhp);
            Check(Blocked(() => File.WriteAllText(Path.Combine(phpDir, "evil.dll"), "x")), "program: adding files to PHP blocked");
            Check(Blocked(() => File.Delete(Path.Combine(phpDir, "php-cgi.exe"))) && File.Exists(Path.Combine(phpDir, "php-cgi.exe")), "program: deleting php-cgi.exe blocked");
            Check(Blocked(() => File.AppendAllText(Path.Combine(Paths.Pma, "index.php"), "//x")), "program: editing phpMyAdmin blocked");
            Check(Blocked(() => File.Delete(Paths.ConfigFile)) && File.Exists(Paths.ConfigFile), "settings: deleting blocked");
            Check(Blocked(() => File.WriteAllText(Paths.Exe, "x")) && Blocked(() => File.Delete(Paths.Exe)), "Khadem.exe: can't be changed or deleted");
            Check(Blocked(() => File.WriteAllText(Path.Combine(Paths.Root, "new.txt"), "x")), "program folder: can't add files");
            // (data contents must stay writable for the database server, so only the folder itself is protected)
            Check(Blocked(() => Directory.Move(Paths.DbData, Paths.DbData + "-x")) && Directory.Exists(Paths.DbData), "data folder can't be renamed or moved away");
            Check(Blocked(() => Directory.Move(Paths.Runtime, Paths.Runtime + "-x")) && Directory.Exists(Paths.Runtime), "runtime folder can't be renamed");
            c.PhpWorkers = 2; Settings.Save();
            Check(FolderLock.IsLocked(Paths.ConfigDir), "app still saves settings, config re-locked");
            await ServiceManager.I.RestartWeb();
            r = await Get("lara-sim.localhost", "/");
            Check(r.StartsWith("200") && File.ReadAllText(Path.Combine(lara, "storage", "logs", "hit.log")).Length > 0, "locked: sites restart, serve and write to storage/");
            r = await Get("demo.localhost", "/");
            Check(r.Contains("DB="), "locked: database works (data folder contents writable)");
            r = await Get("localhost", "/phpmyadmin/");
            Check(r.StartsWith("200"), "locked: phpMyAdmin works");
            var composer = Catalog.Latest(Comp.Composer);
            await Installer.Install(composer, prog, ct);
            Check(Installer.IsInstalled(Comp.Composer, composer.Version) && AppLock.FullyLocked, "locked: installing a version works and everything is locked again after");
            AppLock.UnlockAll();
            Check(!AppLock.Locked && !c.FilesLocked, "unlocked");
            bool canWrite = true;
            try { File.WriteAllText(Path.Combine(demo, "ok.txt"), "x"); File.Delete(Path.Combine(demo, "ok.txt")); File.WriteAllText(Path.Combine(phpDir, "ok.txt"), "x"); File.Delete(Path.Combine(phpDir, "ok.txt")); }
            catch { canWrite = false; }
            Check(canWrite, "writing works again after unlock");

            Console.WriteLine("== patch updates");
            if (php85 != null && phpOld != null)
            {
                await Installer.Install(phpOld, prog, ct);
                var ups = Installer.FindUpdates();
                foreach (var u in ups) Console.WriteLine("  " + u.Component + " " + u.From + " -> " + u.To + (u.NewBranch ? " (new branch)" : ""));
                var phpUp = ups.FirstOrDefault(u => u.Component == Comp.Php && !u.NewBranch && u.From == phpOld.Version);
                Check(phpUp != null && phpUp.To == php85.Version, "PHP patch update detected (" + phpOld.Version + " -> " + php85.Version + ")");
                if (phpUp != null)
                {
                    c.ProjectPhp["demo"] = phpOld.Version; Settings.Save();
                    c.RemoveOldAfterUpdate = true;
                    await Installer.ApplyUpdate(phpUp, prog, ct);
                    Check(c.ProjectPhp["demo"] == php85.Version && !Installer.IsInstalled(Comp.Php, phpOld.Version), "project moved to " + php85.Version + " and old removed");
                    await ServiceManager.I.RestartWeb();
                    r = await Get("demo.localhost", "/");
                    Check(r.Contains("PHP=" + php85.Version) && r.Contains("DB="), "demo runs on its own PHP " + php85.Version);
                    r = await Get("lara-sim.localhost", "/");
                    Check(r.StartsWith("200"), "other project still on default PHP " + c.DefaultPhp);
                    Check(ServiceManager.I.PhpVersionsRunning.Count >= 2, "two PHP versions running side by side");
                }
            }

            Console.WriteLine("== watchdog");
            var victim = Ours("php-cgi").FirstOrDefault();   // never another Khadem's (or XAMPP's) worker
            if (victim != null)
            {
                int before = ServiceManager.I.PhpWorkersRunning;
                victim.Kill();
                await Task.Delay(1500);
                Check(ServiceManager.I.PhpWorkersRunning == before, "crashed php-cgi worker restarted");
            }

            Console.WriteLine("== MySQL as the database");
            await ServiceManager.I.StopDb();
            string mdbVer = c.DbVersion;
            c.DbEngine = Comp.MySql; c.DbVersion = mysqlRow.Package.Version; Settings.Save();
            try
            {
                await ServiceManager.I.StartDb();
                Check(ServiceManager.I.DbRunning && ServiceManager.I.RunningDb.Contains("MySQL"), "MySQL " + c.DbVersion + " starts");
                r = await Get("demo.localhost", "/");
                Check(r.Contains("DB=" + mysqlRow.Package.Version.Split('.')[0]), "PHP talks to MySQL: " + r.Substring(0, Math.Min(r.Length, 80)));
            }
            catch (Exception ex) { Check(false, "MySQL start: " + ex.Message); }
            await ServiceManager.I.StopDb();
            c.DbEngine = Comp.MariaDb; c.DbVersion = mdbVer; Settings.Save();

            Console.WriteLine("== stop");
            await ServiceManager.I.StopAll();
            Check(!ServiceManager.I.WebRunning && !ServiceManager.I.DbRunning, "everything stopped");
            await Task.Delay(800);
            Check(Ours("php-cgi").Count == 0 && Ours("nginx").Count == 0, "no php-cgi / nginx left");

            Console.WriteLine("== db restart keeps data + password");
            await ServiceManager.I.StartDb();
            Check(ServiceManager.I.DbRunning, "database restarts with existing data");
            await ServiceManager.I.StopDb();

            if (hidden) await HiddenTests(demo, lara);
            else Console.WriteLine("== hidden mode: skipped (set KHADEM_TEST_HIDDEN=1 — needs administrator approval)");

            SetupTests();
        }

        // a port in use never stops a server: another port, or the program holding it is closed
        static async Task PortTests()
        {
            var c = Settings.C;
            var svc = ServiceManager.I;
            Console.WriteLine("== busy ports");
            string note;
            var hold1 = new TcpListener(IPAddress.Loopback, 18551); hold1.Start();
            int got = PortUtil.Choose(18551, new[] { 18552 }, 18560, 18570, out note);
            Console.WriteLine("  note: " + note);
            Check(got == 18552 && note != null && note.Contains("18551"), "busy port -> next free one (" + got + ")");

            var hold2 = new TcpListener(IPAddress.Loopback, 18552); hold2.Start();
            hold1.Stop();
            var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(ConfigGen.PhpDir(c.DefaultPhp), "php.exe"), "-S 127.0.0.1:18551")
                                                         { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
            await PortUtil.WaitListening(18551, 10000, () => !other.HasExited);
            string owner = PortUtil.Owner(18551);
            Console.WriteLine("  holder: " + owner);
            Check(owner != null && owner.Contains("php") && owner.Contains("PID " + other.Id), "finds which program holds a port");
            got = PortUtil.Choose(18551, new[] { 18552 }, 18560, 18570, out note);
            Console.WriteLine("  note: " + note);
            Check(got == 18551 && other.WaitForExit(5000), "all ports busy -> the program holding the port is closed");

            var hold3 = new TcpListener(IPAddress.Loopback, 18551); hold3.Start();
            got = PortUtil.Choose(18551, new[] { 18552 }, 18560, 18570, out note);
            Check(got >= 18560 && got <= 18570, "can't be closed -> any free port (" + got + ")");
            hold2.Stop(); hold3.Stop();

            // the real servers: their ports are taken by another program
            await svc.StopAll();
            int oldWeb = c.HttpPort, oldDb = c.DbPort;
            var webHold = new TcpListener(IPAddress.Loopback, oldWeb); webHold.Start();
            var dbHold = new TcpListener(IPAddress.Loopback, oldDb); dbHold.Start();
            await svc.StartAll();
            Check(svc.WebRunning && svc.DbRunning && c.HttpPort != oldWeb && c.DbPort != oldDb, "web and database start on other ports without errors: " + c.HttpPort + " / " + c.DbPort);
            string r = await Get("localhost", "/phpmyadmin/");
            Check(r.StartsWith("200") && File.ReadAllText(Path.Combine(Paths.Pma, "config.inc.php")).Contains("['port'] = '" + c.DbPort + "'"), "phpMyAdmin follows the new database port");
            var saved = InstallInfo.ReadConfig(Paths.Root);
            Check(saved != null && saved.HttpPort == c.HttpPort && saved.DbPort == c.DbPort, "the new ports are saved (links and DB_PORT stay the same)");
            await svc.StopAll();
            webHold.Stop(); dbHold.Stop();
            c.HttpPort = oldWeb; c.DbPort = oldDb; Settings.Save();
            ConfigGen.WritePmaConfig();
            await svc.StartAll();
            Check(svc.WebRunning && svc.DbRunning && c.HttpPort == oldWeb, "back on " + oldWeb + " / " + oldDb);
        }

        /// this test's own server processes (running from its bin folder), not other programs with the same name
        static List<System.Diagnostics.Process> Ours(string name)
        {
            string bin = Paths.Bin.ToLowerInvariant() + "\\";
            return System.Diagnostics.Process.GetProcessesByName(name).Where(p =>
            {
                string path = PortUtil.ExePath(p.Id);
                return path != null && path.ToLowerInvariant().StartsWith(bin);
            }).ToList();
        }

        static bool Denied(Action a)
        {
            try { a(); return false; }
            catch (UnauthorizedAccessException) { return true; }
            catch (IOException) { return true; }
        }

        // servers under the hidden Windows account; the projects can't be opened or copied while locked
        static async Task HiddenTests(string demo, string lara)
        {
            var c = Settings.C;
            var svc = ServiceManager.I;
            var me = WindowsIdentity.GetCurrent().User;
            Console.WriteLine("== hidden mode (account " + ServerAccount.Name + ") — approve the Windows prompt");
            File.WriteAllText(Path.Combine(demo, "who.php"),
                "<?php echo 'WHO=' . trim((string)shell_exec('whoami')) . ';';\n" +
                "echo 'W=' . (@file_put_contents(__DIR__ . '/../lara-sim/storage/logs/h2.log', 'x') !== false ? 'ok' : 'no') . ';';\n" +
                "echo 'E=' . (@file_put_contents(__DIR__ . '/evil.php', 'x') === false ? 'blocked' : 'WROTE') . ';';\n");
            Check(ServerAccount.PlaceProblem() == null, "test folder is outside the user profile: " + Paths.Root);
            await ServerAccount.Enable(s => Console.WriteLine("        status> " + s));
            Check(ServerAccount.Ready && c.HideProjects && ServerAccount.Active, "hidden account created, hidden mode on");
            Check(svc.WebRunning && svc.DbRunning, "servers started under the hidden account");
            string r = await Get("demo.localhost", "/who.php");
            Console.WriteLine("  who => " + r);
            Check(r.StartsWith("200") && r.ToLowerInvariant().Contains("\\" + ServerAccount.Name.ToLowerInvariant() + ";"), "PHP runs as " + ServerAccount.Name);
            r = await Get("demo.localhost", "/");
            Check(r.Contains("DB="), "database works under the hidden account");
            Check(!Denied(() => File.ReadAllText(Path.Combine(demo, "index.php"))), "unlocked: you can open project files");
            Check(!Denied(() => File.WriteAllText(Path.Combine(demo, "tmp.txt"), "x")) && !Denied(() => File.Delete(Path.Combine(demo, "tmp.txt"))), "unlocked: you can edit project files");

            Console.WriteLine("== hidden mode: lock");
            AppLock.LockAll();
            Check(Projects.Hidden && AppLock.FullyLocked && c.FilesLocked, "locked and hidden");
            Check(Denied(() => File.ReadAllText(Path.Combine(demo, "index.php"))), "locked: can't open a project file");
            string copy = Path.Combine(Path.GetTempPath(), "khadem-copy-test.php");
            Check(Denied(() => File.Copy(Path.Combine(demo, "index.php"), copy, true)) && !File.Exists(copy), "locked: can't copy a project file");
            Check(Denied(() => Directory.GetFiles(demo)), "locked: can't list inside a project");
            Check(Denied(() => Directory.GetFiles(Path.Combine(lara, "storage", "logs"))), "locked: can't list storage/ either");
            Check(Directory.GetDirectories(c.Www).Any(x => x.EndsWith("\\demo")), "locked: project names still visible");
            Check(Denied(() => File.WriteAllText(Path.Combine(demo, "x.php"), "x")), "locked: can't add files");
            Check(Denied(() =>
            {
                var di = new DirectoryInfo(c.Www);
                var sec = di.GetAccessControl(AccessControlSections.Access);
                sec.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                di.SetAccessControl(sec);
            }), "locked: you can't give yourself access back (Security tab)");
            Check(Denied(() =>
            {
                var fi = new FileInfo(Path.Combine(demo, "index.php"));
                var sec = fi.GetAccessControl(AccessControlSections.Access);
                sec.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
                fi.SetAccessControl(sec);
            }), "locked: same for a single file");
            Check(Projects.Scan().Any(p => p.Name == "lara-sim" && p.Type == "Laravel"), "locked: Laravel project still detected");
            await svc.RestartWeb();
            r = await Get("demo.localhost", "/who.php");
            Console.WriteLine("  who => " + r);
            Check(r.StartsWith("200") && r.Contains("W=ok") && r.Contains("E=blocked"), "locked: site writes storage/ but can't change code");
            r = await Get("lara-sim.localhost", "/users/1");
            Check(r.StartsWith("200") && r.Contains("LARAVEL-FRONT"), "locked: Laravel routing works");
            r = await Get("demo.localhost", "/");
            Check(r.Contains("DB="), "locked: database works");
            r = await Get("localhost", "/phpmyadmin/");
            Check(r.StartsWith("200") && r.Contains("phpMyAdmin"), "locked: phpMyAdmin works");

            Console.WriteLine("== hidden mode: unlock");
            AppLock.UnlockAll();
            Check(!Projects.Hidden && !AppLock.Locked, "unlocked (through the hidden account)");
            Check(!Denied(() => File.ReadAllText(Path.Combine(demo, "index.php"))), "files open again");
            string h2 = Path.Combine(lara, "storage", "logs", "h2.log");
            Check(File.Exists(h2) && !Denied(() => File.ReadAllText(h2)) && !Denied(() => File.Delete(h2)), "files the server wrote are yours too");
            AppLock.LockAll();
            AppLock.UnlockAll();
            Check(!Projects.Hidden && !Denied(() => File.ReadAllText(Path.Combine(demo, "index.php"))), "lock + unlock again");

            Console.WriteLine("== hidden mode: stopping");
            await svc.StopAll();
            await Task.Delay(800);
            string killErr;
            Check(ServerAccount.RunHelper("kill", new[] { Paths.Bin }, 30000, out killErr) == 0, "everything the hidden account ran is stopped");
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(ConfigGen.PhpDir(c.DefaultPhp), "php-cgi.exe"), "-b 127.0.0.1:9599") { UseShellExecute = false, CreateNoWindow = true };
            ServerAccount.Apply(psi);
            var stray = System.Diagnostics.Process.Start(psi);
            await Task.Delay(1000);
            int killed = ProcUtil.KillOrphans();
            Check(killed >= 1 && stray.WaitForExit(5000), "leftover hidden-account process cleaned up (" + killed + ")");

            Console.WriteLine("== hidden mode: off");
            await ServerAccount.Disable(s => Console.WriteLine("        status> " + s));
            Check(!c.HideProjects && !ServerAccount.Active, "hidden mode off");
            r = await Get("demo.localhost", "/who.php");
            Check(r.StartsWith("200") && r.ToLowerInvariant().Contains("\\" + Environment.UserName.ToLowerInvariant() + ";"), "servers run as you again");
            await svc.StopAll();
            File.Delete(Path.Combine(demo, "who.php"));
            File.Delete(Path.Combine(demo, "evil.php"));
        }

        // installer: folder checks, install into a new folder, registry, lock, uninstall
        static void SetupTests()
        {
            Console.WriteLine("== setup: folder checks");
            string d;
            Check(InstallInfo.CheckDir(@"C:\", out d) != null, "drive root refused");
            Check(InstallInfo.CheckDir(@"C:\Program Files\Khadem", out d) != null, "Program Files refused");
            Check(InstallInfo.CheckDir(@"C:\سيرفر", out d) != null, "Arabic path refused");
            Check(InstallInfo.CheckDir(@"C:\My Server", out d) != null, "path with spaces refused");
            Check(InstallInfo.CheckDir(@"C:\Users\x\CrossDevice\phone\Khadem", out d) != null, "phone-sync folder refused");
            Check(InstallInfo.CheckDir(Environment.GetFolderPath(Environment.SpecialFolder.Windows), out d) != null, "Windows folder refused");
            Check(InstallInfo.CheckDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "KhademX"), out d) != null, "folder inside the user profile refused");
            string target = Paths.Root + "-st";
            if (Directory.Exists(target)) { try { FolderLock.Unlock(target, null); } catch { } Directory.Delete(target, true); }
            string problem = InstallInfo.CheckDir(target, out d);
            Check(problem == null && d == target, "new short English folder accepted: " + target + (problem != null ? " — " + problem : ""));
            Check(InstallInfo.CheckDir(Paths.Root, out d) == null, "existing Khadem folder accepted (reuse)");

            Console.WriteLine("== setup: install into " + target);
            string fakeExe = Path.Combine(Path.GetTempPath(), "KhademSetup-test.exe");
            File.Copy(System.Reflection.Assembly.GetEntryAssembly().Location, fakeExe, true);
            string warn = InstallInfo.Install(new SetupOptions { Dir = target, Password = "pw-123456", DesktopShortcut = false, StartMenu = false, StartWithWindows = false, LockFiles = true, HideProjects = hidden, AskPasswordOnOpen = false },
                                              fakeExe, s => Console.WriteLine("        status> " + s));
            Check(warn == null, "install finished without warnings" + (warn != null ? ": " + warn : ""));
            Check(!Settings.C.AskPasswordOnOpen, "open-without-password option saved");
            if (hidden) Check(ServerAccount.Ready && Settings.C.HideProjects && Projects.Hidden, "setup turned on the hidden lock");
            Check(Paths.SamePath(Paths.Root, target) && File.Exists(Path.Combine(target, "Khadem.exe")), "exe copied as Khadem.exe");
            Check(Paths.SamePath(InstallInfo.RegisteredDir(), target) && InstallInfo.InstalledDir() != null, "registered as the one installation");
            Check(PasswordUtil.Verify(Settings.C, "pw-123456"), "password created");
            Check(AppLock.FullyLocked, "installed files locked");
            Check(Blocked(() => File.Delete(Path.Combine(target, "Khadem.exe"))), "installed exe can't be deleted");
            Check(Directory.Exists(Path.Combine(target, "www")) && Directory.Exists(Path.Combine(target, "runtime", "php")), "folders created");

            Console.WriteLine("== setup: replace exe (update)");
            File.Copy(fakeExe, fakeExe + "2.exe", true);
            InstallInfo.ReplaceExe(target, fakeExe + "2.exe");
            Check(FolderLock.IsFileLocked(Path.Combine(target, "Khadem.exe")), "exe replaced and locked again");

            Console.WriteLine("== setup: uninstall");
            File.WriteAllText(Path.Combine(Paths.Logs, "x.log"), "x");
            warn = InstallInfo.Uninstall(false, s => { });
            if (hidden) Check(warn == null && !ServerAccount.Exists, "hidden account removed from Windows" + (warn != null ? ": " + warn : ""));
            Check(!Directory.Exists(Path.Combine(target, "bin")) && !Directory.Exists(Path.Combine(target, "config")) && !Directory.Exists(Path.Combine(target, "www")), "program folders removed");
            Check(InstallInfo.RegisteredDir() == null, "registry entry removed");
            Check(!Blocked(() => File.Delete(Path.Combine(target, "Khadem.exe"))), "exe unlocked for removal");
            try { Directory.Delete(target, true); } catch { }
            try { File.Delete(fakeExe); File.Delete(fakeExe + "2.exe"); } catch { }
        }
    }
}
