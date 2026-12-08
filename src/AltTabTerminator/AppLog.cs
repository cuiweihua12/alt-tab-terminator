using System;
using System.IO;

namespace AltTabTerminator
{
    /// <summary>极简日志：统一写到 %TEMP%\AltTabTerminator.log，
    /// 界面出问题时也能取证（钩子是否装上、设置页是否抛异常等）。</summary>
    internal static class AppLog
    {
        private static readonly object _gate = new object();

        public static void Write(string text)
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "AltTabTerminator.log");
                lock (_gate)
                {
                    using (var w = new StreamWriter(path, true))
                        w.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + text);
                }
            }
            catch { }
        }
    }
}
