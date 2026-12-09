using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AltTabTerminator
{
    /// <summary>卡片尺寸档位。</summary>
    internal enum CardSizePreset
    {
        Compact = 0,   // 紧凑
        Normal = 1,    // 标准（默认）
        Large = 2      // 大卡片
    }

    /// <summary>面板配色主题。</summary>
    internal enum ThemeMode
    {
        FollowSystem = 0,
        Dark = 1,
        Light = 2
    }

    /// <summary>
    /// 用户设置：纯文本 key=value 持久化到 %AppData%\AltTabTerminator\settings.ini。
    /// 不依赖任何第三方库；文件损坏 / 缺字段时回退默认值，绝不抛异常给调用方。
    /// 枚举字段加载时统一夹取到合法范围，从根上杜绝“取值越界导致窗口构造失败”。
    /// </summary>
    internal sealed class AppSettings
    {
        public CardSizePreset CardSize = CardSizePreset.Normal;
        public bool ShowAllVirtualDesktops = false;   // 是否显示其他虚拟桌面窗口
        public bool ScopeAllMonitors = false;         // 默认是否两屏全显（false=跟随鼠标所在屏）
        public ThemeMode Theme = ThemeMode.FollowSystem;
        public bool RunAtStartup = false;             // 开机自启
        public bool ShowNumberBadges = true;          // 卡片序号角标（Alt+数字直选）
        public bool ShowAppSubtitle = true;           // 卡片底部显示应用名副标题
        public bool UseAcrylic = true;                // 面板背景毛玻璃（亚克力）
        public int GlassOpacityPercent = 30;          // 面板背景不透明度（%）：越小越透（0=全透磨砂~90）

        private static string ConfigDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AltTabTerminator"); }
        }

        private static string ConfigPath
        {
            get { return Path.Combine(ConfigDir, "settings.ini"); }
        }

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (!File.Exists(ConfigPath))
                    return s;

                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in File.ReadAllLines(ConfigPath))
                {
                    string line = raw;
                    int hash = line.IndexOf('#');
                    if (hash >= 0) line = line.Substring(0, hash);
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }

                s.CardSize = ClampEnum<CardSizePreset>(GetInt(map, "CardSize", (int)CardSizePreset.Normal));
                s.ShowAllVirtualDesktops = GetBool(map, "ShowAllVirtualDesktops", false);
                s.ScopeAllMonitors = GetBool(map, "ScopeAllMonitors", false);
                s.Theme = ClampEnum<ThemeMode>(GetInt(map, "Theme", (int)ThemeMode.FollowSystem));
                s.RunAtStartup = GetBool(map, "RunAtStartup", false);
                s.ShowNumberBadges = GetBool(map, "ShowNumberBadges", true);
                s.ShowAppSubtitle = GetBool(map, "ShowAppSubtitle", true);
                s.UseAcrylic = GetBool(map, "UseAcrylic", true);
                s.GlassOpacityPercent = Math.Max(0, Math.Min(90, GetInt(map, "GlassOpacityPercent", 40)));
            }
            catch
            {
                // 配置不可读时静默回退默认值
            }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                var lines = new[]
                {
                    "# AltTabTerminator 用户设置（可手动编辑，改动后在托盘菜单重新打开设置即可生效）",
                    "CardSize=" + (int)CardSize,
                    "ShowAllVirtualDesktops=" + (ShowAllVirtualDesktops ? "1" : "0"),
                    "ScopeAllMonitors=" + (ScopeAllMonitors ? "1" : "0"),
                    "Theme=" + (int)Theme,
                    "RunAtStartup=" + (RunAtStartup ? "1" : "0"),
                    "ShowNumberBadges=" + (ShowNumberBadges ? "1" : "0"),
                    "ShowAppSubtitle=" + (ShowAppSubtitle ? "1" : "0"),
                    "UseAcrylic=" + (UseAcrylic ? "1" : "0"),
                    "GlassOpacityPercent=" + GlassOpacityPercent
                };
                File.WriteAllLines(ConfigPath, lines);
            }
            catch
            {
                // 配置目录不可写时不影响主功能
            }
        }

        /// <summary>最终是否使用深色配色（跟随系统时读注册表）。</summary>
        public bool ResolveDark()
        {
            if (Theme == ThemeMode.Dark) return true;
            if (Theme == ThemeMode.Light) return false;
            return SystemUsesDarkTheme();
        }

        private static bool SystemUsesDarkTheme()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AppsUseLightTheme");
                        if (v is int i) return i == 0;   // 0=深色应用
                    }
                }
            }
            catch { }
            return true;   // 取不到时默认深色（切换器经典外观）
        }

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "AltTabTerminator";

        /// <summary>读取当前开机自启实际状态（以注册表为准）。</summary>
        public static bool IsStartupEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    return key != null && key.GetValue(RunValue) != null;
                }
            }
            catch { return false; }
        }

        /// <summary>设置/取消开机自启（HKCU，无需管理员权限）。</summary>
        public static void SetStartup(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exe = Application.ExecutablePath;
                        key.SetValue(RunValue, "\"" + exe + "\"");
                    }
                    else
                    {
                        if (key.GetValue(RunValue) != null)
                            key.DeleteValue(RunValue, false);
                    }
                }
            }
            catch { }
        }

        private static int GetInt(Dictionary<string, string> m, string k, int def)
        {
            string v;
            return (m.TryGetValue(k, out v) && int.TryParse(v, out int n)) ? n : def;
        }

        private static bool GetBool(Dictionary<string, string> m, string k, bool def)
        {
            string v;
            if (!m.TryGetValue(k, out v)) return def;
            v = v.Trim();
            return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)
                || v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v == "是";
        }

        private static T ClampEnum<T>(int v) where T : struct
        {
            // 越界值一律回到默认 0 档之外的第一项合法值，杜绝 InvalidEnumArgumentException
            var values = Enum.GetValues(typeof(T));
            int min = (int)values.GetValue(0);
            int max = (int)values.GetValue(values.Length - 1);
            if (v < min || v > max) v = min;
            return (T)Enum.ToObject(typeof(T), v);
        }
    }
}
