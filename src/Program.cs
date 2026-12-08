// Khadem - entry point: setup on first run, then always the one installed copy
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Khadem
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // helper modes: one administrator step (create/remove the hidden server account), or running as that account
            if (args.Length > 0 && args[0] == "--elevated") return Elevated.Handle(args);
            if (args.Length > 0 && args[0] == "--as-server") return ServerHelper.Handle(args);

            // child processes inherit this: no "missing DLL" popups from php/mysqld, we report them ourselves
            Jobs.SetErrorMode(0x0001 | 0x0002 | 0x8000);
            Net.InitTls();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => { Log.Error(e.Exception.ToString()); Theme.Error(null, e.Exception.Message); };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error(e.ExceptionObject.ToString());

            bool tray = args.Contains("--tray");
            string snap = Arg(args, "--snap");
            string exeDir = Paths.ExeDir;
            string exePath = Application.ExecutablePath;
            string installed = InstallInfo.InstalledDir();
            bool here = InstallInfo.IsKhademFolder(exeDir) || Paths.SamePath(installed, exeDir);

            // dev helper: picture of the setup wizard
            string snapSetup = Arg(args, "--snap-setup");
            if (snapSetup != null)
            {
                using (var f = new SetupForm(exePath)) f.SaveSnapshot(snapSetup);
                return 0;
            }

            if (args.Contains("--uninstall"))
                return RunUninstall(here ? exeDir : installed);

            bool justInstalled = false, installLatest = false;
            if (here)
            {
                Paths.Init(exeDir);
                // folder moved, or registry cleaned: this copy becomes the installed one
                if (snap == null && installed == null) { try { InstallInfo.Register(Paths.Root); } catch { } }
            }
            else if (installed != null)
            {
                return OpenInstalled(installed, exePath, args);
            }
            else
            {
                // first run of the downloaded file: install (Paths/Settings then point at the new folder)
                SetupOptions o;
                using (var setup = new SetupForm(exePath))
                {
                    if (setup.ShowDialog() != DialogResult.OK) return 0;
                    o = setup.Result;
                }
                justInstalled = true;
                installLatest = o.InstallLatest;
            }

            // one running copy per installation
            bool created;
            using (var mutex = new Mutex(true, Instance.MutexName(Paths.Root), out created))
            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Instance.ShowEventName(Paths.Root)))
            using (var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Instance.QuitEventName(Paths.Root)))
            {
                if (!created)
                {
                    showEvent.Set();   // bring the running copy to front
                    return 0;
                }

                try { if (!justInstalled) Settings.Load(); Installer.Reconcile(); }
                catch (Exception ex)
                {
                    Theme.Error(null, ex.Message + "\n\nالبرنامج مش هيكمل علشان ميعملش كلمة مرور جديدة فوق القديمة.\nلو عايز تبدأ من جديد امسح الملف:\n" + Paths.ConfigFile);
                    return 1;
                }

                if (snap != null)
                {
                    // layout screenshots for development: still requires the real password
                    string pw = Environment.GetEnvironmentVariable("KHADEM_SNAP_PASSWORD");
                    if (!PasswordUtil.Verify(Settings.C, pw)) return 2;
                }
                else if (!Settings.C.HasPassword)
                {
                    using (var setup = new LoginForm(true, null))
                        if (setup.ShowDialog() != DialogResult.OK) return 0;
                }
                else if (!tray && !justInstalled && Settings.C.AskPasswordOnOpen)
                {
                    if (!LoginForm.Ask(null, null)) return 0;
                    MainForm.PasswordEntered = true;
                }
                if (justInstalled || snap != null) MainForm.PasswordEntered = true;

                var form = new MainForm(tray, snap, installLatest);
                var waiter = new Thread(() =>
                {
                    var handles = new WaitHandle[] { showEvent, quitEvent };
                    while (true)
                    {
                        int which;
                        try { which = WaitHandle.WaitAny(handles); } catch { return; }
                        try
                        {
                            if (which == 0) form.BeginInvoke(new Action(form.ShowFromTray));
                            else { form.BeginInvoke(new Action(form.QuitRequested)); return; }
                        }
                        catch { }
                    }
                }) { IsBackground = true };
                waiter.Start();
                Application.Run(form);
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        static string Arg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        /// The setup file was opened again (e.g. from Downloads) while Khadem is already installed:
        /// open the installed copy — or update it if this file is a different build.
        static int OpenInstalled(string dir, string exePath, string[] args)
        {
            string target = Path.Combine(dir, Paths.ExeName);
            string pass = args.Contains("--tray") ? "--tray" : "";
            if (InstallInfo.FileHash(target) == InstallInfo.FileHash(exePath))
            {
                Process.Start(new ProcessStartInfo(target, pass) { UseShellExecute = false, WorkingDirectory = dir });
                return 0;
            }

            string vThis = InstallInfo.FileVersion(exePath), vInst = InstallInfo.FileVersion(target);
            int cmp = Ver.Compare(vThis, vInst);
            string msg = "خادم متثبت بالفعل في:\n" + Theme.Ltr(dir) + "  (الإصدار " + vInst + ")\n\n" +
                         (cmp > 0 ? "الملف ده إصدار أحدث (" + vThis + "). تحب تحدّث البرنامج المتثبت بيه؟ مشاريعك وقواعد البيانات والإعدادات هتفضل زي ما هي."
                          : cmp == 0 ? "الملف ده نفس الإصدار بس نسخة مختلفة. تحب تستبدل بيه البرنامج المتثبت؟"
                          : "الملف ده إصدار أقدم (" + vThis + ") من المتثبت. الأفضل تفتح البرنامج المتثبت.");
            int choice;
            if (cmp >= 0) choice = ChoiceDialog.Ask("خادم متثبت بالفعل", msg, "تحديث البرنامج المتثبت", "فتح البرنامج المتثبت", "إلغاء");
            else choice = ChoiceDialog.Ask("خادم متثبت بالفعل", msg, "فتح البرنامج المتثبت", "إلغاء") == 0 ? 1 : 2;
            if (choice == 1)
            {
                Process.Start(new ProcessStartInfo(target, pass) { UseShellExecute = false, WorkingDirectory = dir });
                return 0;
            }
            if (choice != 0) return 0;

            // update: needs the password of the installed copy (its files are protected by it)
            Paths.Init(dir);
            try { Settings.Load(); } catch (Exception ex) { Theme.Error(null, ex.Message); return 1; }
            if (Settings.C.HasPassword && !LoginForm.Ask(null, "اكتب كلمة مرور البرنامج علشان تحدّثه")) return 0;
            if (!Instance.Quit(dir, 90000))
            {
                Theme.Error(null, "البرنامج المتثبت لسه شغال ومش راضي يقفل — اقفله (خروج) وجرب تاني.");
                return 1;
            }
            try { InstallInfo.ReplaceExe(dir, exePath); }
            catch (Exception ex) { Theme.Error(null, "تعذر التحديث: " + ex.Message); return 1; }
            Process.Start(new ProcessStartInfo(target, pass) { UseShellExecute = false, WorkingDirectory = dir });
            return 0;
        }

        /// "Apps & features" → Uninstall, or the button in Settings.
        static int RunUninstall(string dir)
        {
            if (dir == null || !File.Exists(Path.Combine(dir, Paths.ExeName)))
            {
                Theme.Info(null, "خادم مش متثبت على الجهاز ده.");
                InstallInfo.Unregister();
                return 0;
            }
            Paths.Init(dir);
            try { Settings.Load(); } catch { }
            if (Settings.C.HasPassword && !LoginForm.Ask(null, "اكتب كلمة مرور البرنامج علشان تحذفه من الجهاز")) return 0;

            bool keep;
            using (var d = new FieldsDialog("حذف خادم من الجهاز", "هيتم إيقاف السيرفر وحذف البرنامج من:\n" + Theme.Ltr(dir)))
            {
                var keepBox = d.AddCheck("احتفظ بمشاريعي وقواعد البيانات (مجلد www و data) — هتفضل موجودة ومفتوحة", true);
                d.StartPosition = FormStartPosition.CenterScreen;
                d.TopMost = true;
                if (d.ShowDialog() != DialogResult.OK) return 0;
                keep = keepBox.Checked;
            }
            if (!keep && !Theme.Confirm(null, "متأكد؟ مشاريعك وقواعد البيانات هتتمسح نهائياً ومش هتقدر ترجعها.")) return 0;

            if (!Instance.Quit(dir, 90000))
            {
                Theme.Error(null, "البرنامج لسه شغال ومش راضي يقفل — اقفله (خروج) وجرب تاني.");
                return 1;
            }
            Cursor.Current = Cursors.WaitCursor;
            string warn = null;
            try { warn = InstallInfo.Uninstall(keep, s => { }); }
            catch (Exception ex) { Theme.Error(null, "حصلت مشكلة أثناء الحذف: " + ex.Message); }
            Theme.Info(null, "تم حذف خادم من الجهاز ✔" + (keep ? "\n\nمشاريعك وقواعد البيانات لسه موجودة في:\n" + Theme.Ltr(dir) : "") +
                             (warn != null ? "\n\n" + warn : ""));
            InstallInfo.DeleteSelfLater();
            return 0;
        }
    }
}
