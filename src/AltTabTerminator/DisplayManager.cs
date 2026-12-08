using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace AltTabTerminator
{
    /// <summary>枚举所有显示器，按物理位置排序并命名（主屏 / 副屏 1…）。</summary>
    internal static class DisplayManager
    {
        private static Native.MonitorEnumProc _proc;
        private static List<DisplayInfo> _list;

        public static List<DisplayInfo> Enumerate(bool sortByPhysical, Dictionary<string, string> customNames)
        {
            _list = new List<DisplayInfo>();
            if (_proc == null)
                _proc = Callback;
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, _proc, IntPtr.Zero);

            if (sortByPhysical)
            {
                _list.Sort(delegate (DisplayInfo a, DisplayInfo b)
                {
                    int c = a.Monitor.Left.CompareTo(b.Monitor.Left);
                    if (c != 0) return c;
                    return a.Monitor.Top.CompareTo(b.Monitor.Top);
                });
            }

            for (int i = 0; i < _list.Count; i++)
            {
                if (_list[i].Primary)
                    _list[i].FriendlyName = NameOf(_list[i], "主屏", customNames);
            }
            int sub = 0;
            for (int i = 0; i < _list.Count; i++)
            {
                if (_list[i].Primary) continue;
                sub++;
                _list[i].FriendlyName = NameOf(_list[i], "副屏 " + sub, customNames);
            }
            return _list;
        }

        private static string NameOf(DisplayInfo d, string fallback, Dictionary<string, string> custom)
        {
            if (custom != null && d.DeviceName != null)
            {
                string n;
                if (custom.TryGetValue(d.DeviceName, out n) && !string.IsNullOrEmpty(n))
                    return n;
            }
            return fallback;
        }

        public static DisplayInfo FindByHandle(List<DisplayInfo> list, IntPtr hmon)
        {
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
                if (list[i].Handle == hmon)
                    return list[i];
            return null;
        }

        private static bool Callback(IntPtr hMon, IntPtr hdc, ref Native.RECT rect, IntPtr data)
        {
            var d = new DisplayInfo();
            d.Handle = hMon;
            d.Monitor = Native.ToRectangle(rect);
            d.Work = d.Monitor;

            var mi = new Native.MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
            mi.szDevice = "";
            if (Native.GetMonitorInfoEx(hMon, ref mi))
            {
                d.Monitor = Native.ToRectangle(mi.rcMonitor);
                d.Work = Native.ToRectangle(mi.rcWork);
                d.Primary = (mi.dwFlags & Native.MONITORINFOF_PRIMARY) != 0;
                d.DeviceName = mi.szDevice != null ? mi.szDevice : "";
            }

            uint dx, dy;
            if (Native.GetDpiForMonitor(hMon, 0, out dx, out dy) == 0 && dx > 0)
                d.Dpi = dx;
            d.Scale = d.Dpi / 96f;
            if (d.Scale <= 0.01f) d.Scale = 1f;

            _list.Add(d);
            return true;
        }
    }
}
