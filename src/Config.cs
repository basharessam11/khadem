// Khadem - settings, password hashing, DPAPI and folder locking (NTFS ACL)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;

namespace Khadem
{
    public class AppConfig
    {
        // master password (PBKDF2-SHA256)
        public string PasswordHash;
        public string PasswordSalt;
        public int PasswordIterations;

        // ports & tuning
        public int HttpPort = 80;
        public int DbPort = 3306;
        public int PhpWorkers = 3;
        public string Timezone;
        public string WwwPath;
        public string WritableDirs = "storage;bootstrap/cache;wp-content;uploads";

        // active versions
        public string DefaultPhp;
        public string ActiveNginx;
        public string DbEngine;        // "mariadb" | "mysql"
        public string DbVersion;
        public string PmaVersion;
        public string PmaPhpConstraint;
        public string ComposerVersion;
        public Dictionary<string, string> ProjectPhp = new Dictionary<string, string>();

        // behaviour
        public bool AutoStartServices = true;
        public bool StartWithWindows = false;
        public bool LockFilesWhenAppLocks = true;
        public bool AutoCheckUpdates = true;
        public bool MinimizeToTray = true;
        public bool RemoveOldAfterUpdate = true;
        public bool FilesLocked = false;
        public bool AskPasswordOnOpen = true;     // false: the window opens without a password (unlocking etc. still asks)
        public bool HideProjects = false;         // servers run as a hidden account; locked projects can't be opened or copied
        public string ServerPasswordEnc;          // that account's password (DPAPI)

        // secrets
        public string DbRootPasswordEnc;
        public string PmaSecret;
        public string LastUpdateCheck;

        [ScriptIgnore]
        public string Www { get { return string.IsNullOrEmpty(WwwPath) ? Paths.DefaultWww : WwwPath; } }

        [ScriptIgnore]
        public string DbRootPassword
        {
            get { return string.IsNullOrEmpty(DbRootPasswordEnc) ? "" : Dpapi.Unprotect(DbRootPasswordEnc); }
            set { DbRootPasswordEnc = string.IsNullOrEmpty(value) ? null : Dpapi.Protect(value); }
        }

        [ScriptIgnore]
        public bool HasPassword { get { return !string.IsNullOrEmpty(PasswordHash); } }
    }

    public static class Settings
    {
        public static AppConfig C = new AppConfig();
        static readonly object sync = new object();

        public static void Load()
        {
            if (File.Exists(Paths.ConfigFile))
            {
                try { C = Json.Deserialize<AppConfig>(File.ReadAllText(Paths.ConfigFile, Encoding.UTF8)) ?? new AppConfig(); }
                catch (Exception ex)
                {
                    // keep a copy of the broken file and refuse to silently reset the password
                    throw new Exception("ملف الإعدادات تالف: " + ex.Message);
                }
            }
            else C = new AppConfig(); // a fresh folder never inherits another folder's password
            if (C.ProjectPhp == null) C.ProjectPhp = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(C.Timezone)) C.Timezone = TimeZones.Guess();
            if (string.IsNullOrEmpty(C.PmaSecret)) C.PmaSecret = RandomString(32);
            if (!Directory.Exists(C.Www))
            {
                try { Directory.CreateDirectory(C.Www); }
                catch (UnauthorizedAccessException) { using (AppLock.Open(Paths.Root)) Directory.CreateDirectory(C.Www); }
            }
        }

        public static void Save()
        {
            lock (sync)
            {
                using (AppLock.Open(Paths.ConfigDir))
                {
                    string tmp = Paths.ConfigFile + ".tmp";
                    FileUtil.WriteUtf8NoBom(tmp, Json.Serialize(C));
                    if (File.Exists(Paths.ConfigFile)) File.Replace(tmp, Paths.ConfigFile, null);
                    else File.Move(tmp, Paths.ConfigFile);
                }
            }
        }

        public static string RandomString(int len)
        {
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
            var bytes = new byte[len];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var sb = new StringBuilder();
            foreach (var b in bytes) sb.Append(chars[b % chars.Length]);
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------- password
    public static class PasswordUtil
    {
        const int Iterations = 210000;

        public static void Set(AppConfig c, string password)
        {
            var salt = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(salt);
            c.PasswordIterations = Iterations;
            c.PasswordSalt = Convert.ToBase64String(salt);
            c.PasswordHash = Convert.ToBase64String(Derive(password, salt, Iterations));
        }

        public static bool Verify(AppConfig c, string password)
        {
            if (!c.HasPassword || password == null) return false;
            var expected = Convert.FromBase64String(c.PasswordHash);
            var actual = Derive(password, Convert.FromBase64String(c.PasswordSalt), c.PasswordIterations);
            int diff = expected.Length ^ actual.Length;
            for (int i = 0; i < Math.Min(expected.Length, actual.Length); i++) diff |= expected[i] ^ actual[i];
            return diff == 0;
        }

        static byte[] Derive(string password, byte[] salt, int iterations)
        {
            using (var k = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256))
                return k.GetBytes(32);
        }
    }

    public static class Dpapi
    {
        static readonly byte[] entropy = Encoding.UTF8.GetBytes("Khadem-local-server");

        public static string Protect(string s)
        {
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), entropy, DataProtectionScope.CurrentUser));
        }

        public static string Unprotect(string s)
        {
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), entropy, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
    }

    // ------------------------------------------------------------ folder lock
    /// Write-protects a folder tree with a "Deny Everyone: write/delete" ACE.
    /// The servers can still read and serve the files; nobody can edit, add or delete
    /// files from Explorer, editors or scripts until Khadem removes the rule.
    /// Sub-folders that apps must write to (Laravel storage, ...) get an explicit
    /// allow rule for the current user, which Windows evaluates before inherited denies.
    public static class FolderLock
    {
        static readonly SecurityIdentifier Everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);

        const FileSystemRights DenyRights =
            FileSystemRights.WriteData | FileSystemRights.AppendData |
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes |
            FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles;

        const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        public static FileSystemAccessRule DenyRule()
        {
            return new FileSystemAccessRule(Everyone, DenyRights, Inherit, PropagationFlags.None, AccessControlType.Deny);
        }

        // contents of a writable folder: full modify (inherit-only, so it does not apply to the folder itself)
        static FileSystemAccessRule AllowChildrenRule()
        {
            return new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.Modify | FileSystemRights.Synchronize,
                                            Inherit, PropagationFlags.InheritOnly, AccessControlType.Allow);
        }

        // the writable folder itself: may add/remove entries, but the folder can't be deleted or renamed
        static FileSystemAccessRule AllowFolderRule()
        {
            return new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,
                                            FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes |
                                            FileSystemRights.WriteExtendedAttributes | FileSystemRights.DeleteSubdirectoriesAndFiles,
                                            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow);
        }

        public static bool IsLocked(string dir)
        {
            if (!Directory.Exists(dir)) return false;
            try
            {
                var rules = new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access)
                                .GetAccessRules(true, false, typeof(SecurityIdentifier));
                foreach (FileSystemAccessRule r in rules)
                    if (r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Equals(Everyone)
                        && (r.FileSystemRights & FileSystemRights.Delete) != 0)
                        return true;
            }
            catch { }
            return false;
        }

        public static void Lock(string dir, IEnumerable<string> writableDirs)
        {
            if (writableDirs != null)
            {
                foreach (var w in writableDirs.Where(Directory.Exists))
                {
                    var wi = new DirectoryInfo(w);
                    var ws = wi.GetAccessControl(AccessControlSections.Access);
                    ws.AddAccessRule(AllowChildrenRule());
                    ws.AddAccessRule(AllowFolderRule());
                    wi.SetAccessControl(ws);
                }
            }
            var di = new DirectoryInfo(dir);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            sec.AddAccessRule(DenyRule());
            di.SetAccessControl(sec);
        }

        // ---- single objects (no inheritance) ----
        // the program folder itself: nothing can be added to it, and nothing in it can be deleted or renamed through it
        const FileSystemRights RootDenyRights =
            FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes |
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles;
        // a folder whose contents must stay writable (data, logs, runtime): only the folder itself can't be deleted or renamed
        const FileSystemRights KeepDenyRights = FileSystemRights.Delete;
        // one file (Khadem.exe): can run, can't be changed, replaced or deleted
        const FileSystemRights FileDenyRights =
            FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes |
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete;

        public static void LockFolderOnly(string dir, bool contentsStayWritable)
        {
            var di = new DirectoryInfo(dir);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            sec.AddAccessRule(new FileSystemAccessRule(Everyone, contentsStayWritable ? KeepDenyRights : RootDenyRights,
                                                       InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));
            di.SetAccessControl(sec);
        }

        public static void LockFile(string file)
        {
            var fi = new FileInfo(file);
            var sec = fi.GetAccessControl(AccessControlSections.Access);
            sec.AddAccessRule(new FileSystemAccessRule(Everyone, FileDenyRights, AccessControlType.Deny));
            fi.SetAccessControl(sec);
        }

        public static void UnlockFile(string file)
        {
            var fi = new FileInfo(file);
            var sec = fi.GetAccessControl(AccessControlSections.Access);
            sec.RemoveAccessRuleAll(new FileSystemAccessRule(Everyone, FileDenyRights, AccessControlType.Deny));
            fi.SetAccessControl(sec);
        }

        public static bool IsFileLocked(string file)
        {
            if (!File.Exists(file)) return false;
            try
            {
                var rules = new FileInfo(file).GetAccessControl(AccessControlSections.Access)
                                .GetAccessRules(true, false, typeof(SecurityIdentifier));
                foreach (FileSystemAccessRule r in rules)
                    if (r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Equals(Everyone)
                        && (r.FileSystemRights & FileSystemRights.Delete) != 0)
                        return true;
            }
            catch { }
            return false;
        }

        /// true if this account can change permissions in the folder (needed for the lock); used by setup
        public static bool CanLock(string dir)
        {
            string probe = Path.Combine(dir, ".khadem-lock-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(probe);
                File.WriteAllText(Path.Combine(probe, "t.txt"), "x");
                Lock(probe, null);
                bool blocked = false;
                try { File.WriteAllText(Path.Combine(probe, "t.txt"), "y"); } catch (UnauthorizedAccessException) { blocked = true; }
                Unlock(probe, null);
                Directory.Delete(probe, true);
                return blocked;
            }
            catch
            {
                try { if (Directory.Exists(probe)) { Unlock(probe, null); Directory.Delete(probe, true); } } catch { }
                return false;
            }
        }

        public static void Unlock(string dir, IEnumerable<string> writableDirs)
        {
            var di = new DirectoryInfo(dir);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            sec.RemoveAccessRuleAll(new FileSystemAccessRule(Everyone, DenyRights, AccessControlType.Deny));
            di.SetAccessControl(sec);
            if (writableDirs != null)
            {
                foreach (var w in writableDirs.Where(Directory.Exists))
                {
                    try
                    {
                        var wi = new DirectoryInfo(w);
                        var ws = wi.GetAccessControl(AccessControlSections.Access);
                        ws.RemoveAccessRuleSpecific(AllowChildrenRule());
                        ws.RemoveAccessRuleSpecific(AllowFolderRule());
                        wi.SetAccessControl(ws);
                    }
                    catch { }
                }
            }
        }
    }

    // --------------------------------------------------------------- app lock
    /// Locks the whole installation with one switch: the program itself (Khadem.exe, PHP, Nginx, MySQL/MariaDB,
    /// phpMyAdmin, Composer), its settings and the projects folder. Folders the servers must write to (databases,
    /// logs, temp) keep working but can't be deleted or renamed. Khadem opens only what an operation needs
    /// (e.g. bin\ while installing a version) and re-locks it right after.
    public static class AppLock
    {
        enum Kind { Tree, Www, Keep, Root, File }

        static readonly object sync = new object();
        static readonly Dictionary<string, int> openCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> relock = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static Kind KindOf(string t)
        {
            if (Paths.SamePath(t, Paths.Root)) return Kind.Root;
            if (Paths.SamePath(t, Paths.Exe)) return Kind.File;
            if (Paths.SamePath(t, Settings.C.Www)) return Kind.Www;
            if (Paths.SamePath(t, Paths.Runtime) || Paths.SamePath(t, Paths.Logs) || Paths.SamePath(t, Paths.DbData)) return Kind.Keep;
            return Kind.Tree;
        }

        /// everything the lock covers
        static List<string> Targets()
        {
            var l = new List<string> { Settings.C.Www, Paths.Bin, Paths.Apps, Paths.ConfigDir, Paths.Runtime, Paths.Logs, Paths.DbData, Paths.Exe, Paths.Root };
            return l.Select(Paths.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).Where(t => File.Exists(t) || Directory.Exists(t)).ToList();
        }

        /// hidden mode: the projects folder is locked so that only the server account can read it
        static bool Hide { get { return Settings.C.HideProjects && ServerAccount.Ready; } }

        /// any kind of lock is on (Open() has to remove it before Khadem writes there)
        static bool IsLocked(string t)
        {
            if (File.Exists(t)) return FolderLock.IsFileLocked(t);
            return FolderLock.IsLocked(t) || (KindOf(t) == Kind.Www && HiddenLock.IsHidden(t));
        }

        /// locked the way the settings want it (a projects folder locked without hiding gets converted)
        static bool Satisfied(string t)
        {
            if (!File.Exists(t) && KindOf(t) == Kind.Www && Hide) return HiddenLock.IsHidden(t) && FolderLock.IsLocked(t);
            return IsLocked(t);
        }

        static void LockOne(string t)
        {
            switch (KindOf(t))
            {
                case Kind.Www:
                    if (Hide)
                    {
                        var writable = Projects.WritableDirs();
                        if (FolderLock.IsLocked(t) && !HiddenLock.IsHidden(t)) FolderLock.Unlock(t, writable);
                        HiddenLock.Lock(t, writable, ServerAccount.Sid, WindowsIdentity.GetCurrent().User);
                    }
                    else FolderLock.Lock(t, Projects.WritableDirs());
                    break;
                case Kind.Tree: FolderLock.Lock(t, null); break;
                case Kind.Keep: FolderLock.LockFolderOnly(t, true); break;
                case Kind.Root: FolderLock.LockFolderOnly(t, false); break;
                case Kind.File: FolderLock.LockFile(t); break;
            }
        }

        static void UnlockOne(string t)
        {
            switch (KindOf(t))
            {
                case Kind.Www:
                    if (HiddenLock.IsHidden(t)) HiddenLock.UnlockAsServer(t, Projects.WritableDirs());
                    if (FolderLock.IsLocked(t)) FolderLock.Unlock(t, Projects.WritableDirs());
                    break;
                case Kind.File: FolderLock.UnlockFile(t); break;
                default: FolderLock.Unlock(t, null); break;
            }
        }

        /// What the UI shows: the projects folder or the program files are locked.
        public static bool Locked
        {
            get { return FolderLock.IsLocked(Settings.C.Www) || FolderLock.IsLocked(Paths.Bin) || FolderLock.IsLocked(Paths.Root); }
        }

        /// true if every part is locked (used after updates / older versions that locked only www + config)
        public static bool FullyLocked
        {
            get { lock (sync) return Targets().All(t => Satisfied(t) || relock.Contains(t)); }
        }

        public static void LockAll()
        {
            // save outside our lock: Settings.Save takes its own lock and then calls Open()
            var c = Settings.C;
            if (!c.FilesLocked) { c.FilesLocked = true; Settings.Save(); }
            lock (sync)
            {
                foreach (var t in Targets())
                {
                    int n;
                    if (openCount.TryGetValue(t, out n) && n > 0) { relock.Add(t); continue; }   // an operation has it open: locks when done
                    if (!Satisfied(t)) LockOne(t);
                }
            }
            Log.Info(Hide ? "🔒 تم قفل ملفات البرنامج، والمشاريع اتقفلت واتخفت (محدش يقدر يفتحها أو ينسخها)" : "🔒 تم قفل ملفات البرنامج والمشاريع");
        }

        public static void UnlockAll()
        {
            lock (sync)
            {
                relock.Clear();
                foreach (var t in Targets()) { try { UnlockOne(t); } catch (Exception ex) { Log.Warn("تعذر فك قفل " + t + ": " + ex.Message); } }
            }
            var c = Settings.C;
            if (c.FilesLocked) { c.FilesLocked = false; Settings.Save(); }
            Log.Info("🔓 تم فك قفل الملفات");
        }

        /// Temporarily opens locked parts for Khadem's own changes; Dispose re-locks what was locked.
        public static IDisposable Open(params string[] targets)
        {
            var opened = new List<string>();
            lock (sync)
            {
                foreach (var raw in targets)
                {
                    if (string.IsNullOrEmpty(raw)) continue;
                    string t;
                    try { t = Paths.Normalize(raw); } catch { continue; }
                    if (!File.Exists(t) && !Directory.Exists(t)) continue;
                    if (opened.Contains(t, StringComparer.OrdinalIgnoreCase)) continue;
                    int n;
                    openCount.TryGetValue(t, out n);
                    if (n == 0 && IsLocked(t)) { UnlockOne(t); relock.Add(t); }
                    openCount[t] = n + 1;
                    opened.Add(t);
                }
            }
            return new Closer(opened);
        }

        static void Close(List<string> opened)
        {
            lock (sync)
            {
                foreach (var t in opened)
                {
                    int n;
                    if (!openCount.TryGetValue(t, out n)) continue;
                    if (n > 1) { openCount[t] = n - 1; continue; }
                    openCount.Remove(t);
                    if (relock.Remove(t))
                    {
                        try { if (File.Exists(t) || Directory.Exists(t)) LockOne(t); }
                        catch (Exception ex) { Log.Warn("تعذر إعادة قفل " + t + ": " + ex.Message); }
                    }
                }
            }
        }

        sealed class Closer : IDisposable
        {
            readonly List<string> list;
            bool done;
            public Closer(List<string> l) { list = l; }
            public void Dispose() { if (done) return; done = true; Close(list); }
        }
    }
}
