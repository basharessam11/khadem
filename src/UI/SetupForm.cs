// Khadem - setup wizard, "install the latest of everything" dialog, and a small choice dialog
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Khadem
{
    /// First run of the downloaded exe: choose where to install, create the password, pick options.
    public class SetupForm : Form
    {
        readonly TextBox dirBox, pw, pw2;
        readonly Label dirNote, error, status;
        readonly CheckBox desktop, startMenu, withWindows, lockFiles, askOnOpen, latest;
        readonly Button ok;
        readonly string sourceExe;
        public SetupOptions Result;

        public SetupForm(string sourceExe)
        {
            this.sourceExe = sourceExe;
            Theme.Prepare(this);
            Text = "تثبيت خادم";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var band = new Panel { Dock = DockStyle.Top, Height = Theme.S(96), BackColor = Theme.Sidebar };
            band.Controls.Add(new Label { Text = "تثبيت خادم", Font = new Font("Segoe UI Semibold", 22f), ForeColor = Color.White, AutoSize = true, Location = new Point(Theme.S(24), Theme.S(12)) });
            band.Controls.Add(new Label { Text = Theme.Digits("سيرفر PHP و Laravel المحلي الخاص بيك — الإصدار " + AppInfo.Version), Font = Theme.Small, ForeColor = Theme.SidebarText, AutoSize = true, Location = new Point(Theme.S(26), Theme.S(60)) });

            var body = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(Theme.S(26), Theme.S(16), Theme.S(26), Theme.S(14)), BackColor = Color.White };
            int w = 470;

            body.Controls.Add(Theme.Label("مكان التثبيت", Theme.Bold));
            dirBox = new TextBox { Text = InstallInfo.RunningKhademFolder() ?? @"C:\Khadem", Width = Theme.S(w - 110), RightToLeft = RightToLeft.No, Font = new Font("Segoe UI", 11f), Margin = new Padding(Theme.S(2), Theme.S(4), Theme.S(2), Theme.S(2)) };
            var browse = Theme.Ghost("اختيار...", (s, e) => Browse());
            browse.AutoSize = false;
            browse.Padding = new Padding(0);
            browse.Size = new Size(Theme.S(92), dirBox.PreferredHeight + Theme.S(2));
            browse.Margin = new Padding(Theme.S(2), Theme.S(4), Theme.S(4), Theme.S(2));
            var dirRow = Theme.Row(dirBox, browse);
            dirRow.WrapContents = false;
            dirRow.Margin = new Padding(0);
            body.Controls.Add(dirRow);
            dirNote = Theme.Para("", w);
            body.Controls.Add(dirNote);
            dirBox.TextChanged += (s, e) => UpdateDirNote();

            var l1 = Theme.Label("كلمة مرور البرنامج (6 حروف على الأقل)", Theme.Bold);
            l1.Margin = new Padding(Theme.S(2), Theme.S(12), Theme.S(2), Theme.S(2));
            body.Controls.Add(l1);
            pw = new TextBox { UseSystemPasswordChar = true, Width = Theme.S(w), Font = new Font("Segoe UI", 11f) };
            body.Controls.Add(pw);
            body.Controls.Add(Theme.Label("تأكيد كلمة المرور", Theme.Bold));
            pw2 = new TextBox { UseSystemPasswordChar = true, Width = Theme.S(w), Font = new Font("Segoe UI", 11f) };
            body.Controls.Add(pw2);
            body.Controls.Add(Theme.Para("هتحتاجها علشان تفك قفل الملفات (وتفتح البرنامج لو اخترت كده تحت). خلي بالك: مفيش طريقة لاسترجاعها لو نسيتها.", w));

            desktop = Check("اختصار على سطح المكتب", true);
            startMenu = Check("اختصار في قائمة ابدأ", true);
            withWindows = Check("تشغيل تلقائي مع الويندوز (في الخلفية)", true);
            lockFiles = Check("اقفل المشاريع بكلمة المرور — محدش يقدر يفتحها أو ينسخها أو يعدّلها", true);
            askOnOpen = Check("اطلب كلمة المرور كل ما البرنامج يتفتح", true);
            latest = Check("نزّل أحدث إصدار من كل حاجة بعد التثبيت", true);
            var checks = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, Theme.S(10), 0, 0) };
            checks.Controls.AddRange(new Control[] { desktop, startMenu, withWindows, lockFiles, askOnOpen, latest });
            body.Controls.Add(checks);
            body.Controls.Add(Theme.Para("القفل: وقت القفل ملفات مشاريعك مش بتتفتح ولا بتتنسخ ولا بتتعدّل حتى من حسابك — بتظهر أسماء المشاريع بس، والمواقع شغالة عادي. " +
                                        "السيرفر بيشتغل بحساب ويندوز مخفي، فالويندوز هيطلب موافقتك مرة واحدة (اضغط نعم).\n" +
                                        "من غير كلمة مرور عند الفتح: البرنامج يفتح على طول، بس فك القفل والإعدادات المهمة لسه محتاجين كلمة المرور.\n" +
                                        "أحدث إصدار: PHP و Nginx و MariaDB و MySQL و phpMyAdmin و Composer — مستقر بس، وتقدر تشيل اللي مش عايزه قبل التحميل.", w));

            status = Theme.Label("", Theme.Small, Theme.Accent);
            status.MaximumSize = new Size(Theme.S(w), 0);
            body.Controls.Add(status);
            error = Theme.Label("", Theme.Small, Theme.Red);
            error.MaximumSize = new Size(Theme.S(w), 0);
            body.Controls.Add(error);
            ok = Theme.Button("تثبيت", Theme.Accent, (s, e) => DoInstall());
            ok.MinimumSize = new Size(Theme.S(150), Theme.S(40));
            var cancel = Theme.Ghost("إلغاء", (s, e) => { DialogResult = DialogResult.Cancel; });
            body.Controls.Add(Theme.Row(ok, cancel));
            AcceptButton = ok;
            CancelButton = cancel;

            // body fills what the band leaves
            AutoSize = false;
            body.Dock = DockStyle.Fill;
            body.AutoSize = false;
            body.AutoScroll = true;
            Controls.Add(body);
            Controls.Add(band);
            ClientSize = Theme.S(w + 60, 860);
            UpdateDirNote();
            Shown += (s, e) => pw.Focus();
        }

        CheckBox Check(string text, bool on)
        {
            return new CheckBox { Text = text, Checked = on, AutoSize = true, Margin = new Padding(Theme.S(2), Theme.S(3), Theme.S(2), Theme.S(3)) };
        }

        void Browse()
        {
            using (var fb = new FolderBrowserDialog { Description = "اختار المكان اللي هيتثبت فيه خادم (مسار إنجليزي قصير)", ShowNewFolderButton = true })
            {
                try { if (Directory.Exists(dirBox.Text)) fb.SelectedPath = dirBox.Text; } catch { }
                if (fb.ShowDialog(this) != DialogResult.OK) return;
                string p = fb.SelectedPath;
                bool usable = Directory.Exists(p) && (!Directory.EnumerateFileSystemEntries(p).Any() || InstallInfo.IsKhademFolder(p));
                dirBox.Text = usable && p.Length > 3 ? p : Path.Combine(p, "Khadem");
            }
        }

        void UpdateDirNote()
        {
            string dir;
            string problem = InstallInfo.CheckDir(dirBox.Text, out dir);
            if (problem != null) { dirNote.Text = "⚠ " + problem; dirNote.ForeColor = Theme.Red; return; }
            long free = FileUtil.FreeSpace(dir);
            string txt = Theme.Digits("المساحة الفاضية: " + Net.FormatSize(free) + " — البرنامج صغير، بس الإصدارات اللي هتنزلها محتاجة حوالي 3 جيجا.");
            if (InstallInfo.IsKhademFolder(dir)) txt = "في الفولدر ده نسخة خادم قديمة — هتتستخدم بمشاريعها وقواعد بياناتها. اكتب كلمة المرور بتاعتها.\n" + txt;
            dirNote.Text = txt;
            dirNote.ForeColor = free < 2.5 * 1024 * 1024 * 1024 ? Theme.Amber : Theme.Muted;
        }

        async void DoInstall()
        {
            error.Text = "";
            string dir;
            string problem = InstallInfo.CheckDir(dirBox.Text, out dir);
            if (problem != null) { error.Text = problem; return; }
            if (pw.Text.Length < 6) { error.Text = "كلمة المرور قصيرة — 6 حروف على الأقل"; return; }
            if (pw.Text != pw2.Text) { error.Text = "كلمتين المرور مش زي بعض"; return; }
            var old = InstallInfo.ReadConfig(dir);
            if (old != null && old.HasPassword && !PasswordUtil.Verify(old, pw.Text))
            { error.Text = "الفولدر ده فيه نسخة خادم قديمة بكلمة مرور مختلفة — اكتب كلمة المرور القديمة أو اختار فولدر تاني."; return; }

            var o = new SetupOptions
            {
                Dir = dir, Password = pw.Text, DesktopShortcut = desktop.Checked, StartMenu = startMenu.Checked,
                StartWithWindows = withWindows.Checked, LockFiles = lockFiles.Checked, HideProjects = lockFiles.Checked,
                AskPasswordOnOpen = askOnOpen.Checked, InstallLatest = latest.Checked
            };
            UseWaitCursor = true;
            ok.Enabled = false;
            status.Text = "جاري التثبيت...";
            Action<string> st = t => { try { BeginInvoke(new Action(() => status.Text = t)); } catch { } };
            try
            {
                string src = sourceExe;
                string warn = await Task.Run(() => InstallInfo.Install(o, src, st));
                if (warn != null) Theme.Info(this, warn);
                Result = o;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                error.Text = "التثبيت ما كملش: " + ex.Message;
                status.Text = "";
                Log.Error("فشل التثبيت: " + ex);
            }
            finally { UseWaitCursor = false; ok.Enabled = true; }
        }

        /// dev helper: screenshot of the wizard without installing
        public void SaveSnapshot(string file)
        {
            Show();
            Refresh();
            Application.DoEvents();
            System.Threading.Thread.Sleep(600);
            Application.DoEvents();
            var b = Bounds;
            using (var bmp = new Bitmap(b.Width, b.Height))
            {
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }

    /// "Install the latest of everything": one row per component, newest stable version, one button.
    public class LatestDialog : Form
    {
        readonly ListView list;
        readonly CheckBox removeOld;
        readonly List<Installer.LatestItem> plan;
        public bool RemoveOld { get { return removeOld.Checked; } }

        public LatestDialog(List<Installer.LatestItem> plan)
        {
            this.plan = plan;
            Theme.Prepare(this);
            Text = "تثبيت أحدث إصدار من كل حاجة";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = Color.White;
            ClientSize = Theme.S(820, 520);

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(Theme.S(20), Theme.S(16), Theme.S(20), Theme.S(12)), BackColor = Color.White };
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(Theme.Label("تثبيت أحدث إصدار من كل حاجة", Theme.H2));
            t.Controls.Add(Theme.Para("هنزّل أحدث إصدار مستقر بس (مش تجريبي) من المواقع الرسمية وأتحقق من بصمته، وبعدين أخليه هو المستخدم وأشغّل السيرفر. شيل العلامة من أي حاجة مش عايزها.", 760));

            list = Theme.List("المكوّن", 150, "أحدث إصدار", 120, "عندك دلوقتي", 120, "ملاحظات", 360);
            list.CheckBoxes = true;
            list.Dock = DockStyle.Fill;
            foreach (var it in plan)
            {
                string title = Comp.Title(it.Component) + (it.ForPma ? " (إضافي)" : "");
                var row = Theme.Item(it, title, it.Package.Version, it.Have ?? "—", it.AlreadyInstalled ? "✔ متثبت بالفعل" : it.Note);
                row.Checked = !it.AlreadyInstalled && it.Selected;
                if (it.AlreadyInstalled) row.ForeColor = Theme.Green;
                list.Items.Add(row);
            }
            list.ItemCheck += (s, e) =>
            {
                var it = (Installer.LatestItem)list.Items[e.Index].Tag;
                if (it.AlreadyInstalled) e.NewValue = CheckState.Unchecked;
            };
            t.Controls.Add(list);

            removeOld = new CheckBox { Text = "احذف الإصدارات القديمة بعد التثبيت (المشاريع وقواعد البيانات نفسها مش هتتمسح)", Checked = true, AutoSize = true, Margin = new Padding(Theme.S(4), Theme.S(10), 0, Theme.S(4)) };
            t.Controls.Add(removeOld);

            bool nothing = plan.All(i => i.AlreadyInstalled);
            var ok = Theme.Button(nothing ? "تمام" : "⬇  تثبيت", Theme.Accent, (s, e) =>
            {
                foreach (ListViewItem row in list.Items) ((Installer.LatestItem)row.Tag).Selected = row.Checked;
                DialogResult = nothing || !plan.Any(i => i.Selected) ? DialogResult.Cancel : DialogResult.OK;
            });
            ok.MinimumSize = new Size(Theme.S(140), Theme.S(38));
            var cancel = Theme.Ghost("إلغاء", (s, e) => DialogResult = DialogResult.Cancel);
            var bar = Theme.Row(ok, cancel);
            if (nothing) bar.Controls.Add(Theme.Label("✔ عندك أحدث إصدار من كل حاجة", Theme.Bold, Theme.Green));
            t.Controls.Add(bar);
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.Add(t);
        }
    }

    /// A message with several buttons; returns the index of the clicked button, or -1.
    public class ChoiceDialog : Form
    {
        int choice = -1;

        ChoiceDialog(string title, string message, string[] buttons)
        {
            Theme.Prepare(this);
            Text = "خادم";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(Theme.S(20));
            TopMost = true;
            var t = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
            t.Controls.Add(Theme.Label(title, Theme.H2));
            var msg = Theme.Label(Theme.Digits(message), Theme.Base, Theme.Text);
            msg.MaximumSize = new Size(Theme.S(460), 0);
            msg.Margin = new Padding(Theme.S(2), Theme.S(8), Theme.S(2), Theme.S(12));
            t.Controls.Add(msg);
            var row = Theme.Row();
            for (int i = 0; i < buttons.Length; i++)
            {
                int idx = i;
                var b = i == 0 ? Theme.Button(buttons[i], Theme.Accent, (s, e) => { choice = idx; DialogResult = DialogResult.OK; })
                               : Theme.Ghost(buttons[i], (s, e) => { choice = idx; DialogResult = DialogResult.OK; });
                row.Controls.Add(b);
                if (i == 0) AcceptButton = b;
            }
            t.Controls.Add(row);
            Controls.Add(t);
        }

        public static int Ask(string title, string message, params string[] buttons)
        {
            using (var d = new ChoiceDialog(title, message, buttons))
            {
                d.ShowDialog();
                return d.choice;
            }
        }
    }
}
