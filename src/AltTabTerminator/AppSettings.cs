using System.Collections.Generic;

namespace AltTabTerminator
{
    internal enum CardSizePreset { Compact = 0, Normal = 1, Roomy = 2 }
    internal enum PanelBackMode { Opaque = 0, Translucent = 1, Acrylic = 2 }

    /// <summary>可配置项，对应设计规范第六章 6.3 清单。全部即时生效并持久化。</summary>
    internal sealed class AppSettings
    {
        // —— 默认启动模式 ——（false = 光标屏聚焦模式，true = 全屏全显模式）
        public bool StartInAllDisplays { get; set; } = false;

        // —— 窗口过滤 ——
        public bool ShowMinimized { get; set; } = true;
        public bool ShowAllVirtualDesktops { get; set; } = false;
        public bool GroupSameApp { get; set; } = false;

        // —— 外观 ——
        public CardSizePreset CardSize { get; set; } = CardSizePreset.Normal;
        public PanelBackMode BackMode { get; set; } = PanelBackMode.Opaque;
        public bool Animations { get; set; } = true;
        public int PanelCornerRadius { get; set; } = 8;
        public ThemeMode Theme { get; set; } = ThemeMode.System;

        // —— 快捷键 ——（存储用 token 串，如 "Alt+Oem3"）
        public string ModeSwitchHotkey { get; set; } = "Alt+Oem3";

        // —— 多屏 ——
        public bool SortByPhysicalPosition { get; set; } = true;
        public bool ShowScreenLabels { get; set; } = true;
        public Dictionary<string, string> ScreenNames { get; set; } = new Dictionary<string, string>();
    }
}
