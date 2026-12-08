using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>枚举鼠标所在显示器上、会被 Alt+Tab 显示的顶层窗口（按 Z 序，最近使用在前）。</summary>
    internal static class WindowEnumerator
    {
        private static Native.EnumWindowsProc _proc;

        private static IntPtr _targetMonitor;
        private static List<WindowInfo> _list;
        private static IntPtr[] _exclude;
        private static int _myPid;

        public static void Collect(IntPtr targetMonitor, List<WindowInfo> outList, IntPtr[] exclude)
        {
            _targetMonitor = targetMonitor;
            _list = outList;
            _exclude = exclude ?? new IntPtr[0];
            _myPid = System.Diagnostics.Process.GetCurrentProcess().Id;

            if (_proc == null)
                _proc = Callback;

            Native.EnumWindows(_proc, IntPtr.Zero);
        }

        private static bool Callback(IntPtr hwnd, IntPtr lParam)
        {
            if (hwnd == IntPtr.Zero)
                return true;

            // 排除自身窗口（面板 / 消息窗口）
            for (int i = 0; i < _exclude.Length; i++)
            {
                if (_exclude[i] != IntPtr.Zero && _exclude[i] == hwnd)
                    return true;
            }

            if (!Native.IsWindowVisible(hwnd))
                return true;

            // 排除自身进程
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if ((int)pid == _myPid)
                return true;

            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            bool appWin = (ex & Native.WS_EX_APPWINDOW) != 0;
            bool toolWin = (ex & Native.WS_EX_TOOLWINDOW) != 0;

            // 有 owner 且不是 appwindow -> 通常是对话框/工具窗，跳过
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

            // 无传统标题栏的窗口里，绝大多数是 Electron / 自绘界面的正常主窗口
            // （企业微信、Trae、VS Code、QQ 等），不能一刀切。只过滤同时具备
            // “启动画面 / 幽灵残留窗”特征的：既不能缩放也不能最大化、没有系统菜单，
            // 且可见尺寸很小（splash 通常 200~500px）。最小化窗口一律先放行。
            if (!hasCaption && !minimized)
            {
                bool sizable = hasThickFrame || hasMaxBox;
                bool small = frame.Width > 0 && frame.Height > 0
                             && frame.Width <= 560 && frame.Height <= 400;
                if (!sizable && small)
                    return true;
                if (!sizable && !hasSysMenu && title.Length == 0)
                    return true;
            }

            // 进程已经挂死（标题栏显示“无响应”），切过去没有意义
            try
            {
                if (Native.IsHungAppWindow(hwnd))
                    return true;
            }
            catch { }

            // DWM 隐藏（UWP 幽灵窗口）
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

            // 已知的启动画面 / 过渡窗口类名（Trae、VS Code 等 Electron 应用的 splash）
            if (cls.IndexOf("splash", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            if (title.Length == 0 && !appWin && !minimized
                && frame.Width < 200 && frame.Height < 120)
                return true;

            // 尺寸异常小的可见顶层窗口（残留小窗），过滤；最小化窗口跳过此检查
            if (!minimized && frame.Width > 0 && frame.Height > 0
                && frame.Width < 140 && frame.Height < 80)
                return true;

            // 只保留鼠标所在显示器上的窗口
            if (Native.MonitorOfWindow(hwnd) != _targetMonitor)
                return true;

            var info = WindowInfo.FromHandle(hwnd);
            if (string.IsNullOrEmpty(info.Title))
                info.Title = string.IsNullOrEmpty(info.AppName) ? "（无标题窗口）" : info.AppName;

            _list.Add(info);
            return true;
        }
    }
}
