using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 程序主体：装键盘 / 鼠标低级钩子接管 Alt+Tab 与滚轮、点击外部事件，
    /// 按鼠标所在屏筛选窗口并弹出面板，松开 Alt 时把选中窗口切到前台；
    /// 兼顾托盘菜单、设置页、模式切换与提权重试。
    /// </summary>
    internal sealed class SwitcherContext : ApplicationContext
    {
        private readonly AppSettings _settings;
        private readonly MruTracker _mru = new MruTracker();
        private readonly PanelHost _host;
        private readonly MsgWindow _msg;
        private NotifyIcon _tray;

        private IntPtr _kbdHook = IntPtr.Zero;
        private Native.HookProc _kbdProc;

        // 外部点击关闭：用 120ms 轻量轮询替代全局低级鼠标钩子。
        // 低级鼠标钩子会把整机鼠标输入都串到本进程 UI 线程上，UI 一忙整机鼠标就卡。
        private Timer _outsideTimer;
        private bool _lBtnWasDown;

        private bool _paused;          // 打开设置页时暂停接管
        private bool _allMode;
        private HotkeySpec _hotkey;

        // 非阻塞激活重试
        private Timer _retryTimer;
        private IntPtr _retryTarget = IntPtr.Zero;
        private int _retryStage;
        private bool _retryElevated;
        private bool _elevNotified;

        private SettingsForm _settingsForm;

        public SwitcherContext()
        {
            _settings = SettingsStore.Load();
            _hotkey = HotkeySpec.FromStorage(_settings.ModeSwitchHotkey);
            _allMode = _settings.StartInAllDisplays;

            _host = new PanelHost(_settings, _mru);
            _host.ActivateRequested += OnActivateRequested;

            _retryTimer = new Timer();
            _retryTimer.Interval = 40;
            _retryTimer.Tick += RetryTick;

            // 外部点击关闭：常驻 120ms 轮询，每次只做两次极轻的 API 调用（读按键状态 + 取光标），
            // 不占用钩子链；面板没打开时几乎零成本。
            _outsideTimer = new Timer();
            _outsideTimer.Interval = 120;
            _outsideTimer.Tick += OutsideTick;
            _outsideTimer.Start();

            _msg = new MsgWindow(OnTab, OnAltUp, OnEsc, OnPrewarm, OnArrow, OnHotkey, OnEnter, OnWheel, null);
            InstallHooks();
            BuildTray();
        }

        // ==================== 钩子 ====================

        private void InstallHooks()
        {
            IntPtr hmod = Native.GetModuleHandle(null);
            _kbdProc = KeyboardHook;
            _kbdHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _kbdProc, hmod, 0);
            if (_kbdHook == IntPtr.Zero)
            {
                // 钩子没装上，Alt+Tab 会完全没反应；明确提示，避免用户以为程序坏了。
                AppLog.Write("SetWindowsHookEx(WH_KEYBOARD_LL) 失败，lastError="
                    + Marshal.GetLastWin32Error());
                try
                {
                    MessageBox.Show(
                        "键盘钩子安装失败，Alt+Tab 接管将无法工作。\n\n"
                        + "请尝试：\n"
                        + "1) 右键以管理员身份运行；\n"
                        + "2) 退出可能抢占键盘的安全软件后重试。",
                        "同屏 Alt+Tab 切换器",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
            }
        }

        private IntPtr KeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            // 低级钩子回调绝不能抛异常：异常一旦冒泡回钩子链，Windows 会静默卸载本钩子，
            // 之后 Alt+Tab 将彻底无响应（只能重启程序）。此处与早期可用版本保持一致，加兜底。
            try
            {
            if (nCode >= 0 && !_paused)
            {
                var data = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                int vk = data.vkCode;
                int msg = wParam.ToInt32();
                bool down = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
                bool up = msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP;
                bool alt = Native.IsDown(Native.VK_MENU);

                // 模式切换快捷键（仅在面板打开时生效，避免抢占系统快捷键）
                if (down && _hotkey != null && _host.IsOpen && _hotkey.Matches(vk))
                {
                    _msg.Post(MsgWindow.WM_APP_HOTKEY, 0, 0);
                    return (IntPtr)1;
                }

                // Alt+Tab 接管
                if (vk == Native.VK_TAB && alt)
                {
                    if (down)
                    {
                        bool shift = Native.IsDown(Native.VK_SHIFT);
                        _msg.Post(MsgWindow.WM_APP_TAB, shift ? -1 : 1, 0);
                    }
                    return (IntPtr)1;   // 吞掉按下与抬起，屏蔽系统原生切换器
                }

                if (_host.IsOpen)
                {
                    if (down && (vk == Native.VK_LEFT || vk == Native.VK_RIGHT
                              || vk == Native.VK_UP || vk == Native.VK_DOWN))
                    {
                        _msg.Post(MsgWindow.WM_APP_ARROW, vk, 0);
                        return (IntPtr)1;
                    }
                    if (down && vk == Native.VK_ESCAPE)
                    {
                        _msg.Post(MsgWindow.WM_APP_ESC, 0, 0);
                        return (IntPtr)1;
                    }
                    if (down && vk == Native.VK_RETURN)
                    {
                        _msg.Post(MsgWindow.WM_APP_ENTER, 0, 0);
                        return (IntPtr)1;
                    }
                }

                if (up && (vk == Native.VK_LMENU || vk == Native.VK_RMENU || vk == Native.VK_MENU))
                {
                    if (_host.IsOpen)
                        _msg.Post(MsgWindow.WM_APP_ALTUP, 0, 0);
                }

                if (down && !_host.IsOpen
                    && (vk == Native.VK_LMENU || vk == Native.VK_RMENU || vk == Native.VK_MENU))
                {
                    _msg.Post(MsgWindow.WM_APP_PREWARM, 0, 0);
                }
            }
            }
            catch { }   // 钩子回调吞掉一切异常，宁可漏一次按键也不能让钩子被系统卸载
            return Native.CallNextHookEx(_kbdHook, nCode, wParam, lParam);
        }

        // ==================== 钩子事件 ====================

        private void OnTab(int dir)
        {
            if (_host.IsOpen)
                _host.Next(dir);
            else
                _host.Open(dir > 0, _allMode);
        }

        private void OnAltUp()
        {
            if (_host.IsOpen)
                _host.Commit();
        }

        private void OnEsc()
        {
            if (_host.IsOpen)
                _host.Cancel();
        }

        private void OnEnter()
        {
            if (_host.IsOpen)
                _host.Commit();
        }

        private void OnArrow(int vk)
        {
            if (_host.IsOpen)
                _host.MoveArrow(vk);
        }

        private void OnHotkey()
        {
            if (_host.IsOpen)
            {
                _host.ToggleAllMode();
                _allMode = _host.AllMode;
            }
        }

        private void OnWheel(int delta)
        {
            if (!_host.IsOpen)
                return;
            Native.POINT p;
            if (Native.GetCursorPos(out p))
                _host.HandleWheel(new Point(p.X, p.Y), delta);
        }

        private void OnMouse(int x, int y)
        {
            if (!_host.IsOpen)
                return;
            _host.HandleOutsideClick(new Point(x, y));
        }

        private void OnPrewarm()
        {
            // 按 Alt、还没按 Tab 的间隙：后台预热窗口枚举，降低首次弹出顿挫。
            _host.Prewarm();
        }

        /// <summary>面板打开期间的轻量轮询：检测“面板外左键按下”用于关闭面板。</summary>
        private void OutsideTick(object sender, EventArgs e)
        {
            if (!_host.IsOpen)
            {
                _lBtnWasDown = false;
                return;
            }
            bool down = Native.IsDown(Native.VK_LBUTTON);
            if (down && !_lBtnWasDown)
            {
                Native.POINT cp;
                if (Native.GetCursorPos(out cp))
                    _host.HandleOutsideClick(new System.Drawing.Point(cp.X, cp.Y));
            }
            _lBtnWasDown = down;
        }

        // ==================== 激活 ====================

        private void OnActivateRequested(IntPtr hwnd)
        {
            _mru.Track(hwnd);

            bool elevated;
            if (Native.ActivateWindowOnce(hwnd, out elevated))
            {
                _retryTarget = IntPtr.Zero;
                return;
            }
            _retryTarget = hwnd;
            _retryStage = 0;
            _retryElevated = elevated;
            _retryTimer.Start();
        }

        private void RetryTick(object sender, EventArgs e)
        {
            _retryTimer.Stop();
            if (_retryTarget == IntPtr.Zero)
                return;
            if (!Native.IsWindow(_retryTarget) || Native.GetForegroundWindow() == _retryTarget)
            {
                _retryTarget = IntPtr.Zero;
                return;
            }

            if (_retryStage == 0)
            {
                _retryStage = 1;
                bool elevated;
                Native.ActivateWindowOnce(_retryTarget, out elevated);
                _retryElevated = _retryElevated || elevated;
                _retryTimer.Start();
                return;
            }

            if (!Native.ForceActivate(_retryTarget) && _retryElevated)
                NotifyNeedsElevation();
            _retryTarget = IntPtr.Zero;
        }

        private void NotifyNeedsElevation()
        {
            if (_elevNotified || _tray == null)
                return;
            _elevNotified = true;
            try
            {
                _tray.BalloonTipTitle = "需要管理员权限";
                _tray.BalloonTipText = "目标窗口是管理员程序（如任务管理器-显示所有进程），普通权限无法切到它。点托盘菜单“以管理员身份重启”后即可一次切换。";
                _tray.ShowBalloonTip(5000);
            }
            catch { }
        }

        // ==================== 托盘 ====================

        private void BuildTray()
        {
            _tray = new NotifyIcon();
            Icon appIcon = null;
            try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            _tray.Icon = appIcon != null ? appIcon : SystemIcons.Application;
            _tray.Text = "同屏 Alt+Tab 切换器";
            _tray.Visible = true;
            _tray.DoubleClick += delegate { OpenSettings(); };
            RefreshTrayMenu();
        }

        private void RefreshTrayMenu()
        {
            var menu = new ContextMenuStrip();

            var miMode = new ToolStripMenuItem("全屏全显模式（Alt+` 切换）");
            miMode.Checked = _settings.StartInAllDisplays;
            miMode.CheckOnClick = false;
            miMode.Click += delegate
            {
                _settings.StartInAllDisplays = !_settings.StartInAllDisplays;
                _allMode = _settings.StartInAllDisplays;
                SettingsStore.Save(_settings);
                RefreshTrayMenu();
            };
            menu.Items.Add(miMode);

            var miMin = new ToolStripMenuItem("显示最小化窗口");
            miMin.Checked = _settings.ShowMinimized;
            miMin.Click += delegate
            {
                _settings.ShowMinimized = !_settings.ShowMinimized;
                SettingsStore.Save(_settings);
                _host.Rebuild();
                RefreshTrayMenu();
            };
            menu.Items.Add(miMin);

            var miDesk = new ToolStripMenuItem("显示其他虚拟桌面窗口");
            miDesk.Checked = _settings.ShowAllVirtualDesktops;
            miDesk.Click += delegate
            {
                _settings.ShowAllVirtualDesktops = !_settings.ShowAllVirtualDesktops;
                SettingsStore.Save(_settings);
                _host.Rebuild();
                RefreshTrayMenu();
            };
            menu.Items.Add(miDesk);

            menu.Items.Add(new ToolStripSeparator());

            var miSet = new ToolStripMenuItem("设置…");
            miSet.Click += delegate { OpenSettings(); };
            menu.Items.Add(miSet);

            menu.Items.Add(new ToolStripSeparator());

            var miHelp = new ToolStripMenuItem("使用说明 / 关于");
            miHelp.Click += ShowAbout;
            menu.Items.Add(miHelp);

            var miElev = new ToolStripMenuItem("以管理员身份重启");
            miElev.Click += RestartElevated;
            menu.Items.Add(miElev);

            menu.Items.Add(new ToolStripSeparator());

            var miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { ExitThread(); };
            menu.Items.Add(miExit);

            _tray.ContextMenuStrip = menu;
        }

        private void OpenSettings()
        {
            if (_settingsForm != null && !_settingsForm.IsDisposed)
            {
                _settingsForm.Activate();
                return;
            }
            try
            {
                _settingsForm = new SettingsForm(_settings, OnSettingsChanged, OnSettingsVisibility);
                _settingsForm.Show();
                _settingsForm.Activate();
            }
            catch (Exception ex)
            {
                // 之前这里异常会被全局兜底静默吞掉，用户只看到“设置打不开 / 白屏”却不知原因。
                AppLog.Write("打开设置页失败: " + ex);
                if (_settingsForm != null)
                {
                    try { _settingsForm.Dispose(); } catch { }
                    _settingsForm = null;
                }
                _paused = false;
                try
                {
                    MessageBox.Show("设置窗口打开失败：\n\n" + ex.Message,
                        "同屏 Alt+Tab 切换器", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
            }
        }

        private void OnSettingsVisibility(bool visible)
        {
            _paused = visible;
            if (!visible && _settingsForm != null && _settingsForm.IsDisposed)
                _settingsForm = null;
        }

        private void OnSettingsChanged()
        {
            _hotkey = HotkeySpec.FromStorage(_settings.ModeSwitchHotkey);
            if (!_host.IsOpen)
                _allMode = _settings.StartInAllDisplays;
            _host.Rebuild();
            RefreshTrayMenu();
        }

        private void ShowAbout(object sender, EventArgs e)
        {
            MessageBox.Show(
                "同屏 Alt+Tab 缩略图切换器\n\n" +
                "· 鼠标放到目标屏，按住 Alt 再按 Tab：只列这块屏的窗口\n" +
                "· 松开 Alt 切换；Shift+Alt+Tab 反向\n" +
                "· 方向键在当前屏内移动；Alt+` 切换全屏全显模式\n" +
                "· 鼠标悬停或点击卡片切换；点卡片右上角 × 关闭该窗口\n" +
                "· 点击面板之外、或按 Esc 取消\n\n" +
                "早期版本遗留：本程序未签名，SmartScreen 提示时选“仍要运行”。",
                "同屏 Alt+Tab 切换器",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void RestartElevated(object sender, EventArgs e)
        {
            try
            {
                var psi = new ProcessStartInfo();
                psi.FileName = Application.ExecutablePath;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                ExitThread();
            }
            catch
            {
                // 用户取消 UAC 或提权失败：保持原进程
            }
        }

        // ==================== 释放 ====================

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_kbdHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_kbdHook);
                _kbdHook = IntPtr.Zero;

                if (_outsideTimer != null) { _outsideTimer.Stop(); _outsideTimer.Tick -= OutsideTick; _outsideTimer.Dispose(); }
                if (_retryTimer != null) { _retryTimer.Stop(); _retryTimer.Dispose(); }
                if (_host != null) _host.Dispose();
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
                if (_msg != null) _msg.ReleaseHandle();
            }
            base.Dispose(disposing);
        }
    }
}
