using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;

namespace AltTabTerminator
{
    /// <summary>一个可切换的窗口条目。</summary>
    internal sealed class WindowInfo
    {
        public IntPtr Hwnd;
        public string Title = "";
        public string AppName = "";
        public bool IsMinimized;
        public bool IsOtherDesktop;   // 位于其他虚拟桌面（DWM cloaked，但仍由 DWM 合成，实时缩略图可用）
        public Rectangle Rect;

        // 进程友好名按 pid 缓存：同一个应用的多个窗口（如多个 Trae / 浏览器窗口）
        // 只查一次进程模块，避免每次弹出面板都逐个 OpenProcess，造成首次卡顿。
        private static readonly Dictionary<uint, string> _appNameCache =
            new Dictionary<uint, string>();
        private const int CacheLimit = 256;

        /// <summary>进程可执行文件描述名（回退进程名），作为副标题。</summary>
        private static string FriendlyAppName(IntPtr hwnd)
        {
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0)
                return "";

            lock (_appNameCache)
            {
                string cached;
                if (_appNameCache.TryGetValue(pid, out cached))
                    return cached;
            }

            string result = "";
            try
            {
                using (var p = Process.GetProcessById((int)pid))
                {
                    string name = p.ProcessName;
                    try
                    {
                        var fi = p.MainModule != null ? p.MainModule.FileVersionInfo : null;
                        if (fi != null && !string.IsNullOrEmpty(fi.FileDescription))
                            result = fi.FileDescription;
                    }
                    catch { }
                    if (string.IsNullOrEmpty(result))
                        result = name;
                }
            }
            catch
            {
                result = "";
            }

            lock (_appNameCache)
            {
                if (_appNameCache.Count > CacheLimit)
                    _appNameCache.Clear();
                _appNameCache[pid] = result;
            }
            return result;
        }

        public static WindowInfo FromHandle(IntPtr hwnd)
        {
            string title = Native.GetWindowTextOf(hwnd);
            var info = new WindowInfo
            {
                Hwnd = hwnd,
                Title = title,
                IsMinimized = Native.IsIconic(hwnd),
                Rect = Native.GetExtendedFrame(hwnd),
                AppName = FriendlyAppName(hwnd)
            };
            if (string.IsNullOrEmpty(info.AppName))
                info.AppName = Native.GetClassNameOf(hwnd);

            // 最小化窗口的扩展边框 / GetWindowRect 是 (-32000) 处的无效小矩形，会让缩略图等比
            // 目标框算错（画面被放大/变形）。改用“还原位置矩形”作为其几何尺寸——它和 DWM 为
            // 最小化窗口保留的缓存合成表面宽高一致，原生 Alt+Tab 显示的正是这张还原态画面。
            if (info.IsMinimized)
            {
                var wp = new Native.WINDOWPLACEMENT();
                wp.length = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
                if (Native.GetWindowPlacement(hwnd, ref wp))
                {
                    var nr = wp.rcNormalPosition;
                    int rw = nr.Right - nr.Left;
                    int rh = nr.Bottom - nr.Top;
                    if (rw > 0 && rh > 0)
                        info.Rect = new Rectangle(nr.Left, nr.Top, rw, rh);
                }
            }
            return info;
        }

        /// <summary>抓一张窗口的静态位图，仅作为 DWM 实时缩略图注册失败时的兜底。失败或全黑返回 null。</summary>
        public static Bitmap CaptureBitmap(IntPtr hwnd, int maxW, int maxH)
        {
            try
            {
                // 抓取口径必须与面板显示口径（it.Rect = DWM 扩展边框）一致：否则同一窗口的
                // 位图宽高比与卡片缩略区对不上，DrawImage 会非等比拉伸，表现为“图被放大/只
                // 看到一部分”。优先用扩展边框，依次回退“还原位置矩形”“窗口矩形”。
                int w = 0, h = 0;
                var frame = Native.GetExtendedFrame(hwnd);
                if (frame.Width > 0 && frame.Height > 0)
                {
                    w = frame.Width;
                    h = frame.Height;
                }
                else
                {
                    var wp = new Native.WINDOWPLACEMENT();
                    wp.length = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
                    if (Native.GetWindowPlacement(hwnd, ref wp))
                    {
                        var nr = wp.rcNormalPosition;
                        w = nr.Right - nr.Left;
                        h = nr.Bottom - nr.Top;
                    }
                    else
                    {
                        Native.RECT r;
                        if (!Native.GetWindowRect(hwnd, out r))
                            return null;
                        w = r.Right - r.Left;
                        h = r.Bottom - r.Top;
                    }
                }

                if (w <= 0 || h <= 0)
                    return null;

                // 限制抓取尺寸，避免超大窗口占用过多内存（上限由调用方传入，缺省 1200x800）
                if (maxW <= 0) maxW = 1200;
                if (maxH <= 0) maxH = 800;
                if (w > maxW || h > maxH)
                {
                    double s = Math.Min((double)maxW / w, (double)maxH / h);
                    w = Math.Max(1, (int)(w * s));
                    h = Math.Max(1, (int)(h * s));
                }

                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    try
                    {
                        Native.PrintWindow(hwnd, hdc, Native.PW_RENDERFULLCONTENT);
                    }
                    finally
                    {
                        g.ReleaseHdc(hdc);
                    }
                }

                if (IsBlank(bmp))
                {
                    bmp.Dispose();
                    return null;
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        // 判断一张快照是否“没有有效内容”。最小化窗口的 PrintWindow 往往只留下一条标题栏
        // 残影、其余全黑；只要有一个非黑点就判为有效（旧逻辑）会把这条残影当成缩略图显示成
        // “一块黑”。改为统计非黑像素占比，占比过低即视为无内容。
        private static bool IsBlank(Bitmap bmp)
        {
            try
            {
                const int grid = 32;
                int stepX = Math.Max(1, bmp.Width / grid);
                int stepY = Math.Max(1, bmp.Height / grid);
                int total = 0, lit = 0;
                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    for (int x = 0; x < bmp.Width; x += stepX)
                    {
                        total++;
                        Color c = bmp.GetPixel(x, y);
                        if (c.R > 16 || c.G > 16 || c.B > 16) lit++;
                    }
                }
                if (total == 0) return true;
                return lit * 100 < total * 3;   // 非黑像素不足 3% 判为无内容
            }
            catch
            {
                return false;
            }
        }
    }
}
