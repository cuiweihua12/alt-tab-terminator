using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 程序主体：装低级键盘钩子接管 Alt+Tab，按鼠标所在显示器（或全部显示器）筛选窗口，
    /// 弹出缩略图面板，松开 Alt 时把选中窗口切到前台。
    /// 基于 v2 稳定版本增量改造：钩子回调全程 try/catch、打开设置不卸载钩子、
    /// 预热复用、非阻塞激活重试。
    /// </summary>
    internal sealed class SwitcherContext : ApplicationContext
    {
        private static SwitcherContext _inst;

        private IntPtr _hook = IntPtr.Zero;
        private Native.HookProc _hookProc;
        private MsgWindow _msg;
        private ThumbnailPanel _panel;
        private NotifyIcon _tray;

        private AppSettings _cfg;

        private readonly List<WindowInfo> _items = new List<WindowInfo>();
        private int _sel;
        private bool _open;

        // 本次会话的作用域：false=跟随鼠标所在屏，true=全部屏。
        // 初值取设置默认；打开时按 Alt+` 可临时翻转。
        private bool _scopeAll;

        // Alt 按下时预热快照
        private List<WindowInfo> _warm;
        private IntPtr _warmMon;
        private bool _warmAll;
        private int _warmTick;

        private const int WarmValidMs = 2500;

        private System.Windows.Forms.Timer _retryTimer;
        private IntPtr _retryTarget = IntPtr.Zero;
        private int _retryStage;
        private bool _retryElevated;

        public SwitcherContext()
        {
            _inst = this;
            try { _cfg = AppSettings.Load(); } catch { _cfg = new AppSettings(); }
            _scopeAll = _cfg.ScopeAllMonitors;

            BuildTray();

            _msg = new MsgWindow(OnTab, OnAltUp, OnEscape, OnPrewarm, OnToggleScope, OnDigit);
            _panel = new ThumbnailPanel();
            _panel.RowActivated += OnRowActivated;
            _panel.Configure(_cfg, _scopeAll);

            _hookProc = HookProc;
            _hook = Native.SetWindowsHookEx(
                Native.WH_KEYBOARD_LL, _hookProc, Native.GetModuleHandle(null), 0);

            if (_hook == IntPtr.Zero)
            {
                MessageBox.Show("键盘钩子安装失败，程序无法工作。\n请尝试以管理员身份运行。",
                    "同屏 Alt+Tab 切换器", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BuildTray()
        {
            _tray = new NotifyIcon();
            try { _tray.Icon = AppResources.AppIcon; }
            catch { _tray.Icon = SystemIcons.Application; }
            _tray.Text = "同屏 Alt+Tab 切换器";
            _tray.Visible = true;

            var menu = new ContextMenuStrip();
            menu.Items.Add("设置...", null, (s, e) => OpenSettings());
            menu.Items.Add("使用说明", null, (s, e) => ShowAbout());

            if (!Native.IsCurrentProcessElevated())
            {
                var eleItem = new ToolStripMenuItem("以管理员身份重启（切换任务管理器等）");
                eleItem.Click += (s, e) => RestartElevated();
                menu.Items.Add(eleItem);
            }
            else
            {
                menu.Items.Add("当前以管理员身份运行").Enabled = false;
            }

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => OpenSettings();
        }

        private void OpenSettings()
        {
            // 打开设置不卸载、不暂停键盘钩子；设置窗口是普通可激活窗口。
            SettingsForm.ShowOnce(_cfg, OnSettingsApplied);
        }

        private void OnSettingsApplied()
        {
            _scopeAll = _cfg.ScopeAllMonitors;
            try { _panel.Configure(_cfg, _scopeAll); } catch { }
        }

        private void RestartElevated()
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                // 先释放单实例互斥体，否则新起的进程会被自己挡在门外
                Program.ReleaseSingleInstance();
                System.Diagnostics.Process.Start(psi);
            }
            catch { return; }
            ExitApp();
        }

        private void ShowAbout()
        {
            MessageBox.Show(
                "同屏 Alt+Tab 切换器 v7\n\n" +
                "把鼠标放到哪块屏，按住 Alt 再按 Tab，\n" +
                "缩略图列表默认只包含这块屏上的窗口。\n\n" +
                "· Tab / Shift+Alt+Tab：前 / 后选择\n" +
                "· 鼠标移动到卡片：选中；点击：直接切换\n" +
                "· 按住 Alt 按数字 1~9：直选对应窗口\n" +
                "· 按住 Alt 按 `（Tab 上方）：当前屏 / 全部屏\n" +
                "· 滚轮：窗口较多时滚动\n" +
                "· Esc：取消；松开 Alt：切到选中窗口\n\n" +
                "更多选项见托盘菜单「设置」。",
                "同屏 Alt+Tab 切换器", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ExitApp()
        {
            if (_retryTimer != null)
            {
                _retryTimer.Stop();
                _retryTimer.Dispose();
                _retryTimer = null;
            }
            if (_hook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            if (_panel != null)
            {
                _panel.HidePanel();
                _panel.Dispose();
                _panel = null;
            }
            if (_msg != null)
            {
                _msg.DestroyHandle();
                _msg = null;
            }
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
            ExitThread();
        }

        // ==================== 键盘钩子 ====================

        private static IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode == 0 && _inst != null && _inst._msg != null)
                {
                    int msg = (int)wParam;
                    bool isDown = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
                    bool isUp = msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP;

                    if (isDown || isUp)
                    {
                        var kbd = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                        int vk = kbd.vkCode;

                        // Alt+Tab：自己接管
                        if (isDown && vk == Native.VK_TAB && Native.IsDown(Native.VK_MENU))
                        {
                            int dir = Native.IsDown(Native.VK_SHIFT) ? -1 : 1;
                            _inst._msg.Post(MsgWindow.WM_APP_TAB, dir, 0);
                            return new IntPtr(1);
                        }

                        // Alt 单独按下：预热
                        if (isDown && !_inst._open
                            && (vk == Native.VK_MENU || vk == Native.VK_LMENU || vk == Native.VK_RMENU)
                            && !Native.IsDown(Native.VK_TAB))
                        {
                            _inst._msg.Post(MsgWindow.WM_APP_PREWARM, 0, 0);
                        }

                        // Alt 松开：提交
                        if (isUp && (vk == Native.VK_MENU || vk == Native.VK_LMENU || vk == Native.VK_RMENU))
                            _inst._msg.Post(MsgWindow.WM_APP_ALTUP, 0, 0);

                        // Alt+` ：切换作用域（面板打开时）
                        if (isDown && _inst._open && vk == Native.VK_OEM_3 && Native.IsDown(Native.VK_MENU))
                        {
                            _inst._msg.Post(MsgWindow.WM_APP_SCOPE, 0, 0);
                            return new IntPtr(1);
                        }

                        // Alt+1..9：直选（面板打开时）
                        if (isDown && _inst._open && Native.IsDown(Native.VK_MENU)
                            && vk >= Native.VK_1 && vk <= Native.VK_9)
                        {
                            _inst._msg.Post(MsgWindow.WM_APP_DIGIT, vk - Native.VK_1 + 1, 0);
                            return new IntPtr(1);
                        }

                        // Esc：取消
                        if (isDown && vk == Native.VK_ESCAPE && _inst._open)
                        {
                            _inst._msg.Post(MsgWindow.WM_APP_ESC, 0, 0);
                            return new IntPtr(1);
                        }
                    }
                }
            }
            catch
            {
                // 钩子回调绝不抛异常：异常冒泡回钩子链会导致系统静默卸载钩子
            }

            return Native.CallNextHookEx(
                _inst != null ? _inst._hook : IntPtr.Zero, nCode, wParam, lParam);
        }

        // ==================== 枚举（当前屏 / 全部屏） ====================

        private static IntPtr CursorMonitor()
        {
            var pt = Native.GetCursorPoint();
            return Native.MonitorFromPoint(new Native.POINT { X = pt.X, Y = pt.Y },
                Native.MONITOR_DEFAULTTONEAREST);
        }

        /// <summary>全部屏时的定位基准：返回包含光标屏工作区；调用方据此居中面板。</summary>
        private static Rectangle AllMonitorsAnchor()
        {
            // 以虚拟屏整体工作区定位：用 SM_CXVIRTUALSCREEN 等即可，这里取系统信息
            int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
            int vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
            int vw = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN);
            int vh = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
            if (vw <= 0 || vh <= 0)
                return Native.GetMonitorRect(CursorMonitor(), true);
            // 去掉任务栏高度（粗略：用主屏工作区高度不跨屏），居中用整体虚拟屏即可
            return new Rectangle(vx, vy, vw, vh);
        }

        private void CollectScope(bool all, IntPtr mon, List<WindowInfo> list)
        {
            var exclude = new[]
            {
                SafeHandleOf(_panel),
                SafeHandleOf(_msg)
            };
            if (all)
                WindowEnumerator.CollectAll(list, exclude, _cfg.ShowAllVirtualDesktops);
            else
                WindowEnumerator.Collect(mon, list, exclude, _cfg.ShowAllVirtualDesktops);
        }

        // ==================== 面板逻辑 ====================

        private void OnPrewarm()
        {
            if (_open) return;
            try
            {
                bool all = _cfg.ScopeAllMonitors;
                IntPtr mon = CursorMonitor();
                var list = new List<WindowInfo>();
                CollectScope(all, mon, list);
                _warm = list;
                _warmMon = mon;
                _warmAll = all;
                _warmTick = Environment.TickCount;
            }
            catch { }
        }

        private void OnTab(int dir)
        {
            if (!_open) OpenPanel(dir);
            else MoveSelection(dir);
        }

        private void OpenPanel(int dir)
        {
            bool all = _scopeAll;
            IntPtr mon = CursorMonitor();

            bool useWarm = _warm != null && _warmAll == all
                && (all || _warmMon == mon)
                && Environment.TickCount - _warmTick < WarmValidMs;

            _items.Clear();
            if (useWarm)
            {
                foreach (var w in _warm)
                    if (Native.IsWindow(w.Hwnd)) _items.Add(w);
                _warm = null;
            }
            else
            {
                CollectScope(all, mon, _items);
            }

            if (_items.Count == 0) return;

            IntPtr fg = Native.GetForegroundWindow();
            int idx = _items.FindIndex(w => w.Hwnd == fg);
            if (dir < 0)
                _sel = idx >= 0 ? (idx - 1 + _items.Count) % _items.Count : _items.Count - 1;
            else
                _sel = idx >= 0 ? (idx + 1) % _items.Count : 0;

            Rectangle work = all ? AllMonitorsAnchor() : Native.GetMonitorRect(mon, true);
            IntPtr scopeMon = all ? IntPtr.Zero : mon;
            try
            {
                _panel.Configure(_cfg, all);
                _panel.ShowList(_items, _sel, work, scopeMon, all);
                _open = true;
            }
            catch (Exception ex)
            {
                // 面板窗口类注册失败（Win32 1410「类已存在」）等异常不能吞掉，
                // 否则表现为「按 Alt+Tab 毫无反应」，日志里也查不到原因。
                _open = false;
                Program.LogException("Panel", ex);
                NotifyPanelFailure(ex);
            }
        }

        private void MoveSelection(int dir)
        {
            int n = _items.Count;
            if (n == 0 || _panel == null) return;
            _sel = ((_sel + dir) % n + n) % n;
            TrySelect(_sel);
        }

        private void OnDigit(int n1based)
        {
            if (!_open || _panel == null) return;
            int idx = n1based - 1;
            if (idx < 0 || idx >= _items.Count) return;
            _sel = idx;
            TrySelect(_sel);
        }

        private void OnToggleScope()
        {
            if (!_open) return;
            // 临时翻转本次会话作用域并立刻重建面板
            _scopeAll = !_scopeAll;
            try
            {
                _panel.HidePanel();
            }
            catch { }
            _open = false;
            _items.Clear();
            OpenPanel(0);
        }

        private void OnAltUp()
        {
            if (!_open) return;
            _open = false;

            var items = _items;
            int sel = _sel;

            if (_panel != null) _panel.HidePanel();

            if (sel >= 0 && sel < items.Count)
            {
                IntPtr tgt = items[sel].Hwnd;
                IntPtr fg = Native.GetForegroundWindow();
                if (fg != IntPtr.Zero && fg != tgt)
                    Native.PostMessage(fg, Native.WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
                BeginActivate(tgt);
            }

            // 作用域回到设置默认（临时翻转不持久化）
            _scopeAll = _cfg.ScopeAllMonitors;
            _warm = null;
            _items.Clear();
        }

        private void OnEscape()
        {
            if (!_open) return;
            _open = false;
            if (_panel != null) _panel.HidePanel();
            _scopeAll = _cfg.ScopeAllMonitors;
            _warm = null;
            _items.Clear();
        }

        private void OnRowActivated(IntPtr hwnd)
        {
            if (!_open) return;
            _open = false;
            if (_panel != null) _panel.HidePanel();
            _warm = null;
            _items.Clear();
            BeginActivate(hwnd);
        }

        // ==================== 激活（非阻塞重试，沿用 v2） ====================

        /// <summary>安全取窗口句柄：句柄创建失败时返回 Zero，不让枚举整体失败。</summary>
        private static IntPtr SafeHandleOf(Control c)
        {
            if (c == null) return IntPtr.Zero;
            try { return c.Handle; }
            catch (Exception ex) { Program.LogException("Handle", ex); return IntPtr.Zero; }
        }

        private static IntPtr SafeHandleOf(NativeWindow w)
        {
            if (w == null) return IntPtr.Zero;
            try { return w.Handle; }
            catch (Exception ex) { Program.LogException("Handle", ex); return IntPtr.Zero; }
        }

        /// <summary>安全切换选中项：面板不可用时静默忽略，不影响键盘接管。</summary>
        private void TrySelect(int idx)
        {
            try { if (_panel != null) _panel.SelectIndex(idx); }
            catch { }
        }

        private bool _panelFailNotified;

        private void NotifyPanelFailure(Exception ex)
        {
            if (_panelFailNotified || _tray == null) return;
            _panelFailNotified = true;
            try
            {
                _tray.BalloonTipTitle = "切换面板无法显示";
                _tray.BalloonTipText = "面板创建失败：" + ex.Message +
                    "\n诊断（含本进程窗口类清单）已写入 " + Program.LogPath;
                _tray.ShowBalloonTip(6000);
            }
            catch { }
        }

        private void BeginActivate(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return;

            bool elevated;
            if (Native.ActivateWindowOnce(hwnd, out elevated)) return;

            _retryTarget = hwnd;
            _retryElevated = elevated;
            _retryStage = 0;
            if (_retryTimer == null)
            {
                _retryTimer = new System.Windows.Forms.Timer();
                _retryTimer.Interval = 40;
                _retryTimer.Tick += OnRetryTick;
            }
            _retryTimer.Start();
        }

        private void OnRetryTick(object sender, EventArgs e)
        {
            _retryTimer.Stop();
            if (_retryTarget == IntPtr.Zero) return;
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
                _retryTimer.Start();
                return;
            }

            if (!Native.ForceActivate(_retryTarget) && _retryElevated)
                NotifyNeedsElevation();
            _retryTarget = IntPtr.Zero;
        }

        private bool _elevNotified;

        private void NotifyNeedsElevation()
        {
            if (_elevNotified || _tray == null) return;
            _elevNotified = true;
            try
            {
                _tray.BalloonTipTitle = "需要管理员权限";
                _tray.BalloonTipText = "目标窗口是管理员程序，普通权限无法切到它。点托盘菜单“以管理员身份重启”后即可一次切换。";
                _tray.ShowBalloonTip(5000);
            }
            catch { }
        }
    }
}
