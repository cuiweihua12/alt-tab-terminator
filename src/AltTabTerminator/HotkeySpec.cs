using System;

namespace AltTabTerminator
{
    /// <summary>
    /// 模式切换快捷键（默认 Alt+`）。按规范 6.3 / 2.4，键位可自定义，
    /// 避免反引号写死带来的键盘布局与输入法冲突。
    /// </summary>
    internal sealed class HotkeySpec
    {
        public bool Alt;
        public bool Ctrl;
        public bool Shift;
        public bool Win;
        public int Vk;

        public static HotkeySpec CreateDefault()
        {
            return new HotkeySpec { Alt = true, Vk = Native.VK_OEM_3 };
        }

        /// <summary>按下 pressedVk 时，当前修饰键状态是否与本快捷键一致。</summary>
        public bool Matches(int pressedVk)
        {
            if (pressedVk != Vk)
                return false;
            bool alt = Native.IsDown(Native.VK_MENU);
            bool ctrl = Native.IsDown(Native.VK_CONTROL)
                        || Native.IsDown(Native.VK_LCONTROL)
                        || Native.IsDown(Native.VK_RCONTROL);
            bool shift = Native.IsDown(Native.VK_SHIFT);
            bool win = Native.IsDown(Native.VK_LWIN) || Native.IsDown(Native.VK_RWIN);
            return Alt == alt && Ctrl == ctrl && Shift == shift && Win == win;
        }

        // —— 存储格式：修饰键用名称，主键用 token ——

        private static readonly string[] KeyTokens =
        {
            "Oem3", "Oem1", "Oem2", "Oem4", "Oem5", "Oem6", "Oem7", "Oem8", "Oem102",
            "Space", "Escape", "Tab", "Return", "Back", "Delete", "Insert",
            "Left", "Right", "Up", "Down", "Home", "End", "PageUp", "PageDown",
            "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12"
        };

        private static readonly int[] KeyVks =
        {
            Native.VK_OEM_3, 0xBD, 0xBE, 0xBB, 0xBF, 0xBC, 0xDE, 0xDF, 0xE2,
            0x20, Native.VK_ESCAPE, Native.VK_TAB, Native.VK_RETURN, 0x08, 0x2E, 0x2D,
            Native.VK_LEFT, Native.VK_RIGHT, Native.VK_UP, Native.VK_DOWN,
            Native.VK_HOME, Native.VK_END, 0x21, 0x22,
            0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x7B
        };

        // 本机可达的补充键（避免与非主键常量缺失相关）
        private const int VK_SPACE = 0x20;
        private const int VK_BACK = 0x08;
        private const int VK_DELETE = 0x2E;
        private const int VK_INSERT = 0x2D;
        private const int VK_HOME = 0x24;
        private const int VK_END = 0x23;

        public string ToStorage()
        {
            var sb = new System.Text.StringBuilder();
            if (Ctrl) sb.Append("Ctrl+");
            if (Alt) sb.Append("Alt+");
            if (Shift) sb.Append("Shift+");
            if (Win) sb.Append("Win+");
            sb.Append(TokenOf(Vk));
            return sb.ToString();
        }

        public static HotkeySpec FromStorage(string s)
        {
            var spec = new HotkeySpec();
            if (string.IsNullOrEmpty(s))
                return CreateDefault();
            string[] parts = s.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (p.Length == 0) continue;
                if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) spec.Ctrl = true;
                else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) spec.Alt = true;
                else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) spec.Shift = true;
                else if (p.Equals("Win", StringComparison.OrdinalIgnoreCase)) spec.Win = true;
                else spec.Vk = VkOfToken(p);
            }
            if (spec.Vk == 0)
                return CreateDefault();
            return spec;
        }

        public string ToDisplay()
        {
            var sb = new System.Text.StringBuilder();
            if (Ctrl) sb.Append("Ctrl+");
            if (Alt) sb.Append("Alt+");
            if (Shift) sb.Append("Shift+");
            if (Win) sb.Append("Win+");
            sb.Append(DisplayOf(Vk));
            return sb.ToString();
        }

        private static string TokenOf(int vk)
        {
            for (int i = 0; i < KeyVks.Length; i++)
                if (KeyVks[i] == vk)
                    return KeyTokens[i];
            if (vk >= 0x30 && vk <= 0x39)
                return ((char)vk).ToString();
            if (vk >= 0x41 && vk <= 0x5A)
                return ((char)vk).ToString();
            return "Vk" + vk.ToString("X2");
        }

        private static int VkOfToken(string token)
        {
            for (int i = 0; i < KeyTokens.Length; i++)
                if (string.Equals(KeyTokens[i], token, StringComparison.OrdinalIgnoreCase))
                    return KeyVks[i];
            if (token.Length == 1)
            {
                char c = char.ToUpperInvariant(token[0]);
                if (c >= 'A' && c <= 'Z') return c;
                if (c >= '0' && c <= '9') return c;
            }
            if (token.StartsWith("Vk", StringComparison.OrdinalIgnoreCase) && token.Length >= 4)
            {
                try { return Convert.ToInt32(token.Substring(2), 16); } catch { }
            }
            return 0;
        }

        private static string DisplayOf(int vk)
        {
            if (vk == Native.VK_OEM_3) return "`";
            if (vk == 0xBD) return "-";
            if (vk == 0xBE) return "=";
            if (vk == 0xBB) return "+";
            if (vk == 0xBF) return "/";
            if (vk == 0xBC) return ",";
            if (vk == 0xDE) return "]";
            if (vk == 0xDF) return "[";
            if (vk == VK_SPACE) return "Space";
            if (vk == Native.VK_ESCAPE) return "Esc";
            if (vk == Native.VK_TAB) return "Tab";
            if (vk == Native.VK_RETURN) return "Enter";
            if (vk == VK_BACK) return "Back";
            if (vk == VK_DELETE) return "Del";
            if (vk == VK_INSERT) return "Ins";
            if (vk == Native.VK_LEFT) return "Left";
            if (vk == Native.VK_RIGHT) return "Right";
            if (vk == Native.VK_UP) return "Up";
            if (vk == Native.VK_DOWN) return "Down";
            if (vk == VK_HOME) return "Home";
            if (vk == VK_END) return "End";
            if (vk >= 0x70 && vk <= 0x7B) return "F" + (vk - 0x6F);
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            return "0x" + vk.ToString("X2");
        }
    }
}
