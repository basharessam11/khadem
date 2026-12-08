// Khadem - installation: one installed copy per user (registry), shortcuts, folder checks, update and uninstall
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Khadem
{
    public class SetupOptions
    {
        public string Dir;
        public string Password;
        public bool DesktopShortcut = true;
        public bool StartMenu = true;
        public bool StartWithWindows = true;
        public bool LockFiles = true;
        public bool HideProjects = true;       // with the lock: nobody can open or copy the projects (hidden server account)
        public bool AskPasswordOnOpen = true;
        public bool InstallLatest = true;
    }

    /// Where Khadem is installed (HKCU\Software\Khadem — no admin rights needed) and the
    /// "Apps & features" entry that uninstalls it.
    public static class InstallInfo
    {
        // tests use their own names so they never touch the real installation
        public static string KeyName = Environment.GetEnvironmentVariable("KHADEM_REG_NAME") ?? "Khadem";
        public static bool NoShortcuts = Environment.GetEnvironmentVariable("KHADEM_NO_SHORTCUTS") == "1";

        static string AppKey { get { return @"Software\" + KeyName; } }
        static string UninstallKey { get { return @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + KeyName; } }

        public static string RegisteredDir()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(AppKey))
            {
                var v = k == null ? null : k.GetValue("InstallDir") as string;
                return string.IsNullOrEmpty(v) ? null : v;
            }
        }

        /// the registered installation, if its Khadem.exe still exists
        public static string InstalledDir()
        {
            string d = RegisteredDir();
            return d != null && File.Exists(Path.Combine(d, Paths.ExeName)) ? d : null;
        }

        public static void Register(string dir)
        {
            string exe = Path.Combine(dir, Paths.ExeName);
            using (var k = Registry.CurrentUser.CreateSubKey(AppKey))
            {
                k.SetValue("InstallDir", dir);
                k.SetValue("Version", AppInfo.Version);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "خادم (Khadem) — سيرفر PHP و Laravel المحلي");
                k.SetValue("DisplayVersion", AppInfo.Version);
                k.SetValue("Publisher", "Khadem");
                k.SetValue("DisplayIcon", exe);
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }
        }

        public static void UpdateSize(string dir)
        {
            try
            {
                long bytes = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey, true))
                    if (k != null) k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, bytes / 1024), RegistryValueKind.DWord);
            }
            catch { }
        }

        public static void Unregister()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(AppKey, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        }

        // ------------------------------------------------------- shortcuts
        public static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "خادم.lnk"); } }
        public static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "خادم.lnk"); } }

        public static void CreateShortcut(string lnk, string target, string args)
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            try
            {
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                var st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
                st.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { args ?? "" });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "خادم — سيرفر PHP و Laravel المحلي" });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                Marshal.FinalReleaseComObject(sc);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        static string ShortcutTarget(string lnk)
        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                string target = sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string;
                Marshal.FinalReleaseComObject(sc);
                Marshal.FinalReleaseComObject(shell);
                return target;
            }
            catch { return null; }
        }

        /// removes our shortcuts (only those that point into this installation)
        public static void RemoveShortcuts(string dir)
        {
            foreach (var lnk in new[] { DesktopLink, StartMenuLink })
            {
                try
                {
                    if (!File.Exists(lnk)) continue;
                    string target = ShortcutTarget(lnk);
                    if (target == null || Paths.IsInside(target, dir)) File.Delete(lnk);
                }
                catch { }
            }
        }

        // ------------------------------------------------------ folder check
        /// null when the folder is fine for installing; otherwise an Arabic explanation. dir gets the clean full path.
        public static string CheckDir(string input, out string dir)
        {
            dir = null;
            string s = (input ?? "").Trim().Trim('"').Trim();
            if (s.Length == 0) return "اكتب مكان التثبيت.";
            if (!Regex.IsMatch(s, @"^[A-Za-z]:\\")) return "اكتب مسار كامل يبدأ بحرف القرص، مثلاً C:\\Khadem";
            try { dir = Paths.Normalize(s); } catch { return "المسار ده مش صحيح."; }
            if (dir.Length <= 3) { string d = dir; dir = null; return "اختار فولدر جوه القرص (مثلاً " + d.Substring(0, 2) + "\\Khadem) — مش القرص نفسه."; }
            if (!Regex.IsMatch(dir, @"^[A-Za-z]:\\[A-Za-z0-9_.\-\\]+$"))
                return "المسار لازم يكون حروف إنجليزي وأرقام بس، من غير مسافات ولا حروف عربي (Nginx و MySQL مش بيشتغلوا غير كده). مثال: C:\\Khadem";
            if (dir.Length > 80) return "المسار طويل — اختار مسار أقصر زي C:\\Khadem";
            try
            {
                var drive = new DriveInfo(dir.Substring(0, 1));
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed) return "اختار مكان على قرص ثابت في الجهاز (مش فلاشة ولا قرص شبكة).";
            }
            catch { return "القرص ده مش موجود."; }
            foreach (var sys in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows, Environment.SpecialFolder.CommonApplicationData })
            {
                string p = Environment.GetFolderPath(sys);
                if (!string.IsNullOrEmpty(p) && Paths.IsInside(dir, p)) return "المكان ده محتاج صلاحيات مدير — اختار مكان زي C:\\Khadem";
            }
            if (Regex.IsMatch(dir, @"\\(OneDrive[^\\]*|CrossDevice|Dropbox|Google Drive|iCloudDrive)(\\|$)", RegexOptions.IgnoreCase))
                return "الفولدر ده بيتزامن مع السحابة أو الموبايل — اختار مكان عادي زي C:\\Khadem";
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile) && Paths.IsInside(dir, profile))
                return "اختار مكان برا فولدر المستخدم (زي C:\\Khadem) — السيرفر المخفي اللي بيحمي ملفاتك مش بيقدر يوصل لفولدر المستخدم.";
            if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any() && !IsKhademFolder(dir))
                return "الفولدر ده فيه ملفات تانية — اختار فولدر فاضي أو اسم جديد (مثلاً " + Path.Combine(dir, "Khadem") + ")";
            long free = FileUtil.FreeSpace(dir);
            if (free < 800L * 1024 * 1024) return "المساحة الفاضية على القرص " + Net.FormatSize(free) + " بس — محتاج 2 جيجا على الأقل.";
            return null;
        }

        /// an earlier Khadem installation (its projects and databases can be reused)
        public static bool IsKhademFolder(string dir)
        {
            return File.Exists(Path.Combine(dir, "config", "settings.json"));
        }

        /// the password saved in an existing installation folder (null if none)
        public static AppConfig ReadConfig(string dir)
        {
            try
            {
                string f = Path.Combine(dir, "config", "settings.json");
                return File.Exists(f) ? Json.Deserialize<AppConfig>(File.ReadAllText(f, Encoding.UTF8)) : null;
            }
            catch { return null; }
        }

        /// a Khadem folder whose Khadem.exe is running right now (an older copy that was never installed) — offered as the default
        public static string RunningKhademFolder()
        {
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName("Khadem"))
            {
                try
                {
                    if (p.Id == me) continue;
                    string dir = Path.GetDirectoryName(p.MainModule.FileName);
                    if (IsKhademFolder(dir)) return Paths.Normalize(dir);
                }
                catch { }
                finally { p.Dispose(); }
            }
            return null;
        }

        /// stops a Khadem copy (any version) that runs from dir, and its servers, so its files can be replaced
        public static void StopRunning(string dir)
        {
            // a copy that can be asked to quit stops its servers cleanly; older copies are just closed
            EventWaitHandle ev;
            if (EventWaitHandle.TryOpenExisting(Instance.QuitEventName(dir), out ev))
            {
                ev.Dispose();
                try { Instance.Quit(dir, 30000); } catch { }
            }
            string exe = Path.Combine(dir, Paths.ExeName);
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName("Khadem"))
            {
                try { if (p.Id != me && Paths.SamePath(p.MainModule.FileName, exe)) { p.Kill(); p.WaitForExit(10000); } }
                catch { }
                finally { p.Dispose(); }
            }
            try { ProcUtil.KillOrphans(); } catch { }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFile(string path);

        /// removes the "downloaded from the internet" mark, so Windows doesn't warn every time the installed program opens
        public static void Unblock(string file)
        {
            try { DeleteFile(file + ":Zone.Identifier"); } catch { }
        }

        // ------------------------------------------------------------ install
        /// Copies the program into o.Dir, creates the settings and password, registers it, adds shortcuts,
        /// and (with o.HideProjects) sets up the hidden server account — Windows asks for approval once.
        /// Afterwards Paths/Settings point at the new installation. Returns a warning to show, or null.
        public static string Install(SetupOptions o, string sourceExe, Action<string> status = null)
        {
            if (status == null) status = s => { };
            string warning = null;
            Directory.CreateDirectory(o.Dir);
            if (o.LockFiles && !FolderLock.CanLock(o.Dir))
                throw new Exception("مش قادر أتحكم في صلاحيات الفولدر ده علشان أقفله بكلمة المرور — اختار مكان تاني زي C:\\Khadem");
            Paths.Init(o.Dir);
            status("قفل أي نسخة قديمة شغالة من الفولدر ده...");
            StopRunning(Paths.Root);
            if (!Paths.SamePath(sourceExe, Paths.Exe))
            {
                status("نسخ البرنامج...");
                using (AppLock.Open(Paths.Root, Paths.Exe))
                {
                    File.Copy(sourceExe, Paths.Exe, true);
                    Unblock(Paths.Exe);
                }
            }

            Settings.Load();
            var c = Settings.C;
            if (!c.HasPassword) PasswordUtil.Set(c, o.Password);
            c.StartWithWindows = o.StartWithWindows;
            c.LockFilesWhenAppLocks = o.LockFiles;
            c.AskPasswordOnOpen = o.AskPasswordOnOpen;
            Settings.Save();

            Register(Paths.Root);
            if (!NoShortcuts)
            {
                try { if (o.DesktopShortcut) CreateShortcut(DesktopLink, Paths.Exe, null); } catch (Exception ex) { Log.Warn("تعذر عمل اختصار سطح المكتب: " + ex.Message); }
                try { if (o.StartMenu) CreateShortcut(StartMenuLink, Paths.Exe, null); } catch (Exception ex) { Log.Warn("تعذر عمل اختصار قائمة ابدأ: " + ex.Message); }
            }
            try { AutoStart.Apply(o.StartWithWindows); } catch (Exception ex) { Log.Warn("تعذر ضبط التشغيل مع الويندوز: " + ex.Message); }

            if (o.LockFiles && o.HideProjects)
            {
                try { ServerAccount.EnableCore(status); }
                catch (Exception ex)
                {
                    warning = "القفل اشتغل، بس منع فتح ونسخ المشاريع ما اتفعّلش:\n" + ex.Message + "\n\nتقدر تفعّله بعدين من الإعدادات.";
                    Log.Warn(warning);
                }
            }
            if (o.LockFiles) { status("قفل الملفات..."); AppLock.LockAll(); }
            Log.Info("تم تثبيت خادم " + AppInfo.Version + " في " + Paths.Root);
            return warning;
        }

        // ------------------------------------------------------------- update
        public static string FileHash(string file)
        {
            try { return FileUtil.Sha256(file); } catch { return ""; }
        }

        public static string FileVersion(string file)
        {
            try { return FileVersionInfo.GetVersionInfo(file).FileVersion ?? ""; } catch { return ""; }
        }

        /// Replaces the installed Khadem.exe with sourceExe (the installed copy must not be running).
        public static void ReplaceExe(string dir, string sourceExe)
        {
            Paths.Init(dir);
            using (AppLock.Open(Paths.Exe))
            {
                File.Copy(sourceExe, Paths.Exe, true);
                Unblock(Paths.Exe);
            }
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(AppKey)) k.SetValue("Version", AppInfo.Version);
                Register(Paths.Root);
            }
            catch { }
            Log.Info("تم تحديث البرنامج نفسه للإصدار " + AppInfo.Version);
        }

        // ---------------------------------------------------------- uninstall
        /// Removes the installation in Paths.Root (Settings loaded, running copy already closed).
        /// keepUserData keeps www\ and data\ (projects and databases). Returns a warning to show, or null.
        public static string Uninstall(bool keepUserData, Action<string> status)
        {
            string root = Paths.Root;
            string warning = null;
            status("إيقاف السيرفر...");
            ProcUtil.KillOrphans();
            status("فك القفل...");
            try { AppLock.UnlockAll(); } catch (Exception ex) { Log.Warn(ex.Message); }
            if (ServerAccount.Configured)
            {
                status("حذف حساب السيرفر المخفي...");
                try { warning = ServerAccount.Remove(keepUserData); } catch (Exception ex) { warning = ex.Message; }
            }
            try
            {
                string cmd = AutoStart.Current();
                if (cmd != null && cmd.IndexOf(root, StringComparison.OrdinalIgnoreCase) >= 0) AutoStart.Apply(false);
            }
            catch { }
            RemoveShortcuts(root);
            if (Paths.SamePath(RegisteredDir(), root)) Unregister();

            status("حذف الملفات...");
            var dirs = new[] { Paths.Bin, Paths.Apps, Paths.ConfigDir, Paths.Runtime, Paths.Logs }.ToList();
            if (!keepUserData)
            {
                dirs.Add(Paths.DbData);
                if (Paths.IsInside(Settings.C.Www, root)) dirs.Add(Settings.C.Www);
            }
            foreach (var d in dirs)
            {
                try { if (Directory.Exists(d)) FileUtil.DeleteDir(d); }
                catch (Exception ex) { Log.Warn("تعذر حذف " + d + ": " + ex.Message); }
            }
            return warning;
        }

        /// Deletes Khadem.exe (and the folder, if empty) a few seconds after this process exits.
        public static void DeleteSelfLater()
        {
            string cmd = "/d /c ping 127.0.0.1 -n 4 > nul & del /f /q \"" + Paths.Exe + "\" & rmdir \"" + Paths.Root + "\"";
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), cmd)
            {
                CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath(),
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);
        }
    }

    // ------------------------------------------------------------- instance
    /// One running copy per installation: a named mutex, plus events to bring it to front or ask it to quit.
    public static class Instance
    {
        public static string Id(string root)
        {
            using (var sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Paths.Normalize(root).ToLowerInvariant()))).Replace("-", "").Substring(0, 16);
        }

        public static string MutexName(string root) { return "Khadem-" + Id(root); }
        public static string ShowEventName(string root) { return "Khadem-show-" + Id(root); }
        public static string QuitEventName(string root) { return "Khadem-quit-" + Id(root); }

        public static bool IsRunning(string root)
        {
            Mutex m;
            if (Mutex.TryOpenExisting(MutexName(root), out m)) { m.Dispose(); return true; }
            return false;
        }

        public static void Show(string root)
        {
            EventWaitHandle ev;
            if (EventWaitHandle.TryOpenExisting(ShowEventName(root), out ev)) using (ev) ev.Set();
        }

        /// asks the running copy to stop its servers and exit; true once it is gone
        public static bool Quit(string root, int timeoutMs)
        {
            if (!IsRunning(root)) return true;
            EventWaitHandle ev;
            if (EventWaitHandle.TryOpenExisting(QuitEventName(root), out ev)) using (ev) ev.Set();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (!IsRunning(root)) return true;
                Thread.Sleep(300);
            }
            return !IsRunning(root);
        }
    }
}
