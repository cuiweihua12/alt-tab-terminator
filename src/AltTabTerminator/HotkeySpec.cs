using System;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 快捷键模型：每个动作 = 修饰键位掩码 + 主键虚拟键码。
    /// 两者都存成整数，便于直接写进纯文本设置文件；同时提供描述文本供界面显示。
    /// 默认值与历史版本保持完全一致：Alt+Tab / Alt+W / Alt+` / Alt+V。
    /// </summary>
    internal static class HotkeySpec
    {
        public const int MOD_ALT = 1;
        public const int MOD_CTRL = 2;
        public const int MOD_SHIFT = 4;
        public const int MOD_WIN = 8;
        public const int MOD_ALL = MOD_ALT | MOD_CTRL | MOD_SHIFT | MOD_WIN;

        // 默认：打开/切换窗口 Alt+Tab，关闭选中窗口 Alt+W，切换显示范围 Alt+`，切换虚拟桌面范围 Alt+V
        public const int DefaultSwitchMods = MOD_ALT;
        public const int DefaultSwitchKey = 0x09;   // Tab
        public const int DefaultCloseMods = MOD_ALT;
        public const int DefaultCloseKey = 0x57;    // W
        public const int DefaultScopeMods = MOD_ALT;
        public const int DefaultScopeKey = 0xC0;    // `（Tab 上方）
        public const int DefaultVdMods = MOD_ALT;
        public const int DefaultVdKey = 0x56;       // V

        /// <summary>修饰键位掩码是否合法：至少含一个已知修饰键，且不含未知位。</summary>
        public static bool IsValidMods(int mods)
        {
            return mods != 0 && (mods & ~MOD_ALL) == 0;
        }

        /// <summary>主键虚拟键码是否可用（排除修饰键本身与明显越界值）。</summary>
        public static bool IsValidKey(int vk)
        {
            if (vk <= 0 || vk > 0xFF) return false;
            return !IsModifierKey(vk);
        }

        public static bool IsModifierKey(int vk)
        {
            switch (vk)
            {
                case 0x10: case 0x11: case 0x12:                          // Shift / Ctrl / Alt
                case 0xA0: case 0xA1: case 0xA2: case 0xA3: case 0xA4: case 0xA5:   // 左右 Shift/Ctrl/Alt
                case 0x5B: case 0x5C:                                     // LWin / RWin
                case 0x14: case 0x90: case 0x91:                          // CapsLock / NumLock / ScrollLock
                    return true;
                default:
                    return false;
            }
        }

        public static string ModsText(int mods)
        {
            if ((mods & MOD_ALL) == 0) return "无";
            string s = "";
            if ((mods & MOD_CTRL) != 0) s += "Ctrl+";
            if ((mods & MOD_ALT) != 0) s += "Alt+";
            if ((mods & MOD_SHIFT) != 0) s += "Shift+";
            if ((mods & MOD_WIN) != 0) s += "Win+";
            return s.TrimEnd('+');
        }

        public static string Describe(int mods, int vk)
        {
            return ModsText(mods) + "+" + KeyName(vk);
        }

        /// <summary>虚拟键码 → 界面显示用的键名。</summary>
        public static string KeyName(int vk)
        {
            switch (vk)
            {
                case 0xC0: return "`";
                case 0x09: return "Tab";
                case 0x20: return "Space";
                case 0x1B: return "Esc";
                case 0x0D: return "Enter";
                case 0x2E: return "Delete";
                case 0x08: return "Backspace";
                case 0x21: return "PageUp";
                case 0x22: return "PageDown";
                case 0x23: return "End";
                case 0x24: return "Home";
                case 0x25: return "←";
                case 0x26: return "↑";
                case 0x27: return "→";
                case 0x28: return "↓";
                case 0xBA: return ";";
                case 0xBB: return "=";
                case 0xBC: return ",";
                case 0xBD: return "-";
                case 0xBE: return ".";
                case 0xBF: return "/";
                case 0xDB: return "[";
                case 0xDC: return "\\";
                case 0xDD: return "]";
                case 0xDE: return "'";
            }
            if (vk >= 0x70 && vk <= 0x7B) return "F" + (vk - 0x6F);        // F1..F12
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();     // 0..9
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();     // A..Z
            try
            {
                string n = ((Keys)vk).ToString();
                if (!string.IsNullOrEmpty(n) && !n.StartsWith("Oem")) return n;
            }
            catch { }
            return "0x" + vk.ToString("X2");
        }
    }
}
