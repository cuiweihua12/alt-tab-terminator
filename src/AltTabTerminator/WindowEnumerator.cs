using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 枚举鼠标所在显示器上、会被 Alt+Tab 显示的顶层窗口（按 Z 序，最近使用在前）。
    /// 过滤阈值集中为常量，并按窗口所在屏的 DPI 归一化后再比较，
    /// 避免 4K/缩放屏下把真实窗口误杀、或把残留小窗误放。
    /// </summary>
    internal static class WindowEnumerator
    {
        // 以下阈值单位均为 DIP（96 DPI 基准）；比较前先除以窗口所在屏的缩放系数。
        private const int SplashMaxW = 560;   // 启动画面 / 幽灵窗的最大宽度
        private const int SplashMaxH = 400;   // 启动画面 / 幽灵窗的最大高度
        private const int TinyW = 200;        // 无标题小窗判定宽度
        private const int TinyH = 120;        // 无标题小窗判定高度
        private const int ResidW = 140;       // 残留小窗判定宽度
        private const int ResidH = 80;        // 残留小窗判定高度

        private static Native.EnumWindowsProc _proc;

        private static IntPtr _targetMonitor;
        private static List<WindowInfo> _list;
        private static IntPtr[] _exclude;
        private static int _myPid;
        private static bool _showAllVirtualDesktops;

        public static void Collect(IntPtr targetMonitor, List<WindowInfo> outList,
            IntPtr[] exclude, bool showAllVirtualDesktops)
        {
            _targetMonitor = targetMonitor;
            Run(outList, exclude, showAllVirtualDesktops);
        }

        /// <summary>枚举所有显示器上的窗口（双屏全显）：targetMonitor 置零，过滤逻辑与单屏完全共用。</summary>
        public static void CollectAll(List<WindowInfo> outList,
            IntPtr[] exclude, bool showAllVirtualDesktops)
        {
            _targetMonitor = IntPtr.Zero;
            Run(outList, exclude, showAllVirtualDesktops);
        }

        private static void Run(List<WindowInfo> outList,
            IntPtr[] exclude, bool showAllVirtualDesktops)
        {
            _list = outList;
            _exclude = exclude ?? new IntPtr[0];
            _showAllVirtualDesktops = showAllVirtualDesktops;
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

            // 虚拟桌面过滤：默认只看当前桌面，避免列出并允许切到其他虚拟桌面的窗口
            if (!_showAllVirtualDesktops && !Native.IsWindowOnCurrentVirtualDesktop(hwnd))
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

            // 窗口所在屏与缩放系数：所有尺寸阈值都按此归一化后再比较
            IntPtr winMon = Native.MonitorOfWindow(hwnd);
            float scale = winMon != IntPtr.Zero ? Native.GetMonitorScale(winMon) : 1f;
            if (scale <= 0.01f) scale = 1f;
            int fw = (int)Math.Round(frame.Width / scale);
            int fh = (int)Math.Round(frame.Height / scale);

            // 无传统标题栏的窗口里，绝大多数是 Electron / 自绘界面的正常主窗口
            // （企业微信、Trae、VS Code、QQ 等），不能一刀切。只过滤同时具备
            // “启动画面 / 幽灵残留窗”特征的：既不能缩放也不能最大化、没有系统菜单，
            // 且归一化后尺寸很小（splash 通常 200~500 DIP）。最小化窗口一律先放行。
            if (!hasCaption && !minimized)
            {
                bool sizable = hasThickFrame || hasMaxBox;
                bool small = fw > 0 && fh > 0 && fw <= SplashMaxW && fh <= SplashMaxH;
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

            // DWM 隐藏（cloaked=2）：既包含 UWP 幽灵窗口，也包含“其他虚拟桌面上的窗口”。
            // 勾选“显示其他虚拟桌面”时，仅放行确实位于其他虚拟桌面的窗口（否则它会被
            // 这条 cloaked 检查挡掉，表现为该选项“不太好使”）；
            // 当前桌面上 cloaked 的窗口仍是幽灵，照旧过滤。
            bool otherDesktop = false;
            int cloaked;
            if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                if (!_showAllVirtualDesktops)
                    return true;
                if (Native.IsWindowOnCurrentVirtualDesktop(hwnd))
                    return true;
                // 确属其他虚拟桌面的窗口：放行但打标。cloaked 窗口仍由 DWM 合成，面板侧同样可注册
                // DWM 实时缩略图；仅 DWM 失败时才退回静态快照。
                otherDesktop = true;
            }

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

            if (title.Length == 0 && !appWin && !minimized && fw < TinyW && fh < TinyH)
                return true;

            // 尺寸异常小的可见顶层窗口（残留小窗），过滤；最小化窗口跳过此检查
            if (!minimized && fw > 0 && fh > 0 && fw < ResidW && fh < ResidH)
                return true;

            // 只保留目标显示器上的窗口；_targetMonitor 为 Zero 表示全部屏，跳过该过滤
            if (_targetMonitor != IntPtr.Zero && winMon != _targetMonitor)
                return true;

            var info = WindowInfo.FromHandle(hwnd);
            info.IsOtherDesktop = otherDesktop;
            if (string.IsNullOrEmpty(info.Title))
                info.Title = string.IsNullOrEmpty(info.AppName) ? "（无标题窗口）" : info.AppName;

            _list.Add(info);
            return true;
        }
    }
}
