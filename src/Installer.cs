// Khadem - download, verify, install, remove and update components
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Khadem
{
    public class OpProgress
    {
        public Action<string> Status = delegate { };
        public Action<double> Percent = delegate { };   // 0..100, or -1 for indeterminate
    }

    public static class Installer
    {
        // ------------------------------------------------------- inventory
        public static List<string> Installed(string comp)
        {
            var c = Settings.C;
            if (comp == Comp.Pma)
                return (File.Exists(Path.Combine(Paths.Pma, "index.php")) && !string.IsNullOrEmpty(c.PmaVersion)) ? new List<string> { c.PmaVersion } : new List<string>();
            if (comp == Comp.Composer)
                return (File.Exists(Path.Combine(Paths.ComposerDir, "composer.phar")) && !string.IsNullOrEmpty(c.ComposerVersion)) ? new List<string> { c.ComposerVersion } : new List<string>();
            string dir = Paths.ComponentDir(comp);
            if (!Directory.Exists(dir)) return new List<string>();
            return Directory.GetDirectories(dir)
                .Select(Path.GetFileName)
                .Where(n => Regex.IsMatch(n, @"^\d+\.\d+\.\d+$") && IsComplete(comp, n))
                .OrderByDescending(n => n, Comparer<string>.Create(Ver.Compare)).ToList();
        }

        public static bool IsInstalled(string comp, string ver) { return Installed(comp).Contains(ver); }

        /// Repairs settings that point at missing versions (or are empty after a reset) using what is on disk.
        public static void Reconcile()
        {
            var c = Settings.C;
            bool changed = false;
            var php = Installed(Comp.Php);
            if (php.Count > 0 && (c.DefaultPhp == null || !php.Contains(c.DefaultPhp))) { c.DefaultPhp = php[0]; changed = true; }
            var ng = Installed(Comp.Nginx);
            if (ng.Count > 0 && (c.ActiveNginx == null || !ng.Contains(c.ActiveNginx))) { c.ActiveNginx = ng[0]; changed = true; }
            if (c.DbEngine == null || !IsInstalled(c.DbEngine, c.DbVersion))
            {
                var m = Installed(Comp.MariaDb); var y = Installed(Comp.MySql);
                if (m.Count > 0) { c.DbEngine = Comp.MariaDb; c.DbVersion = m[0]; changed = true; }
                else if (y.Count > 0) { c.DbEngine = Comp.MySql; c.DbVersion = y[0]; changed = true; }
            }
            if (string.IsNullOrEmpty(c.PmaVersion) && Directory.Exists(Paths.Pma))
            {
                var rel = Directory.GetFiles(Paths.Pma, "RELEASE-DATE-*").Select(Path.GetFileName).FirstOrDefault();
                if (rel != null) { c.PmaVersion = rel.Substring("RELEASE-DATE-".Length); changed = true; }
            }
            if (string.IsNullOrEmpty(c.ComposerVersion) && File.Exists(Path.Combine(Paths.ComposerDir, "composer.phar"))) { c.ComposerVersion = "0.0.0"; changed = true; }
            foreach (var k in c.ProjectPhp.Where(kv => !php.Contains(kv.Value)).Select(kv => kv.Key).ToList()) { c.ProjectPhp.Remove(k); changed = true; }
            if (changed) { try { Settings.Save(); } catch { } }
        }

        static bool IsComplete(string comp, string ver)
        {
            string d = Paths.VersionDir(comp, ver);
            switch (comp)
            {
                case Comp.Php: return File.Exists(Path.Combine(d, "php-cgi.exe"));
                case Comp.Nginx: return File.Exists(Path.Combine(d, "nginx.exe"));
                case Comp.MariaDb:
                case Comp.MySql: return DbServerExe(comp, ver) != null;
            }
            return true;
        }

        public static string DbServerExe(string engine, string ver)
        {
            string bin = Path.Combine(Paths.VersionDir(engine, ver), "bin");
            foreach (var n in new[] { "mariadbd.exe", "mysqld.exe" })
                if (File.Exists(Path.Combine(bin, n))) return Path.Combine(bin, n);
            return null;
        }

        public static string DbTool(string engine, string ver, params string[] names)
        {
            string bin = Path.Combine(Paths.VersionDir(engine, ver), "bin");
            foreach (var n in names)
                if (File.Exists(Path.Combine(bin, n))) return Path.Combine(bin, n);
            return null;
        }

        // --------------------------------------------------------- install
        public static async Task Install(PackageInfo p, OpProgress prog, CancellationToken ct)
        {
            string title = Comp.Title(p.Component) + " " + p.Version;
            Log.Info("بدء تثبيت " + title);
            Directory.CreateDirectory(Paths.Downloads);
            string file = Path.Combine(Paths.Downloads, p.FileName);

            if (FileUtil.FreeSpace(Paths.Root) < 400L * 1024 * 1024)
                throw new Exception("المساحة الفاضية على القرص قليلة جداً (أقل من 400 ميجا).");

            // 1) hash (if upstream publishes one)
            string sha = p.Sha256;
            if (string.IsNullOrEmpty(sha) && !string.IsNullOrEmpty(p.ShaListUrl))
            {
                prog.Status("جلب بصمة التحقق لـ " + title + "...");
                string list = await Net.TryGetString(p.ShaListUrl, ct);
                if (list != null)
                {
                    foreach (var line in list.Split('\n'))
                    {
                        var m = Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(?:\./)?(\S+)$");
                        if (m.Success && (m.Groups[2].Value == p.FileName || list.Trim().Split('\n').Length == 1)) { sha = m.Groups[1].Value.ToLowerInvariant(); break; }
                    }
                }
            }

            // 2) download (primary url, then mirror/archive)
            bool reuse = File.Exists(file) && sha != null && FileUtil.Sha256(file) == sha.ToLowerInvariant();
            if (!reuse)
            {
                var urls = new[] { p.Url, p.AltUrl }.Where(u => !string.IsNullOrEmpty(u)).ToList();
                Exception last = null;
                foreach (var url in urls)
                {
                    try
                    {
                        prog.Status("تحميل " + title + "...");
                        var dp = new Progress<DownloadProgress>(d =>
                        {
                            string txt = "تحميل " + title + " — " + Net.FormatSize(d.Received) + (d.Total > 0 ? " / " + Net.FormatSize(d.Total) : "") +
                                         "  (" + Net.FormatSize((long)d.BytesPerSecond) + "/ث)";
                            prog.Status(txt);
                            prog.Percent(d.Total > 0 ? d.Received * 100.0 / d.Total : -1);
                        });
                        await Net.Download(url, file, dp, ct);
                        last = null;
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { last = ex; Log.Warn("فشل التحميل من " + url + " — " + ex.Message); }
                }
                if (last != null) throw new Exception("تعذر تحميل " + title + ": " + last.Message);
            }

            // 3) verify
            if (sha != null)
            {
                prog.Status("التحقق من سلامة الملف...");
                prog.Percent(-1);
                string actual = await Task.Run(() => FileUtil.Sha256(file));
                if (actual != sha.ToLowerInvariant())
                {
                    try { File.Delete(file); } catch { }
                    throw new Exception("بصمة الملف غير مطابقة (SHA-256) — تم رفض " + title + ". جرّب تاني.");
                }
                Log.Info("تم التحقق من بصمة SHA-256 لـ " + title);
            }

            ct.ThrowIfCancellationRequested();

            // 4) extract / place — the program files are opened only for this step, then locked again
            using (AppLock.Open(Paths.Bin, Paths.Apps))
                await Place(p, file, prog, ct);
            try { File.Delete(file); } catch { }   // keep the disk free
            if (p.Component == Comp.Php)
            {
                await EnsureCaCert(ct);
                ConfigGen.WritePhpIni(p.Version);
            }
            prog.Percent(100);
            Log.Info("تم تثبيت " + title + " بنجاح ✔");
        }

        static async Task Place(PackageInfo p, string file, OpProgress prog, CancellationToken ct)
        {
            prog.Status("فك الضغط...");
            switch (p.Component)
            {
                case Comp.Composer:
                    Directory.CreateDirectory(Paths.ComposerDir);
                    File.Copy(file, Path.Combine(Paths.ComposerDir, "composer.phar"), true);
                    FileUtil.WriteUtf8NoBom(Path.Combine(Paths.ComposerDir, "composer.bat"), "@php \"%~dp0composer.phar\" %*\r\n");
                    Settings.C.ComposerVersion = p.Version;
                    break;

                case Comp.Pma:
                    {
                        string staging = Path.Combine(Paths.Apps, "phpmyadmin-new");
                        await Task.Run(() => FileUtil.ExtractFlatten(file, staging, (i, n) => prog.Percent(i * 100.0 / n)), ct);
                        if (Directory.Exists(Paths.Pma)) FileUtil.DeleteDir(Paths.Pma);
                        Directory.Move(staging, Paths.Pma);
                        Settings.C.PmaVersion = p.Version;
                        Settings.C.PmaPhpConstraint = p.Requires;
                        ConfigGen.WritePmaConfig();
                        break;
                    }

                default:
                    {
                        string target = Paths.VersionDir(p.Component, p.Version);
                        await Task.Run(() => FileUtil.ExtractFlatten(file, target, (i, n) => prog.Percent(i * 100.0 / n)), ct);
                        break;
                    }
            }

            // 5) post-install
            var c = Settings.C;
            switch (p.Component)
            {
                case Comp.Php:
                    ConfigGen.WritePhpIni(p.Version);
                    if (string.IsNullOrEmpty(c.DefaultPhp) || !IsInstalled(Comp.Php, c.DefaultPhp)) c.DefaultPhp = p.Version;
                    break;
                case Comp.Nginx:
                    if (string.IsNullOrEmpty(c.ActiveNginx) || !IsInstalled(Comp.Nginx, c.ActiveNginx)) c.ActiveNginx = p.Version;
                    break;
                case Comp.MariaDb:
                case Comp.MySql:
                    if (string.IsNullOrEmpty(c.DbEngine) || !IsInstalled(c.DbEngine, c.DbVersion)) { c.DbEngine = p.Component; c.DbVersion = p.Version; }
                    break;
            }
            Settings.Save();
        }

        public static async Task EnsureCaCert(CancellationToken ct)
        {
            if (File.Exists(Paths.CaCert) && (DateTime.Now - File.GetLastWriteTime(Paths.CaCert)).TotalDays < 90) return;
            try
            {
                string tmp = Path.Combine(Paths.Downloads, "cacert.pem");
                await Net.Download("https://curl.se/ca/cacert.pem", tmp, null, ct);
                using (AppLock.Open(Paths.Bin)) File.Copy(tmp, Paths.CaCert, true);
                try { File.Delete(tmp); } catch { }
                Log.Info("تم تحديث شهادات SSL (cacert.pem) لـ PHP و Composer");
            }
            catch (Exception ex) { Log.Warn("تعذر تحميل cacert.pem: " + ex.Message); }
        }

        // ---------------------------------------------------------- remove
        public static void Uninstall(string comp, string ver)
        {
            using (AppLock.Open(Paths.Bin, Paths.Apps)) UninstallCore(comp, ver);
        }

        static void UninstallCore(string comp, string ver)
        {
            var c = Settings.C;
            if (comp == Comp.Pma)
            {
                FileUtil.DeleteDir(Paths.Pma);
                c.PmaVersion = null;
            }
            else if (comp == Comp.Composer)
            {
                FileUtil.DeleteDir(Paths.ComposerDir);
                c.ComposerVersion = null;
            }
            else
            {
                FileUtil.DeleteDir(Paths.VersionDir(comp, ver));
                if (comp == Comp.Php)
                {
                    if (c.DefaultPhp == ver) c.DefaultPhp = Installed(Comp.Php).FirstOrDefault();
                    foreach (var k in c.ProjectPhp.Where(kv => kv.Value == ver).Select(kv => kv.Key).ToList()) c.ProjectPhp.Remove(k);
                }
                if (comp == Comp.Nginx && c.ActiveNginx == ver) c.ActiveNginx = Installed(Comp.Nginx).FirstOrDefault();
                if (comp == c.DbEngine && c.DbVersion == ver)
                {
                    var other = Installed(comp).FirstOrDefault();
                    if (other == null)
                    {
                        string alt = comp == Comp.MariaDb ? Comp.MySql : Comp.MariaDb;
                        other = Installed(alt).FirstOrDefault();
                        c.DbEngine = other == null ? null : alt;
                    }
                    c.DbVersion = other;
                }
            }
            Settings.Save();
            Log.Info("تم حذف " + Comp.Title(comp) + " " + ver + " (قواعد البيانات نفسها لم تُحذف)");
        }

        // ---------------------------------------------------------- update
        public class UpdateItem
        {
            public string Component, From, To;
            public bool NewBranch;    // a newer branch exists (installed side by side, not replaced)
            public PackageInfo Package;
            public string Kind { get { return NewBranch ? "إصدار رئيسي جديد (يتثبت جنب القديم)" : "تحديث إصلاحات وأمان"; } }
        }

        public static List<UpdateItem> FindUpdates()
        {
            var result = new List<UpdateItem>();
            foreach (var comp in Comp.All)
            {
                var installed = Installed(comp);
                if (installed.Count == 0) continue;
                var cat = Catalog.Cached(comp);
                if (cat.Count == 0) continue;

                if (comp == Comp.Pma || comp == Comp.Composer)
                {
                    var latest = Catalog.Recommended(comp);
                    if (comp == Comp.Composer) latest = cat.FirstOrDefault();
                    if (comp == Comp.Pma) latest = cat.FirstOrDefault(p => Ver.Branch(p.Version) == Ver.Branch(installed[0])) ?? cat[0];
                    if (latest != null && Ver.Compare(latest.Version, installed[0]) > 0)
                        result.Add(new UpdateItem { Component = comp, From = installed[0], To = latest.Version, Package = latest });
                    continue;
                }

                foreach (var v in installed)
                {
                    var latest = Catalog.LatestInBranch(comp, Ver.Branch(v));
                    if (latest != null && Ver.Compare(latest.Version, v) > 0 && !installed.Contains(latest.Version)
                        && !result.Any(r => r.Component == comp && r.To == latest.Version))
                        result.Add(new UpdateItem { Component = comp, From = v, To = latest.Version, Package = latest });
                }

                // newer branch than anything installed?
                string newest = installed[0];
                var newer = cat.Where(p => p.Current && Ver.Compare(p.Branch, Ver.Branch(newest)) > 0 && !p.IsPreRelease)
                               .OrderByDescending(p => p.Version, Comparer<string>.Create(Ver.Compare)).FirstOrDefault();
                if (newer != null)
                    result.Add(new UpdateItem { Component = comp, From = newest, To = newer.Version, Package = newer, NewBranch = true });
            }
            return result;
        }

        /// Installs the newer version, moves everything that used the old one over to it, and (optionally) removes the old one.
        public static async Task ApplyUpdate(UpdateItem u, OpProgress prog, CancellationToken ct)
        {
            var c = Settings.C;
            var svc = ServiceManager.I;
            if (!Installer.IsInstalled(u.Component, u.To) || u.Component == Comp.Pma || u.Component == Comp.Composer) await Install(u.Package, prog, ct);
            if (u.NewBranch) return;

            switch (u.Component)
            {
                case Comp.Php:
                    {
                        try { CopyPhpCustom(u.From, u.To); } catch { }
                        bool wasRunning = svc.WebRunning;
                        if (c.DefaultPhp == u.From) c.DefaultPhp = u.To;
                        foreach (var k in c.ProjectPhp.Where(kv => kv.Value == u.From).Select(kv => kv.Key).ToList()) c.ProjectPhp[k] = u.To;
                        Settings.Save();
                        if (wasRunning) { await svc.StopWeb(); }
                        if (c.RemoveOldAfterUpdate) Uninstall(Comp.Php, u.From);
                        if (wasRunning) await svc.StartWeb();
                        break;
                    }
                case Comp.Nginx:
                    {
                        bool wasRunning = svc.WebRunning;
                        if (c.ActiveNginx == u.From)
                        {
                            if (wasRunning) await svc.StopWeb();
                            c.ActiveNginx = u.To;
                            Settings.Save();
                        }
                        if (c.RemoveOldAfterUpdate) Uninstall(Comp.Nginx, u.From);
                        if (wasRunning && !svc.WebRunning) await svc.StartWeb();
                        break;
                    }
                case Comp.MariaDb:
                case Comp.MySql:
                    {
                        bool active = c.DbEngine == u.Component && c.DbVersion == u.From;
                        bool wasRunning = svc.DbRunning;
                        if (active)
                        {
                            if (wasRunning) await svc.StopDb();
                            c.DbVersion = u.To;
                            Settings.Save();
                        }
                        if (c.RemoveOldAfterUpdate) Uninstall(u.Component, u.From);
                        if (active && wasRunning) await svc.StartDb();
                        break;
                    }
            }
        }

        public static void CopyPhpCustom(string from, string to)
        {
            // custom ini is per branch (8.3.ini), so patch updates keep it automatically.
            if (Ver.Branch(from) == Ver.Branch(to)) return;
            string a = Path.Combine(Paths.PhpCustomDir, Ver.Branch(from) + ".ini");
            string b = Path.Combine(Paths.PhpCustomDir, Ver.Branch(to) + ".ini");
            if (File.Exists(a) && !File.Exists(b))
                using (AppLock.Open(Paths.ConfigDir)) File.Copy(a, b);
        }

        // ------------------------------------------------- latest of everything
        public class LatestItem
        {
            public string Component;
            public PackageInfo Package;
            public List<PackageInfo> Candidates = new List<PackageInfo>();
            public string Have;            // newest installed version (or null)
            public bool AlreadyInstalled;
            public bool ForPma;            // the extra PHP that phpMyAdmin officially supports
            public bool Selected = true;
            public string Note = "";
        }

        public static readonly string[] LatestOrder = { Comp.Php, Comp.Nginx, Comp.MariaDb, Comp.MySql, Comp.Pma, Comp.Composer };

        /// One row per component with its newest stable version (catalogs must be fetched first).
        public static List<LatestItem> LatestPlan()
        {
            var plan = new List<LatestItem>();
            foreach (var comp in LatestOrder)
            {
                var cands = Catalog.LatestCandidates(comp);
                if (cands.Count == 0) continue;
                var inst = Installed(comp);
                var it = new LatestItem { Component = comp, Package = cands[0], Candidates = cands, Have = inst.FirstOrDefault() };
                it.AlreadyInstalled = (comp == Comp.Pma || comp == Comp.Composer)
                    ? (it.Have != null && Ver.Compare(it.Have, cands[0].Version) >= 0)
                    : inst.Contains(cands[0].Version);
                if (comp == Comp.MariaDb) it.Note = "قاعدة البيانات الأساسية (" + (cands[0].Label ?? "Stable") + ")";
                if (comp == Comp.MySql) it.Note = "بديل لـ MariaDB — ملف كبير (حوالي 300MB)";
                if (comp == Comp.Nginx) it.Note = cands[0].Label ?? "";
                plan.Add(it);
            }
            // phpMyAdmin officially supports only some PHP versions: add the newest one it supports
            var pma = plan.FirstOrDefault(i => i.Component == Comp.Pma);
            var php = plan.FirstOrDefault(i => i.Component == Comp.Php);
            string constraint = pma != null ? pma.Package.Requires : Settings.C.PmaPhpConstraint;
            var compat = Catalog.PhpForPma(constraint, php != null ? php.Package.Version : null);
            if (compat != null && php != null)
            {
                var inst = Installed(Comp.Php);
                plan.Insert(plan.IndexOf(php) + 1, new LatestItem
                {
                    Component = Comp.Php, Package = compat, Candidates = new List<PackageInfo> { compat }, ForPma = true,
                    Have = inst.FirstOrDefault(v => Ver.Branch(v) == compat.Branch), AlreadyInstalled = inst.Contains(compat.Version),
                    Note = "علشان phpMyAdmin (بيدعم PHP " + constraint + ")"
                });
            }
            return plan;
        }

        /// Installs the selected rows, makes them the versions in use, optionally removes older versions,
        /// and (re)starts the services. Returns problems (empty when everything went fine).
        public static async Task<List<string>> InstallLatest(List<LatestItem> plan, bool removeOld, OpProgress prog, CancellationToken ct)
        {
            var c = Settings.C;
            var svc = ServiceManager.I;
            var problems = new List<string>();
            var chosen = plan.Where(i => i.Selected).ToList();
            int n = 0, total = chosen.Count(i => !i.AlreadyInstalled);

            foreach (var it in chosen.Where(i => !i.AlreadyInstalled))
            {
                n++;
                Exception last = null;
                bool ok = false;
                foreach (var cand in it.Candidates)
                {
                    try
                    {
                        var inner = new OpProgress { Status = s => prog.Status("(" + n + "/" + total + ") " + s), Percent = prog.Percent };
                        await Install(cand, inner, ct);
                        it.Package = cand; ok = true;
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        last = ex;
                        Log.Warn(Comp.Title(it.Component) + " " + cand.Version + ": " + ex.Message + (cand != it.Candidates.Last() ? " — هجرب الإصدار اللي قبله" : ""));
                    }
                }
                if (!ok) problems.Add(Comp.Title(it.Component) + ": " + (last != null ? last.Message : "فشل"));
            }

            // the new versions become the ones in use
            prog.Status("تجهيز الإصدارات الجديدة...");
            prog.Percent(-1);
            Func<string, LatestItem> pickMain = comp => chosen.FirstOrDefault(i => i.Component == comp && !i.ForPma && IsInstalled(comp, i.Package.Version));
            var php = pickMain(Comp.Php);
            var ng = pickMain(Comp.Nginx);
            var maria = pickMain(Comp.MariaDb);
            var mysql = pickMain(Comp.MySql);
            var db = (c.DbEngine == Comp.MySql && mysql != null) ? mysql : (maria ?? mysql);

            bool webChange = (php != null && c.DefaultPhp != php.Package.Version) || (ng != null && c.ActiveNginx != ng.Package.Version) || chosen.Any(i => i.ForPma);
            bool dbChange = db != null && (c.DbEngine != db.Component || c.DbVersion != db.Package.Version);
            bool webWas = svc.WebRunning, dbWas = svc.DbRunning;
            if (webChange || removeOld) await svc.StopWeb();
            if (dbChange || removeOld) await svc.StopDb();

            if (php != null) c.DefaultPhp = php.Package.Version;
            if (ng != null) c.ActiveNginx = ng.Package.Version;
            if (db != null) { c.DbEngine = db.Component; c.DbVersion = db.Package.Version; }
            Settings.Save();
            if (php != null) Log.Info("PHP المستخدم: " + c.DefaultPhp);
            if (db != null) Log.Info("قاعدة البيانات المستخدمة: " + Comp.Title(c.DbEngine) + " " + c.DbVersion);

            if (removeOld)
            {
                var pinned = new HashSet<string>(c.ProjectPhp.Values);
                foreach (var comp in new[] { Comp.Php, Comp.Nginx, Comp.MariaDb, Comp.MySql })
                {
                    var keep = new HashSet<string>(chosen.Where(i => i.Component == comp && IsInstalled(comp, i.Package.Version)).Select(i => i.Package.Version));
                    if (keep.Count == 0) continue;   // nothing new of this kind: leave it alone
                    foreach (var v in Installed(comp).Where(v => !keep.Contains(v)).ToList())
                    {
                        if (comp == Comp.Php && pinned.Contains(v)) { Log.Info("PHP " + v + " اتساب لأن فيه مشروع بيستخدمه"); continue; }
                        try { Uninstall(comp, v); }
                        catch (Exception ex) { Log.Warn("تعذر حذف " + Comp.Title(comp) + " " + v + ": " + ex.Message); }
                    }
                }
            }

            // start again (or for the first time)
            prog.Status("تشغيل الخدمات...");
            bool startWeb = webWas || c.AutoStartServices, startDb = dbWas || c.AutoStartServices;
            if (startWeb && !svc.WebRunning && Installed(Comp.Nginx).Count > 0)
                try { await Task.Run(() => svc.StartWeb()); } catch (Exception ex) { problems.Add(ex.Message); svc.WebError = ex.Message; }
            if (startDb && !svc.DbRunning && c.DbEngine != null)
                try { await Task.Run(() => svc.StartDb()); } catch (Exception ex) { problems.Add(ex.Message); svc.DbError = ex.Message; }
            Log.Info(problems.Count == 0 ? "✔ تم تثبيت أحدث إصدار من كل حاجة" : "خلص التثبيت مع مشاكل: " + string.Join(" | ", problems));
            return problems;
        }
    }
}
