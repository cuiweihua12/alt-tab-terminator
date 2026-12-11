using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace AltTabPlus
{
    /// <summary>
    /// 标准 WinForms 设置窗口。
    /// 关键点（针对历史“设置窗口打开失败：类已存在 / 打开设置后 Alt+Tab 失灵”）：
    /// 1) 不手动 RegisterClass、不自定义 CreateParams.ClassName——窗口类由 WinForms 框架注册，
    ///    框架内部保证只注册一次，不会触发 Win32 错误 1410（ERROR_CLASS_ALREADY_EXISTS）。
    /// 2) 打开设置时主程序不卸载、不暂停键盘钩子；本窗口是普通可激活窗口，不影响 Alt+Tab 接管。
    /// 3) 单实例：重复点托盘只把已打开的窗口前置，不重复 new（彻底回避任何重复创建路径）。
    /// 4) 所有 ComboBox 用受控的固定项集合 + 安全索引，越界值夹取，杜绝构造期枚举异常。
    /// </summary>
    internal sealed class SettingsForm : Form
    {
        private static SettingsForm _open;

        public static void ShowOnce(AppSettings settings, Action onApplied)
        {
            if (_open != null && !_open.IsDisposed)
            {
                try
                {
                    if (_open.WindowState == FormWindowState.Minimized)
                        _open.WindowState = FormWindowState.Normal;
                    _open.BringToFront();
                    _open.Activate();
                }
                catch { }
                return;
            }
            SettingsForm form = null;
            try
            {
                form = new SettingsForm(settings, onApplied);
                // 先把窗口句柄显式建出来：一旦窗口类注册失败（Win32 1410「类已存在」），
                // 异常在这里就被捕获，不会给用户留一个半成品白窗。
                form.CreateControl();
                _open = form;
                form.Show();
            }
            catch (Exception ex)
            {
                try { if (form != null) form.Dispose(); } catch { }
                _open = null;
                ReportOpenFailure(ex);
            }
        }

        /// <summary>打开失败时：写日志 + 弹出真实原因（含错误码与本进程窗口类清单）。</summary>
        private static void ReportOpenFailure(Exception ex)
        {
            Program.LogException("Settings", ex);

            int code = 0;
            var w32 = ex as Win32Exception;
            if (w32 != null) code = w32.NativeErrorCode;

            string msg = "设置窗口打开失败：" + ex.Message
                + (code != 0 ? "\n\n错误码：" + code : "")
                + "\n\n诊断已写入日志：" + Program.LogPath
                + "\n\n当前进程的窗口类：\n" + Program.ClassDiagnostics();

            try
            {
                MessageBox.Show(msg, "同屏 Alt+Tab 切换器",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }
        }

        private readonly AppSettings _settings;
        private readonly Action _onApplied;

        private readonly ComboBox _cardSize;
        private readonly ComboBox _theme;
        private readonly CheckBox _allVd;
        private readonly CheckBox _scopeAll;
        private readonly CheckBox _startup;
        private readonly CheckBox _badges;
        private readonly CheckBox _subtitle;

        // 快捷键：各动作当前值（录制框改动时同步更新，Commit 时写回设置）
        private const int HK_SWITCH = 0, HK_CLOSE = 1, HK_SCOPE = 2, HK_VD = 3;
        private int _hkSwitchMods, _hkSwitchKey;
        private int _hkCloseMods, _hkCloseKey;
        private int _hkScopeMods, _hkScopeKey;
        private int _hkVdMods, _hkVdKey;
        private Label _hotkeyStatus;
        private readonly TextBox[] _hkBoxes = new TextBox[4];   // 四个动作的录制框，便于“恢复默认”时同步文本

        private SettingsForm(AppSettings settings, Action onApplied)
        {
            _settings = settings;
            _onApplied = onApplied;

            _hkSwitchMods = settings.SwitchMods; _hkSwitchKey = settings.SwitchKey;
            _hkCloseMods = settings.CloseMods; _hkCloseKey = settings.CloseKey;
            _hkScopeMods = settings.ScopeMods; _hkScopeKey = settings.ScopeKey;
            _hkVdMods = settings.VdMods; _hkVdKey = settings.VdKey;

            Text = "同屏 Alt+Tab 切换器 - 设置";
            Icon = AppResources.AppIcon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(440, 660);
            Font = new Font("Microsoft YaHei UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;

            int pad = 16, gap = 8;
            int left = pad, top = pad;

            // ---- 外观分组 ----
            var grpLook = new GroupBox
            {
                Text = "外观",
                Bounds = new Rectangle(pad, top, ClientSize.Width - pad * 2, 142)
            };
            BuildLookGroup(grpLook, out _cardSize, out _theme, out _badges, out _subtitle);
            Controls.Add(grpLook);

            // ---- 切换范围分组 ----
            var grpScope = new GroupBox
            {
                Text = "切换范围",
                Bounds = new Rectangle(pad, grpLook.Bottom + gap, ClientSize.Width - pad * 2, 168)
            };
            BuildScopeGroup(grpScope, out _allVd, out _scopeAll);
            Controls.Add(grpScope);

            // ---- 快捷键分组 ----
            var grpHotkey = new GroupBox
            {
                Text = "快捷键",
                Bounds = new Rectangle(pad, grpScope.Bottom + gap, ClientSize.Width - pad * 2, 186)
            };
            BuildHotkeyGroup(grpHotkey);
            Controls.Add(grpHotkey);

            // ---- 常规分组 ----
            var grpGeneral = new GroupBox
            {
                Text = "常规",
                Bounds = new Rectangle(pad, grpHotkey.Bottom + gap, ClientSize.Width - pad * 2, 64)
            };
            _startup = new CheckBox
            {
                Text = "开机时自动启动",
                Left = 14, Top = 26, Width = grpGeneral.Width - 28,
                Checked = StartupTask.IsInstalled()
            };
            grpGeneral.Controls.Add(_startup);
            Controls.Add(grpGeneral);

            // ---- 底部按钮 ----
            int btnW = 86, btnH = 30;
            int btnTop = grpGeneral.Bottom + 14;
            var btnCancel = new Button { Text = "取消", Width = btnW, Height = btnH, Left = ClientSize.Width - pad - btnW, Top = btnTop, DialogResult = DialogResult.Cancel };
            var btnApply = new Button { Text = "应用", Width = btnW, Height = btnH, Top = btnTop };
            btnApply.Left = btnCancel.Left - btnW - 8;
            var btnOk = new Button { Text = "确定", Width = btnW, Height = btnH, Top = btnTop };
            btnOk.Left = btnApply.Left - btnW - 8;

            btnOk.Click += (s, e) => { if (Commit()) { Close(); } };
            btnApply.Click += (s, e) => { Commit(); };
            btnCancel.Click += (s, e) => { Close(); };

            // 左下角「恢复默认」：一键把全部设置恢复为程序默认值并立即保存生效
            var btnReset = new Button { Text = "恢复默认", Width = btnW + 10, Height = btnH, Left = pad, Top = btnTop };
            btnReset.Click += (s, e) => OnResetDefaults();

            Controls.Add(btnOk);
            Controls.Add(btnApply);
            Controls.Add(btnCancel);
            Controls.Add(btnReset);
            AcceptButton = btnOk;
            CancelButton = btnCancel;

            FormClosed += (s, e) => { _open = null; };
        }

        /// <summary>
        /// 修正 DropDownList 下拉列表底部多出空白行：高 DPI 下原生下拉会按整行取整，
        /// 与项数不整除时底部露出 1~2 个空行。关闭 IntegralHeight 并把下拉高度精确设为
        /// 「项数 × 项高 + 边框」，列表高度与项数严丝合缝，不再多出空白选项框。
        /// </summary>
        private static void FixDropDown(ComboBox cb)
        {
            try
            {
                cb.IntegralHeight = false;
                Action apply = () =>
                {
                    try
                    {
                        int n = Math.Max(1, cb.Items.Count);
                        int rows = Math.Min(n, 12);
                        cb.DropDownHeight = cb.ItemHeight * rows + 2;
                    }
                    catch { }
                };
                cb.HandleCreated += (s, e) => apply();
                cb.FontChanged += (s, e) => apply();
                apply();
            }
            catch { }
        }

        private void BuildLookGroup(GroupBox g, out ComboBox cardSize, out ComboBox theme,
            out CheckBox badges, out CheckBox subtitle)
        {
            var lblSize = new Label { Text = "卡片大小：", Left = 14, Top = 28, AutoSize = true };
            cardSize = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Left = 96, Top = 24, Width = 150
            };
            cardSize.Items.AddRange(new object[] { "紧凑", "标准", "大卡片" });
            // 固定三项，安全夹取到 [0,2]
            int cs = (int)_settings.CardSize;
            cardSize.SelectedIndex = Math.Max(0, Math.Min(2, cs));
            FixDropDown(cardSize);

            var lblTheme = new Label { Text = "配色主题：", Left = 14, Top = 60, AutoSize = true };
            theme = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Left = 96, Top = 56, Width = 150
            };
            theme.Items.AddRange(new object[] { "跟随系统", "深色", "浅色" });
            int th = (int)_settings.Theme;
            theme.SelectedIndex = Math.Max(0, Math.Min(2, th));
            FixDropDown(theme);

            badges = new CheckBox
            {
                Text = "卡片显示序号角标（按住 Alt 按数字键直选）",
                Left = 14, Top = 92, Width = g.Width - 28,
                Checked = _settings.ShowNumberBadges
            };
            subtitle = new CheckBox
            {
                Text = "卡片底部显示应用名副标题",
                Left = 220, Top = 60, Width = g.Width - 234,
                Checked = _settings.ShowAppSubtitle
            };
            g.Controls.Add(lblSize);
            g.Controls.Add(cardSize);
            g.Controls.Add(lblTheme);
            g.Controls.Add(theme);
            g.Controls.Add(badges);
            g.Controls.Add(subtitle);
        }

        private void BuildScopeGroup(GroupBox g, out CheckBox allVd, out CheckBox scopeAll)
        {
            scopeAll = new CheckBox
            {
                Text = "默认显示所有屏幕的窗口（关闭则只切鼠标所在屏）",
                Left = 14, Top = 26, Width = g.Width - 28,
                Checked = _settings.ScopeAllMonitors
            };
            allVd = new CheckBox
            {
                Text = "显示其他虚拟桌面的窗口",
                Left = 14, Top = 58, Width = g.Width - 28,
                Checked = _settings.ShowAllVirtualDesktops
            };

            // 长提示两行显示：AutoSize+WordBreak 让 Label 按宽度自动折行并撑足高度
            var hint = new Label
            {
                Text = "提示：面板打开时，按住 Alt 再按 `（Tab 上方）可临时切换“当前屏 / 全部屏”；"
                     + "按住 Alt 再按 V 可临时切换是否包含其他虚拟桌面的窗口。",
                Left = 14, Top = 88, Width = g.Width - 28,
                ForeColor = Color.Gray,
                AutoSize = true,
                MaximumSize = new Size(g.Width - 28, 0),
                UseCompatibleTextRendering = true
            };

            g.Controls.Add(scopeAll);
            g.Controls.Add(allVd);
            g.Controls.Add(hint);
        }

        /// <summary>
        /// 快捷键分组：每个动作一行「名称 + 录制框」。点录制框后按下组合键即可录入，
        /// 需包含 Alt / Ctrl / Shift 等修饰键；与其他动作重复则拒绝并提示。
        /// </summary>
        private void BuildHotkeyGroup(GroupBox g)
        {
            var hint = new Label
            {
                Text = "点右侧方框，再按下要用的组合键即可录入（需含 Alt / Ctrl / Shift）。",
                Left = 14, Top = 18, Width = g.Width - 28,
                ForeColor = Color.Gray
            };
            g.Controls.Add(hint);

            int labelW = 156, boxW = 160, rowH = 30, y = 42;
            _hkBoxes[HK_SWITCH] = MakeHotkeyRow(g, "打开 / 切换窗口", y, labelW, boxW, HK_SWITCH, _hkSwitchMods, _hkSwitchKey); y += rowH;
            _hkBoxes[HK_CLOSE] = MakeHotkeyRow(g, "关闭选中窗口", y, labelW, boxW, HK_CLOSE, _hkCloseMods, _hkCloseKey); y += rowH;
            _hkBoxes[HK_SCOPE] = MakeHotkeyRow(g, "切换显示范围", y, labelW, boxW, HK_SCOPE, _hkScopeMods, _hkScopeKey); y += rowH;
            _hkBoxes[HK_VD] = MakeHotkeyRow(g, "切换虚拟桌面范围", y, labelW, boxW, HK_VD, _hkVdMods, _hkVdKey); y += rowH;

            _hotkeyStatus = new Label
            {
                Left = 14, Top = y + 2, Width = g.Width - 28, Height = 16,
                ForeColor = Color.FromArgb(200, 60, 60), AutoSize = false
            };
            g.Controls.Add(_hotkeyStatus);
        }

        private TextBox MakeHotkeyRow(GroupBox g, string text, int top, int labelW, int boxW,
            int action, int mods, int vk)
        {
            var lbl = new Label
            {
                Text = text, Left = 14, Top = top + 4, Width = labelW, AutoSize = false
            };
            var box = new TextBox
            {
                Left = 14 + labelW, Top = top, Width = boxW,
                ReadOnly = true, TextAlign = HorizontalAlignment.Center,
                Text = HotkeySpec.Describe(mods, vk),
                Cursor = Cursors.Hand,
                Tag = action
            };
            box.KeyDown += OnHotkeyBoxKeyDown;
            box.Enter += delegate { if (_hotkeyStatus != null) _hotkeyStatus.Text = ""; };
            g.Controls.Add(lbl);
            g.Controls.Add(box);
            return box;
        }

        private void OnHotkeyBoxKeyDown(object sender, KeyEventArgs e)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;

            var box = sender as TextBox;
            if (box == null) return;

            int vk = (int)e.KeyCode;
            if (HotkeySpec.IsModifierKey(vk))
                return;   // 只按下了修饰键，继续等主键

            int mods = 0;
            if ((e.Modifiers & Keys.Control) != 0) mods |= HotkeySpec.MOD_CTRL;
            if ((e.Modifiers & Keys.Alt) != 0) mods |= HotkeySpec.MOD_ALT;
            if ((e.Modifiers & Keys.Shift) != 0) mods |= HotkeySpec.MOD_SHIFT;

            if (!HotkeySpec.IsValidMods(mods) || !HotkeySpec.IsValidKey(vk))
            {
                WarnHotkey("快捷键需包含 Alt / Ctrl / Shift 等修饰键。");
                return;
            }

            int action = box.Tag is int ? (int)box.Tag : -1;
            if (HotkeyConflicts(action, mods, vk))
            {
                WarnHotkey("该组合键已被其他动作占用，请换一个。");
                return;
            }

            SetHotkey(action, mods, vk);
            box.Text = HotkeySpec.Describe(mods, vk);
            if (_hotkeyStatus != null) _hotkeyStatus.Text = "";
        }

        private void SetHotkey(int action, int mods, int vk)
        {
            switch (action)
            {
                case HK_SWITCH: _hkSwitchMods = mods; _hkSwitchKey = vk; break;
                case HK_CLOSE: _hkCloseMods = mods; _hkCloseKey = vk; break;
                case HK_SCOPE: _hkScopeMods = mods; _hkScopeKey = vk; break;
                case HK_VD: _hkVdMods = mods; _hkVdKey = vk; break;
            }
        }

        private bool HotkeyConflicts(int action, int mods, int vk)
        {
            if (action != HK_SWITCH && mods == _hkSwitchMods && vk == _hkSwitchKey) return true;
            if (action != HK_CLOSE && mods == _hkCloseMods && vk == _hkCloseKey) return true;
            if (action != HK_SCOPE && mods == _hkScopeMods && vk == _hkScopeKey) return true;
            if (action != HK_VD && mods == _hkVdMods && vk == _hkVdKey) return true;
            return false;
        }

        private void WarnHotkey(string msg)
        {
            if (_hotkeyStatus != null) _hotkeyStatus.Text = msg;
        }

        /// <summary>把一份设置的值同步到界面控件（“恢复默认”时复用）。</summary>
        private void ApplyToControls(AppSettings s)
        {
            _cardSize.SelectedIndex = Math.Max(0, Math.Min(2, (int)s.CardSize));
            _theme.SelectedIndex = Math.Max(0, Math.Min(2, (int)s.Theme));
            _badges.Checked = s.ShowNumberBadges;
            _subtitle.Checked = s.ShowAppSubtitle;
            _scopeAll.Checked = s.ScopeAllMonitors;
            _allVd.Checked = s.ShowAllVirtualDesktops;
            _startup.Checked = s.RunAtStartup;

            _hkSwitchMods = s.SwitchMods; _hkSwitchKey = s.SwitchKey;
            _hkCloseMods = s.CloseMods; _hkCloseKey = s.CloseKey;
            _hkScopeMods = s.ScopeMods; _hkScopeKey = s.ScopeKey;
            _hkVdMods = s.VdMods; _hkVdKey = s.VdKey;

            SyncHotkeyBox(HK_SWITCH, _hkSwitchMods, _hkSwitchKey);
            SyncHotkeyBox(HK_CLOSE, _hkCloseMods, _hkCloseKey);
            SyncHotkeyBox(HK_SCOPE, _hkScopeMods, _hkScopeKey);
            SyncHotkeyBox(HK_VD, _hkVdMods, _hkVdKey);

            if (_hotkeyStatus != null) _hotkeyStatus.Text = "";
        }

        private void SyncHotkeyBox(int action, int mods, int vk)
        {
            var box = _hkBoxes[action];
            if (box != null) box.Text = HotkeySpec.Describe(mods, vk);
        }

        /// <summary>「恢复默认」：确认后把全部设置恢复为程序默认值并立即保存生效。</summary>
        private void OnResetDefaults()
        {
            var dr = MessageBox.Show(this,
                "将把外观、切换范围、快捷键和常规设置全部恢复为默认值。\n"
                + "快捷键默认：切换窗口 Alt+Tab、关闭窗口 Alt+W、切换显示范围 Alt+`、切换虚拟桌面范围 Alt+V。\n\n"
                + "确定要恢复默认并立即生效吗？",
                "恢复默认设置", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (dr != DialogResult.OK) return;

            ApplyToControls(new AppSettings());
            Commit();
        }

        /// <summary>把控件值写回设置并持久化 / 应用。返回是否成功。</summary>
        private bool Commit()
        {
            try
            {
                _settings.CardSize = (CardSizePreset)Math.Max(0, Math.Min(2, _cardSize.SelectedIndex));
                _settings.Theme = (ThemeMode)Math.Max(0, Math.Min(2, _theme.SelectedIndex));
                _settings.ShowAllVirtualDesktops = _allVd.Checked;
                _settings.ScopeAllMonitors = _scopeAll.Checked;
                _settings.RunAtStartup = _startup.Checked;
                _settings.ShowNumberBadges = _badges.Checked;
                _settings.ShowAppSubtitle = _subtitle.Checked;

                _settings.SwitchMods = _hkSwitchMods;
                _settings.SwitchKey = _hkSwitchKey;
                _settings.CloseMods = _hkCloseMods;
                _settings.CloseKey = _hkCloseKey;
                _settings.ScopeMods = _hkScopeMods;
                _settings.ScopeKey = _hkScopeKey;
                _settings.VdMods = _hkVdMods;
                _settings.VdKey = _hkVdKey;

                _settings.Save();

                // 开机自启：由计划任务实现（登录时以最高权限静默启动）。
                // 注册 / 删除任务需要管理员权限——未提权时会弹一次 UAC，
                // 由提权子进程完成；用户取消则回滚复选框显示，其余设置保持已保存。
                bool wantStartup = _startup.Checked;
                if (wantStartup != StartupTask.IsInstalled())
                {
                    string err;
                    if (!StartupTask.TryApply(wantStartup, out err))
                    {
                        MessageBox.Show(this,
                            "设置「开机时自动启动」失败：" + err + "\n\n"
                            + "该功能通过计划任务实现，需以管理员身份注册，"
                            + "以便开机后自动获得管理员权限（切换任务管理器等窗口无需再手动提权）。",
                            "开机自启", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        _startup.Checked = StartupTask.IsInstalled();
                    }
                }

                if (_onApplied != null)
                {
                    try { _onApplied(); } catch { }
                }
                return true;
            }
            catch (Exception ex)
            {
                // 设置页异常不再被静默吞掉，弹出真实原因，便于定位
                MessageBox.Show("保存设置失败：" + ex.Message, "同屏 Alt+Tab 切换器",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
    }
}
