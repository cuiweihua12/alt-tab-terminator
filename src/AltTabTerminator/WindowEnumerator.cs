using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 枚举会被 Alt+Tab 显示的顶层窗口（按 Z 序，最近使用在前），跨全部显示器。
    /// 过滤阈值集中为常量，并按窗口所在屏的 DPI 归一化后再比较，
    /// 避免 4K/缩放屏下把真实窗口误杀、或把残留小窗误放。
    /// </summary>
    internal static class WindowEnumerator
    {
        private const int SplashMaxW = 560;
        private const int SplashMaxH = 400;
        private const int TinyW = 200;
        private const int TinyH = 120;
        private const int ResidW = 140;
        private const int ResidH = 80;

        private static Native.EnumWindowsProc _proc;
        private static List<WindowInfo> _list;
        private static IntPtr[] _exclude;
        private static int _myPid;
        private static bool _showAllVirtualDesktops;
        private static bool _showMinimized;

        // 枚举使用静态字段：加锁防止 UI 线程与后台预热线程并发调用时互相串数据。
        private static readonly object _gate = new object();

        public static void CollectAll(List<WindowInfo> outList, IntPtr[] exclude,
            bool showMinimized, bool showAllVirtualDesktops)
        {
            lock (_gate)
            {
                _list = outList;
                _exclude = exclude ?? new IntPtr[0];
                _showAllVirtualDesktops = showAllVirtualDesktops;
                _showMinimized = showMinimized;
                if (_myPid == 0)
                    _myPid = System.Diagnostics.Process.GetCurrentProcess().Id;

                if (_proc == null)
                    _proc = Callback;

                Native.EnumWindows(_proc, IntPtr.Zero);
            }
        }

        private static bool Callback(IntPtr hwnd, IntPtr lParam)
        {
            if (hwnd == IntPtr.Zero)
                return true;

            for (int i = 0; i < _exclude.Length; i++)
            {
                if (_exclude[i] != IntPtr.Zero && _exclude[i] == hwnd)
                    return true;
            }

            if (!Native.IsWindowVisible(hwnd))
                return true;

            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if ((int)pid == _myPid)
                return true;

            // 虚拟桌面过滤：默认只看当前桌面
            if (!_showAllVirtualDesktops && !Native.IsWindowOnCurrentVirtualDesktop(hwnd))
                return true;

            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            bool appWin = (ex & Native.WS_EX_APPWINDOW) != 0;
            bool toolWin = (ex & Native.WS_EX_TOOLWINDOW) != 0;

            IntPtr owner = Native.GetWindow(hwnd, Native.GW_OWNER);
            if (owner != IntPtr.Zero && !appWin)
                return true;
            if (toolWin && !appWin)
                return true;

            long style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64();
            bool hasCaption = (style & Native.WS_CAPTION) == Native.WS_CAPTION;
            bool hasThickFrame = (style & Native.WS_THICKFRAME) != 0;
            bool hasMaxBox = (style & Native.WS_MAXIMIZEBOX) != 0;
            bool hasSysMenu = (style & Native.WS_SYSMENU) != 0;
            bool minimized = Native.IsIconic(hwnd);
            string title = Native.GetWindowTextOf(hwnd);
            var frame = Native.GetExtendedFrame(hwnd);

            IntPtr winMon = Native.MonitorOfWindow(hwnd);
            float scale = winMon != IntPtr.Zero ? Native.GetMonitorScale(winMon) : 1f;
            if (scale <= 0.01f) scale = 1f;
            int fw = (int)Math.Round(frame.Width / scale);
            int fh = (int)Math.Round(frame.Height / scale);

            // 无传统标题栏的窗口里绝大多数是自绘主窗口（企业微信 / Trae / VS Code 等），
            // 只过滤同时具备“启动画面 / 幽灵残留窗”特征的：既不能缩放也不能最大化、
            // 没有系统菜单，且归一化后尺寸很小。最小化窗口一律先放行。
            if (!hasCaption && !minimized)
            {
                bool sizable = hasThickFrame || hasMaxBox;
                bool small = fw > 0 && fh > 0 && fw <= SplashMaxW && fh <= SplashMaxH;
                if (!sizable && small)
                    return true;
                if (!sizable && !hasSysMenu && title.Length == 0)
                    return true;
            }

            try
            {
                if (Native.IsHungAppWindow(hwnd))
                    return true;
            }
            catch { }

            int cloaked;
            if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            string cls = Native.GetClassNameOf(hwnd);
            if (cls == "Progman" || cls == "WorkerW"
                || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd"
                || cls == "Windows.UI.Core.CoreWindow"
                || cls == "ApplicationManager_DesktopShellWindow"
                || cls == "XamlExplorerHostIslandWindow")
                return true;

            if (cls.IndexOf("splash", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            if (title.Length == 0 && !appWin && !minimized && fw < TinyW && fh < TinyH)
                return true;

            if (!minimized && fw > 0 && fh > 0 && fw < ResidW && fh < ResidH)
                return true;

            // 最小化窗口按设置过滤（规范 4.3 / 6.3）
            if (minimized && !_showMinimized)
                return true;

            var info = WindowInfo.FromHandle(hwnd);
            info.OnCurrentDesktop = Native.IsWindowOnCurrentVirtualDesktop(hwnd);
            if (string.IsNullOrEmpty(info.Title))
                info.Title = string.IsNullOrEmpty(info.AppName) ? "（无标题窗口）" : info.AppName;

            _list.Add(info);
            return true;
        }
    }
}
