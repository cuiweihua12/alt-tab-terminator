using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace AltTabTerminator
{
    /// <summary>所有 Win32 / DWM 互操作集中在这里。</summary>
    internal static class Native
    {
        // ---- 键盘钩子 ----
        public const int WH_KEYBOARD_LL = 13;

        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;
        public const int WM_CANCELMODE = 0x001F;
        public const int WM_ERASEBKGND = 0x0014;

        public const int VK_TAB = 0x09;
        public const int VK_SHIFT = 0x10;
        public const int VK_MENU = 0x12;
        public const int VK_ESCAPE = 0x1B;
        public const int VK_LMENU = 0xA4;
        public const int VK_RMENU = 0xA5;
        public const int VK_1 = 0x31;
        public const int VK_9 = 0x39;
        public const int VK_OEM_3 = 0xC0;   // ` ~ 键（Tab 上方）
        public const int VK_V = 0x56;       // V 键（临时切换虚拟桌面范围）
        // 方向键 / 翻页键（面板打开时用于移动选择并滚动）
        public const int VK_PRIOR = 0x21;   // PageUp
        public const int VK_NEXT = 0x22;    // PageDown
        public const int VK_END = 0x23;
        public const int VK_HOME = 0x24;
        public const int VK_LEFT = 0x25;
        public const int VK_UP = 0x26;
        public const int VK_RIGHT = 0x27;
        public const int VK_DOWN = 0x28;

        // ---- 窗口样式 / 常量 ----
        public const int SW_RESTORE = 9;

        public const uint MONITOR_DEFAULTTONEAREST = 2;

        // ---- 虚拟屏系统度量 ----
        public const int SM_XVIRTUALSCREEN = 76;
        public const int SM_YVIRTUALSCREEN = 77;
        public const int SM_CXVIRTUALSCREEN = 78;
        public const int SM_CYVIRTUALSCREEN = 79;

        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        public const int GW_OWNER = 4;
        public const int WS_CAPTION = 0x00C00000;
        public const int WS_THICKFRAME = 0x00040000;
        public const int WS_MAXIMIZEBOX = 0x00010000;
        public const int WS_SYSMENU = 0x00080000;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_APPWINDOW = 0x00040000;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        public const int DWMWA_CLOAKED = 14;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_DEFAULT = 0;
        public const int DWMWCP_ROUND = 2;

        public const int WM_GETICON = 0x007F;
        public const int ICON_SMALL = 0;
        public const int ICON_BIG = 1;
        public const int ICON_SMALL2 = 2;
        public const int GCLP_HICON = -14;
        public const int GCLP_HICONSM = -34;

        // ---- DWM 缩略图 ----
        public const int DWM_TNP_RECTDESTINATION = 0x00000001;
        public const int DWM_TNP_RECTSOURCE = 0x00000002;
        public const int DWM_TNP_OPACITY = 0x00000004;
        public const int DWM_TNP_VISIBLE = 0x00000008;
        public const int DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;

        public const uint PW_RENDERFULLCONTENT = 0x00000002;

        public static readonly IntPtr HWND_TOP = IntPtr.Zero;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_MESSAGE = new IntPtr(-3);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        // ==================== 结构体 ====================

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public int vkCode;
            public int scanCode;
            public int flags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public POINT ptMinPosition;
            public POINT ptMaxPosition;
            public RECT rcNormalPosition;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DWM_THUMBNAIL_PROPERTIES
        {
            public int dwFlags;
            public RECT rcDestination;
            public RECT rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }

        // ==================== user32 ====================

        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern IntPtr GetShellWindow();

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsHungAppWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, int uCmd);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentProcessId();

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        public const uint RDW_INVALIDATE = 0x0001;
        public const uint RDW_ERASE = 0x0004;
        public const uint RDW_UPDATENOW = 0x0100;
        public const uint RDW_ALLCHILDREN = 0x0080;

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        public static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass,
            IntPtr TokenInformation, int TokenInformationLength, out int ReturnLength);

        [DllImport("kernel32.dll")]
        public static extern uint GetLastError();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
        public static extern IntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);

        // ==================== dwmapi ====================

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT val, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int val, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);

        [DllImport("dwmapi.dll")]
        public static extern int DwmUnregisterThumbnail(IntPtr thumb);

        [DllImport("dwmapi.dll")]
        public static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);

        // ==================== 亚克力毛玻璃（非分层窗口合成） ====================
        // 历史教训：用 WS_EX_LAYERED + UpdateLayeredWindow 做透明会让 DwmRegisterThumbnail
        // 注册的实时缩略图无法显示。这里改用 SetWindowCompositionAttribute 的桌面亚克力，
        // 窗口保持普通（非分层）窗口，实时缩略图照常工作，毛玻璃只从未绘制不透明底色的区域透出。

        private const int WCA_ACCENT_POLICY = 19;
        private const int ACCENT_DISABLED = 0;
        private const int ACCENT_ENABLE_BLURBEHIND = 3;      // 纯高斯模糊（不吃 tint，最透）
        private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS
        {
            public int Left;
            public int Right;
            public int Top;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public int GradientColor;   // 0xAABBGGRR
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        /// <summary>
        /// 在非分层窗口上启用桌面亚克力。tint 为带 Alpha 的 ARGB 颜色（Alpha 越小越透）。
        /// 需先把玻璃边框扩 1px 进客户区，亚克力才覆盖整窗；不添加 WS_EX_LAYERED。
        /// 不支持的系统返回 false，调用方回退实色底。
        /// </summary>
        public static bool EnableAcrylic(IntPtr hwnd, Color tint)
        {
            try
            {
                var m = new MARGINS { Left = 1, Right = 1, Top = 1, Bottom = 1 };
                DwmExtendFrameIntoClientArea(hwnd, ref m);

                int abgr = unchecked((int)(
                    ((uint)tint.A << 24) | ((uint)tint.B << 16) | ((uint)tint.G << 8) | tint.R));

                // 很透时（tint Alpha 很低）：Win11 会把 ACRYLIC 的 tint Alpha 抬到一个下限，
                // 表现为“拉到最透仍不够透”。此时改用纯模糊 BLURBEHIND，不吃 tint，能真正透出桌面。
                bool ultraClear = tint.A < 24;
                var accent = new AccentPolicy
                {
                    AccentState = ultraClear ? ACCENT_ENABLE_BLURBEHIND : ACCENT_ENABLE_ACRYLICBLURBEHIND,
                    AccentFlags = 0,
                    GradientColor = ultraClear ? 0 : abgr,
                    AnimationId = 0
                };

                int bytes = Marshal.SizeOf(typeof(AccentPolicy));
                IntPtr ptr = Marshal.AllocHGlobal(bytes);
                try
                {
                    Marshal.StructureToPtr(accent, ptr, false);
                    var data = new WindowCompositionAttributeData
                    {
                        Attribute = WCA_ACCENT_POLICY,
                        Data = ptr,
                        SizeOfData = bytes
                    };
                    return SetWindowCompositionAttribute(hwnd, ref data) != 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>关闭亚克力并恢复零玻璃边框（回退实色底时调用）。</summary>
        public static void DisableAcrylic(IntPtr hwnd)
        {
            try
            {
                var m = new MARGINS { Left = 0, Right = 0, Top = 0, Bottom = 0 };
                DwmExtendFrameIntoClientArea(hwnd, ref m);

                var accent = new AccentPolicy { AccentState = ACCENT_DISABLED };
                int bytes = Marshal.SizeOf(typeof(AccentPolicy));
                IntPtr ptr = Marshal.AllocHGlobal(bytes);
                try
                {
                    Marshal.StructureToPtr(accent, ptr, false);
                    var data = new WindowCompositionAttributeData
                    {
                        Attribute = WCA_ACCENT_POLICY,
                        Data = ptr,
                        SizeOfData = bytes
                    };
                    SetWindowCompositionAttribute(hwnd, ref data);
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
            catch { }
        }

        /// <summary>Win11：交给系统绘制顶层窗口圆角；老版本返回失败，调用方忽略即可。</summary>
        public static bool TrySetSystemRoundCorner(IntPtr hwnd)
        {
            try
            {
                int v = DWMWCP_ROUND;
                return DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref v, sizeof(int)) == 0;
            }
            catch { return false; }
        }

        // ==================== 虚拟桌面（COM） ====================

        [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IVirtualDesktopManager
        {
            [PreserveSig]
            int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, out int onCurrentDesktop);
            [PreserveSig]
            int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
            [PreserveSig]
            int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
        }

        [ComImport, Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")]
        private class VirtualDesktopManagerClass { }

        private static IVirtualDesktopManager _vdm;
        private static bool _vdmUnavailable;

        /// <summary>
        /// 窗口是否位于当前虚拟桌面。无法判定时保守返回 true（视为在当前桌面，不过滤），
        /// 避免在老系统或接口异常时误删正常窗口。
        /// </summary>
        public static bool IsWindowOnCurrentVirtualDesktop(IntPtr hwnd)
        {
            try
            {
                if (_vdm == null && !_vdmUnavailable)
                {
                    try { _vdm = (IVirtualDesktopManager)new VirtualDesktopManagerClass(); }
                    catch { _vdmUnavailable = true; }
                }
                if (_vdm == null)
                    return true;

                int on;
                if (_vdm.IsWindowOnCurrentVirtualDesktop(hwnd, out on) != 0)
                    return true;
                return on != 0;
            }
            catch
            {
                return true;
            }
        }

        // ==================== 托管辅助 ====================

        public static bool IsDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        /// <summary>取窗口图标（不销毁原始句柄）。</summary>
        public static Icon GetWindowIcon(IntPtr hwnd)
        {
            try
            {
                IntPtr h = SendMessage(hwnd, WM_GETICON, new IntPtr(ICON_SMALL2), IntPtr.Zero);
                if (h == IntPtr.Zero) h = SendMessage(hwnd, WM_GETICON, new IntPtr(ICON_BIG), IntPtr.Zero);
                if (h == IntPtr.Zero) h = SendMessage(hwnd, WM_GETICON, new IntPtr(ICON_SMALL), IntPtr.Zero);
                if (h == IntPtr.Zero) h = GetClassLongPtr(hwnd, GCLP_HICONSM);
                if (h == IntPtr.Zero) h = GetClassLongPtr(hwnd, GCLP_HICON);
                if (h != IntPtr.Zero)
                    return Icon.FromHandle(h);
            }
            catch { }
            return null;
        }

        public static Point GetCursorPoint()
        {
            POINT pt;
            GetCursorPos(out pt);
            return new Point(pt.X, pt.Y);
        }

        public static string GetWindowTextOf(IntPtr hwnd)
        {
            int len = GetWindowTextLength(hwnd);
            if (len <= 0)
                return "";
            var sb = new StringBuilder(len + 2);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetClassNameOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        /// <summary>
        /// 列出本进程全部顶层窗口与 message-only 窗口的窗口类名。
        /// 用于排查 Win32 1410（ERROR_CLASS_ALREADY_EXISTS）：同一进程内窗口类名必须唯一，
        /// 出现重名或异常类名即可定位到重复注册的来源。
        /// </summary>
        public static string DumpOwnWindowClasses()
        {
            uint me = GetCurrentProcessId();
            var sb = new StringBuilder();
            int count = 0;

            Action<IntPtr> add = delegate(IntPtr h)
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid != me) return;
                count++;
                sb.Append("  #").Append(count)
                  .Append(" class=\"").Append(GetClassNameOf(h)).Append("\"")
                  .Append(" hwnd=0x").Append(h.ToInt64().ToString("X"))
                  .Append(" title=\"").Append(GetWindowTextOf(h)).Append("\"").Append("\n");
            };

            EnumWindows(delegate(IntPtr h, IntPtr l) { add(h); return true; }, IntPtr.Zero);

            // message-only 窗口不在 EnumWindows 结果里，单独遍历 HWND_MESSAGE 的子窗口
            IntPtr child = IntPtr.Zero;
            while (true)
            {
                child = FindWindowEx(HWND_MESSAGE, child, null, null);
                if (child == IntPtr.Zero) break;
                add(child);
            }

            if (count == 0) return "(未枚举到本进程窗口)";
            return "共 " + count + " 个窗口：\n" + sb;
        }

        public static Rectangle ToRectangle(RECT r)
        {
            return new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }

        public static RECT ToRECT(Rectangle r)
        {
            return new RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
        }

        /// <summary>取窗口的可见外框（DWM 扩展边框，回退到 GetWindowRect）。</summary>
        public static Rectangle GetExtendedFrame(IntPtr hwnd)
        {
            RECT r;
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(RECT))) == 0)
            {
                var rect = ToRectangle(r);
                if (rect.Width > 0 && rect.Height > 0)
                    return rect;
            }
            if (GetWindowRect(hwnd, out r))
                return ToRectangle(r);
            return Rectangle.Empty;
        }

        /// <summary>窗口归属的显示器；最小化窗口用还原位置判断。</summary>
        public static IntPtr MonitorOfWindow(IntPtr hwnd)
        {
            if (IsIconic(hwnd))
            {
                var wp = new WINDOWPLACEMENT();
                wp.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
                if (GetWindowPlacement(hwnd, ref wp))
                {
                    var nr = wp.rcNormalPosition;
                    var p = new POINT { X = (nr.Left + nr.Right) / 2, Y = (nr.Top + nr.Bottom) / 2 };
                    return MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST);
                }
            }
            return MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        }

        /// <summary>取显示器矩形（work=true 为工作区）。</summary>
        public static Rectangle GetMonitorRect(IntPtr hmon, bool work)
        {
            var mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (GetMonitorInfo(hmon, ref mi))
            {
                var r = work ? mi.rcWork : mi.rcMonitor;
                return ToRectangle(r);
            }
            return new Rectangle(0, 0, 1920, 1080);
        }

        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        public static float GetMonitorScale(IntPtr hmon)
        {
            try
            {
                uint dx, dy;
                if (GetDpiForMonitor(hmon, 0 /* MDT_EFFECTIVE_DPI */, out dx, out dy) == 0 && dx > 0)
                    return dx / 96f;
            }
            catch { }
            return 1f;
        }

        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint TOKEN_QUERY = 0x0008;
        public const int TokenIntegrityLevel = 25;

        // TOKEN_MANDATORY_LABEL 之后的 SID 指针与 SID 结构无需强类型定义，
        // 只需从 TOKEN_MANDATORY_LABEL.Label.Attributes（偏移 0）和指针（偏移 8）读取。
        private const uint SECURITY_MANDATORY_MEDIUM_RID = 0x2000;
        private const uint SECURITY_MANDATORY_HIGH_RID = 0x3000;

        /// <summary>当前进程是否以管理员（高完整性 / 提升）身份运行。</summary>
        public static bool IsCurrentProcessElevated()
        {
            IntPtr hToken;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out hToken))
                return false;
            try
            {
                return TokenRid(hToken) >= SECURITY_MANDATORY_HIGH_RID;
            }
            finally
            {
                CloseHandle(hToken);
            }
        }

        /// <summary>目标窗口所属进程是否为管理员（高完整性）进程。读不到时返回 false。</summary>
        public static bool IsWindowProcessElevated(IntPtr hwnd)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0)
                return false;

            // 普通权限下对高权限进程只能拿到 LIMITED 访问权，但读完整性级别足够
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero)
                h = OpenProcess(PROCESS_QUERY_INFORMATION, false, pid);
            if (h == IntPtr.Zero)
                return false;   // 访问被拒：通常意味着目标是更高权限进程，保守起见不据此下结论

            try
            {
                IntPtr hToken;
                if (!OpenProcessToken(h, TOKEN_QUERY, out hToken))
                    return false;
                try
                {
                    return TokenRid(hToken) >= SECURITY_MANDATORY_HIGH_RID;
                }
                finally
                {
                    CloseHandle(hToken);
                }
            }
            finally
            {
                CloseHandle(h);
            }
        }

        private static uint TokenRid(IntPtr hToken)
        {
            int len = 0;
            GetTokenInformation(hToken, TokenIntegrityLevel, IntPtr.Zero, 0, out len);
            if (len <= 0)
                return 0;

            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetTokenInformation(hToken, TokenIntegrityLevel, buf, len, out len))
                    return 0;

                // TOKEN_MANDATORY_LABEL { LUID_AND_ATTRIBUTES Label; }
                // LUID_AND_ATTRIBUTES 在 x64 上：指针 Sid（8 字节）+ Attributes（4 字节）
                IntPtr pSid = Marshal.ReadIntPtr(buf);
                if (pSid == IntPtr.Zero)
                    return 0;

                // SID: Revision(1) SubAuthorityCount(1) IdentifierAuthority(6)
                //      SubAuthority[] 每项 4 字节；最后一个 SubAuthority 即完整性 RID。
                byte subCount = Marshal.ReadByte(pSid, 1);
                if (subCount == 0)
                    return 0;
                int offset = 8 + (subCount - 1) * 4;
                return (uint)Marshal.ReadInt32(pSid, offset);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        /// <summary>
        /// 尝试把目标窗口切到前台（单次，不做任何阻塞等待）。
        /// 返回值 true 表示前台已经是目标窗口。
        /// 高完整性目标（如点过“显示所有进程”的任务管理器）在本进程普通权限运行时，
        /// 系统 UIPI 会拦截 SetForegroundWindow，需调用方提示“以管理员身份重启”。
        /// 需要重试时由调用方（UI 线程定时器）另行调度，切勿在本方法内 Sleep——
        /// 同步等待会阻塞消息泵，正是连续快速切换时“卡一下”的根因。
        /// </summary>
        public static bool ActivateWindowOnce(IntPtr hwnd, out bool targetElevated)
        {
            targetElevated = false;
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return false;

            if (!IsCurrentProcessElevated())
                targetElevated = IsWindowProcessElevated(hwnd);

            if (IsIconic(hwnd))
                ShowWindow(hwnd, SW_RESTORE);

            // 经典 AttachThreadInput 法：把当前线程的输入队列同时接到原前台线程和
            // 目标线程上，绕过前台锁定。
            bool ok = ActivateCore(hwnd);

            // 同一拍内的兜底：SwitchToThisWindow 对部分系统窗口比 SetForegroundWindow 更有效
            if (!ok && GetForegroundWindow() != hwnd)
            {
                try { SwitchToThisWindow(hwnd, true); } catch { }
                ok = GetForegroundWindow() == hwnd;
            }

            return ok;
        }

        /// <summary>最后兜底：只负责把窗口切到前台，不做恢复/附加线程处理，不阻塞。</summary>
        public static bool ForceActivate(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return false;
            try
            {
                if (IsIconic(hwnd))
                    ShowWindow(hwnd, SW_RESTORE);
                SwitchToThisWindow(hwnd, true);
            }
            catch { }
            return GetForegroundWindow() == hwnd;
        }

        private static bool ActivateCore(IntPtr hwnd)
        {
            IntPtr fg = GetForegroundWindow();
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, IntPtr.Zero) : 0;
            uint curThread = GetCurrentThreadId();
            uint tgtThread = GetWindowThreadProcessId(hwnd, IntPtr.Zero);

            bool a1 = false, a2 = false;
            if (fgThread != 0 && fgThread != curThread)
                a1 = AttachThreadInput(fgThread, curThread, true);
            if (tgtThread != 0 && tgtThread != curThread && tgtThread != fgThread)
                a2 = AttachThreadInput(tgtThread, curThread, true);

            SetWindowPos(hwnd, HWND_TOP, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            SetFocus(hwnd);

            if (a2) AttachThreadInput(tgtThread, curThread, false);
            if (a1) AttachThreadInput(fgThread, curThread, false);

            return GetForegroundWindow() == hwnd;
        }
    }
}
