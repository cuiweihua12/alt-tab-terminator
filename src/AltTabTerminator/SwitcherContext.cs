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
        // 钩子跑在专用线程上并自建消息循环（见 StartHookThread）。
        private System.Threading.Thread _hookThread;
        private uint _hookThreadId;
        private readonly System.Threading.ManualResetEventSlim _hookReady =
            new System.Threading.ManualResetEventSlim(false);
        // 修饰键状态由钩子自己记录：MSDN 明确“回调触发时按键的异步状态尚未更新，
        // 不能在回调里用 GetAsyncKeyState 判断”，否则会偶发漏判 Alt，把 Alt+Tab
        // 放行给系统原生切换器。
        private volatile bool _altDown;
        private volatile bool _shiftDown;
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

        // 本次会话的虚拟桌面范围：false=只看当前虚拟桌面，true=包含其他虚拟桌面。
        // 初值取设置默认；打开时按 Alt+V 可临时翻转。
        private bool _scopeAllVd;

        // Alt 按下时预热快照
        private List<WindowInfo> _warm;
        private IntPtr _warmMon;
        private bool _warmAll;
        private bool _warmAllVd;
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
            _scopeAllVd = _cfg.ShowAllVirtualDesktops;

            BuildTray();

            _msg = new MsgWindow(OnTab, OnAltUp, OnEscape, OnPrewarm, OnToggleScope, OnToggleScopeVd, OnDigit, OnNav);
            _panel = new ThumbnailPanel();
            _panel.RowActivated += OnRowActivated;
            _panel.Configure(_cfg, _scopeAll);

            StartHookThread();
        }

        // ==================== 键盘钩子线程 ====================

        /// <summary>
        /// 在专用线程上安装低级键盘钩子，并让该线程泵消息。
        /// MSDN 建议：低级钩子应运行在“把工作交给工作线程后立即返回”的专用线程上，
        /// 且安装钩子的线程必须有消息循环。若把钩子装在这里的 UI 线程，UI 一旦忙
        /// （枚举窗口、重绘面板）就会拖住钩子回调，超过 LowLevelHooksTimeout 后系统
        /// 会静默摘掉钩子，表现为 Alt+Tab 偶尔落回系统原生切换器。
        /// 本钩子回调只做判断 + PostMessage，真正重活仍在 UI 线程。
        /// </summary>
        private void StartHookThread()
        {
            _hookThread = new System.Threading.Thread(HookThreadProc);
            _hookThread.IsBackground = true;
            _hookThread.Name = "AltTabTerminator.Hook";
            _hookThread.Start();

            // 等钩子装好（最多 3 秒），避免启动瞬间的按键先于钩子就绪而漏给系统
            _hookReady.Wait(3000);

            if (_hook == IntPtr.Zero)
            {
                MessageBox.Show("键盘钩子安装失败，程序无法工作。\n请尝试以管理员身份运行。",
                    "同屏 Alt+Tab 切换器", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void HookThreadProc()
        {
            _hookThreadId = Native.GetCurrentThreadId();
            _hookProc = HookProc;
            _hook = Native.SetWindowsHookEx(
                Native.WH_KEYBOARD_LL, _hookProc, Native.GetModuleHandle(null), 0);
            _hookReady.Set();

            if (_hook == IntPtr.Zero) return;

            // 低级钩子的回调经“向安装线程投递消息”的方式触发，本线程必须泵消息
            Native.MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }

            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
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
            _scopeAllVd = _cfg.ShowAllVirtualDesktops;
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
                "同屏 Alt+Tab 切换器 v18\n\n" +
                "把鼠标放到哪块屏，按住 Alt 再按 Tab，\n" +
                "缩略图列表默认只包含这块屏上的窗口。\n\n" +
                "· Tab / Shift+Alt+Tab：前 / 后选择\n" +
                "· 鼠标移动到卡片：选中；点击：直接切换\n" +
                "· 按住 Alt 按数字 1~9：直选对应窗口\n" +
                "· 按住 Alt 按 `（Tab 上方）：当前屏 / 全部屏\n" +
                "· 按住 Alt 按 V：是否包含其他虚拟桌面的窗口\n" +
                "· 方向键 / PageUp、PageDown：移动选择并滚动\n" +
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
            // 通知钩子线程退出消息循环（由该线程自行卸载钩子），并等它收尾
            if (_hookThreadId != 0)
            {
                try { Native.PostThreadMessage(_hookThreadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero); }
                catch { }
                try { if (_hookThread != null) _hookThread.Join(1000); } catch { }
            }
            else if (_hook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            try { _hookReady.Dispose(); } catch { }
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

                        // 修饰键状态自己记录（回调里 GetAsyncKeyState 不可靠，见字段注释）。
                        if (vk == Native.VK_MENU || vk == Native.VK_LMENU || vk == Native.VK_RMENU)
                        {
                            if (isDown) _inst._altDown = true;
                            else if (isUp) _inst._altDown = false;
                        }
                        if (vk == Native.VK_SHIFT || vk == Native.VK_LSHIFT || vk == Native.VK_RSHIFT)
                        {
                            if (isDown) _inst._shiftDown = true;
                            else if (isUp) _inst._shiftDown = false;
                        }

                        // Alt 是否按下：本地记录为主，再拿事件自带的 LLKHF_ALTDOWN 与
                        // GetAsyncKeyState 兜底，三者取或——只要 Alt 确实按着就一定判为按下。
                        bool altHeld = _inst._altDown
                            || (kbd.flags & Native.LLKHF_ALTDOWN) != 0
                            || Native.IsDown(Native.VK_MENU);
                        bool shiftHeld = _inst._shiftDown || Native.IsDown(Native.VK_SHIFT);

                        // Alt+Tab：自己接管
                        if (isDown && vk == Native.VK_TAB && altHeld)
                        {
                            int dir = shiftHeld ? -1 : 1;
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
                        if (isDown && _inst._open && vk == Native.VK_OEM_3 && altHeld)
                        {
                            _inst._msg.Post(MsgWindow.WM_APP_SCOPE, 0, 0);
                            return new IntPtr(1);
                        }

                        // Alt+V：临时切换“是否包含其他虚拟桌面的窗口”（面板打开时）
                        if (isDown && _inst._open && vk == Native.VK_V && altHeld)
                        {
                            _inst._msg.Post(MsgWindow.WM_APP_VD, 0, 0);
                            return new IntPtr(1);
                        }

                        // Alt+1..9：直选（面板打开时）
                        if (isDown && _inst._open && altHeld
                            && vk >= Native.VK_1 && vk <= Native.VK_9)
                        {
                            _inst._msg.Post(MsgWindow.WM_APP_DIGIT, vk - Native.VK_1 + 1, 0);
                            return new IntPtr(1);
                        }

                        // 方向键 / PageUp / PageDown / Home / End（面板打开时）：移动选择并自动滚动
                        if (isDown && _inst._open && altHeld)
                        {
                            int nav = 0;
                            switch (vk)
                            {
                                case Native.VK_LEFT: nav = 1; break;
                                case Native.VK_RIGHT: nav = 2; break;
                                case Native.VK_UP: nav = 3; break;
                                case Native.VK_DOWN: nav = 4; break;
                                case Native.VK_PRIOR: nav = 5; break;
                                case Native.VK_NEXT: nav = 6; break;
                                case Native.VK_HOME: nav = 7; break;
                                case Native.VK_END: nav = 8; break;
                            }
                            if (nav != 0)
                            {
                                _inst._msg.Post(MsgWindow.WM_APP_NAV, nav, 0);
                                return new IntPtr(1);
                            }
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

        private void CollectScope(bool all, IntPtr mon, List<WindowInfo> list)
        {
            var exclude = new[]
            {
                SafeHandleOf(_panel),
                SafeHandleOf(_msg)
            };
            if (all)
                WindowEnumerator.CollectAll(list, exclude, _scopeAllVd);
            else
                WindowEnumerator.Collect(mon, list, exclude, _scopeAllVd);
        }

        // ==================== 面板逻辑 ====================

        private void OnPrewarm()
        {
            if (_open) return;
            try
            {
                bool all = _scopeAll;
                IntPtr mon = CursorMonitor();
                var list = new List<WindowInfo>();
                CollectScope(all, mon, list);
                _warm = list;
                _warmMon = mon;
                _warmAll = all;
                _warmAllVd = _scopeAllVd;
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

            bool useWarm = _warm != null && _warmAll == all && _warmAllVd == _scopeAllVd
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

            // 无论是否“全部屏”，面板都只在鼠标所在屏居中显示；“全部屏”只扩大窗口集合，
            // 定位基准与 DPI 缩放一律取鼠标所在屏，避免面板压在屏幕接缝被劈成两半。
            Rectangle work = Native.GetMonitorRect(mon, true);
            IntPtr scopeMon = mon;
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

        /// <summary>方向键 / 翻页键：移动选择，面板会自动把选中项滚进视野。</summary>
        private void OnNav(int action)
        {
            if (!_open || _panel == null) return;
            int n = _items.Count;
            if (n == 0) return;
            int cols = Math.Max(1, _panel.Cols);
            int page = Math.Max(1, cols * Math.Max(1, _panel.VisibleRows));
            switch (action)
            {
                case 1: _sel = (_sel - 1 + n) % n; break;            // 左：上一个
                case 2: _sel = (_sel + 1) % n; break;                // 右：下一个
                case 3: _sel = Math.Max(0, _sel - cols); break;      // 上：上一行
                case 4: _sel = Math.Min(n - 1, _sel + cols); break;  // 下：下一行
                case 5: _sel = Math.Max(0, _sel - page); break;      // PageUp
                case 6: _sel = Math.Min(n - 1, _sel + page); break;  // PageDown
                case 7: _sel = 0; break;                             // Home
                case 8: _sel = n - 1; break;                         // End
                default: return;
            }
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

        private void OnToggleScopeVd()
        {
            if (!_open) return;
            // 临时翻转“是否包含其他虚拟桌面窗口”并立刻重建面板
            _scopeAllVd = !_scopeAllVd;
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
            _scopeAllVd = _cfg.ShowAllVirtualDesktops;
            _warm = null;
            _items.Clear();
        }

        private void OnEscape()
        {
            if (!_open) return;
            _open = false;
            if (_panel != null) _panel.HidePanel();
            _scopeAll = _cfg.ScopeAllMonitors;
            _scopeAllVd = _cfg.ShowAllVirtualDesktops;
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
