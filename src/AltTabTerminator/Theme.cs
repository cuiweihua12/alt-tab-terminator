using System.Drawing;

namespace AltTabTerminator
{
    internal enum ThemeMode { System = 0, Light = 1, Dark = 2 }

    /// <summary>亮 / 暗双主题色板，取值对齐设计规范 1.1。</summary>
    internal sealed class Theme
    {
        public bool Dark;

        public Color PanelBack;       // 不透明面板底色
        public Color PanelBackTrans;  // 半透明 / 亚克力面板底色（带 alpha）
        public Color CardBack;
        public Color SelCardBack;
        public Color CardBorder;
        public Color SelBorder;
        public Color Glow;            // 选中外发光
        public Color Text;
        public Color SubText;
        public Color Divider;         // 分隔线（含 alpha）
        public Color ThumbBack;
        public Color ThumbBorder;
        public Color CloseBack;
        public Color CloseGlyph;

        public static Theme Create(ThemeMode mode)
        {
            bool dark = mode == ThemeMode.Dark
                || (mode == ThemeMode.System && IsSystemDark());
            return dark ? MakeDark() : MakeLight();
        }

        private static bool IsSystemDark()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k != null ? k.GetValue("AppsUseLightTheme") : null;
                    if (v is int)
                        return (int)v == 0;
                }
            }
            catch { }
            return false;
        }

        private static Theme MakeLight()
        {
            return new Theme
            {
                Dark = false,
                PanelBack = Color.FromArgb(242, 242, 242),
                PanelBackTrans = Color.FromArgb(217, 242, 242, 242),
                CardBack = Color.FromArgb(255, 255, 255),
                SelCardBack = Color.FromArgb(240, 245, 250),
                CardBorder = Color.FromArgb(0xE4, 0xE4, 0xE4),
                SelBorder = Color.FromArgb(0x00, 0x78, 0xD4),
                Glow = Color.FromArgb(51, 0x00, 0x78, 0xD4),
                Text = Color.FromArgb(0x1A, 0x1A, 0x1A),
                SubText = Color.FromArgb(0x66, 0x66, 0x66),
                Divider = Color.FromArgb(20, 0, 0, 0),
                ThumbBack = Color.FromArgb(0xE9, 0xE9, 0xE9),
                ThumbBorder = Color.FromArgb(0xD2, 0xD2, 0xD2),
                CloseBack = Color.FromArgb(0xE8, 0x4A, 0x4A),
                CloseGlyph = Color.FromArgb(255, 255, 255)
            };
        }

        private static Theme MakeDark()
        {
            return new Theme
            {
                Dark = true,
                PanelBack = Color.FromArgb(31, 31, 31),
                PanelBackTrans = Color.FromArgb(224, 31, 31, 31),
                CardBack = Color.FromArgb(45, 45, 45),
                SelCardBack = Color.FromArgb(38, 50, 58),
                CardBorder = Color.FromArgb(60, 60, 60),
                SelBorder = Color.FromArgb(0x4C, 0xC2, 0xFF),
                Glow = Color.FromArgb(51, 0x4C, 0xC2, 0xFF),
                Text = Color.FromArgb(255, 255, 255),
                SubText = Color.FromArgb(204, 204, 204),
                Divider = Color.FromArgb(26, 255, 255, 255),
                ThumbBack = Color.FromArgb(20, 20, 20),
                ThumbBorder = Color.FromArgb(72, 72, 72),
                CloseBack = Color.FromArgb(0xD8, 0x40, 0x40),
                CloseGlyph = Color.FromArgb(255, 255, 255)
            };
        }
    }
}
