using System;
using System.Drawing;

namespace AltTabTerminator
{
    /// <summary>一台显示器的信息（物理像素坐标 + 独立 DPI）。</summary>
    internal sealed class DisplayInfo
    {
        public IntPtr Handle;          // HMONITOR
        public Rectangle Monitor;      // 含任务栏的完整物理区域
        public Rectangle Work;         // 工作区（不含任务栏）
        public bool Primary;
        public uint Dpi = 96;
        public float Scale = 1f;
        public string DeviceName = ""; // \\.\DISPLAY1 等
        public string FriendlyName = ""; // 主屏 / 副屏 N 或自定义名
    }
}
