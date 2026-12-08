using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AltTabTerminator
{
    /// <summary>设置持久化到 %AppData%\AltTabTerminator\settings.json。</summary>
    internal static class SettingsStore
    {
        private static string DirPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "AltTabTerminator");
            }
        }

        private static string FilePath
        {
            get { return Path.Combine(DirPath, "settings.json"); }
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath, Encoding.UTF8);
                    var s = JsonSerializer.Deserialize<AppSettings>(json);
                    if (s != null)
                    {
                        if (s.ScreenNames == null)
                            s.ScreenNames = new System.Collections.Generic.Dictionary<string, string>();
                        if (s.PanelCornerRadius < 0) s.PanelCornerRadius = 0;
                        if (s.PanelCornerRadius > 24) s.PanelCornerRadius = 24;
                        // 枚举越界会让设置页里 “ComboBox.SelectedIndex = (int)值” 直接抛异常，
                        // 表现为“设置页打不开 / 白屏”。统一夹回合法区间。
                        int cs = (int)s.CardSize; if (cs < 0 || cs > 2) s.CardSize = CardSizePreset.Normal;
                        int bm = (int)s.BackMode; if (bm < 0 || bm > 2) s.BackMode = PanelBackMode.Opaque;
                        int tm = (int)s.Theme; if (tm < 0 || tm > 2) s.Theme = ThemeMode.System;
                        return s;
                    }
                }
            }
            catch { }
            return new AppSettings();
        }

        public static void Save(AppSettings s)
        {
            try
            {
                Directory.CreateDirectory(DirPath);
                var opt = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(s, opt);
                File.WriteAllText(FilePath, json, Encoding.UTF8);
            }
            catch { }
        }
    }
}
