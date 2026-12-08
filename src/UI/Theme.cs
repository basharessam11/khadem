// Khadem - look & feel helpers and small dialogs (WinForms, right-to-left Arabic)
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Khadem
{
    public static class Theme
    {
        public static readonly Color Sidebar = Color.FromArgb(15, 23, 42);
        public static readonly Color SidebarHover = Color.FromArgb(30, 41, 59);
        public static readonly Color SidebarText = Color.FromArgb(203, 213, 225);
        public static readonly Color Bg = Color.FromArgb(241, 245, 249);
        public static readonly Color CardBg = Color.White;
        public static readonly Color Border = Color.FromArgb(226, 232, 240);
        public static readonly Color Text = Color.FromArgb(15, 23, 42);
        public static readonly Color Muted = Color.FromArgb(100, 116, 139);
        public static readonly Color Accent = Color.FromArgb(37, 99, 235);
        public static readonly Color Green = Color.FromArgb(22, 163, 74);
        public static readonly Color Red = Color.FromArgb(220, 38, 38);
        public static readonly Color Amber = Color.FromArgb(217, 119, 6);
        public static readonly Color Gray = Color.FromArgb(100, 116, 139);
        public static readonly Color Dark = Color.FromArgb(51, 65, 85);

        public static readonly Font Base = new Font("Segoe UI", 10f);
        public static readonly Font Bold = new Font("Segoe UI Semibold", 10f);
        public static readonly Font Small = new Font("Segoe UI", 9f);
        public static readonly Font H1 = new Font("Segoe UI Semibold", 17f);
        public static readonly Font H2 = new Font("Segoe UI Semibold", 12.5f);
        public static readonly Font Mono = new Font("Consolas", 9f);

        static float scale = 0;
        public static float Scale
        {
            get
            {
                if (scale == 0)
                {
                    using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
                    if (scale < 1) scale = 1;
                }
                return scale;
            }
        }

        public static int S(int px) { return (int)Math.Round(px * Scale); }

        // Arabic Windows shows digits after Arabic text as ٠١٢٣; versions, ports and times read better as 0123.
        // A left-to-right mark before each number makes Windows draw Latin digits.
        public static string Digits(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            return Regex.Replace(s, @"(?<![A-Za-z0-9_\\/:.\-])\d+(?:[.:,/]\d+)*(?![A-Za-z0-9_\\/\-])", m => "\u200E" + m.Value + "\u200F");
        }

        // keeps URLs / paths in left-to-right order inside Arabic text (so the trailing "/" stays at the end)
        public static string Ltr(string s) { return "\u202A" + s + "\u202C"; }

        public static ListViewItem Item(object tag, params string[] cells)
        {
            return new ListViewItem(cells.Select(c => Digits(c)).ToArray()) { Tag = tag };
        }
        public static Size S(int w, int h) { return new Size(S(w), S(h)); }

        // ----------------------------------------------------------- icon
        static Icon icon;
        public static Icon AppIcon
        {
            get
            {
                if (icon == null)
                {
                    try { icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
                    if (icon == null || icon.Width < 16)
                    {
                        var bmp = new Bitmap(32, 32);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            using (var b = new SolidBrush(Accent)) g.FillEllipse(b, 1, 1, 30, 30);
                            TextRenderer.DrawText(g, "خ", new Font("Segoe UI", 14f, FontStyle.Bold), new Rectangle(0, -1, 32, 32), Color.White,
                                                  TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                        }
                        icon = Icon.FromHandle(bmp.GetHicon());
                    }
                }
                return icon;
            }
        }

        // -------------------------------------------------------- factories
        public static Label Label(string text, Font font = null, Color? color = null)
        {
            return new Label { Text = text, AutoSize = true, Font = font ?? Base, ForeColor = color ?? Text, Margin = new Padding(S(2), S(2), S(2), S(2)) };
        }

        public static Label Para(string text, int maxWidth)
        {
            var l = Label(text, Small, Muted);
            l.MaximumSize = new Size(S(maxWidth), 0);
            return l;
        }

        public static Button Button(string text, Color bg, EventHandler onClick)
        {
            var b = new Button
            {
                Text = text, Font = Bold, BackColor = bg, ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(S(10), S(5), S(10), S(5)),
                Margin = new Padding(S(4)), Cursor = Cursors.Hand, UseVisualStyleBackColor = false
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = ControlPaint.Light(bg, 0.15f);
            b.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(bg, 0.05f);
            if (onClick != null) b.Click += onClick;
            return b;
        }

        public static Button Ghost(string text, EventHandler onClick)
        {
            var b = Button(text, Color.White, onClick);
            b.ForeColor = Text;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Border;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(248, 250, 252);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(226, 232, 240);
            return b;
        }

        public static FlowLayoutPanel Row(params Control[] controls)
        {
            var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0, S(4), 0, S(4)), BackColor = Color.Transparent };
            f.Controls.AddRange(controls);
            return f;
        }

        public static Panel Card()
        {
            var p = new Panel { BackColor = CardBg, Padding = new Padding(S(16), S(14), S(16), S(14)), Margin = new Padding(S(6)) };
            p.Paint += (s, e) =>
            {
                var c = (Control)s;
                using (var pen = new Pen(Border)) e.Graphics.DrawRectangle(pen, 0, 0, c.Width - 1, c.Height - 1);
            };
            return p;
        }

        public static ListView List(params object[] columns) // "title", width, "title", width ...
        {
            var lv = new ListView
            {
                View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Font = Base,
                HeaderStyle = ColumnHeaderStyle.Nonclickable, Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle,
                RightToLeftLayout = true, Margin = new Padding(0, S(6), 0, 0)
            };
            for (int i = 0; i + 1 < columns.Length; i += 2) lv.Columns.Add((string)columns[i], S((int)columns[i + 1]));
            var il = new ImageList { ImageSize = new Size(1, S(28)) };   // taller rows
            lv.SmallImageList = il;
            return lv;
        }

        /// Vertical page: header rows auto-size, the row at fillIndex takes the remaining height.
        public static Control Page(int fillIndex, params Control[] rows)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length, Padding = new Padding(S(24), S(18), S(24), S(12)), BackColor = Bg };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < rows.Length; i++)
            {
                t.RowStyles.Add(i == fillIndex ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
                if (i == fillIndex) rows[i].Dock = DockStyle.Fill;
                else if (!(rows[i] is Label)) rows[i].Dock = DockStyle.Top;
                t.Controls.Add(rows[i], 0, i);
            }
            if (fillIndex < 0) { t.AutoScroll = true; t.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); t.RowCount++; }
            return t;
        }

        public static void Prepare(Form f)
        {
            f.AutoScaleMode = AutoScaleMode.None;
            f.Font = Base;
            f.RightToLeft = RightToLeft.Yes;
            f.RightToLeftLayout = true;
            f.Icon = AppIcon;
            f.BackColor = Bg;
        }

        public static void Error(IWin32Window owner, string msg)
        {
            MessageBox.Show(owner, msg, "خادم", MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        }

        public static void Info(IWin32Window owner, string msg)
        {
            MessageBox.Show(owner, msg, "خادم", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        }

        public static bool Confirm(IWin32Window owner, string msg)
        {
            return MessageBox.Show(owner, msg, "خادم", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) == DialogResult.Yes;
        }
    }

    // ------------------------------------------------------------ dialogs
    /// A small form with labelled fields (text / password / choice).
    public class FieldsDialog : Form
    {
        readonly List<Control> inputs = new List<Control>();
        readonly TableLayoutPanel grid;
        readonly Label error;
        public Func<FieldsDialog, string> Validator;

        public FieldsDialog(string title, string note)
        {
            Theme.Prepare(this);
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(Theme.S(18));
            BackColor = Color.White;

            grid = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
            grid.Controls.Add(Theme.Label(title, Theme.H2));
            if (!string.IsNullOrEmpty(note)) grid.Controls.Add(Theme.Para(note, 380));
            error = Theme.Label("", Theme.Small, Theme.Red);
            Controls.Add(grid);
        }

        public TextBox AddText(string label, string value, bool password)
        {
            grid.Controls.Add(Theme.Label(label, Theme.Bold));
            var tb = new TextBox { Text = value ?? "", Width = Theme.S(380), UseSystemPasswordChar = password, Margin = new Padding(Theme.S(2), Theme.S(2), Theme.S(2), Theme.S(8)) };
            if (!password) tb.RightToLeft = RightToLeft.No;
            grid.Controls.Add(tb);
            inputs.Add(tb);
            return tb;
        }

        public ComboBox AddChoice(string label, IEnumerable<string> items, string selected)
        {
            grid.Controls.Add(Theme.Label(label, Theme.Bold));
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.S(380), Margin = new Padding(Theme.S(2), Theme.S(2), Theme.S(2), Theme.S(8)) };
            foreach (var i in items) cb.Items.Add(i);
            if (selected != null && cb.Items.Contains(selected)) cb.SelectedItem = selected;
            else if (cb.Items.Count > 0) cb.SelectedIndex = 0;
            grid.Controls.Add(cb);
            inputs.Add(cb);
            return cb;
        }

        public CheckBox AddCheck(string text, bool value)
        {
            var cb = new CheckBox { Text = text, Checked = value, AutoSize = true, MaximumSize = new Size(Theme.S(400), 0), Margin = new Padding(Theme.S(2), Theme.S(6), Theme.S(2), Theme.S(8)) };
            grid.Controls.Add(cb);
            return cb;
        }

        public string Value(int i) { return inputs[i].Text; }

        protected override void OnLoad(EventArgs e)
        {
            grid.Controls.Add(error);
            var ok = Theme.Button("موافق", Theme.Accent, (s, a) =>
            {
                string err = Validator == null ? null : Validator(this);
                if (err != null) { error.Text = err; return; }
                DialogResult = DialogResult.OK;
            });
            var cancel = Theme.Ghost("إلغاء", (s, a) => DialogResult = DialogResult.Cancel);
            grid.Controls.Add(Theme.Row(ok, cancel));
            AcceptButton = ok;
            CancelButton = cancel;
            base.OnLoad(e);
        }
    }
}
