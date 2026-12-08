using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 单页设置弹窗（规范第六章）：宽 480，最大高度不超过工作区 80%，超出滚动；
    /// 分「常规 / 外观 / 快捷键 / 多屏」四段，每段左标签右控件，改动即时生效。
    /// </summary>
    internal sealed class SettingsForm : Form
    {
        private const int MarginX = 20;
        private const int LabelW = 190;
        private const int CtrlW = 230;
        private const int RowH = 36;
        private const int SectionH = 40;

        private readonly AppSettings _settings;
        private readonly Action _onChanged;
        private readonly Action<bool> _onVisibility;

        private int _y = 14;

        private ComboBox _cbStartMode;
        private CheckBox _chkMinimized;
        private CheckBox _chkAllDesktops;
        private CheckBox _chkGroup;

        private ComboBox _cbTheme;
        private ComboBox _cbCardSize;
        private ComboBox _cbBack;
        private NumericUpDown _numRadius;
        private CheckBox _chkAnim;

        private TextBox _tbHotkey;

        private CheckBox _chkLabels;
        private CheckBox _chkSortPhysical;
        private readonly List<string> _screenDevices = new List<string>();
        private readonly List<TextBox> _screenNames = new List<TextBox>();

        public SettingsForm(AppSettings settings, Action onChanged, Action<bool> onVisibility)
        {
            _settings = settings;
            _onChanged = onChanged;
            _onVisibility = onVisibility;

            Text = "Alt+Tab 切换器 · 设置";
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
            BackColor = Color.FromArgb(250, 250, 250);

            BuildUi();

            int contentBottom = _y + 16;
            int maxH = (int)(Screen.PrimaryScreen.WorkingArea.Height * 0.8);
            int h = Math.Min(contentBottom, maxH);
            ClientSize = new Size(480, Math.Max(240, h));
            AutoScroll = contentBottom > h;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_onVisibility != null) _onVisibility(true);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_onVisibility != null) _onVisibility(false);
            base.OnFormClosed(e);
        }

        // ==================== 构建界面 ====================

        private void BuildUi()
        {
            Section("常规");

            _cbStartMode = Combo(new[] { "光标屏聚焦模式", "全屏全显模式" });
            _cbStartMode.SelectedIndex = _settings.StartInAllDisplays ? 1 : 0;
            _cbStartMode.SelectedIndexChanged += delegate
            {
                _settings.StartInAllDisplays = _cbStartMode.SelectedIndex == 1;
                Apply();
            };
            Row("默认启动模式", _cbStartMode);

            _chkMinimized = Check("显示最小化窗口", _settings.ShowMinimized);
            _chkMinimized.CheckedChanged += delegate { _settings.ShowMinimized = _chkMinimized.Checked; Apply(); };
            Row("", _chkMinimized);

            _chkAllDesktops = Check("显示其他虚拟桌面窗口", _settings.ShowAllVirtualDesktops);
            _chkAllDesktops.CheckedChanged += delegate { _settings.ShowAllVirtualDesktops = _chkAllDesktops.Checked; Apply(); };
            Row("", _chkAllDesktops);

            _chkGroup = Check("同应用窗口分组", _settings.GroupSameApp);
            _chkGroup.CheckedChanged += delegate { _settings.GroupSameApp = _chkGroup.Checked; Apply(); };
            Row("", _chkGroup);

            Section("外观");

            _cbTheme = Combo(new[] { "跟随系统", "亮色", "暗色" });
            _cbTheme.SelectedIndex = (int)_settings.Theme;
            _cbTheme.SelectedIndexChanged += delegate { _settings.Theme = (ThemeMode)_cbTheme.SelectedIndex; Apply(); };
            Row("主题", _cbTheme);

            _cbCardSize = Combo(new[] { "紧凑", "默认", "宽松" });
            _cbCardSize.SelectedIndex = (int)_settings.CardSize;
            _cbCardSize.SelectedIndexChanged += delegate { _settings.CardSize = (CardSizePreset)_cbCardSize.SelectedIndex; Apply(); };
            Row("卡片大小", _cbCardSize);

            _cbBack = Combo(new[] { "不透明", "半透明", "亚克力" });
            _cbBack.SelectedIndex = (int)_settings.BackMode;
            _cbBack.SelectedIndexChanged += delegate { _settings.BackMode = (PanelBackMode)_cbBack.SelectedIndex; Apply(); };
            Row("面板底色", _cbBack);

            _numRadius = new NumericUpDown();
            _numRadius.Minimum = 0;
            _numRadius.Maximum = 24;
            _numRadius.Value = Math.Max(0, Math.Min(24, _settings.PanelCornerRadius));
            _numRadius.ValueChanged += delegate { _settings.PanelCornerRadius = (int)_numRadius.Value; Apply(); };
            Row("面板圆角", _numRadius);

            _chkAnim = Check("启用动画", _settings.Animations);
            _chkAnim.CheckedChanged += delegate { _settings.Animations = _chkAnim.Checked; Apply(); };
            Row("", _chkAnim);

            Section("快捷键");

            _tbHotkey = new TextBox();
            _tbHotkey.ReadOnly = true;
            _tbHotkey.Width = CtrlW;
            _tbHotkey.Text = HotkeySpec.FromStorage(_settings.ModeSwitchHotkey).ToDisplay();
            _tbHotkey.KeyDown += HotkeyKeyDown;
            Row("模式切换快捷键", _tbHotkey);
            HintRow("点上方输入框后直接按下想用的组合键（需含 Alt / Ctrl / Shift / Win）");

            Section("多屏");

            _chkLabels = Check("显示屏幕名称标签", _settings.ShowScreenLabels);
            _chkLabels.CheckedChanged += delegate { _settings.ShowScreenLabels = _chkLabels.Checked; Apply(); };
            Row("", _chkLabels);

            _chkSortPhysical = Check("按屏幕物理位置排序", _settings.SortByPhysicalPosition);
            _chkSortPhysical.CheckedChanged += delegate { _settings.SortByPhysicalPosition = _chkSortPhysical.Checked; Apply(); };
            Row("", _chkSortPhysical);

            BuildScreenNameRows();
        }

        private void BuildScreenNameRows()
        {
            if (_settings.ScreenNames == null)
                _settings.ScreenNames = new Dictionary<string, string>();

            var displays = DisplayManager.Enumerate(_settings.SortByPhysicalPosition, _settings.ScreenNames);
            for (int i = 0; i < displays.Count; i++)
            {
                var d = displays[i];
                string key = d.DeviceName != null ? d.DeviceName : ("DISPLAY" + i);
                string cur;
                if (!_settings.ScreenNames.TryGetValue(key, out cur) || string.IsNullOrEmpty(cur))
                    cur = d.FriendlyName;

                var tb = new TextBox();
                tb.Width = CtrlW;
                tb.Text = cur;
                string capturedKey = key;
                tb.TextChanged += delegate
                {
                    _settings.ScreenNames[capturedKey] = tb.Text;
                    Apply();
                };
                Row(d.FriendlyName + " 名称", tb);
                _screenDevices.Add(key);
                _screenNames.Add(tb);
            }
        }

        // ==================== 行布局辅助 ====================

        private void Section(string title)
        {
            _y += 6;
            var lbl = new Label();
            lbl.Text = title;
            lbl.AutoSize = false;
            lbl.Bounds = new Rectangle(MarginX, _y, ClientSize.Width - 2 * MarginX, 24);
            lbl.Font = new Font(Font, FontStyle.Bold);
            lbl.ForeColor = Color.FromArgb(0x00, 0x5A, 0x9E);
            Controls.Add(lbl);

            var line = new Label();
            line.Bounds = new Rectangle(MarginX, _y + 26, 440, 1);
            line.BackColor = Color.FromArgb(0xE0, 0xE0, 0xE0);
            Controls.Add(line);

            _y += SectionH - 10;
        }

        private void Row(string label, Control ctrl)
        {
            if (!string.IsNullOrEmpty(label))
            {
                var lbl = new Label();
                lbl.Text = label;
                lbl.AutoSize = false;
                lbl.TextAlign = ContentAlignment.MiddleLeft;
                lbl.Bounds = new Rectangle(MarginX, _y, LabelW, RowH);
                Controls.Add(lbl);
            }

            ctrl.Left = MarginX + LabelW;
            ctrl.Top = _y + (RowH - ctrl.Height) / 2;
            if (ctrl.Width > CtrlW)
                ctrl.Width = CtrlW;
            Controls.Add(ctrl);

            _y += RowH;
        }

        private void HintRow(string text)
        {
            var lbl = new Label();
            lbl.Text = text;
            lbl.AutoSize = false;
            lbl.ForeColor = Color.FromArgb(0x80, 0x80, 0x80);
            lbl.Bounds = new Rectangle(MarginX + LabelW, _y, CtrlW + 30, 28);
            Controls.Add(lbl);
            _y += 28;
        }

        private static ComboBox Combo(string[] items)
        {
            var cb = new ComboBox();
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            cb.Width = CtrlW;
            cb.Items.AddRange(items);
            return cb;
        }

        private static CheckBox Check(string text, bool value)
        {
            var c = new CheckBox();
            c.Text = text;
            c.Checked = value;
            c.AutoSize = true;
            return c;
        }

        // ==================== 快捷键录入 ====================

        private void HotkeyKeyDown(object sender, KeyEventArgs e)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;

            Keys code = e.KeyCode & Keys.KeyCode;
            if (code == Keys.ControlKey || code == Keys.ShiftKey || code == Keys.Menu
                || code == Keys.LWin || code == Keys.RWin)
                return;   // 只按了修饰键

            var spec = new HotkeySpec();
            spec.Ctrl = (Control.ModifierKeys & Keys.Control) == Keys.Control;
            spec.Alt = (Control.ModifierKeys & Keys.Alt) == Keys.Alt;
            spec.Shift = (Control.ModifierKeys & Keys.Shift) == Keys.Shift;
            spec.Win = (Control.ModifierKeys & Keys.LWin) == Keys.LWin
                       || (Control.ModifierKeys & Keys.RWin) == Keys.RWin;
            spec.Vk = (int)code;

            if (!spec.Alt && !spec.Ctrl && !spec.Shift && !spec.Win)
                return;   // 至少一个修饰键，避免把裸键设为切换键

            _settings.ModeSwitchHotkey = spec.ToStorage();
            _tbHotkey.Text = spec.ToDisplay();
            Apply();
        }

        // ==================== 应用改动 ====================

        private void Apply()
        {
            SettingsStore.Save(_settings);
            if (_onChanged != null)
                _onChanged();
        }
    }
}
