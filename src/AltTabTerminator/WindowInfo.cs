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
        public IntPtr Monitor;          // 归属显示器的 HMONITOR
        public string Title = "";
        public string AppName = "";     // 进程友好名（副标题）
        public string ProcessName = ""; // 进程名（用于“同应用分组”）
        public bool IsMinimized;
        public Rectangle Rect;
        public int GroupCount = 1;      // 同应用分组时的组内窗口数
        public bool OnCurrentDesktop = true; // 是否位于当前虚拟桌面

        // 进程名 / 友好名按 pid 缓存：同一应用的多个窗口只查一次，避免首次卡顿。
        private static readonly Dictionary<uint, string> _procNameCache = new Dictionary<uint, string>();
        private static readonly Dictionary<uint, string> _friendlyCache = new Dictionary<uint, string>();
        private const int CacheLimit = 256;

        private static string ProcName(uint pid)
        {
            if (pid == 0) return "";
            lock (_procNameCache)
            {
                string c;
                if (_procNameCache.TryGetValue(pid, out c)) return c;
            }
            string result = "";
            try
            {
                using (var p = Process.GetProcessById((int)pid))
                    result = p.ProcessName;
            }
            catch { }
            lock (_procNameCache)
            {
                if (_procNameCache.Count > CacheLimit) _procNameCache.Clear();
                _procNameCache[pid] = result;
            }
            return result;
        }

        private static string FriendlyName(uint pid)
        {
            if (pid == 0) return "";
            lock (_friendlyCache)
            {
                string c;
                if (_friendlyCache.TryGetValue(pid, out c)) return c;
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
            catch { }
            lock (_friendlyCache)
            {
                if (_friendlyCache.Count > CacheLimit) _friendlyCache.Clear();
                _friendlyCache[pid] = result;
            }
            return result;
        }

        public static WindowInfo FromHandle(IntPtr hwnd)
        {
            var info = new WindowInfo();
            info.Hwnd = hwnd;
            info.Title = Native.GetWindowTextOf(hwnd);
            info.IsMinimized = Native.IsIconic(hwnd);
            info.Rect = Native.GetExtendedFrame(hwnd);

            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            info.ProcessName = ProcName(pid);
            info.AppName = FriendlyName(pid);
            if (string.IsNullOrEmpty(info.AppName))
                info.AppName = Native.GetClassNameOf(hwnd);
            if (string.IsNullOrEmpty(info.ProcessName))
                info.ProcessName = info.AppName;

            info.Monitor = Native.MonitorOfWindow(hwnd);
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

                const int CapW = 1200;
                const int CapH = 800;
                if (w > CapW || h > CapH)
                {
                    double s = Math.Min((double)CapW / w, (double)CapH / h);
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
