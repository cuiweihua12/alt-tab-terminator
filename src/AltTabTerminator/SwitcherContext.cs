using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 程序主体：装低级键盘钩子接管 Alt+Tab，按鼠标所在显示器筛选窗口，
    /// 弹出缩略图面板，松开 Alt 时真正把选中窗口切到前台。
    /// </summary>
    internal sealed class SwitcherContext : ApplicationContext
    {
        private static SwitcherContext _inst;

        private IntPtr _hook = IntPtr.Zero;
        private Native.HookProc _hookProc;      // 保持引用，防止被 GC 回收
        private MsgWindow _msg;
        private ThumbnailPanel _panel;
        private NotifyIcon _tray;

        private readonly List<WindowInfo> _items = new List<WindowInfo>();
        private int _sel;
        private bool _open;

        // Alt 按下时预热的窗口快照：短时间内按 Tab 直接复用，避免首次卡顿
        private List<WindowInfo> _warm;
        private IntPtr _warmMon;
        private int _warmTick;

        public SwitcherContext()
        {
            _inst = this;

            BuildTray();

            _msg = new MsgWindow(OnTab, OnAltUp, OnEscape, OnPrewarm);
            _panel = new ThumbnailPanel();
            _panel.RowActivated += OnRowActivated;

            _hookProc = HookProc;
            _hook = Native.SetWindowsHookEx(
                Native.WH_KEYBOARD_LL, _hookProc, Native.GetModuleHandle(null), 0);

            if (_hook == IntPtr.Zero)
            {
                MessageBox.Show("键盘钩子安装失败，程序无法工作。\n请尝试以管理员身份运行。",
                    "AltTabTerminator", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BuildTray()
        {
            _tray = new NotifyIcon();
            _tray.Icon = SystemIcons.Application;
            _tray.Text = "AltTabTerminator - 同屏 Alt+Tab 切换器";
            _tray.Visible = true;

            var menu = new ContextMenuStrip();
            menu.Items.Add("关于 / 使用说明", null, (s, e) => ShowAbout());

            // 普通权限运行时提供一键提权重启：切换高权限窗口（如提权后的任务管理器）必需
            if (!Native.IsCurrentProcessElevated())
            {
                var eleItem = new ToolStripMenuItem("以管理员身份重启（切换任务管理器等）");
                eleItem.Click += (s, e) => RestartElevated();
                menu.Items.Add(eleItem);
            }
            else
            {
                menu.Items.Add("当前以管理员身份运行", null, (s, e) => { }).Enabled = false;
            }

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => ShowAbout();
        }

        private void RestartElevated()
        {
            try
            {
                string exe = Application.ExecutablePath;
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                System.Diagnostics.Process.Start(psi);
            }
            catch
            {
                // 用户在 UAC 点了“否”或启动失败：什么也不做，留在当前实例
                return;
            }
            ExitApp();
        }

        private void ShowAbout()
        {
            MessageBox.Show(
                "AltTabTerminator\n\n" +
                "把鼠标放到哪块屏，按住 Alt 再按 Tab，\n" +
                "弹出的缩略图列表只包含这块屏上的窗口。\n\n" +
                "· Shift+Alt+Tab：反向选择\n" +
                "· 鼠标移动到某项：选中它\n" +
                "· 鼠标点击某项：直接切换过去\n" +
                "· Esc：取消\n" +
                "· 松开 Alt：切到选中窗口",
                "AltTabTerminator", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ExitApp()
        {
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
                            return new IntPtr(1);   // 吃掉，阻止系统默认 Alt+Tab
                        }

                        // Alt 单独按下：提前枚举窗口（预热），消除第一次弹出面板的延迟
                        if (isDown && !_inst._open
                            && (vk == Native.VK_MENU || vk == Native.VK_LMENU || vk == Native.VK_RMENU)
                            && !Native.IsDown(Native.VK_TAB))
                        {
                            _inst._msg.Post(MsgWindow.WM_APP_PREWARM, 0, 0);
                        }

                        // Alt 松开：提交切换
                        if (isUp && (vk == Native.VK_MENU || vk == Native.VK_LMENU || vk == Native.VK_RMENU))
                        {
                            _inst._msg.Post(MsgWindow.WM_APP_ALTUP, 0, 0);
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
                // 钩子回调绝不抛异常
            }

            return Native.CallNextHookEx(
                _inst != null ? _inst._hook : IntPtr.Zero, nCode, wParam, lParam);
        }

        // ==================== 面板逻辑 ====================

        private void OnPrewarm()
        {
            if (_open)
                return;
            try
            {
                var pt = Native.GetCursorPoint();
                var p = new Native.POINT { X = pt.X, Y = pt.Y };
                IntPtr mon = Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST);

                var list = new List<WindowInfo>();
                var exclude = new[]
                {
                    _panel != null ? _panel.Handle : IntPtr.Zero,
                    _msg != null ? _msg.Handle : IntPtr.Zero
                };
                WindowEnumerator.Collect(mon, list, exclude);

                _warm = list;
                _warmMon = mon;
                _warmTick = Environment.TickCount;
            }
            catch { }
        }

        private void OnTab(int dir)
        {
            if (!_open)
                OpenPanel(dir);
            else
                MoveSelection(dir);
        }

        private void OpenPanel(int dir)
        {
            var cursor = Native.GetCursorPoint();
            var pt = new Native.POINT { X = cursor.X, Y = cursor.Y };
            IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);

            // 优先复用 Alt 按下时预热好的同屏快照（600ms 内），否则现场枚举
            bool useWarm = _warm != null && _warmMon == mon
                && Environment.TickCount - _warmTick < 600;

            _items.Clear();
            if (useWarm)
            {
                // 过滤掉快照生成后已关闭的窗口句柄
                foreach (var w in _warm)
                {
                    if (Native.IsWindow(w.Hwnd))
                        _items.Add(w);
                }
                _warm = null;
            }
            else
            {
                var exclude = new[]
                {
                    _panel != null ? _panel.Handle : IntPtr.Zero,
                    _msg != null ? _msg.Handle : IntPtr.Zero
                };
                WindowEnumerator.Collect(mon, _items, exclude);
            }

            if (_items.Count == 0)
                return;

            IntPtr fg = Native.GetForegroundWindow();
            int idx = _items.FindIndex(w => w.Hwnd == fg);

            if (dir < 0)
                _sel = idx >= 0 ? (idx - 1 + _items.Count) % _items.Count : _items.Count - 1;
            else
                _sel = idx >= 0 ? (idx + 1) % _items.Count : 0;

            var work = Native.GetMonitorRect(mon, true);
            _panel.ShowList(_items, _sel, work, mon);
            _open = true;
        }

        private void MoveSelection(int dir)
        {
            int n = _items.Count;
            if (n == 0 || _panel == null)
                return;
            _sel = ((_sel + dir) % n + n) % n;
            _panel.SelectIndex(_sel);
        }

        private void OnAltUp()
        {
            if (!_open)
                return;
            _open = false;

            var items = _items;
            int sel = _sel;

            if (_panel != null)
                _panel.HidePanel();

            if (sel >= 0 && sel < items.Count)
            {
                IntPtr tgt = items[sel].Hwnd;
                IntPtr fg = Native.GetForegroundWindow();
                bool elevated;
                bool ok = Native.ActivateWindow(tgt, out elevated);
                // 让原窗口退出 Alt 菜单高亮，避免残留
                if (fg != IntPtr.Zero && fg != tgt)
                    Native.PostMessage(fg, Native.WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);

                if (!ok && elevated)
                    NotifyNeedsElevation();
            }

            _warm = null;
            _items.Clear();
        }

        private void OnEscape()
        {
            if (!_open)
                return;
            _open = false;
            if (_panel != null)
                _panel.HidePanel();
            _warm = null;
            _items.Clear();
        }

        private void OnRowActivated(IntPtr hwnd)
        {
            if (!_open)
                return;
            _open = false;
            if (_panel != null)
                _panel.HidePanel();
            _warm = null;
            _items.Clear();

            bool elevated;
            bool ok = Native.ActivateWindow(hwnd, out elevated);
            if (!ok && elevated)
                NotifyNeedsElevation();
        }

        // 高权限窗口（如点过“显示所有进程”的任务管理器）激活失败时，
        // 用托盘气泡提示一次，避免反复弹消息框打断切换。
        private bool _elevNotified;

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
    }
}
