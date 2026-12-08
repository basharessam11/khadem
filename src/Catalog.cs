// Khadem - online catalogs of available versions (official download sources only)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Khadem
{
    public static class Comp
    {
        public const string Php = "php", MariaDb = "mariadb", MySql = "mysql", Nginx = "nginx", Pma = "phpmyadmin", Composer = "composer";
        public static readonly string[] All = { Php, MariaDb, MySql, Nginx, Pma, Composer };

        public static string Title(string c)
        {
            switch (c)
            {
                case Php: return "PHP";
                case MariaDb: return "MariaDB";
                case MySql: return "MySQL";
                case Nginx: return "Nginx";
                case Pma: return "phpMyAdmin";
                case Composer: return "Composer";
            }
            return c;
        }
    }

    public class PackageInfo
    {
        public string Component;
        public string Version;
        public string Branch;
        public string Url;
        public string AltUrl;
        public string Sha256;
        public string ShaListUrl;    // a sha256sums file to look the hash up in, when Sha256 is unknown
        public string FileName;
        public string Label;         // "LTS", "Stable", "Mainline" ...
        public string Requires;      // e.g. phpMyAdmin PHP constraint
        public bool Current;         // listed as currently supported by upstream
        public bool PreRelease;      // RC / alpha / beta / preview — never picked as "latest"

        public static bool LooksPreRelease(string label)
        {
            return Regex.IsMatch(label ?? "", @"\b(RC|alpha|beta|preview|gamma|release candidate)\b|تجريبي", RegexOptions.IgnoreCase);
        }
        [System.Web.Script.Serialization.ScriptIgnore]
        public bool IsPreRelease { get { return PreRelease || LooksPreRelease(Label); } }
    }

    /// Microsoft Visual C++ runtime check: PHP builds need a runtime at least as new as the compiler they were built with.
    public static class VcRuntime
    {
        public const string DownloadUrl = "https://aka.ms/vc14/vc_redist.x64.exe";
        public const string OldRuntimesPage = "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist";
        static Version installed;

        public static Version Installed
        {
            get
            {
                if (installed == null)
                {
                    installed = new Version(0, 0);
                    try
                    {
                        var fi = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(Environment.SystemDirectory, "vcruntime140.dll"));
                        installed = new Version(fi.FileMajorPart, fi.FileMinorPart);
                    }
                    catch { }
                }
                return installed;
            }
        }

        public static void Reset() { installed = null; }

        /// a problem that the official Visual C++ 2015-2022+ installer fixes (not the old 2008/2012 runtimes)
        public static bool Fixable(PackageInfo p)
        {
            if (p == null || p.Component != Comp.Php) return false;
            string tc = Toolchain(p.FileName);
            if (tc == null || tc == "vc9" || tc == "vc11") return false;
            return Problem(p) != null;
        }

        static string Toolchain(string fileName)
        {
            var m = Regex.Match(fileName ?? "", @"-(vc|vs)(\d+)-", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() + m.Groups[2].Value : null;
        }

        /// null when fine, otherwise an Arabic explanation.
        public static string Problem(PackageInfo p)
        {
            if (p == null || p.Component != Comp.Php) return null;
            string tc = Toolchain(p.FileName);
            if (tc == null) return null;
            if (tc == "vc9" || tc == "vc11")
            {
                string dll = tc == "vc9" ? "msvcr90.dll" : "msvcr110.dll";
                return File.Exists(Path.Combine(Environment.SystemDirectory, dll)) ? null : "محتاج Visual C++ " + (tc == "vc9" ? "2008" : "2012") + " (x64)";
            }
            int n = int.Parse(Regex.Match(tc, @"\d+").Value);
            var need = n >= 18 ? new Version(14, 50) : n >= 17 ? new Version(14, 30) : n >= 16 ? new Version(14, 20) : n >= 15 ? new Version(14, 10) : new Version(14, 0);
            return Installed >= need ? null : "محتاج تحديث Visual C++ (" + need + " أو أحدث)";
        }
    }

    public static class Catalog
    {
        const string PhpBase = "https://downloads.php.net/~windows/releases/";

        static readonly Dictionary<string, List<PackageInfo>> memory = new Dictionary<string, List<PackageInfo>>();
        static readonly object sync = new object();

        public static List<PackageInfo> Cached(string comp)
        {
            lock (sync)
            {
                List<PackageInfo> l;
                if (memory.TryGetValue(comp, out l)) return l;
            }
            string f = Path.Combine(Paths.Cache, "catalog-" + comp + ".json");
            if (File.Exists(f))
            {
                try
                {
                    var l = Json.Deserialize<List<PackageInfo>>(File.ReadAllText(f, Encoding.UTF8));
                    lock (sync) memory[comp] = l;
                    return l;
                }
                catch { }
            }
            return new List<PackageInfo>();
        }

        public static async Task<List<PackageInfo>> Fetch(string comp, CancellationToken ct)
        {
            List<PackageInfo> list;
            switch (comp)
            {
                case Comp.Php: list = await FetchPhp(ct); break;
                case Comp.MariaDb: list = await FetchMariaDb(ct); break;
                case Comp.MySql: list = await FetchMySql(ct); break;
                case Comp.Nginx: list = await FetchNginx(ct); break;
                case Comp.Pma: list = await FetchPma(ct); break;
                case Comp.Composer: list = await FetchComposer(ct); break;
                default: throw new ArgumentException(comp);
            }
            list = list.GroupBy(p => p.Version).Select(g => g.First())
                       .OrderByDescending(p => p.Version, Comparer<string>.Create(Ver.Compare)).ToList();
            lock (sync) memory[comp] = list;
            try { FileUtil.WriteUtf8NoBom(Path.Combine(Paths.Cache, "catalog-" + comp + ".json"), Json.Serialize(list)); } catch { }
            return list;
        }

        public static PackageInfo LatestInBranch(string comp, string branch)
        {
            return Cached(comp).Where(p => p.Branch == branch).OrderByDescending(p => p.Version, Comparer<string>.Create(Ver.Compare)).FirstOrDefault();
        }

        public static PackageInfo Find(string comp, string version)
        {
            return Cached(comp).FirstOrDefault(p => p.Version == version);
        }

        // ------------------------------------------------------------- PHP
        static async Task<List<PackageInfo>> FetchPhp(CancellationToken ct)
        {
            var list = new List<PackageInfo>();
            var rx = new Regex(@"php-(\d+\.\d+\.\d+)-nts-Win32-(vc\d+|vs\d+|VC\d+|VS\d+)-x64\.zip", RegexOptions.IgnoreCase);

            // currently supported releases (with sha256)
            string json = await Net.GetString(PhpBase + "releases.json", ct);
            var root = Json.Obj(Json.Parse(json));
            var current = new HashSet<string>();
            foreach (var kv in root)
            {
                var branchObj = Json.Obj(kv.Value);
                if (branchObj == null) continue;
                string version = Json.Str(branchObj, "version");
                foreach (var build in branchObj)
                {
                    if (!Regex.IsMatch(build.Key, @"^nts-(vc|vs)\d+-x64$", RegexOptions.IgnoreCase)) continue;
                    var zip = Json.Get(build.Value, "zip");
                    string path = Json.Str(zip, "path");
                    if (path == null) continue;
                    current.Add(version);
                    list.Add(new PackageInfo
                    {
                        Component = Comp.Php, Version = version, Branch = Ver.Branch(version), FileName = path,
                        Url = PhpBase + path, AltUrl = PhpBase + "archives/" + path,
                        Sha256 = Json.Str(zip, "sha256"), Current = true, Label = "مدعوم"
                    });
                }
            }

            // the archive: every x64 build ever published (PHP 5.5+)
            string html = await Net.TryGetString(PhpBase + "archives/", ct);
            if (html != null)
            {
                var best = new Dictionary<string, string>();
                foreach (Match m in rx.Matches(html))
                {
                    string v = m.Groups[1].Value;
                    string prev;
                    // prefer the newest toolchain build (vs17 > vs16 > vc15)
                    if (!best.TryGetValue(v, out prev) || string.Compare(m.Value, prev, StringComparison.OrdinalIgnoreCase) > 0)
                        best[v] = m.Value;
                }
                foreach (var kv in best)
                {
                    if (current.Contains(kv.Key)) continue;
                    list.Add(new PackageInfo
                    {
                        Component = Comp.Php, Version = kv.Key, Branch = Ver.Branch(kv.Key), FileName = kv.Value,
                        Url = PhpBase + "archives/" + kv.Value, ShaListUrl = PhpBase + "archives/sha256sum.txt",
                        Label = current.Any(c => Ver.Branch(c) == Ver.Branch(kv.Key)) ? "" : "منتهي الدعم"
                    });
                }
            }
            return list;
        }

        // ---------------------------------------------------------- MariaDB
        static async Task<List<PackageInfo>> FetchMariaDb(CancellationToken ct)
        {
            var list = new List<PackageInfo>();
            var labels = new Dictionary<string, string>();
            var unstable = new HashSet<string>();
            string majors = await Net.TryGetString("https://downloads.mariadb.org/rest-api/mariadb/", ct);
            if (majors != null)
            {
                foreach (var r in Json.Arr(Json.Get(Json.Parse(majors), "major_releases")))
                {
                    string id = Json.Str(r, "release_id");
                    string status = Json.Str(r, "release_status") ?? "";
                    string support = Json.Str(r, "release_support_type") ?? "";
                    string label = support.Contains("Long Term") ? "LTS" : support == "Rolling" ? "Rolling" : support;
                    if (status != "Stable") { label = status + (label.Length > 0 ? " · " + label : ""); unstable.Add(id); }
                    labels[id] = label;
                }
            }
            // branches newer than anything the REST API lists are previews
            string newestKnown = labels.Keys.OrderByDescending(b => b, Comparer<string>.Create(Ver.Compare)).FirstOrDefault();

            string html = await Net.GetString("https://archive.mariadb.org/", ct);
            foreach (Match m in Regex.Matches(html, @"mariadb-(\d+\.\d+\.\d+)/"))
            {
                string v = m.Groups[1].Value;
                if (!Ver.AtLeast(v, "10.3.0")) continue;
                string br = Ver.Branch(v);
                string label;
                bool current = labels.TryGetValue(br, out label);
                bool preview = !current && newestKnown != null && Ver.Compare(br, newestKnown) > 0;
                string file = "mariadb-" + v + "-winx64.zip";
                list.Add(new PackageInfo
                {
                    Component = Comp.MariaDb, Version = v, Branch = br, FileName = file,
                    Url = "https://downloads.mariadb.org/rest-api/mariadb/" + v + "/" + file,
                    AltUrl = "https://archive.mariadb.org/mariadb-" + v + "/winx64-packages/" + file,
                    ShaListUrl = "https://archive.mariadb.org/mariadb-" + v + "/winx64-packages/sha256sums.txt",
                    Label = current ? label : preview ? "تجريبي" : "منتهي الدعم", Current = current,
                    PreRelease = preview || unstable.Contains(br)
                });
            }
            return list;
        }

        // ------------------------------------------------------------ MySQL
        static async Task<List<PackageInfo>> FetchMySql(CancellationToken ct)
        {
            var list = new List<PackageInfo>();
            // git "smart http" ref advertisement: lists every release tag in one request
            string refs = await Net.GetString("https://github.com/mysql/mysql-server.git/info/refs?service=git-upload-pack", ct, "git/2.45 (Khadem)");
            var seen = new HashSet<string>();
            foreach (Match m in Regex.Matches(refs, @"refs/tags/mysql-(\d+\.\d+\.\d+)(?=[\^\s\x00\n]|$)"))
            {
                string v = m.Groups[1].Value;
                if (!seen.Add(v)) continue;
                if (!Ver.AtLeast(v, "5.7.9")) continue;
                if (Ver.Branch(v) == "8.0" && !Ver.AtLeast(v, "8.0.11")) continue;   // 8.0 dev milestones have no zips
                string br = Ver.Branch(v);
                string file = "mysql-" + v + "-winx64.zip";
                string label = br == "8.4" ? "LTS" : (br == "5.7" || br == "8.0") ? "منتهي الدعم" : (Ver.Parse(v)[0] == 9 ? "Innovation" : "");
                list.Add(new PackageInfo
                {
                    Component = Comp.MySql, Version = v, Branch = br, FileName = file,
                    Url = "https://cdn.mysql.com/Downloads/MySQL-" + br + "/" + file,
                    AltUrl = "https://cdn.mysql.com/archives/mysql-" + br + "/" + file,
                    Label = label
                });
            }
            return list;
        }

        // ------------------------------------------------------------ Nginx
        static async Task<List<PackageInfo>> FetchNginx(CancellationToken ct)
        {
            var list = new List<PackageInfo>();
            var labels = new Dictionary<string, string>();
            string page = await Net.TryGetString("https://nginx.org/en/download.html", ct);
            if (page != null)
            {
                foreach (Match m in Regex.Matches(page, @"(Mainline|Stable|Legacy) version.{0,400}?nginx-(\d+\.\d+\.\d+)\.zip", RegexOptions.Singleline))
                    labels[Ver.Branch(m.Groups[2].Value)] = m.Groups[1].Value;
            }
            string html = await Net.GetString("https://nginx.org/download/", ct);
            foreach (Match m in Regex.Matches(html, @"nginx-(\d+\.\d+\.\d+)\.zip"))
            {
                string v = m.Groups[1].Value;
                if (!Ver.AtLeast(v, "1.18.0")) continue;
                string br = Ver.Branch(v), label;
                bool current = labels.TryGetValue(br, out label);
                list.Add(new PackageInfo
                {
                    Component = Comp.Nginx, Version = v, Branch = br, FileName = "nginx-" + v + ".zip",
                    Url = "https://nginx.org/download/nginx-" + v + ".zip",
                    Label = current ? label : (Ver.Parse(v)[1] % 2 == 1 ? "mainline قديم" : "قديم"), Current = current
                });
            }
            return list;
        }

        // ------------------------------------------------------- phpMyAdmin
        static async Task<List<PackageInfo>> FetchPma(CancellationToken ct)
        {
            var list = new List<PackageInfo>();
            string json = await Net.GetString("https://www.phpmyadmin.net/home_page/version.json", ct);
            foreach (var r in Json.Arr(Json.Get(Json.Parse(json), "releases")))
            {
                string v = Json.Str(r, "version");
                string file = "phpMyAdmin-" + v + "-all-languages.zip";
                list.Add(new PackageInfo
                {
                    Component = Comp.Pma, Version = v, Branch = Ver.Branch(v), FileName = file,
                    Url = "https://files.phpmyadmin.net/phpMyAdmin/" + v + "/" + file,
                    ShaListUrl = "https://files.phpmyadmin.net/phpMyAdmin/" + v + "/" + file + ".sha256",
                    Requires = Json.Str(r, "php_versions"), Label = "PHP " + Json.Str(r, "php_versions"), Current = true
                });
            }
            return list;
        }

        // --------------------------------------------------------- Composer
        static async Task<List<PackageInfo>> FetchComposer(CancellationToken ct)
        {
            var list = new List<PackageInfo>();
            string json = await Net.GetString("https://getcomposer.org/versions", ct);
            foreach (var r in Json.Arr(Json.Get(Json.Parse(json), "stable")))
            {
                string v = Json.Str(r, "version");
                list.Add(new PackageInfo
                {
                    Component = Comp.Composer, Version = v, Branch = Ver.Branch(v), FileName = "composer.phar",
                    Url = "https://getcomposer.org" + Json.Str(r, "path"),
                    ShaListUrl = "https://getcomposer.org" + Json.Str(r, "path") + ".sha256sum",
                    Label = (Json.Str(r, "lts") == "True" ? "LTS" : "Stable"), Current = true
                });
            }
            return list;
        }

        // ------------------------------------------------------ recommended
        /// The versions "quick setup" installs: mature PHP, stable Nginx, newest MariaDB LTS, phpMyAdmin, Composer.
        public static PackageInfo Recommended(string comp)
        {
            var all = Cached(comp);
            if (all.Count == 0) return null;
            switch (comp)
            {
                case Comp.Php:
                    {
                        // newest branch that already had a few patch releases
                        var cur = all.Where(p => p.Current && VcRuntime.Problem(p) == null && Ver.Parse(p.Version).Length == 3 && Ver.Parse(p.Version)[2] >= 2).ToList();
                        return cur.FirstOrDefault() ?? all.FirstOrDefault(p => p.Current) ?? all[0];
                    }
                case Comp.MariaDb:
                    return all.FirstOrDefault(p => p.Label == "LTS") ?? all.FirstOrDefault(p => p.Current) ?? all[0];
                case Comp.MySql:
                    return all.FirstOrDefault(p => p.Label == "LTS") ?? all[0];
                case Comp.Nginx:
                    return all.FirstOrDefault(p => p.Label == "Stable") ?? all[0];
                case Comp.Composer:
                    return all.FirstOrDefault(p => p.Label != "LTS") ?? all[0];
                default:
                    return all[0];
            }
        }

        // ----------------------------------------------------------- latest
        /// Newest stable versions of a component, newest first (the first is "the latest"; the rest are
        /// fallbacks if a just-tagged release has no Windows download yet). Never RC / alpha / beta.
        public static List<PackageInfo> LatestCandidates(string comp)
        {
            var all = Cached(comp).Where(p => !p.IsPreRelease && !string.IsNullOrEmpty(p.Url))
                                  .OrderByDescending(p => p.Version, Comparer<string>.Create(Ver.Compare)).ToList();
            IEnumerable<PackageInfo> pick;
            switch (comp)
            {
                case Comp.Php:
                    // newest supported release that runs on this PC (Visual C++ runtime new enough)
                    pick = all.Where(p => p.Current && VcRuntime.Problem(p) == null);
                    if (!pick.Any()) pick = all.Where(p => p.Current);
                    break;
                case Comp.MariaDb:
                    pick = all.Where(p => p.Current);
                    break;
                case Comp.Composer:
                    pick = all.Where(p => p.Label != "LTS");
                    break;
                default:
                    pick = all;
                    break;
            }
            var list = pick.ToList();
            if (list.Count == 0) list = all;
            // fallbacks: only older patches of the same branch
            return list.Where(p => p.Branch == list[0].Branch).Take(3).ToList();
        }

        public static PackageInfo Latest(string comp) { return LatestCandidates(comp).FirstOrDefault(); }

        /// newest PHP that a phpMyAdmin version officially supports (null if the given PHP already fits)
        public static PackageInfo PhpForPma(string constraint, string newestPhp)
        {
            if (string.IsNullOrEmpty(constraint) || (newestPhp != null && Ver.Satisfies(newestPhp, constraint))) return null;
            return Cached(Comp.Php).Where(p => p.Current && !p.IsPreRelease && VcRuntime.Problem(p) == null && Ver.Satisfies(p.Version, constraint))
                                   .OrderByDescending(p => p.Version, Comparer<string>.Create(Ver.Compare)).FirstOrDefault();
        }
    }
}
