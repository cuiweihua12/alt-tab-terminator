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
        public bool IsOtherDesktop;   // 位于其他虚拟桌面（DWM cloaked）：实时缩略图为纯黑，需静态捕获/占位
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
            return info;
        }

        /// <summary>抓一张窗口的静态位图（主要给最小化窗口用）。失败或全黑返回 null。</summary>
        public static Bitmap CaptureBitmap(IntPtr hwnd, int maxW, int maxH)
        {
            try
            {
                int w, h;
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

        private static bool IsBlank(Bitmap bmp)
        {
            try
            {
                int stepX = Math.Max(1, bmp.Width / 16);
                int stepY = Math.Max(1, bmp.Height / 16);
                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    for (int x = 0; x < bmp.Width; x += stepX)
                    {
                        Color c = bmp.GetPixel(x, y);
                        if (c.R > 8 || c.G > 8 || c.B > 8)
                            return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
