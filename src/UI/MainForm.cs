// Khadem - main window
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Khadem
{
    public class MainForm : Form
    {
        readonly ServiceManager svc = ServiceManager.I;
        readonly bool startHidden;
        readonly string snapDir;
        readonly bool installLatestNow;
        bool exiting, handleReady;

        // chrome
        readonly Panel content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        readonly Dictionary<string, Control> pages = new Dictionary<string, Control>();
        readonly Dictionary<string, Button> nav = new Dictionary<string, Button>();
        string currentPage;
        Label headerStatus;
        TextBox logBox;
        Panel opPanel;
        Label opLabel;
        ProgressBar opBar;
        NotifyIcon tray;
        CancellationTokenSource opCts;
        bool opBusy;

        // dashboard
        Label webStatus, webInfo, phpStatus, phpInfo, dbStatus, dbInfo, lockStatus;
        ComboBox webCombo, phpCombo, dbCombo;
        Button webBtn, dbBtn, lockBtn;
        CheckBox autoStartBox;
        Control quickCard;
        bool suppress;

        // projects
        ListView projList;
        Label wwwLabel;
        FileSystemWatcher watcher;
        readonly System.Windows.Forms.Timer watchDebounce = new System.Windows.Forms.Timer { Interval = 1500 };

        // versions
        TabControl verTabs;
        readonly Dictionary<string, ListView> verLists = new Dictionary<string, ListView>();
        CheckBox verAll;
        TextBox verSearch;

        // updates
        ListView updList;
        Label updLast;
        CheckBox updRemoveOld;
        List<Installer.UpdateItem> updates = new List<Installer.UpdateItem>();

        // settings
        NumericUpDown setHttp, setDb, setWorkers;
        TextBox setTz, setWww, setWritable;
        CheckBox setAuto, setWin, setLockOnLock, setAutoUpd, setTray, setAskPw;
        Label hideStatus;
        Button hideBtn;

        /// the password was typed since the window was last opened/locked (the window itself may open without it)
        public static bool PasswordEntered;

        public MainForm(bool hidden, string snapshotDir, bool installLatest)
        {
            startHidden = hidden;
            snapDir = snapshotDir;
            installLatestNow = installLatest;
            Theme.Prepare(this);
            Text = "خادم — سيرفر PHP و Laravel المحلي";
            MinimumSize = Theme.S(1040, 680);
            Size = Theme.S(1200, 780);
            StartPosition = FormStartPosition.CenterScreen;

            SuspendLayout();
            BuildChrome();
            pages["dash"] = BuildDashboard();
            pages["projects"] = BuildProjects();
            pages["versions"] = BuildVersions();
            pages["updates"] = BuildUpdates();
            pages["settings"] = BuildSettings();
            foreach (var p in pages.Values) { p.Visible = false; content.Controls.Add(p); }
            ResumeLayout(true);

            Log.Message += OnLog;
            svc.Changed += () => UI(RefreshDashboard);
            svc.AskCopyData = (from, to) =>
            {
                bool answer = false;
                Invoke(new Action(() => answer = Theme.Confirm(this,
                    "إصدار قاعدة البيانات الجديد (" + to + ") لسه ملوش بيانات.\nتحب أنسخ قواعد البيانات بتاعتك من " + from + " وأرقيها للإصدار الجديد؟\n\n(النسخة القديمة هتفضل زي ما هي)")));
                return answer;
            };
            ShowPage("dash");
            SetupTray();
            SetupWatcher();
        }

        // ================================================================ chrome
        void BuildChrome()
        {
            // header
            var header = new Panel { Dock = DockStyle.Top, Height = Theme.S(58), BackColor = Color.White };
            header.Paint += (s, e) => { using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1); };
            header.Padding = new Padding(Theme.S(22), Theme.S(8), Theme.S(12), Theme.S(8));
            headerStatus = new Label { Dock = DockStyle.Fill, AutoSize = false, Font = Theme.Bold, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft };
            var hbtns = Theme.Row(
                Theme.Ghost("🔒 قفل البرنامج", (s, e) => LockApp()),
                Theme.Button("خروج", Theme.Dark, (s, e) => ExitApp()));
            hbtns.WrapContents = false;
            hbtns.Dock = DockStyle.Right;
            hbtns.Margin = new Padding(0);
            header.Controls.Add(headerStatus);
            header.Controls.Add(hbtns);

            // sidebar
            var side = new Panel { Dock = DockStyle.Left, Width = Theme.S(215), BackColor = Theme.Sidebar };
            var brand = new Panel { Dock = DockStyle.Top, Height = Theme.S(92), BackColor = Theme.Sidebar };
            brand.Controls.Add(new Label { Text = "خادم", Font = new Font("Segoe UI Semibold", 22f), ForeColor = Color.White, AutoSize = true, Location = new Point(Theme.S(20), Theme.S(10)) });
            brand.Controls.Add(new Label { Text = "Khadem · v" + AppInfo.Version, Font = Theme.Small, ForeColor = Theme.SidebarText, AutoSize = true, Location = new Point(Theme.S(22), Theme.S(56)) });
            var navPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Sidebar, Padding = new Padding(0, Theme.S(8), 0, 0) };
            foreach (var item in new[] { new[] { "dash", "لوحة التحكم" }, new[] { "projects", "المشاريع" }, new[] { "versions", "الإصدارات" }, new[] { "updates", "التحديثات" }, new[] { "settings", "الإعدادات والأمان" } })
            {
                string key = item[0];
                var b = new Button
                {
                    Text = "   " + item[1], Width = Theme.S(215), Height = Theme.S(46), FlatStyle = FlatStyle.Flat, BackColor = Theme.Sidebar,
                    ForeColor = Theme.SidebarText, Font = new Font("Segoe UI", 11f), TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0),
                    Cursor = Cursors.Hand, UseVisualStyleBackColor = false
                };
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = Theme.SidebarHover;
                b.Click += (s, e) => ShowPage(key);
                nav[key] = b;
                navPanel.Controls.Add(b);
            }
            side.Controls.Add(navPanel);
            side.Controls.Add(brand);

            // bottom: operation progress + log
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(140), BackColor = Color.White };
            bottom.Paint += (s, e) => { using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, bottom.Width, 0); };
            opPanel = new Panel { Dock = DockStyle.Top, Height = Theme.S(46), Visible = false, BackColor = Color.FromArgb(239, 246, 255), Padding = new Padding(Theme.S(12), Theme.S(8), Theme.S(12), Theme.S(8)) };
            var opTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
            opTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            opTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            opTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            opLabel = Theme.Label("", Theme.Bold, Theme.Accent);
            opLabel.AutoEllipsis = true; opLabel.AutoSize = false; opLabel.Dock = DockStyle.Fill; opLabel.TextAlign = ContentAlignment.MiddleLeft;
            opBar = new ProgressBar { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, RightToLeftLayout = true, Margin = new Padding(Theme.S(8), Theme.S(6), Theme.S(8), Theme.S(6)) };
            var opCancel = Theme.Ghost("إلغاء", (s, e) => { if (opCts != null) opCts.Cancel(); });
            opCancel.Margin = new Padding(0);
            opTable.Controls.Add(opLabel, 0, 0);
            opTable.Controls.Add(opBar, 1, 0);
            opTable.Controls.Add(opCancel, 2, 0);
            opPanel.Controls.Add(opTable);
            logBox = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                BackColor = Color.White, ForeColor = Theme.Dark, Font = Theme.Small, WordWrap = true
            };
            var logWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.S(14), Theme.S(8), Theme.S(14), Theme.S(6)), BackColor = Color.White };
            logWrap.Controls.Add(logBox);
            bottom.Controls.Add(logWrap);
            bottom.Controls.Add(opPanel);

            // dock order: header, sidebar, bottom, content
            Controls.Add(content);
            Controls.Add(bottom);
            Controls.Add(side);
            Controls.Add(header);
        }

        void ShowPage(string key)
        {
            currentPage = key;
            foreach (var kv in pages) kv.Value.Visible = kv.Key == key;
            foreach (var kv in nav)
            {
                bool active = kv.Key == key;
                kv.Value.BackColor = active ? Theme.Accent : Theme.Sidebar;
                kv.Value.ForeColor = active ? Color.White : Theme.SidebarText;
                kv.Value.FlatAppearance.MouseOverBackColor = active ? Theme.Accent : Theme.SidebarHover;
            }
            if (key == "projects") RefreshProjects();
            if (key == "versions")
            {
                RefreshVersionList();
                if (Catalog.Cached(Comp.Php).Count == 0 && !opBusy) RefreshCatalogs(false);
            }
            if (key == "updates") RefreshUpdatesList();
            if (key == "settings") LoadSettingsPage();
            if (key == "dash") RefreshDashboard();
        }

        void UI(Action a)
        {
            if (IsDisposed || !handleReady) return;
            try { if (InvokeRequired) BeginInvoke(a); else a(); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
        }

        void OnLog(string line)
        {
            UI(() =>
            {
                if (logBox.TextLength > 150000) logBox.Text = logBox.Text.Substring(logBox.TextLength - 50000);
                logBox.AppendText(Theme.Digits(line).Replace("\n", "\r\n      ") + "\r\n");
            });
        }

        // ============================================================== dashboard
        Control BuildDashboard()
        {
            var title = Theme.Label("لوحة التحكم", Theme.H1);
            var sub = Theme.Para("شغّل وأوقف الخدمات واختار الإصدار اللي يشتغل. كل فولدر في مجلد المشاريع بيبقى موقع — مثلاً فولدر blog بيفتح على " + Theme.Ltr("http://blog.localhost"), 800);

            var cards = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, Theme.S(10), 0, 0) };
            for (int i = 0; i < 3; i++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));

            webStatus = Theme.Label("", Theme.Bold); webInfo = Theme.Label("", Theme.Small, Theme.Muted);
            webCombo = NewCombo(); webCombo.SelectedIndexChanged += OnWebComboChanged;
            webBtn = Theme.Button("تشغيل", Theme.Green, async (s, e) => await RunSvc(svc.WebRunning ? (Func<Task>)svc.StopWeb : svc.StartWeb));
            cards.Controls.Add(ServiceCard("سيرفر الويب — Nginx", webStatus, webInfo, "إصدار Nginx:", webCombo, Theme.Row(webBtn,
                Theme.Ghost("إعادة تشغيل", async (s, e) => await RunSvc(svc.RestartWeb)))), 0, 0);

            phpStatus = Theme.Label("", Theme.Bold); phpInfo = Theme.Label("", Theme.Small, Theme.Muted);
            phpCombo = NewCombo(); phpCombo.SelectedIndexChanged += OnPhpComboChanged;
            cards.Controls.Add(ServiceCard("PHP", phpStatus, phpInfo, "إصدار PHP الافتراضي:", phpCombo, Theme.Row(
                Theme.Ghost("php.ini", (s, e) => EditPhpIni()),
                Theme.Ghost("سجل الأخطاء", (s, e) => OpenPhpLog()))), 1, 0);

            dbStatus = Theme.Label("", Theme.Bold); dbInfo = Theme.Label("", Theme.Small, Theme.Muted);
            dbCombo = NewCombo(); dbCombo.SelectedIndexChanged += OnDbComboChanged;
            dbBtn = Theme.Button("تشغيل", Theme.Green, async (s, e) => await RunSvc(svc.DbRunning ? (Func<Task>)svc.StopDb : svc.StartDb));
            cards.Controls.Add(ServiceCard("قاعدة البيانات", dbStatus, dbInfo, "المحرك والإصدار:", dbCombo, Theme.Row(dbBtn,
                Theme.Ghost("phpMyAdmin", (s, e) => OpenPma()))), 2, 0);

            var actions = Theme.Row(
                Theme.Button("▶  تشغيل الكل", Theme.Green, async (s, e) => await RunSvc(svc.StartAll)),
                Theme.Button("■  إيقاف الكل", Theme.Red, async (s, e) => await RunSvc(svc.StopAll)),
                Theme.Ghost("فتح localhost", (s, e) => ProcUtil.OpenUrl(BaseUrl())),
                Theme.Ghost("phpMyAdmin", (s, e) => OpenPma()),
                Theme.Ghost("مجلد المشاريع", (s, e) => ProcUtil.OpenFolder(Settings.C.Www)),
                Theme.Ghost("سطر الأوامر", (s, e) => { if (!HiddenNow()) Terminal.Open(Settings.C.Www, null, null); }));
            actions.Margin = new Padding(0, Theme.S(8), 0, Theme.S(4));
            autoStartBox = new CheckBox { Text = "تشغيل تلقائي مع الويندوز", AutoSize = true, Font = Theme.Bold, Margin = new Padding(Theme.S(14), Theme.S(12), Theme.S(4), Theme.S(2)) };
            new ToolTip().SetToolTip(autoStartBox, "البرنامج يشتغل في الخلفية جنب الساعة أول ما الويندوز يفتح: المواقع وقاعدة البيانات تشتغل لوحدها، والواجهة تفضل مقفولة بكلمة المرور.");
            autoStartBox.CheckedChanged += (s, e) => { if (!suppress) SetAutoStart(autoStartBox.Checked); };
            actions.Controls.Add(autoStartBox);

            // quick setup
            var qc = Theme.Card();
            qc.AutoSize = true; qc.AutoSizeMode = AutoSizeMode.GrowAndShrink; qc.BackColor = Color.FromArgb(239, 246, 255);
            var qt = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill, BackColor = Color.Transparent };
            qt.Controls.Add(Theme.Label("أول مرة؟ ابدأ من هنا", Theme.H2, Theme.Accent));
            qt.Controls.Add(Theme.Para("دوسة واحدة وأنا هنزّل لك أحدث إصدار مستقر من كل حاجة من المواقع الرسمية: PHP، Nginx، MariaDB، MySQL، phpMyAdmin و Composer — وأشغّل السيرفر. بعدها تقدر تضيف أي إصدارات قديمة من صفحة الإصدارات.", 900));
            qt.Controls.Add(Theme.Row(Theme.Button("⬇  تثبيت أحدث إصدار من كل حاجة", Theme.Accent, (s, e) => InstallLatestAll()),
                                      Theme.Ghost("اختيار الإصدارات بنفسي", (s, e) => ShowPage("versions"))));
            qc.Controls.Add(qt);
            quickCard = qc;

            // security
            var sc = Theme.Card();
            sc.AutoSize = true; sc.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var st = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill, BackColor = Color.Transparent };
            lockStatus = Theme.Label("", Theme.H2);
            lockBtn = Theme.Button("قفل الملفات", Theme.Dark, async (s, e) => await ToggleFilesLock());
            st.Controls.Add(lockStatus);
            st.Controls.Add(Theme.Para("القفل بيحمي البرنامج كله: Khadem.exe و PHP و Nginx و MariaDB/MySQL و phpMyAdmin و Composer والإعدادات، ومجلد المشاريع. محدش يقدر يعدّل أو يمسح أو يضيف ملفات فيهم — حتى من الإكسبلورر أو أي محرر — لحد ما تفك القفل بكلمة المرور. " +
                                       "ومع «منع فتح ونسخ المشاريع» (من الإعدادات والأمان) ملفات المشاريع كمان مش بتتفتح ولا بتتنسخ وقت القفل — بتظهر أسماؤها بس. " +
                                       "المواقع وقاعدة البيانات بتفضل شغالة عادي، والمجلدات اللي لازم تتكتب (زي storage في Laravel) بتفضل مسموحة للسيرفر. لما تقفل البرنامج أو تخرج منه بيتقفل تاني لوحده.", 900));
            st.Controls.Add(Theme.Row(lockBtn));

            sc.Controls.Add(st);

            return Theme.Page(-1, title, sub, cards, actions, quickCard, sc);
        }

        ComboBox NewCombo()
        {
            return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, Font = Theme.Base, RightToLeft = RightToLeft.No, Margin = new Padding(Theme.S(2), Theme.S(4), Theme.S(2), Theme.S(6)) };
        }

        Control ServiceCard(string title, Label status, Label info, string comboLabel, ComboBox combo, Control buttons)
        {
            var card = Theme.Card();
            card.Dock = DockStyle.Fill;
            card.Height = Theme.S(248);
            var t = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, BackColor = Color.Transparent };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.Controls.Add(Theme.Label(title, Theme.H2));
            t.Controls.Add(status);
            info.MaximumSize = new Size(Theme.S(320), 0);
            t.Controls.Add(info);
            t.Controls.Add(Theme.Label(comboLabel, Theme.Small, Theme.Muted));
            t.Controls.Add(combo);
            t.Controls.Add(buttons);
            card.Controls.Add(t);
            return card;
        }

        void SetStatus(Label l, bool running, string error, string runText, string stopText)
        {
            if (running) { l.Text = Theme.Digits("●  " + runText); l.ForeColor = Theme.Green; }
            else if (error != null) { l.Text = "●  فيه مشكلة — شوف السجل تحت"; l.ForeColor = Theme.Red; }
            else { l.Text = "●  " + stopText; l.ForeColor = Theme.Gray; }
        }

        void FillCombo(ComboBox cb, List<string> items, string selected, string emptyText)
        {
            suppress = true;
            cb.Items.Clear();
            foreach (var i in items) cb.Items.Add(i);
            if (items.Count == 0) { cb.Items.Add(emptyText); cb.SelectedIndex = 0; cb.Enabled = false; }
            else
            {
                cb.Enabled = true;
                int idx = selected == null ? -1 : items.IndexOf(selected);
                cb.SelectedIndex = idx >= 0 ? idx : 0;
            }
            suppress = false;
        }

        static string DbLabel(string engine, string ver) { return Comp.Title(engine) + " " + ver; }

        void RefreshDashboard()
        {
            var c = Settings.C;
            FillCombo(webCombo, Installer.Installed(Comp.Nginx), c.ActiveNginx, "(مش متثبت)");
            SetStatus(webStatus, svc.WebRunning, svc.WebError, "شغال", "متوقف");
            int projects = 0;
            try { projects = Projects.Scan().Count(p => p.Valid); } catch { }
            webInfo.Text = Theme.Digits("المنفذ " + c.HttpPort + "  ·  " + projects + " مشروع");
            webBtn.Text = svc.WebRunning ? "إيقاف" : "تشغيل";
            webBtn.BackColor = svc.WebRunning ? Theme.Red : Theme.Green;

            FillCombo(phpCombo, Installer.Installed(Comp.Php), c.DefaultPhp, "(مش متثبت)");
            int workers = svc.PhpWorkersRunning;
            SetStatus(phpStatus, workers > 0, null, "شغال: " + string.Join("، ", svc.PhpVersionsRunning), "متوقف (بيشتغل مع سيرفر الويب)");
            phpInfo.Text = Theme.Digits(workers + " عملية شغالة  ·  " + Installer.Installed(Comp.Php).Count + " إصدار متثبت");

            var dbs = Installer.Installed(Comp.MariaDb).Select(v => DbLabel(Comp.MariaDb, v))
                     .Concat(Installer.Installed(Comp.MySql).Select(v => DbLabel(Comp.MySql, v))).ToList();
            FillCombo(dbCombo, dbs, c.DbEngine == null ? null : DbLabel(c.DbEngine, c.DbVersion), "(مش متثبتة)");
            SetStatus(dbStatus, svc.DbRunning, svc.DbError, "شغالة: " + svc.RunningDb, "متوقفة");
            dbInfo.Text = Theme.Digits("المنفذ " + c.DbPort + "  ·  المستخدم root " + (string.IsNullOrEmpty(c.DbRootPassword) ? "(بدون كلمة مرور)" : "(بكلمة مرور)") +
                                       (c.DbPort != 3306 ? "\nفي .env بتاع Laravel: DB_PORT=" + c.DbPort : ""));
            dbBtn.Text = svc.DbRunning ? "إيقاف" : "تشغيل";
            dbBtn.BackColor = svc.DbRunning ? Theme.Red : Theme.Green;

            bool locked = AppLock.Locked;
            lockStatus.Text = !locked ? "🔓  الملفات مفتوحة للتعديل"
                            : Projects.Hidden ? "🔒  الملفات مقفولة ومخفية — محدش يقدر يفتحها أو ينسخها أو يعدّل فيها"
                            : "🔒  الملفات مقفولة — محدش يقدر يعدّل فيها";
            lockStatus.ForeColor = locked ? Theme.Amber : Theme.Green;
            lockBtn.Text = locked ? "فك القفل (بكلمة المرور)" : "🔒  قفل الملفات";
            lockBtn.BackColor = locked ? Theme.Amber : Theme.Dark;

            quickCard.Visible = Installer.Installed(Comp.Php).Count == 0 || Installer.Installed(Comp.Nginx).Count == 0 || dbs.Count == 0;

            var parts = new List<string>();
            parts.Add(svc.WebRunning ? "الويب: شغال" : "الويب: متوقف");
            parts.Add(svc.DbRunning ? "قاعدة البيانات: شغالة" : "قاعدة البيانات: متوقفة");
            if (locked) parts.Add("الملفات مقفولة 🔒");
            headerStatus.Text = string.Join("   ·   ", parts);
            suppress = true; autoStartBox.Checked = Settings.C.StartWithWindows; suppress = false;
            headerStatus.ForeColor = svc.WebRunning && svc.DbRunning ? Theme.Green : Theme.Muted;
            if (tray != null) tray.Text = "خادم — " + (svc.WebRunning ? "شغال" : "متوقف");
        }

        async void OnWebComboChanged(object s, EventArgs e)
        {
            if (suppress || !webCombo.Enabled) return;
            string v = (string)webCombo.SelectedItem;
            if (v == Settings.C.ActiveNginx) return;
            Settings.C.ActiveNginx = v; Settings.Save();
            Log.Info("Nginx الافتراضي: " + v);
            if (svc.WebRunning) await RunSvc(svc.RestartWeb);
        }

        async void OnPhpComboChanged(object s, EventArgs e)
        {
            if (suppress || !phpCombo.Enabled) return;
            string v = (string)phpCombo.SelectedItem;
            if (v == Settings.C.DefaultPhp) return;
            Settings.C.DefaultPhp = v; Settings.Save();
            Log.Info("PHP الافتراضي بقى " + v);
            if (svc.WebRunning) await RunSvc(svc.RestartWeb);
            else RefreshDashboard();
        }

        async void OnDbComboChanged(object s, EventArgs e)
        {
            if (suppress || !dbCombo.Enabled) return;
            var parts = ((string)dbCombo.SelectedItem).Split(' ');
            string engine = parts[0] == "MySQL" ? Comp.MySql : Comp.MariaDb;
            string ver = parts[1];
            var c = Settings.C;
            if (engine == c.DbEngine && ver == c.DbVersion) return;
            bool running = svc.DbRunning;
            await RunSvc(async () =>
            {
                if (running) await svc.StopDb();
                c.DbEngine = engine; c.DbVersion = ver; Settings.Save();
                Log.Info("قاعدة البيانات المختارة: " + DbLabel(engine, ver));
                if (running) await svc.StartDb();
            });
        }

        async Task RunSvc(Func<Task> action)
        {
            UseWaitCursor = true;
            try { await Task.Run(action); }
            catch (Exception ex) { Log.Error(ex.Message); Theme.Error(this, ex.Message); }
            finally { UseWaitCursor = false; RefreshDashboard(); }
            ShowServiceWarning();
        }

        void ShowServiceWarning()
        {
            string w = svc.LastWarning;
            svc.LastWarning = null;
            if (w == null || !Visible) return;
            if (w.Contains(VcRuntime.DownloadUrl)) OfferVc(w);
            else Theme.Error(this, w);
        }

        // ------------------------------------------------------ Visual C++ runtime
        /// Downloads Microsoft Visual C++ from Microsoft, checks its signature and installs it (Windows asks once). true when installed.
        async Task<bool> InstallVc()
        {
            string err = null;
            bool ran = false;
            await RunOp("تثبيت Microsoft Visual C++ (PHP و MySQL محتاجينه)", async (p, ct) => { err = await VcRedist.Install(p, ct); ran = true; });
            if (!ran) return false;
            if (err != null) { Log.Warn(err); Theme.Error(this, err); return false; }
            return true;
        }

        /// a server could not start because Visual C++ is missing or old: offer to install it, then restart
        async void OfferVc(string problem)
        {
            if (VcRedist.Declined)
            {
                Theme.Error(this, problem);
                return;
            }
            if (!Theme.Confirm(this, problem + "\n\nتحب أنزّل Microsoft Visual C++ وأثبته لك دلوقتي؟ (من موقع Microsoft مباشرة — الويندوز هيطلب موافقتك، اضغط «نعم»)"))
            {
                VcRedist.Declined = true;
                return;
            }
            if (!await InstallVc()) return;
            if (svc.WebRunning) await RunSvc(svc.RestartWeb);
            else if (Installer.Installed(Comp.Nginx).Count > 0) await RunSvc(svc.StartAll);
        }

        /// the packages about to be installed need Visual C++: install it first, without extra questions (the user asked for automatic)
        async Task EnsureVcFor(IEnumerable<PackageInfo> pkgs)
        {
            if (VcRedist.Declined || !VcRedist.NeededFor(pkgs)) return;
            Log.Info("PHP / MySQL محتاجين Microsoft Visual C++ — هنزّله من Microsoft وأثبته (وافق على رسالة الويندوز)");
            await InstallVc();
        }

        /// the projects are locked in hidden mode: their files can't be opened from this account
        bool HiddenNow()
        {
            if (!Projects.Hidden) return false;
            Theme.Info(this, "ملفات المشاريع مقفولة ومخفية — فك القفل الأول (بكلمة المرور) علشان تفتحها أو تشغّل أوامر عليها.");
            return true;
        }

        /// sensitive actions need the password once per opening when the window itself opened without it
        bool Authorize(string reason)
        {
            if (PasswordEntered || !Settings.C.HasPassword) return true;
            if (!LoginForm.Ask(this, reason)) return false;
            PasswordEntered = true;
            return true;
        }

        string BaseUrl() { return "http://localhost" + (Settings.C.HttpPort == 80 ? "" : ":" + Settings.C.HttpPort) + "/"; }

        void OpenPma()
        {
            if (Installer.Installed(Comp.Pma).Count == 0)
            {
                if (Theme.Confirm(this, "phpMyAdmin مش متثبت. تحب تثبته دلوقتي؟")) { ShowPage("versions"); verTabs.SelectedIndex = Array.IndexOf(Comp.All, Comp.Pma); }
                return;
            }
            if (!svc.WebRunning) Log.Warn("سيرفر الويب متوقف — شغّله الأول علشان phpMyAdmin يفتح");
            ProcUtil.OpenUrl(BaseUrl() + "phpmyadmin/");
        }

        void EditPhpIni()
        {
            string v = Settings.C.DefaultPhp;
            if (v == null) { Theme.Info(this, "ثبّت PHP الأول."); return; }
            if (FolderLock.IsLocked(Paths.ConfigDir)) { Theme.Info(this, "الملفات مقفولة — فك القفل الأول علشان تعدّل إعدادات PHP."); return; }
            string f = ConfigGen.PhpCustomFile(v);
            Theme.Info(this, "هفتح لك ملف الإعدادات الخاص بـ PHP " + Ver.Branch(v) + ".\nأي سطر تكتبه فيه بيتضاف لآخر php.ini.\nبعد الحفظ دوس «إعادة تشغيل» في كارت سيرفر الويب.");
            ProcUtil.OpenInEditor(f);
        }

        void OpenPhpLog()
        {
            string v = Settings.C.DefaultPhp;
            string f = Path.Combine(Paths.Logs, "php-" + v + ".log");
            if (File.Exists(f)) ProcUtil.OpenInEditor(f); else ProcUtil.OpenFolder(Paths.Logs);
        }

        void SetAutoStart(bool on)
        {
            var c = Settings.C;
            try
            {
                AutoStart.Apply(on);
                c.StartWithWindows = on;
                Settings.Save();
                Log.Info(on ? "✔ خادم هيشتغل تلقائياً مع الويندوز (في الخلفية)" : "تم إلغاء التشغيل التلقائي مع الويندوز");
                if (on && !c.AutoStartServices) Log.Info("السيرفر هيشتغل لوحده عند بدء الويندوز حتى لو «تشغيل الخدمات تلقائياً» مقفول");
            }
            catch (Exception ex)
            {
                Theme.Error(this, "تعذر تعديل التشغيل التلقائي: " + ex.Message);
                suppress = true; autoStartBox.Checked = AutoStart.IsEnabled(); suppress = false;
            }
        }

        // ------------------------------------------------------------- file lock
        async Task ToggleFilesLock()
        {
            bool locked = AppLock.Locked;
            if (locked && !LoginForm.Ask(this, "اكتب كلمة المرور علشان تفك قفل الملفات")) return;
            if (locked) PasswordEntered = true;
            await RunOp(locked ? "فك قفل الملفات..." : "قفل الملفات...", async (p, ct) =>
            {
                if (locked) await Task.Run(() => AppLock.UnlockAll());
                else await Task.Run(() => AppLock.LockAll());
            });
            if (locked && Settings.C.LockFilesWhenAppLocks)
                Log.Info("الملفات مفتوحة للتعديل — هتتقفل تاني لوحدها لما تقفل البرنامج أو تخرج منه");
        }

        void LockFiles()
        {
            AppLock.LockAll();
        }

        // ============================================================== projects
        Control BuildProjects()
        {
            var title = Theme.Label("المشاريع", Theme.H1);
            wwwLabel = Theme.Para("", 900);
            var bar = Theme.Row(
                Theme.Button("+ مشروع PHP جديد", Theme.Accent, (s, e) => NewProject(false)),
                Theme.Button("+ مشروع Laravel جديد", Theme.Red, (s, e) => NewProject(true)),
                Theme.Ghost("فتح في المتصفح", (s, e) => { var p = SelectedProject(); if (p != null) OpenProject(p); }),
                Theme.Ghost("فتح المجلد", (s, e) => { var p = SelectedProject(); if (p != null && !HiddenNow()) ProcUtil.OpenFolder(p.Dir); }),
                Theme.Ghost("إصدار PHP للمشروع", (s, e) => ChooseProjectPhp()),
                Theme.Ghost("سطر أوامر هنا", (s, e) => { var p = SelectedProject(); if (p != null && !HiddenNow()) Terminal.Open(p.Dir, p.Php, null); }),
                Theme.Ghost("⟳ تحديث", async (s, e) => { RefreshProjects(); await RunSvc(svc.RestartWebIfRunning); }));
            projList = Theme.List("الاسم", 170, "النوع", 110, "PHP", 80, "الرابط", 280, "ملاحظات", 250);
            projList.DoubleClick += (s, e) => { var p = SelectedProject(); if (p != null) OpenProject(p); };
            return Theme.Page(3, title, wwwLabel, bar, projList);
        }

        Project SelectedProject()
        {
            if (projList.SelectedItems.Count == 0) { Theme.Info(this, "اختار مشروع من القائمة الأول."); return null; }
            return (Project)projList.SelectedItems[0].Tag;
        }

        void OpenProject(Project p)
        {
            if (!p.Valid) { Theme.Error(this, p.Problem); return; }
            if (!svc.WebRunning) Log.Warn("سيرفر الويب متوقف — شغّله الأول");
            ProcUtil.OpenUrl(p.Url);
        }

        void RefreshProjects()
        {
            var c = Settings.C;
            wwwLabel.Text = "مجلد المشاريع: " + Theme.Ltr(c.Www) + "\nحط أي فولدر فيه ملفات PHP أو مشروع Laravel جوه المجلد ده وهيشتغل تلقائياً — مثلاً فولدر shop على " + Theme.Ltr("http://shop.localhost") + " (مشاريع Laravel بتشتغل من public لوحدها)." +
                            (Projects.Hidden ? "\n🔒 الملفات مقفولة ومخفية: بتظهر أسماء المشاريع بس والمواقع شغالة — فك القفل علشان تفتح ملفاتها أو تشغّل artisan و composer." : "");
            projList.BeginUpdate();
            projList.Items.Clear();
            foreach (var p in Projects.Scan())
            {
                var it = Theme.Item(p, p.Name, p.Type, (p.Php ?? "-") + (p.PhpOverride != null ? " *" : ""), "", p.Problem ?? (p.PhpOverride != null ? "إصدار PHP مخصص للمشروع ده" : ""));
                it.SubItems[3].Text = p.Valid ? Theme.Ltr(p.Url) : "-";
                if (!p.Valid) it.ForeColor = Theme.Red;
                projList.Items.Add(it);
            }
            if (projList.Items.Count == 0) projList.Items.Add(new ListViewItem(new[] { "(لسه مفيش مشاريع)", "", "", "", "اعمل مشروع جديد أو حط فولدر في مجلد المشاريع" }) { ForeColor = Theme.Muted, Tag = null });
            projList.EndUpdate();
        }

        async void NewProject(bool laravel)
        {
            var c = Settings.C;
            if (FolderLock.IsLocked(c.Www)) { Theme.Info(this, "الملفات مقفولة — فك القفل الأول من لوحة التحكم."); return; }
            if (laravel && (Installer.Installed(Comp.Composer).Count == 0 || c.DefaultPhp == null))
            {
                Theme.Info(this, "مشروع Laravel محتاج PHP و Composer متثبتين — ثبتهم من صفحة الإصدارات (أو التثبيت السريع).");
                return;
            }
            if (laravel && Ver.Compare(c.DefaultPhp, "8.2") < 0)
            {
                Theme.Info(this, "أحدث Laravel محتاج PHP 8.2 أو أحدث. اختار PHP أحدث كافتراضي الأول.");
                return;
            }
            string name;
            using (var d = new FieldsDialog(laravel ? "مشروع Laravel جديد" : "مشروع PHP جديد",
                "اسم المشروع بالإنجليزي (حروف صغيرة وأرقام و -). هيشتغل على http://الاسم.localhost"))
            {
                d.AddText("اسم المشروع", "", false);
                d.Validator = f =>
                {
                    string n = f.Value(0).Trim();
                    if (!Regex.IsMatch(n, @"^[a-z0-9][a-z0-9-]{0,40}$")) return "الاسم لازم يكون حروف إنجليزي صغيرة وأرقام و - بس";
                    if (Directory.Exists(Path.Combine(c.Www, n))) return "في مشروع بنفس الاسم";
                    return null;
                };
                if (d.ShowDialog(this) != DialogResult.OK) return;
                name = d.Value(0).Trim();
            }
            if (laravel)
            {
                Terminal.Open(c.Www, c.DefaultPhp, "composer create-project laravel/laravel " + name + " && echo. && echo Done! Go back to Khadem and press Refresh. && echo.");
                Log.Info("بدأ إنشاء مشروع Laravel «" + name + "» في نافذة الأوامر — لما يخلص دوس ⟳ تحديث في صفحة المشاريع");
                return;
            }
            string dir = Path.Combine(c.Www, name);
            Directory.CreateDirectory(dir);
            FileUtil.WriteUtf8NoBom(Path.Combine(dir, "index.php"),
                "<?php\n// مشروع جديد من خادم\n?><!doctype html>\n<html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title><?= htmlspecialchars('" + name + "') ?></title></head>\n" +
                "<body style=\"font-family:Segoe UI,Tahoma;padding:40px\">\n<h1>المشروع «" + name + "» شغال ✔</h1>\n<p>PHP <?= PHP_VERSION ?> — عدّل الملف ده: <code><?= __FILE__ ?></code></p>\n" +
                "<p><a href=\"?info=1\">phpinfo()</a></p>\n<?php if (isset($_GET['info'])) phpinfo(); ?>\n</body></html>\n");
            Log.Info("تم إنشاء المشروع " + name);
            RefreshProjects();
            await RunSvc(svc.RestartWebIfRunning);
        }

        async void ChooseProjectPhp()
        {
            var p = SelectedProject();
            if (p == null) return;
            var c = Settings.C;
            var installed = Installer.Installed(Comp.Php);
            if (installed.Count == 0) { Theme.Info(this, "ثبّت PHP الأول."); return; }
            string def = "الافتراضي (" + c.DefaultPhp + ")";
            using (var d = new FieldsDialog("إصدار PHP لمشروع " + p.Name, "كل مشروع ممكن يشتغل بإصدار PHP مختلف في نفس الوقت."))
            {
                var items = new List<string> { def };
                items.AddRange(installed);
                d.AddChoice("الإصدار", items, p.PhpOverride ?? def);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string v = d.Value(0);
                if (v == def) c.ProjectPhp.Remove(p.Name); else c.ProjectPhp[p.Name] = v;
            }
            try { Settings.Save(); }
            catch (Exception ex) { Theme.Error(this, "تعذر الحفظ (الملفات مقفولة؟): " + ex.Message); return; }
            Log.Info("المشروع " + p.Name + " هيشتغل بـ PHP " + (c.ProjectPhp.ContainsKey(p.Name) ? c.ProjectPhp[p.Name] : c.DefaultPhp));
            RefreshProjects();
            await RunSvc(svc.RestartWebIfRunning);
        }

        void SetupWatcher()
        {
            watchDebounce.Tick += async (s, e) =>
            {
                watchDebounce.Stop();
                if (currentPage == "projects") RefreshProjects();
                if (svc.WebRunning && !opBusy)
                {
                    Log.Info("اتغير محتوى مجلد المشاريع — تحديث المواقع...");
                    await RunSvc(svc.RestartWeb);
                }
            };
            try
            {
                watcher = new FileSystemWatcher(Settings.C.Www) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.DirectoryName };
                FileSystemEventHandler h = (s, e) => UI(() => { watchDebounce.Stop(); watchDebounce.Start(); });
                watcher.Created += h; watcher.Deleted += h;
                watcher.Renamed += (s, e) => UI(() => { watchDebounce.Stop(); watchDebounce.Start(); });
                watcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        // ============================================================== versions
        Control BuildVersions()
        {
            var title = Theme.Label("الإصدارات", Theme.H1);
            var sub = Theme.Para("نزّل أي إصدار من المصادر الرسمية مباشرة (windows.php.net، mariadb.org، mysql.com، nginx.org، phpmyadmin.net، getcomposer.org) مع التحقق من بصمة الملف لما تكون متاحة. تقدر تثبت كذا إصدار جنب بعض وتختار منهم.", 900);
            verAll = new CheckBox { Text = "عرض كل الإصدارات القديمة", AutoSize = true, Margin = new Padding(Theme.S(14), Theme.S(10), Theme.S(4), 0) };
            verAll.CheckedChanged += (s, e) => RefreshVersionList();
            verSearch = new TextBox { Width = Theme.S(130), Margin = new Padding(Theme.S(4), Theme.S(8), Theme.S(4), 0), RightToLeft = RightToLeft.No };
            verSearch.TextChanged += (s, e) => RefreshVersionList();
            var bar = Theme.Row(
                Theme.Button("⬇  تثبيت", Theme.Accent, (s, e) => InstallSelected()),
                Theme.Ghost("اجعله الافتراضي", (s, e) => SetDefaultSelected()),
                Theme.Ghost("حذف", (s, e) => RemoveSelected()),
                Theme.Ghost("⟳ تحديث القائمة من الإنترنت", (s, e) => RefreshCatalogs(true)),
                verAll, Theme.Label("بحث:", Theme.Small, Theme.Muted), verSearch);
            foreach (Control ctl in bar.Controls) if (ctl is Label) ctl.Margin = new Padding(Theme.S(4), Theme.S(11), 0, 0);

            verTabs = new TabControl { RightToLeftLayout = true, Font = Theme.Bold, Padding = new Point(Theme.S(14), Theme.S(5)) };
            foreach (var comp in Comp.All)
            {
                var page = new TabPage(Comp.Title(comp)) { BackColor = Color.White, Padding = new Padding(Theme.S(4)) };
                var lv = Theme.List("الإصدار", 120, "الفرع", 80, "الحالة", 210, "ملاحظات", 420);
                lv.Margin = new Padding(0);
                lv.DoubleClick += (s, e) => InstallSelected();
                verLists[comp] = lv;
                page.Controls.Add(lv);
                verTabs.TabPages.Add(page);
            }
            verTabs.SelectedIndexChanged += (s, e) => RefreshVersionList();
            return Theme.Page(3, title, sub, bar, verTabs);
        }

        string CurrentComp { get { return Comp.All[Math.Max(0, verTabs.SelectedIndex)]; } }

        bool IsDefault(string comp, string v)
        {
            var c = Settings.C;
            switch (comp)
            {
                case Comp.Php: return c.DefaultPhp == v;
                case Comp.Nginx: return c.ActiveNginx == v;
                case Comp.MariaDb: case Comp.MySql: return c.DbEngine == comp && c.DbVersion == v;
                default: return true;
            }
        }

        void RefreshVersionList()
        {
            string comp = CurrentComp;
            var lv = verLists[comp];
            var cat = Catalog.Cached(comp);
            var installed = Installer.Installed(comp);
            var rows = new List<PackageInfo>(cat);
            foreach (var v in installed)
                if (!rows.Any(r => r.Version == v)) rows.Add(new PackageInfo { Component = comp, Version = v, Branch = Ver.Branch(v), Label = "(مش في القائمة)" });
            rows = rows.OrderByDescending(r => r.Version, Comparer<string>.Create(Ver.Compare)).ToList();
            if (!verAll.Checked)
            {
                var latestPerBranch = new HashSet<string>(rows.GroupBy(r => r.Branch).Select(g => g.First().Version));
                rows = rows.Where(r => latestPerBranch.Contains(r.Version) || installed.Contains(r.Version)).ToList();
            }
            string q = verSearch.Text.Trim();
            if (q.Length > 0) rows = rows.Where(r => r.Version.StartsWith(q) || (r.Label ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var r in rows)
            {
                bool inst = installed.Contains(r.Version);
                string status = inst ? (IsDefault(comp, r.Version) && (comp == Comp.Php || comp == Comp.Nginx || comp == Comp.MariaDb || comp == Comp.MySql) ? "✔ متثبت — المستخدم حالياً" : "✔ متثبت") : "";
                if (!inst)
                {
                    var latest = rows.FirstOrDefault(x => x.Branch == r.Branch);
                    if (installed.Any(iv => Ver.Branch(iv) == r.Branch && Ver.Compare(iv, r.Version) < 0)) status = "⬆ تحديث متاح";
                }
                string vcProblem = VcRuntime.Problem(r);
                var it = Theme.Item(r, r.Version, r.Branch, status, (r.Label ?? "") + (vcProblem != null ? "  ·  ⚠ " + vcProblem : ""));
                if (inst) { it.ForeColor = Theme.Green; if (status.Contains("حالياً")) it.Font = Theme.Bold; }
                else if (status.Length > 0) it.ForeColor = Theme.Amber;
                lv.Items.Add(it);
            }
            if (rows.Count == 0)
                lv.Items.Add(new ListViewItem(new[] { "", "", cat.Count == 0 ? "دوس «تحديث القائمة من الإنترنت»" : "مفيش نتايج", "" }) { ForeColor = Theme.Muted });
            lv.EndUpdate();
        }

        PackageInfo SelectedPackage()
        {
            var lv = verLists[CurrentComp];
            if (lv.SelectedItems.Count == 0 || lv.SelectedItems[0].Tag == null) { Theme.Info(this, "اختار إصدار من القائمة الأول."); return null; }
            return (PackageInfo)lv.SelectedItems[0].Tag;
        }

        void RefreshCatalogs(bool showErrors)
        {
            var _ = RunOp("جلب قوائم الإصدارات من الإنترنت...", async (p, ct) =>
            {
                var errors = new List<string>();
                var tasks = Comp.All.Select(async comp =>
                {
                    try { await Catalog.Fetch(comp, ct); }
                    catch (Exception ex) { lock (errors) errors.Add(Comp.Title(comp) + ": " + ex.Message); }
                }).ToList();
                await Task.WhenAll(tasks);
                Log.Info("تم تحديث قوائم الإصدارات" + (errors.Count > 0 ? " (مع مشاكل في: " + string.Join("، ", errors) + ")" : ""));
                if (errors.Count > 0 && showErrors && errors.Count == Comp.All.Length) throw new Exception("مفيش اتصال بالإنترنت؟\n" + string.Join("\n", errors));
            });
        }

        async void InstallSelected()
        {
            var pkg = SelectedPackage();
            if (pkg == null) return;
            if (pkg.Url == null) { Theme.Info(this, "الإصدار ده مش في القائمة الأونلاين. حدّث القائمة الأول."); return; }
            if (Installer.IsInstalled(pkg.Component, pkg.Version) && pkg.Component != Comp.Pma && pkg.Component != Comp.Composer)
            { Theme.Info(this, "الإصدار ده متثبت بالفعل."); return; }
            if (pkg.Component == Comp.Pma && Installer.Installed(Comp.Php).Count > 0 && !Installer.Installed(Comp.Php).Any(v => Ver.Satisfies(v, pkg.Requires)))
                Log.Warn("phpMyAdmin " + pkg.Version + " بيحتاج PHP " + pkg.Requires + " — ممكن يظهر تحذيرات مع إصدارات PHP الأحدث.");
            if (pkg.Component == Comp.MySql) Log.Info("ملحوظة: ملف MySQL كبير (حوالي 250-300MB).");
            if (opBusy) { Theme.Info(this, "في عملية شغالة دلوقتي — استنى لما تخلص."); return; }
            string vc = VcRuntime.Problem(pkg);
            bool autoVc = VcRedist.NeededFor(new[] { pkg });
            // very old PHP (Visual C++ 2008/2012) can't be fixed automatically: only a link
            if (vc != null && !autoVc && !Theme.Confirm(this, "PHP " + pkg.Version + " " + vc + " علشان يشتغل على جهازك.\nتقدر تثبته دلوقتي وبعدين تثبّت Visual C++ القديم من:\n" + VcRuntime.OldRuntimesPage + "\n\nأكمل التثبيت؟")) return;
            await EnsureVcFor(new[] { pkg });
            await RunOp("تثبيت " + Comp.Title(pkg.Component) + " " + pkg.Version, (p, ct) => Installer.Install(pkg, p, ct));
        }

        async void SetDefaultSelected()
        {
            var pkg = SelectedPackage();
            if (pkg == null) return;
            if (!Installer.IsInstalled(pkg.Component, pkg.Version)) { Theme.Info(this, "ثبّت الإصدار ده الأول."); return; }
            var c = Settings.C;
            switch (pkg.Component)
            {
                case Comp.Php:
                    c.DefaultPhp = pkg.Version; Settings.Save(); Log.Info("PHP الافتراضي بقى " + pkg.Version);
                    if (svc.WebRunning) await RunSvc(svc.RestartWeb);
                    break;
                case Comp.Nginx:
                    c.ActiveNginx = pkg.Version; Settings.Save(); Log.Info("Nginx المستخدم بقى " + pkg.Version);
                    if (svc.WebRunning) await RunSvc(svc.RestartWeb);
                    break;
                case Comp.MariaDb:
                case Comp.MySql:
                    {
                        bool running = svc.DbRunning;
                        await RunSvc(async () =>
                        {
                            if (running) await svc.StopDb();
                            c.DbEngine = pkg.Component; c.DbVersion = pkg.Version; Settings.Save();
                            Log.Info("قاعدة البيانات المستخدمة بقت " + DbLabel(pkg.Component, pkg.Version));
                            if (running) await svc.StartDb();
                        });
                        break;
                    }
                default:
                    Theme.Info(this, "ده مكوّن واحد بس، مفيش افتراضي ليه.");
                    break;
            }
            RefreshVersionList();
        }

        void RemoveSelected()
        {
            var pkg = SelectedPackage();
            if (pkg == null) return;
            if (!Installer.IsInstalled(pkg.Component, pkg.Version)) { Theme.Info(this, "الإصدار ده مش متثبت."); return; }
            if (!Authorize("اكتب كلمة المرور علشان تحذف " + Comp.Title(pkg.Component) + " " + pkg.Version)) return;
            if (!Theme.Confirm(this, "حذف " + Comp.Title(pkg.Component) + " " + pkg.Version + "؟" +
                ((pkg.Component == Comp.MariaDb || pkg.Component == Comp.MySql) ? "\n\nقواعد البيانات نفسها مش هتتمسح (موجودة في مجلد data)." : ""))) return;
            var c = Settings.C;
            var _ = RunOp("حذف " + Comp.Title(pkg.Component) + " " + pkg.Version, async (p, ct) =>
            {
                bool webWas = svc.WebRunning;
                if (pkg.Component == Comp.Php || (pkg.Component == Comp.Nginx && c.ActiveNginx == pkg.Version))
                    if (webWas) await Task.Run(() => svc.StopWeb());
                if ((pkg.Component == Comp.MariaDb || pkg.Component == Comp.MySql) && c.DbEngine == pkg.Component && c.DbVersion == pkg.Version && svc.DbRunning)
                    await Task.Run(() => svc.StopDb());
                await Task.Run(() => Installer.Uninstall(pkg.Component, pkg.Version));
                if (webWas && !svc.WebRunning && Installer.Installed(Comp.Nginx).Count > 0) await Task.Run(() => svc.StartWeb());
            });
        }

        /// One click: newest stable PHP, Nginx, MariaDB, MySQL, phpMyAdmin, Composer — installed, made current, started.
        async void InstallLatestAll()
        {
            if (opBusy) { Theme.Info(this, "في عملية شغالة دلوقتي — استنى لما تخلص."); return; }
            List<Installer.LatestItem> plan = null;
            await RunOp("جلب أحدث الإصدارات من الإنترنت...", async (p, ct) =>
            {
                var errors = new List<string>();
                await Task.WhenAll(Installer.LatestOrder.Select(async comp =>
                {
                    try { await Catalog.Fetch(comp, ct); }
                    catch (Exception ex) { lock (errors) errors.Add(Comp.Title(comp) + ": " + ex.Message); }
                }));
                if (errors.Count > 0) Log.Warn("تعذر جلب قوائم: " + string.Join("، ", errors));
                plan = Installer.LatestPlan();
                if (plan.Count == 0) throw new Exception("مقدرتش أجيب قوائم الإصدارات — اتأكد من الاتصال بالإنترنت.\n\n" + string.Join("\n", errors));
            });
            if (plan == null || plan.Count == 0) return;

            bool removeOld;
            using (var d = new LatestDialog(plan))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                removeOld = d.RemoveOld;
            }
            Log.Info("تثبيت أحدث الإصدارات: " + string.Join("، ", plan.Where(i => i.Selected && !i.AlreadyInstalled).Select(i => Comp.Title(i.Component) + " " + i.Package.Version)));
            await EnsureVcFor(plan.Where(i => i.Selected && !i.AlreadyInstalled).Select(i => i.Package));
            List<string> problems = null;
            await RunOp("تثبيت أحدث الإصدارات", async (p, ct) => { problems = await Installer.InstallLatest(plan, removeOld, p, ct); });
            try { InstallInfo.UpdateSize(Paths.Root); } catch { }
            svc.LastWarning = null;
            if (problems == null) return;   // cancelled or failed (already shown)
            if (problems.Count == 0)
                Theme.Info(this, "✔ تم تثبيت أحدث إصدار من كل حاجة" + (svc.WebRunning ? " والسيرفر شغال." : ".") +
                                 "\n\nحط مشاريعك في مجلد المشاريع وافتح " + Theme.Ltr(BaseUrl()));
            else
            {
                string all = string.Join("\n\n", problems);
                if (all.Contains(VcRuntime.DownloadUrl)) OfferVc("خلص التثبيت مع مشكلة:\n\n" + all);
                else Theme.Error(this, "خلص التثبيت مع مشاكل:\n\n" + all);
            }
        }

        void UninstallApp()
        {
            if (!File.Exists(Paths.Exe)) { Theme.Info(this, "النسخة دي مش متثبتة بالطريقة العادية — امسح فولدرها بنفسك."); return; }
            if (!Theme.Confirm(this, "عايز تحذف خادم من الجهاز؟\nهيتسألك عن كلمة المرور وهل تحتفظ بمشاريعك وقواعد البيانات.")) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Paths.Exe, "--uninstall") { UseShellExecute = false }); }
            catch (Exception ex) { Theme.Error(this, ex.Message); }
        }

        // ================================================================ updates
        Control BuildUpdates()
        {
            var title = Theme.Label("التحديثات", Theme.H1);
            var sub = Theme.Para(Theme.Digits("بيدور على تحديثات الأمان والإصلاحات لكل إصدار متثبت عندك (مثلاً PHP 8.3.10 ← 8.3.14) وكمان لو نزل إصدار رئيسي جديد. التحديث بينقل المشاريع والإعدادات للإصدار الجديد تلقائياً."), 900);
            updLast = Theme.Label("", Theme.Small, Theme.Muted);
            updLast.Margin = new Padding(Theme.S(10), Theme.S(12), 0, 0);
            var top = Theme.Row(Theme.Button("⟳  البحث عن تحديثات الآن", Theme.Accent, (s, e) => CheckUpdates(true)),
                                Theme.Button("⬇  تثبيت أحدث إصدار من كل حاجة", Theme.Green, (s, e) => InstallLatestAll()), updLast);
            updList = Theme.List("المكوّن", 130, "الإصدار الحالي", 130, "الإصدار الجديد", 130, "النوع", 380);
            updRemoveOld = new CheckBox { Text = "احذف الإصدار القديم بعد التحديث", AutoSize = true, Margin = new Padding(Theme.S(14), Theme.S(10), 0, 0) };
            updRemoveOld.CheckedChanged += (s, e) => { if (Settings.C.RemoveOldAfterUpdate != updRemoveOld.Checked) { Settings.C.RemoveOldAfterUpdate = updRemoveOld.Checked; TrySave(); } };
            var bottom = Theme.Row(
                Theme.Button("تحديث المحدد", Theme.Green, (s, e) => ApplyUpdates(true)),
                Theme.Ghost("تحديث الكل", (s, e) => ApplyUpdates(false)),
                updRemoveOld);
            return Theme.Page(3, title, sub, top, updList, bottom);
        }

        void RefreshUpdatesList()
        {
            var c = Settings.C;
            updRemoveOld.Checked = c.RemoveOldAfterUpdate;
            updLast.Text = string.IsNullOrEmpty(c.LastUpdateCheck) ? "لسه مدورتش على تحديثات" : Theme.Digits("آخر بحث: " + c.LastUpdateCheck);
            updates = Installer.FindUpdates();
            updList.BeginUpdate();
            updList.Items.Clear();
            foreach (var u in updates)
            {
                var it = Theme.Item(u, Comp.Title(u.Component), u.From, u.To, u.Kind);
                it.ForeColor = u.NewBranch ? Theme.Accent : Theme.Amber;
                updList.Items.Add(it);
            }
            if (updates.Count == 0) updList.Items.Add(new ListViewItem(new[] { "", "", "", "✔ كل حاجة محدّثة (حسب آخر قائمة)" }) { ForeColor = Theme.Green });
            updList.EndUpdate();
            nav["updates"].Text = "   التحديثات" + (updates.Count(u => !u.NewBranch) > 0 ? "  (" + updates.Count(u => !u.NewBranch) + ")" : "");
        }

        void CheckUpdates(bool interactive)
        {
            var _ = RunOp("البحث عن تحديثات...", async (p, ct) =>
            {
                var failed = new List<string>();
                await Task.WhenAll(Comp.All.Where(comp => Installer.Installed(comp).Count > 0 || interactive).Select(async comp =>
                {
                    try { await Catalog.Fetch(comp, ct); } catch { lock (failed) failed.Add(Comp.Title(comp)); }
                }));
                Settings.C.LastUpdateCheck = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                TrySave();
                var found = Installer.FindUpdates();
                int fixes = found.Count(u => !u.NewBranch);
                Log.Info(fixes > 0 ? "لقيت " + fixes + " تحديث متاح ⬆" : "كل الإصدارات المتثبتة محدّثة ✔");
                if (failed.Count > 0) Log.Warn("تعذر الوصول لقوائم: " + string.Join("، ", failed));
                if (!interactive && fixes > 0 && tray != null)
                    tray.ShowBalloonTip(5000, "خادم", "فيه " + fixes + " تحديث متاح — افتح صفحة التحديثات", ToolTipIcon.Info);
            }, !interactive);
        }

        void ApplyUpdates(bool selectedOnly)
        {
            var list = selectedOnly
                ? updList.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag as Installer.UpdateItem).Where(u => u != null).ToList()
                : updates.Where(u => !u.NewBranch).ToList();
            if (list.Count == 0) { Theme.Info(this, selectedOnly ? "اختار تحديث من القائمة الأول." : "مفيش تحديثات."); return; }
            var _ = RunOp("تطبيق التحديثات...", async (p, ct) =>
            {
                foreach (var u in list)
                {
                    Log.Info((u.NewBranch ? "تثبيت " : "تحديث ") + Comp.Title(u.Component) + " " + u.From + " ← " + u.To);
                    await Installer.ApplyUpdate(u, p, ct);
                }
            });
        }

        // =============================================================== settings
        Control BuildSettings()
        {
            var title = Theme.Label("الإعدادات والأمان", Theme.H1);
            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, Theme.S(6), 0, 0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.S(260)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Action<string, Control> row = (label, ctl) =>
            {
                var l = Theme.Label(label, Theme.Bold);
                l.Margin = new Padding(Theme.S(4), Theme.S(9), Theme.S(4), Theme.S(4));
                grid.Controls.Add(l);
                ctl.Margin = new Padding(Theme.S(4), Theme.S(5), Theme.S(4), Theme.S(4));
                grid.Controls.Add(ctl);
            };
            setHttp = new NumericUpDown { Minimum = 1, Maximum = 65535, Width = Theme.S(120), RightToLeft = RightToLeft.No };
            setDb = new NumericUpDown { Minimum = 1, Maximum = 65535, Width = Theme.S(120), RightToLeft = RightToLeft.No };
            setWorkers = new NumericUpDown { Minimum = 1, Maximum = 16, Width = Theme.S(120), RightToLeft = RightToLeft.No };
            setTz = new TextBox { Width = Theme.S(260), RightToLeft = RightToLeft.No };
            setWww = new TextBox { Width = Theme.S(420), RightToLeft = RightToLeft.No };
            setWritable = new TextBox { Width = Theme.S(480), RightToLeft = RightToLeft.No };
            var browse = Theme.Ghost("اختيار...", (s, e) =>
            {
                using (var fb = new FolderBrowserDialog { SelectedPath = setWww.Text, Description = "اختار مجلد المشاريع (مسار بحروف إنجليزي)" })
                    if (fb.ShowDialog(this) == DialogResult.OK) setWww.Text = fb.SelectedPath;
            });
            row("منفذ الويب (HTTP)", setHttp);
            row("منفذ قاعدة البيانات", setDb);
            row("عدد عمليات PHP لكل إصدار", setWorkers);
            row("المنطقة الزمنية لـ PHP", setTz);
            var wwwRow = Theme.Row(setWww, browse);
            wwwRow.Margin = new Padding(0);
            row("مجلد المشاريع", wwwRow);
            row("مجلدات مسموح الكتابة فيها وقت القفل", setWritable);

            setAuto = new CheckBox { Text = "شغّل الخدمات تلقائياً لما البرنامج يفتح", AutoSize = true };
            setWin = new CheckBox { Text = "شغّل البرنامج مع الويندوز (في الخلفية جنب الساعة — السيرفر شغال)", AutoSize = true };
            setAskPw = new CheckBox { Text = "اطلب كلمة المرور لما البرنامج يتفتح", AutoSize = true };
            setLockOnLock = new CheckBox { Text = "اقفل الملفات تلقائياً لما أقفل البرنامج أو أخرج منه", AutoSize = true };
            setAutoUpd = new CheckBox { Text = "دوّر على تحديثات تلقائياً (مرة كل يوم)", AutoSize = true };
            setTray = new CheckBox { Text = "زر الإغلاق (X) يخفي البرنامج جنب الساعة بدل ما يقفله", AutoSize = true };
            new ToolTip().SetToolTip(setAskPw, "لو شلت العلامة البرنامج هيفتح على طول من غير كلمة مرور، بس فك قفل الملفات وحفظ الإعدادات وحذف الإصدارات هيفضلوا محتاجين كلمة المرور.");
            var checks = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            checks.Controls.AddRange(new Control[] { setAuto, setWin, setAskPw, setLockOnLock, setAutoUpd, setTray });
            row("السلوك", checks);

            var save = Theme.Row(Theme.Button("حفظ الإعدادات", Theme.Green, (s, e) => SaveSettingsPage()));

            var secTitle = Theme.Label("الأمان وكلمات المرور", Theme.H2);
            secTitle.Margin = new Padding(0, Theme.S(18), 0, Theme.S(4));
            var secBtns = Theme.Row(
                Theme.Button("تغيير كلمة مرور البرنامج", Theme.Dark, (s, e) => ChangeMasterPassword()),
                Theme.Ghost("تغيير كلمة مرور root لقاعدة البيانات", (s, e) => ChangeDbPassword()),
                Theme.Ghost("فتح مجلد السجلات", (s, e) => ProcUtil.OpenFolder(Paths.Logs)),
                Theme.Ghost("فتح مجلد البرنامج", (s, e) => ProcUtil.OpenFolder(Paths.Root)));
            var secNote = Theme.Para("• كلمة مرور البرنامج محفوظة كبصمة PBKDF2-SHA256 (مش النص نفسه)، وكلمة مرور قاعدة البيانات مشفرة بـ Windows DPAPI لحسابك بس.\n" +
                                     "• السيرفر بيسمع على 127.0.0.1 بس — يعني محدش على الشبكة يقدر يفتح مواقعك أو قاعدة البيانات.\n" +
                                     "• القفل بيمنع أي تعديل أو فتح عادي للملفات. لكن حد عنده خبرة تقنية وصلاحيات Administrator (أو بيستخدم حسابك ويعرف يكتب سكربتات) يقدر يتحايل عليه — لحماية كاملة من سرقة الجهاز فعّل BitLocker.", 900);

            var hideTitle = Theme.Label("منع فتح ونسخ المشاريع", Theme.H2);
            hideTitle.Margin = new Padding(0, Theme.S(18), 0, Theme.S(4));
            hideStatus = Theme.Para("", 900);
            hideBtn = Theme.Button("", Theme.Dark, (s, e) => ToggleHideMode());
            var hideBtns = Theme.Row(hideBtn);

            var appTitle = Theme.Label("البرنامج", Theme.H2);
            appTitle.Margin = new Padding(0, Theme.S(18), 0, Theme.S(4));
            var appInfo = Theme.Para(Theme.Digits("خادم " + AppInfo.Version + " — متثبت في: ") + Theme.Ltr(Paths.Root ?? "") +
                                     "\nعلشان تحدّث البرنامج نفسه: شغّل ملف الإصدار الجديد وهيسألك تحدّث النسخة المتثبتة. وتقدر تحذفه من هنا أو من «التطبيقات» في إعدادات الويندوز.", 900);
            var appBtns = Theme.Row(Theme.Ghost("🗑  حذف البرنامج من الجهاز", (s, e) => UninstallApp()));
            return Theme.Page(-1, title, grid, save, secTitle, secBtns, secNote, hideTitle, hideStatus, hideBtns, appTitle, appInfo, appBtns);
        }

        void RefreshHideStatus()
        {
            var c = Settings.C;
            bool on = c.HideProjects && ServerAccount.Ready;
            if (on)
            {
                hideStatus.Text = "🛡  مفعّل — السيرفر شغال بحساب ويندوز مخفي (" + ServerAccount.Name + ").\n" +
                                  "وقت القفل: ملفات مشاريعك مش بتتفتح ولا بتتنسخ ولا بتتعدّل من حسابك ولا من أي حساب تاني — بتظهر أسماء المشاريع بس، والمواقع وقاعدة البيانات شغالين عادي.\n" +
                                  "علشان تعدّل الكود أو تشغّل artisan و composer: فك القفل بكلمة المرور، ولما تقفل البرنامج بيتقفل تاني.";
                hideStatus.ForeColor = Theme.Green;
                hideBtn.Text = "إلغاء منع الفتح والنسخ";
                hideBtn.BackColor = Theme.Gray;
            }
            else
            {
                string place = ServerAccount.PlaceProblem();
                hideStatus.Text = (c.HideProjects ? "⚠  كان مفعّل بس حساب السيرفر المخفي مش موجود على الويندوز — فعّله تاني.\n" : "مش مفعّل — القفل بيمنع التعديل بس، لكن ملفات المشاريع ممكن تتفتح وتتنسخ.\n") +
                                  "لما تفعّله: هعمل حساب ويندوز مخفي مخصوص للسيرفر، ووقت القفل محدش يقدر يفتح أو ينسخ ملفات مشاريعك (حتى من حسابك). الويندوز هيطلب موافقتك مرة واحدة." +
                                  (place != null ? "\n⚠ " + place : "");
                hideStatus.ForeColor = c.HideProjects || place != null ? Theme.Amber : Theme.Muted;
                hideBtn.Text = "🛡  تفعيل منع الفتح والنسخ";
                hideBtn.BackColor = Theme.Accent;
            }
        }

        async void ToggleHideMode()
        {
            if (opBusy) { Theme.Info(this, "في عملية شغالة دلوقتي — استنى لما تخلص."); return; }
            bool on = Settings.C.HideProjects && ServerAccount.Ready;
            if (on)
            {
                if (!LoginForm.Ask(this, "اكتب كلمة المرور علشان تلغي منع فتح ونسخ المشاريع")) return;
                PasswordEntered = true;
                if (!Theme.Confirm(this, "بعد الإلغاء: القفل هيمنع التعديل بس، وملفات المشاريع هتتفتح وتتنسخ عادي.\nالسيرفر هيقف ثواني ويرجع يشتغل بحسابك.\n\nنكمل؟")) return;
                await RunOp("إلغاء منع فتح ونسخ المشاريع...", (p, ct) => ServerAccount.Disable(p.Status));
            }
            else
            {
                string place = ServerAccount.PlaceProblem();
                if (place != null) { Theme.Error(this, place); return; }
                if (!Authorize("اكتب كلمة المرور علشان تفعّل منع فتح ونسخ المشاريع")) return;
                if (!Theme.Confirm(this, "هعمل حساب ويندوز مخفي مخصوص للسيرفر (" + ServerAccount.Name + ") والسيرفر هيشتغل بيه.\n" +
                                         "وقت قفل الملفات: ملفات مشاريعك مش هتتفتح ولا تتنسخ ولا تتعدّل من حسابك ولا من أي حساب تاني — بتظهر أسماء المشاريع بس، والمواقع شغالة عادي.\n\n" +
                                         "الويندوز هيطلب موافقتك مرة واحدة — اضغط «نعم».\nالسيرفر هيقف ثواني ويرجع يشتغل.\n\nنكمل؟")) return;
                await RunOp("تفعيل منع فتح ونسخ المشاريع...", (p, ct) => ServerAccount.Enable(p.Status));
            }
            RefreshHideStatus();
            RefreshProjects();
        }

        void LoadSettingsPage()
        {
            var c = Settings.C;
            setHttp.Value = c.HttpPort; setDb.Value = c.DbPort; setWorkers.Value = Math.Max(1, Math.Min(16, c.PhpWorkers));
            setTz.Text = c.Timezone; setWww.Text = c.Www; setWritable.Text = c.WritableDirs;
            setAuto.Checked = c.AutoStartServices; setWin.Checked = c.StartWithWindows; setLockOnLock.Checked = c.LockFilesWhenAppLocks;
            setAutoUpd.Checked = c.AutoCheckUpdates; setTray.Checked = c.MinimizeToTray; setAskPw.Checked = c.AskPasswordOnOpen;
            RefreshHideStatus();
        }

        async void SaveSettingsPage()
        {
            var c = Settings.C;
            if (!Authorize("اكتب كلمة المرور علشان تحفظ الإعدادات")) return;
            string www = setWww.Text.Trim();
            if (!Paths.IsAscii(www)) { Theme.Error(this, "مسار مجلد المشاريع لازم يكون بحروف إنجليزي بس (Nginx مش بيدعم الحروف العربي في المسارات)."); return; }
            if ((int)setHttp.Value == (int)setDb.Value) { Theme.Error(this, "منفذ الويب ومنفذ قاعدة البيانات لازم يكونوا مختلفين."); return; }
            if (!string.Equals(www.TrimEnd('\\'), c.Www.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && FolderLock.IsLocked(c.Www))
            { Theme.Error(this, "فك قفل الملفات الأول قبل ما تغيّر مجلد المشاريع."); return; }
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (ServerAccount.Active && !string.IsNullOrEmpty(profile) && Paths.IsInside(www, profile))
            { Theme.Error(this, "طول ما «منع فتح ونسخ المشاريع» مفعّل، مجلد المشاريع لازم يكون برا فولدر المستخدم (زي C:\\Khadem\\www) — الحساب المخفي مش بيقدر يوصل جوه فولدر المستخدم."); return; }
            bool restartWeb = c.HttpPort != (int)setHttp.Value || c.PhpWorkers != (int)setWorkers.Value || c.Timezone != setTz.Text.Trim() || !string.Equals(www, c.Www, StringComparison.OrdinalIgnoreCase);
            bool restartDb = c.DbPort != (int)setDb.Value;
            c.HttpPort = (int)setHttp.Value; c.DbPort = (int)setDb.Value; c.PhpWorkers = (int)setWorkers.Value;
            c.Timezone = setTz.Text.Trim().Length == 0 ? "UTC" : setTz.Text.Trim();
            c.WwwPath = string.Equals(www.TrimEnd('\\'), Paths.DefaultWww, StringComparison.OrdinalIgnoreCase) ? null : www;
            c.WritableDirs = setWritable.Text.Trim();
            c.AutoStartServices = setAuto.Checked; c.LockFilesWhenAppLocks = setLockOnLock.Checked;
            c.AutoCheckUpdates = setAutoUpd.Checked; c.MinimizeToTray = setTray.Checked;
            c.StartWithWindows = setWin.Checked;
            if (c.AskPasswordOnOpen != setAskPw.Checked)
                Log.Info(setAskPw.Checked ? "البرنامج هيطلب كلمة المرور كل ما يتفتح" : "البرنامج هيفتح من غير كلمة مرور — فك القفل والإعدادات لسه محتاجين كلمة المرور");
            c.AskPasswordOnOpen = setAskPw.Checked;
            try
            {
                if (!Directory.Exists(c.Www))
                    using (AppLock.Open(Paths.Root)) Directory.CreateDirectory(c.Www);
                // a new projects folder: the hidden server account needs access to it too
                if (ServerAccount.Active && ServerAccount.Ready && !Projects.Hidden) HiddenLock.Prepare(c.Www, ServerAccount.Sid);
                AutoStart.Apply(c.StartWithWindows);
                Settings.Save();
                ConfigGen.WritePmaConfig();
            }
            catch (Exception ex) { Theme.Error(this, "تعذر الحفظ: " + ex.Message); return; }
            Log.Info("تم حفظ الإعدادات");
            if (watcher != null) { watcher.Dispose(); watcher = null; }
            SetupWatcher();
            if (restartWeb && svc.WebRunning) await RunSvc(svc.RestartWeb);
            if (restartDb && svc.DbRunning) await RunSvc(async () => { await svc.StopDb(); await svc.StartDb(); });
            RefreshDashboard();
        }

        void ChangeMasterPassword()
        {
            using (var d = new FieldsDialog("تغيير كلمة مرور البرنامج", null))
            {
                d.AddText("كلمة المرور الحالية", "", true);
                d.AddText("كلمة المرور الجديدة (6 حروف على الأقل)", "", true);
                d.AddText("تأكيد كلمة المرور الجديدة", "", true);
                d.Validator = f =>
                {
                    if (!PasswordUtil.Verify(Settings.C, f.Value(0))) return "كلمة المرور الحالية غلط";
                    if (f.Value(1).Length < 6) return "كلمة المرور الجديدة قصيرة";
                    if (f.Value(1) != f.Value(2)) return "التأكيد مش مطابق";
                    return null;
                };
                if (d.ShowDialog(this) != DialogResult.OK) return;
                PasswordUtil.Set(Settings.C, d.Value(1));
            }
            if (TrySave()) { Log.Info("تم تغيير كلمة مرور البرنامج"); Theme.Info(this, "تم تغيير كلمة المرور ✔"); }
        }

        async void ChangeDbPassword()
        {
            if (!svc.DbRunning) { Theme.Info(this, "شغّل قاعدة البيانات الأول."); return; }
            if (!Authorize("اكتب كلمة مرور البرنامج علشان تغيّر كلمة مرور قاعدة البيانات")) return;
            string newPw;
            using (var d = new FieldsDialog("كلمة مرور root لقاعدة البيانات", "هتستخدمها في phpMyAdmin وفي ملف .env بتاع Laravel (DB_PASSWORD). سيبها فاضية لو عايز root من غير كلمة مرور."))
            {
                d.AddText("كلمة المرور الجديدة", "", true);
                d.AddText("تأكيدها", "", true);
                d.Validator = f => f.Value(0) != f.Value(1) ? "التأكيد مش مطابق" : null;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                newPw = d.Value(0);
            }
            string old = Settings.C.DbRootPassword;
            await RunSvc(() => svc.SetRootPassword(old, newPw));
            RefreshDashboard();
        }

        bool TrySave()
        {
            try { Settings.Save(); return true; }
            catch (Exception ex) { Log.Error("تعذر حفظ الإعدادات: " + ex.Message); return false; }
        }

        // ============================================================ operations
        Task RunOp(string title, Func<OpProgress, CancellationToken, Task> work, bool quiet = false)
        {
            if (opBusy)
            {
                if (!quiet) Theme.Info(this, "في عملية شغالة دلوقتي — استنى لما تخلص.");
                return Task.FromResult(0);
            }
            return RunOpCore(title, work, quiet);
        }

        async Task RunOpCore(string title, Func<OpProgress, CancellationToken, Task> work, bool quiet)
        {
            opBusy = true;
            opCts = new CancellationTokenSource();
            opLabel.Text = title;
            opBar.Style = ProgressBarStyle.Marquee;
            opPanel.Visible = true;
            var prog = new OpProgress
            {
                Status = s => UI(() => opLabel.Text = s),
                Percent = v => UI(() =>
                {
                    if (v < 0) opBar.Style = ProgressBarStyle.Marquee;
                    else { opBar.Style = ProgressBarStyle.Continuous; opBar.Value = Math.Max(0, Math.Min(100, (int)v)); }
                })
            };
            try { await work(prog, opCts.Token); }
            catch (OperationCanceledException) { Log.Warn("اتلغت العملية: " + title); }
            catch (Exception ex)
            {
                Log.Error(ex.Message);
                if (!quiet) Theme.Error(this, ex.Message);
            }
            finally
            {
                opBusy = false;
                opPanel.Visible = false;
                RefreshDashboard();
                if (currentPage == "versions") RefreshVersionList();
                if (currentPage == "updates") RefreshUpdatesList();
                if (currentPage == "projects") RefreshProjects();
            }
        }

        // ================================================================= tray
        void SetupTray()
        {
            var menu = new ContextMenuStrip { RightToLeft = RightToLeft.Yes };
            menu.Items.Add("فتح خادم", null, (s, e) => ShowFromTray());
            menu.Items.Add("فتح localhost", null, (s, e) => ProcUtil.OpenUrl(BaseUrl()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("تشغيل الكل", null, async (s, e) => await RunSvc(svc.StartAll));
            menu.Items.Add("إيقاف الكل", null, async (s, e) => await RunSvc(svc.StopAll));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("خروج", null, (s, e) => { if (Visible || !Settings.C.AskPasswordOnOpen || LoginForm.Ask(null, "اكتب كلمة المرور علشان تقفل السيرفر وتخرج")) ExitApp(); });
            tray = new NotifyIcon { Icon = Theme.AppIcon, Text = "خادم", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => ShowFromTray();
        }

        public void ShowFromTray()
        {
            if (Visible && WindowState != FormWindowState.Minimized) { Activate(); return; }
            if (!Visible && Settings.C.AskPasswordOnOpen)
            {
                if (!LoginForm.Ask(null, "البرنامج مقفول — اكتب كلمة المرور")) return;
                PasswordEntered = true;
            }
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            RefreshDashboard();
        }

        void LockApp()
        {
            Hide();
            PasswordEntered = false;
            if (Settings.C.LockFilesWhenAppLocks && !AppLock.FullyLocked)
                Task.Run(() => { try { LockFiles(); } catch (Exception ex) { Log.Error("تعذر قفل الملفات: " + ex.Message); } });
            tray.ShowBalloonTip(3000, "خادم", Settings.C.AskPasswordOnOpen ? "البرنامج اتقفل والسيرفر لسه شغال. افتحه من الأيقونة دي بكلمة المرور."
                                                                         : "البرنامج اتقفل والسيرفر لسه شغال. افتحه من الأيقونة دي.", ToolTipIcon.Info);
        }

        /// another Khadem process (update / uninstall) asked this one to stop and exit
        public void QuitRequested()
        {
            Log.Info("طلب إغلاق من نسخة تانية (تحديث أو حذف البرنامج)");
            if (opCts != null) try { opCts.Cancel(); } catch { }
            ExitApp();
        }

        async void ExitApp()
        {
            if (exiting) return;
            exiting = true;
            Hide();
            tray.Text = "خادم — جاري الإيقاف...";
            try { await svc.StopAll(); } catch { }
            if (Settings.C.LockFilesWhenAppLocks && !AppLock.FullyLocked)
            {
                try { await Task.Run(() => LockFiles()); } catch { }
            }
            tray.Visible = false;
            tray.Dispose();
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (Settings.C.MinimizeToTray)
                {
                    Hide();
                    tray.ShowBalloonTip(3000, "خادم", "البرنامج لسه شغال هنا. علشان تقفله خالص اختار «خروج».", ToolTipIcon.Info);
                }
                else ExitApp();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void SetVisibleCore(bool value)
        {
            if (startHidden && !IsHandleCreated)
            {
                CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            handleReady = true;
            BeginInvoke(new Action(Startup));
        }

        bool started;
        async void Startup()
        {
            if (started) return;
            started = true;
            var c = Settings.C;
            Log.Info("أهلاً بيك في خادم " + AppInfo.Version + " — مجلد البرنامج: " + Paths.Root);
            if (!Paths.IsAscii(Paths.Root)) Log.Warn("مسار البرنامج فيه حروف غير إنجليزية — انقله لمسار زي C:\\Khadem علشان Nginx و MySQL يشتغلوا.");
            int orphans = ProcUtil.KillOrphans();
            if (orphans > 0) Log.Info("تم قفل " + orphans + " عملية قديمة كانت مفتوحة من تشغيل سابق");
            RefreshDashboard();

            if (snapDir != null) { await Snapshots(); return; }

            if (c.StartWithWindows) { try { AutoStart.Apply(true); } catch { } }   // follows the exe if the folder was moved
            if (startHidden) Log.Info("اشتغل تلقائياً مع الويندوز — افتح الواجهة من الأيقونة جنب الساعة");
            if (c.HideProjects && !ServerAccount.Ready)
                Log.Warn("«منع فتح ونسخ المشاريع» متفعّل بس حساب السيرفر المخفي (" + ServerAccount.Name + ") مش موجود على الويندوز — فعّله تاني من «الإعدادات والأمان».");
            // locked earlier (or by an older version that locked only some folders): make sure everything is covered
            if (c.FilesLocked && !AppLock.FullyLocked)
            {
                try { await Task.Run(() => AppLock.LockAll()); } catch (Exception ex) { Log.Warn("تعذر قفل الملفات: " + ex.Message); }
                RefreshDashboard();
            }
            bool ready = Installer.Installed(Comp.Nginx).Count > 0 || (c.DbEngine != null);
            if ((c.AutoStartServices || startHidden) && ready)
            {
                try { await Task.Run(() => svc.StartAll()); } catch { }
                RefreshDashboard();
            }
            if (installLatestNow) { InstallLatestAll(); return; }
            if (Catalog.Cached(Comp.Php).Count == 0 && Installer.Installed(Comp.Php).Count == 0) RefreshCatalogs(false);
            else if (c.AutoCheckUpdates)
            {
                DateTime last;
                if (!DateTime.TryParse(c.LastUpdateCheck, out last) || (DateTime.Now - last).TotalHours > 24) CheckUpdates(false);
                else RefreshUpdatesList();
            }
        }

        // developer helper: capture each page to PNG (used to check the layout)
        async Task Snapshots()
        {
            Directory.CreateDirectory(snapDir);
            TopMost = true;
            foreach (var key in new[] { "dash", "projects", "versions", "updates", "settings" })
            {
                ShowPage(key);
                await Task.Delay(1200);
                Refresh();
                var b = Bounds;
                using (var bmp = new Bitmap(b.Width, b.Height))
                {
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                    bmp.Save(Path.Combine(snapDir, key + ".png"), ImageFormat.Png);
                }
            }
            var plan = Installer.LatestPlan();
            if (plan.Count > 0)
            {
                ShowPage("dash");
                using (var d = new LatestDialog(plan))
                {
                    d.StartPosition = FormStartPosition.CenterScreen;
                    d.TopMost = true;
                    d.Show(this);
                    await Task.Delay(1200);
                    d.Refresh();
                    var b = d.Bounds;
                    using (var bmp = new Bitmap(b.Width, b.Height))
                    {
                        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                        bmp.Save(Path.Combine(snapDir, "latest.png"), ImageFormat.Png);
                    }
                    d.Close();
                }
            }
            exiting = true;
            tray.Visible = false;
            Application.Exit();
        }
    }
}
