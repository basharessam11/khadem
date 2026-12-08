// Khadem - hidden server account: the web/PHP/database servers run as a separate, hidden Windows account,
// so while the projects are locked the desktop user (and any other account) can't open, copy or re-permission them.
// Also: the small helper modes Khadem.exe runs in (as administrator once, or as the server account).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.DirectoryServices.AccountManagement;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Khadem
{
    // ------------------------------------------------------------- account
    public static class ServerAccount
    {
        /// tests use their own account so they never touch the real one
        public static readonly string Name = Environment.GetEnvironmentVariable("KHADEM_SRV_NAME") ?? "KhademServer";

        static readonly object sync = new object();
        static SecurityIdentifier sid;
        static string cachedEnc;
        static SecureString cachedPw;

        public static SecurityIdentifier Sid
        {
            get
            {
                lock (sync)
                {
                    if (sid == null)
                    {
                        try { sid = (SecurityIdentifier)new NTAccount(Environment.MachineName, Name).Translate(typeof(SecurityIdentifier)); }
                        catch { sid = null; }
                    }
                    return sid;
                }
            }
        }

        public static bool Exists { get { return Sid != null; } }

        /// we have this installation's password for the account (it may still have been deleted from Windows)
        public static bool Configured { get { return !string.IsNullOrEmpty(Settings.C.ServerPasswordEnc); } }

        /// servers must run under the hidden account
        public static bool Active { get { return Settings.C.HideProjects && Configured; } }

        /// the hidden lock can be used right now
        public static bool Ready { get { return Configured && Exists; } }

        static void Forget() { lock (sync) { sid = null; cachedEnc = null; cachedPw = null; } }

        static SecureString Password()
        {
            string enc = Settings.C.ServerPasswordEnc;
            if (string.IsNullOrEmpty(enc)) return null;
            lock (sync)
            {
                if (enc == cachedEnc && cachedPw != null) return cachedPw;
                string plain = Dpapi.Unprotect(enc);
                if (plain.Length == 0) return null;
                var s = new SecureString();
                foreach (char ch in plain) s.AppendChar(ch);
                s.MakeReadOnly();
                cachedEnc = enc; cachedPw = s;
                return s;
            }
        }

        /// makes the process start under the hidden account (no profile, temp files in runtime\tmp)
        public static void Apply(ProcessStartInfo psi)
        {
            var pw = Password();
            if (pw == null) throw new Exception("كلمة مرور حساب السيرفر المخفي مش موجودة — شغّل «منع فتح ونسخ المشاريع» تاني من الإعدادات.");
            psi.UseShellExecute = false;
            psi.UserName = Name;
            psi.Domain = ".";
            psi.Password = pw;
            psi.LoadUserProfile = false;
            // the inherited current folder may be one the account can't open (e.g. inside the user's profile)
            if (string.IsNullOrEmpty(psi.WorkingDirectory)) psi.WorkingDirectory = Paths.Root;
            psi.EnvironmentVariables["TEMP"] = Paths.Tmp;
            psi.EnvironmentVariables["TMP"] = Paths.Tmp;
        }

        /// Arabic explanation for a failed start under the hidden account
        public static Exception Explain(Exception ex)
        {
            var w = ex as Win32Exception;
            if (w == null) return ex;
            switch (w.NativeErrorCode)
            {
                case 1326: case 1327: case 1330: case 1331: case 1909:
                    return new Exception("حساب السيرفر المخفي (" + Name + ") مش بيقبل الدخول (كلمة المرور اتغيرت أو الحساب اتقفل). فعّل «منع فتح ونسخ المشاريع» تاني من الإعدادات علشان يتظبط.");
                case 1058: case 1068:
                    return new Exception("خدمة الويندوز «Secondary Logon» متوقفة، وهي مطلوبة علشان السيرفر يشتغل بالحساب المخفي. شغّلها من services.msc (Startup type: Manual).");
                case 1385:
                    return new Exception("سياسة الجهاز مانعة حساب السيرفر المخفي من تسجيل الدخول (Log on locally).");
                case 2: case 3: case 5: case 267:
                    return new Exception("حساب السيرفر المخفي مش قادر يوصل لملفات البرنامج: " + w.Message);
            }
            return new Exception("تعذر تشغيل عملية بحساب السيرفر المخفي: " + w.Message + " (" + w.NativeErrorCode + ")");
        }

        public static string NewPassword()
        {
            string[] sets = { "ABCDEFGHJKLMNPQRSTUVWXYZ", "abcdefghijkmnopqrstuvwxyz", "23456789", "!#%+-=?@_" };
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var sb = new StringBuilder();
            for (int i = 0; i < bytes.Length; i++)
            {
                string set = sets[i % sets.Length];
                sb.Append(set[bytes[i] % set.Length]);
            }
            return sb.ToString();
        }

        /// the projects (or the program) live somewhere the hidden account can't reach (inside the user's own folder)
        public static string PlaceProblem()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var d in new[] { Paths.Root, Settings.C.Www })
                if (!string.IsNullOrEmpty(profile) && Paths.IsInside(d, profile))
                    return "المكان ده جوه فولدر المستخدم بتاعك (" + d + ")، والحساب المخفي مش هيقدر يوصله.\nانقل البرنامج ومجلد المشاريع لمكان زي C:\\Khadem الأول.";
            return null;
        }

        // ---------------------------------------------- elevated side (administrator)
        const string UserListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList";

        public static void CreateOrReset(string name, string password)
        {
            using (var ctx = new PrincipalContext(ContextType.Machine))
            {
                var u = UserPrincipal.FindByIdentity(ctx, IdentityType.SamAccountName, name);
                if (u == null)
                {
                    u = new UserPrincipal(ctx, name, password, true);
                    u.DisplayName = "Khadem server";
                    u.Description = "Khadem local web server (hidden account)";
                    u.PasswordNeverExpires = true;
                    u.Save();
                }
                else
                {
                    u.SetPassword(password);
                    u.Enabled = true;
                    u.PasswordNeverExpires = true;
                    u.Save();
                }
                try { u.UserCannotChangePassword = true; u.Save(); } catch { }
                u.Dispose();
            }
            // not on the sign-in screen
            using (var k = Registry.LocalMachine.CreateSubKey(UserListKey)) k.SetValue(name, 0, RegistryValueKind.DWord);
        }

        public static void Delete(string name)
        {
            using (var ctx = new PrincipalContext(ContextType.Machine))
            {
                var u = UserPrincipal.FindByIdentity(ctx, IdentityType.SamAccountName, name);
                if (u != null) { u.Delete(); u.Dispose(); }
            }
            try { using (var k = Registry.LocalMachine.OpenSubKey(UserListKey, true)) if (k != null) k.DeleteValue(name, false); } catch { }
        }

        // ------------------------------------------------ user side (normal rights)
        /// Creates the account (or gives it a new password) with one administrator prompt; saves the password (DPAPI).
        /// Returns null when done, otherwise an Arabic explanation.
        public static string Provision()
        {
            string pw = NewPassword();
            Directory.CreateDirectory(Paths.Tmp);
            string pwFile = Path.Combine(Paths.Tmp, "acct-" + Guid.NewGuid().ToString("N") + ".bin");
            File.WriteAllText(pwFile, Dpapi.Protect(pw));
            try
            {
                string err;
                int code = Elevated.Run("create-account", new[] { Name, pwFile }, out err);
                if (code == Elevated.Cancelled) return "اتلغت موافقة الويندوز (Administrator) — من غيرها مينفعش نعمل الحساب المخفي للسيرفر.";
                if (code != 0) return "تعذر عمل حساب السيرفر المخفي: " + err;
            }
            finally { try { File.Delete(pwFile); } catch { } }
            Forget();
            Settings.C.ServerPasswordEnc = Dpapi.Protect(pw);
            Settings.Save();
            Forget();
            if (!Exists) return "الحساب المخفي اتعمل بس الويندوز مش لاقيه — جرّب تاني.";
            return null;
        }

        /// true if the hidden account can log on and run Khadem.exe
        public static bool CanRun(out string error)
        {
            int code = RunHelper("ping", new string[0], 30000, out error);
            return code == 0;
        }

        /// Runs "Khadem.exe --as-server op ..." under the hidden account. Returns its exit code (-1 if it could not run).
        public static int RunHelper(string op, string[] args, int timeoutMs, out string error)
        {
            error = "";
            string exe = Paths.Exe;
            if (!File.Exists(exe)) { error = "Khadem.exe مش موجود في " + Paths.Root; return -1; }
            Directory.CreateDirectory(Paths.Tmp);
            string res = Path.Combine(Paths.Tmp, "srv-" + Guid.NewGuid().ToString("N") + ".txt");
            var psi = new ProcessStartInfo(exe, "--as-server " + op + " " + Q(res) + (args.Length > 0 ? " " + string.Join(" ", args.Select(Q)) : ""))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory
            };
            int code;
            try
            {
                Apply(psi);
                using (var p = Process.Start(psi))
                {
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } error = "انتهت المهلة"; return -1; }
                    code = p.ExitCode;
                }
            }
            catch (Exception ex) { error = Explain(ex).Message; return -1; }
            try { if (File.Exists(res)) { error = File.ReadAllText(res, Encoding.UTF8).Trim(); File.Delete(res); } } catch { }
            return code;
        }

        static string Q(string s) { return "\"" + s.Replace("\"", "") + "\""; }

        // ------------------------------------------------------------- folder access
        const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        static void Grant(string dir, SecurityIdentifier who, FileSystemRights rights)
        {
            if (!Directory.Exists(dir)) return;
            var di = new DirectoryInfo(dir);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            sec.AddAccessRule(new FileSystemAccessRule(who, rights, Inherit, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }

        static void Revoke(string dir, SecurityIdentifier who)
        {
            if (!Directory.Exists(dir) || who == null) return;
            var di = new DirectoryInfo(dir);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            sec.PurgeAccessRules(who);
            di.SetAccessControl(sec);
        }

        /// what the servers need: read the program, write runtime/logs/databases, full access to the projects
        static void GrantFolders(SecurityIdentifier server)
        {
            var me = WindowsIdentity.GetCurrent().User;
            using (AppLock.Open(Paths.Root))
            {
                Grant(Paths.Root, server, FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize);
                foreach (var d in new[] { Paths.Runtime, Paths.Logs, Paths.DbData })
                {
                    // the user keeps full control of files the server creates there (backups, moving databases)
                    Grant(d, me, FileSystemRights.FullControl);
                    Grant(d, server, FileSystemRights.Modify | FileSystemRights.Synchronize);
                }
                HiddenLock.Prepare(Settings.C.Www, server);
            }
        }

        /// Turns hidden mode on (servers must be stopped): account (one administrator prompt if needed), permissions, re-lock.
        public static void EnableCore(Action<string> status)
        {
            string place = PlaceProblem();
            if (place != null) throw new Exception(place);
            string err;
            if (!Ready || !CanRun(out err))
            {
                status("موافقة الويندوز على عمل حساب السيرفر المخفي...");
                string p = Provision();
                if (p != null) throw new Exception(p);
            }
            bool wasLocked = Settings.C.FilesLocked;
            status("فتح الملفات...");
            AppLock.UnlockAll();
            status("إعطاء صلاحيات للسيرفر المخفي (ممكن ياخد دقيقة)...");
            GrantFolders(Sid);
            string e2;
            if (!CanRun(out e2)) throw new Exception("الحساب المخفي مش قادر يشغّل البرنامج: " + e2);
            Settings.C.HideProjects = true;
            Settings.Save();
            if (wasLocked) { status("قفل وإخفاء الملفات..."); AppLock.LockAll(); }
            Log.Info("🛡 السيرفر بقى شغال بحساب ويندوز مخفي (" + Name + ") — وقت القفل محدش يقدر يفتح أو ينسخ ملفات المشاريع");
        }

        /// EnableCore with the servers stopped before and started again after
        public static async Task Enable(Action<string> status)
        {
            var svc = ServiceManager.I;
            status("إيقاف السيرفر...");
            await svc.StopAll();
            Exception failed = null;
            try { await Task.Run(() => EnableCore(status)); }
            catch (Exception ex) { failed = ex; }
            status("تشغيل السيرفر...");
            try { await svc.StartAll(); } catch (Exception ex) { Log.Error(ex.Message); }
            if (failed != null) throw failed;
        }

        /// Turns hidden mode off: servers run as the desktop user again (the account stays, unused).
        public static async Task Disable(Action<string> status)
        {
            var svc = ServiceManager.I;
            status("إيقاف السيرفر...");
            await svc.StopAll();
            bool wasLocked = Settings.C.FilesLocked;
            await Task.Run(() =>
            {
                status("فتح الملفات...");
                AppLock.UnlockAll();
                Settings.C.HideProjects = false;
                Settings.Save();
                if (wasLocked) { status("قفل الملفات (من غير إخفاء)..."); AppLock.LockAll(); }
            });
            Log.Info("السيرفر رجع يشتغل بحسابك العادي — القفل بيمنع التعديل بس");
            status("تشغيل السيرفر...");
            try { await svc.StartAll(); } catch (Exception ex) { Log.Error(ex.Message); }
        }

        /// Before uninstalling: unlock (as the account), take its permissions off what stays, then remove it (administrator prompt).
        public static string Remove(bool keepUserData)
        {
            var server = Sid;
            if (keepUserData && server != null)
            {
                try { Revoke(Settings.C.Www, server); } catch (Exception ex) { Log.Warn(ex.Message); }
                try { using (AppLock.Open(Paths.DbData)) Revoke(Paths.DbData, server); } catch (Exception ex) { Log.Warn(ex.Message); }
            }
            if (server == null) return null;
            string err;
            int code = Elevated.Run("delete-account", new[] { Name }, out err);
            Forget();
            if (code == Elevated.Cancelled) return "حساب السيرفر المخفي (" + Name + ") لسه موجود لأن موافقة الويندوز اتلغت — تقدر تمسحه من «إدارة الكمبيوتر ← المستخدمين».";
            if (code != 0) return "تعذر مسح حساب السيرفر المخفي: " + err;
            return null;
        }
    }

    // ---------------------------------------------------------- hidden lock
    /// The projects folder while locked in hidden mode:
    ///  - its permissions stop inheriting; only SYSTEM and the server account can read inside,
    ///  - the desktop user (who owns the files) sees the project names only — opening, copying or listing fails,
    ///  - an "OWNER RIGHTS" entry takes away the owner's built-in right to change permissions, so the user can't
    ///    simply give access back from the Security tab; Khadem unlocks by running as the server account.
    public static class HiddenLock
    {
        static readonly SecurityIdentifier OwnerRights = new SecurityIdentifier("S-1-3-4");
        static readonly SecurityIdentifier LocalSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        const FileSystemRights SeeTop = FileSystemRights.ListDirectory | FileSystemRights.ReadAttributes | FileSystemRights.ReadExtendedAttributes |
                                        FileSystemRights.ReadPermissions | FileSystemRights.Synchronize | FileSystemRights.Traverse;
        const FileSystemRights SeeInside = FileSystemRights.ReadAttributes | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize;

        public static bool IsHidden(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return false;
                var sec = new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access);
                if (!sec.AreAccessRulesProtected) return false;
                foreach (FileSystemAccessRule r in sec.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                    if (r.IdentityReference.Equals(OwnerRights)) return true;
            }
            catch { }
            return false;
        }

        /// unlocked state in hidden mode: normal permissions + full access for the user and the server account
        public static void Prepare(string www, SecurityIdentifier server)
        {
            var me = WindowsIdentity.GetCurrent().User;
            var di = new DirectoryInfo(www);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            sec.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(server, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }

        static FileSystemAccessRule WritableChildren(SecurityIdentifier server)
        {
            return new FileSystemAccessRule(server, FileSystemRights.Modify | FileSystemRights.Synchronize, Inherit, PropagationFlags.InheritOnly, AccessControlType.Allow);
        }

        static FileSystemAccessRule WritableFolder(SecurityIdentifier server)
        {
            return new FileSystemAccessRule(server, FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes |
                                                    FileSystemRights.WriteExtendedAttributes | FileSystemRights.DeleteSubdirectoriesAndFiles,
                                            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow);
        }

        /// Locks and hides (runs as the desktop user, who still owns the folder).
        public static void Lock(string www, IEnumerable<string> writable, SecurityIdentifier server, SecurityIdentifier user)
        {
            foreach (var w in writable.Where(Directory.Exists))
            {
                var wi = new DirectoryInfo(w);
                var ws = wi.GetAccessControl(AccessControlSections.Access);
                ws.AddAccessRule(WritableChildren(server));
                ws.AddAccessRule(WritableFolder(server));
                wi.SetAccessControl(ws);
            }
            var di = new DirectoryInfo(www);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            foreach (FileSystemAccessRule r in sec.GetAccessRules(true, false, typeof(SecurityIdentifier))) sec.RemoveAccessRuleSpecific(r);
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(FolderLock.DenyRule());   // nobody (the server included) can change code
            sec.AddAccessRule(new FileSystemAccessRule(LocalSystem, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(server, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(OwnerRights, FileSystemRights.ReadPermissions, Inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(user, SeeTop, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(user, SeeInside, Inherit, PropagationFlags.InheritOnly, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }

        /// Unlocks (runs as the server account, the only one that may change the permissions now).
        public static void Unlock(string www, IEnumerable<string> writable, SecurityIdentifier server, SecurityIdentifier user)
        {
            var di = new DirectoryInfo(www);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            foreach (FileSystemAccessRule r in sec.GetAccessRules(true, false, typeof(SecurityIdentifier))) sec.RemoveAccessRuleSpecific(r);
            sec.SetAccessRuleProtection(false, false);
            sec.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(server, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
            foreach (var w in writable.Where(Directory.Exists))
            {
                try
                {
                    var wi = new DirectoryInfo(w);
                    var ws = wi.GetAccessControl(AccessControlSections.Access);
                    ws.RemoveAccessRuleSpecific(WritableChildren(server));
                    ws.RemoveAccessRuleSpecific(WritableFolder(server));
                    wi.SetAccessControl(ws);
                }
                catch { }
            }
        }

        /// called by Khadem (desktop user): unlock through the server account
        public static void UnlockAsServer(string www, List<string> writable)
        {
            Directory.CreateDirectory(Paths.Tmp);
            string list = Path.Combine(Paths.Tmp, "writable-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllLines(list, writable, Encoding.UTF8);
            try
            {
                string err;
                int code = ServerAccount.RunHelper("unlock-www", new[] { www, WindowsIdentity.GetCurrent().User.Value, list }, 600000, out err);
                if (code != 0) throw new Exception("تعذر فك قفل المشاريع المخفية: " + (err.Length > 0 ? err : "كود " + code));
            }
            finally { try { File.Delete(list); } catch { } }
        }
    }

    // -------------------------------------------------------- helper modes
    /// "Khadem.exe --elevated op result-file args..." (started with an administrator prompt)
    public static class Elevated
    {
        public const int Cancelled = 1223;

        static string SelfExe
        {
            get
            {
                if (!string.IsNullOrEmpty(Paths.Root) && File.Exists(Paths.Exe)) return Paths.Exe;
                return Assembly.GetEntryAssembly().Location;
            }
        }

        public static int Run(string op, string[] args, out string error)
        {
            error = "";
            Directory.CreateDirectory(Paths.Tmp);
            string res = Path.Combine(Paths.Tmp, "elev-" + Guid.NewGuid().ToString("N") + ".txt");
            var psi = new ProcessStartInfo(SelfExe, "--elevated " + op + " \"" + res + "\" " + string.Join(" ", args.Select(a => "\"" + a.Replace("\"", "") + "\"")))
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Environment.SystemDirectory
            };
            int code;
            try
            {
                using (var p = Process.Start(psi)) { p.WaitForExit(); code = p.ExitCode; }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == Cancelled) return Cancelled;
                error = ex.Message;
                return -1;
            }
            try { if (File.Exists(res)) { error = File.ReadAllText(res, Encoding.UTF8).Trim(); File.Delete(res); } } catch { }
            return code;
        }

        public static int Handle(string[] args)
        {
            // args: --elevated op result-file ...
            if (args.Length < 3) return 2;
            string res = args[2];
            try
            {
                switch (args[1])
                {
                    case "create-account":
                        {
                            string pw = Dpapi.Unprotect(File.ReadAllText(args[4]));
                            if (pw.Length == 0) throw new Exception("تعذر قراءة كلمة المرور المؤقتة");
                            ServerAccount.CreateOrReset(args[3], pw);
                            break;
                        }
                    case "delete-account":
                        ServerAccount.Delete(args[3]);
                        break;
                    default:
                        throw new Exception("unknown op " + args[1]);
                }
                return 0;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(res, ex.Message, Encoding.UTF8); } catch { }
                return 2;
            }
        }
    }

    /// "Khadem.exe --as-server op result-file args..." (started under the hidden account)
    public static class ServerHelper
    {
        public static int Handle(string[] args)
        {
            if (args.Length < 3) return 2;
            string res = args[2];
            try
            {
                switch (args[1])
                {
                    case "ping":
                        return 0;
                    case "unlock-www":
                        {
                            var user = new SecurityIdentifier(args[4]);
                            var writable = File.ReadAllLines(args[5], Encoding.UTF8).Where(l => l.Trim().Length > 0).ToList();
                            HiddenLock.Unlock(args[3], writable, WindowsIdentity.GetCurrent().User, user);
                            return 0;
                        }
                    case "kill":
                        {
                            // our own leftover servers under bin\ (after a crash): returns how many
                            string bin = args[3].TrimEnd('\\').ToLowerInvariant() + "\\";
                            int killed = 0;
                            foreach (var name in new[] { "nginx", "php-cgi", "mysqld", "mariadbd" })
                                foreach (var p in Process.GetProcessesByName(name))
                                {
                                    try { if (p.MainModule.FileName.ToLowerInvariant().StartsWith(bin)) { p.Kill(); killed++; } }
                                    catch { }
                                    finally { p.Dispose(); }
                                }
                            return killed;
                        }
                }
                throw new Exception("unknown op " + args[1]);
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(res, ex.Message, Encoding.UTF8); } catch { }
                return 200;
            }
        }
    }
}
