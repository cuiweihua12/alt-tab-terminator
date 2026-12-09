using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace AltTabTerminator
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
        private readonly CheckBox _acrylic;
        private readonly TrackBar _glassOpacity;
        private readonly Label _glassValue;

        private SettingsForm(AppSettings settings, Action onApplied)
        {
            _settings = settings;
            _onApplied = onApplied;

            Text = "同屏 Alt+Tab 切换器 - 设置";
            Icon = AppResources.AppIcon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(440, 530);
            Font = new Font("Microsoft YaHei UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;

            int pad = 16, gap = 8;
            int left = pad, top = pad;

            // ---- 外观分组 ----
            var grpLook = new GroupBox
            {
                Text = "外观",
                Bounds = new Rectangle(pad, top, ClientSize.Width - pad * 2, 202)
            };
            BuildLookGroup(grpLook, out _cardSize, out _theme, out _badges, out _subtitle, out _acrylic,
                out _glassOpacity, out _glassValue);
            Controls.Add(grpLook);

            // ---- 切换范围分组 ----
            var grpScope = new GroupBox
            {
                Text = "切换范围",
                Bounds = new Rectangle(pad, grpLook.Bottom + gap, ClientSize.Width - pad * 2, 168)
            };
            BuildScopeGroup(grpScope, out _allVd, out _scopeAll);
            Controls.Add(grpScope);

            // ---- 常规分组 ----
            var grpGeneral = new GroupBox
            {
                Text = "常规",
                Bounds = new Rectangle(pad, grpScope.Bottom + gap, ClientSize.Width - pad * 2, 64)
            };
            _startup = new CheckBox
            {
                Text = "开机时自动启动",
                Left = 14, Top = 26, Width = grpGeneral.Width - 28,
                Checked = AppSettings.IsStartupEnabled()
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

            Controls.Add(btnOk);
            Controls.Add(btnApply);
            Controls.Add(btnCancel);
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
            out CheckBox badges, out CheckBox subtitle, out CheckBox acrylic,
            out TrackBar glassOpacity, out Label glassValue)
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
            acrylic = new CheckBox
            {
                Text = "面板背景使用毛玻璃（亚克力；较吃性能，卡顿时可关闭）",
                Left = 14, Top = 120, Width = g.Width - 28,
                Checked = _settings.UseAcrylic
            };

            // 面板背景不透明度滑条：越左越透（0=全透磨砂，90 近实色），实时刷新右侧百分比
            int gp = _settings.GlassOpacityPercent;
            if (gp < 0) gp = 0;
            if (gp > 90) gp = 90;

            var lblOpacity = new Label { Text = "面板不透明度：", Left = 14, Top = 158, AutoSize = true };
            glassOpacity = new TrackBar
            {
                Left = 104, Top = 146, Width = 232, Height = 45,
                Minimum = 0, Maximum = 90, TickFrequency = 10,
                SmallChange = 5, LargeChange = 10, Value = gp,
                AutoSize = false
            };
            glassValue = new Label
            {
                Text = gp + "%", Left = 340, Top = 158, Width = 48, AutoSize = false
            };
            // out 参数不能进 lambda：先取局部引用再订阅
            TrackBar tbLocal = glassOpacity;
            Label lblLocal = glassValue;
            tbLocal.ValueChanged += (s, e) =>
            {
                try { lblLocal.Text = tbLocal.Value + "%"; } catch { }
            };

            g.Controls.Add(lblSize);
            g.Controls.Add(cardSize);
            g.Controls.Add(lblTheme);
            g.Controls.Add(theme);
            g.Controls.Add(badges);
            g.Controls.Add(subtitle);
            g.Controls.Add(acrylic);
            g.Controls.Add(lblOpacity);
            g.Controls.Add(glassOpacity);
            g.Controls.Add(glassValue);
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
                _settings.UseAcrylic = _acrylic.Checked;
                _settings.GlassOpacityPercent = Math.Max(0, Math.Min(90, _glassOpacity.Value));

                _settings.Save();
                AppSettings.SetStartup(_startup.Checked);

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
