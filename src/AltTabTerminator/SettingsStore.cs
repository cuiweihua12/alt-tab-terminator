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
