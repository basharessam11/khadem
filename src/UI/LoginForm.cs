// Khadem - login / first-run password setup
using System;
using System.Drawing;
using System.Windows.Forms;

namespace Khadem
{
    public class LoginForm : Form
    {
        readonly bool setup;
        readonly TextBox pw, pw2;
        readonly Label error;
        readonly Button ok;
        int failures;
        static DateTime lockedUntil = DateTime.MinValue;
        readonly Timer timer = new Timer { Interval = 1000 };

        public LoginForm(bool setupMode, string reason)
        {
            setup = setupMode;
            Theme.Prepare(this);
            Text = "خادم — " + (setup ? "إنشاء كلمة مرور" : "تسجيل الدخول");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            ClientSize = Theme.S(440, setup ? 430 : 330);
            TopMost = true;

            var band = new Panel { Dock = DockStyle.Top, Height = Theme.S(96), BackColor = Theme.Sidebar };
            var title = new Label { Text = "خادم", Font = new Font("Segoe UI Semibold", 22f), ForeColor = Color.White, AutoSize = true, Location = new Point(Theme.S(24), Theme.S(12)) };
            var sub = new Label { Text = "سيرفر PHP و Laravel المحلي الخاص بيك", Font = Theme.Small, ForeColor = Theme.SidebarText, AutoSize = true, Location = new Point(Theme.S(26), Theme.S(60)) };
            band.Controls.Add(title);
            band.Controls.Add(sub);

            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(Theme.S(26), Theme.S(16), Theme.S(26), Theme.S(10)) };
            if (setup)
            {
                body.Controls.Add(Theme.Para("أول مرة تفتح البرنامج: اختار كلمة مرور. هتحتاجها كل مرة تفتح البرنامج أو تفك قفل الملفات.\nخلي بالك: مفيش طريقة لاسترجاعها لو نسيتها.", 380));
            }
            else if (!string.IsNullOrEmpty(reason))
            {
                body.Controls.Add(Theme.Para(reason, 380));
            }
            body.Controls.Add(Theme.Label(setup ? "كلمة المرور الجديدة (6 حروف على الأقل)" : "كلمة المرور", Theme.Bold));
            pw = new TextBox { UseSystemPasswordChar = true, Width = Theme.S(380), Font = new Font("Segoe UI", 12f), Margin = new Padding(Theme.S(2), Theme.S(4), Theme.S(2), Theme.S(10)) };
            body.Controls.Add(pw);
            if (setup)
            {
                body.Controls.Add(Theme.Label("تأكيد كلمة المرور", Theme.Bold));
                pw2 = new TextBox { UseSystemPasswordChar = true, Width = Theme.S(380), Font = new Font("Segoe UI", 12f), Margin = new Padding(Theme.S(2), Theme.S(4), Theme.S(2), Theme.S(10)) };
                body.Controls.Add(pw2);
            }
            error = Theme.Label("", Theme.Small, Theme.Red);
            body.Controls.Add(error);
            ok = Theme.Button(setup ? "حفظ والدخول" : "دخول", Theme.Accent, OnOk);
            ok.MinimumSize = new Size(Theme.S(140), Theme.S(38));
            var cancel = Theme.Ghost("خروج", (s, e) => { DialogResult = DialogResult.Cancel; });
            body.Controls.Add(Theme.Row(ok, cancel));
            AcceptButton = ok;
            CancelButton = cancel;

            Controls.Add(body);
            Controls.Add(band);
            timer.Tick += (s, e) => UpdateLockout();
            Shown += (s, e) => { pw.Focus(); UpdateLockout(); };
        }

        void UpdateLockout()
        {
            var left = lockedUntil - DateTime.Now;
            if (left.TotalSeconds > 0)
            {
                ok.Enabled = false;
                error.Text = "محاولات كتير غلط — استنى " + Math.Ceiling(left.TotalSeconds) + " ثانية";
                timer.Start();
            }
            else
            {
                if (!ok.Enabled) error.Text = "";
                ok.Enabled = true;
                timer.Stop();
            }
        }

        void OnOk(object sender, EventArgs e)
        {
            if (setup)
            {
                if (pw.Text.Length < 6) { error.Text = "كلمة المرور قصيرة — 6 حروف على الأقل"; return; }
                if (pw.Text != pw2.Text) { error.Text = "كلمتين المرور مش زي بعض"; return; }
                PasswordUtil.Set(Settings.C, pw.Text);
                try { Settings.Save(); }
                catch (Exception ex) { error.Text = ex.Message; return; }
                Log.Info("تم إنشاء كلمة مرور البرنامج");
                DialogResult = DialogResult.OK;
                return;
            }
            Cursor = Cursors.WaitCursor;
            bool good = PasswordUtil.Verify(Settings.C, pw.Text);
            Cursor = Cursors.Default;
            if (good) { DialogResult = DialogResult.OK; return; }
            failures++;
            pw.SelectAll();
            Log.Warn("محاولة دخول بكلمة مرور غلط");
            if (failures >= 5)
            {
                lockedUntil = DateTime.Now.AddSeconds(30 * (failures - 4));
                UpdateLockout();
            }
            else error.Text = "كلمة المرور غلط";
        }

        /// Asks for the master password; true if correct.
        public static bool Ask(IWin32Window owner, string reason)
        {
            using (var f = new LoginForm(false, reason))
            {
                f.TopMost = owner == null;
                return (owner == null ? f.ShowDialog() : f.ShowDialog(owner)) == DialogResult.OK;
            }
        }
    }
}
