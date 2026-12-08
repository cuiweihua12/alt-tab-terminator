using System;
using System.IO;
using System.Windows.Forms;

namespace AltTabTerminator
{
    internal static class Program
    {
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "AltTabTerminator.log");

        [STAThread]
        private static void Main()
        {
            try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 任何线程的未捕获异常都写日志，避免进程无声退出后无从排查
            Application.ThreadException += (s, e) =>
                LogException("UI", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                LogException("AppDomain", e.ExceptionObject as Exception);

            try
            {
                using (var ctx = new SwitcherContext())
                    Application.Run(ctx);
            }
            catch (Exception ex)
            {
                LogException("Main", ex);
                MessageBox.Show("程序遇到错误，详情见：\n" + LogPath + "\n\n" + ex.Message,
                    "同屏 Alt+Tab 切换器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        internal static void LogException(string tag, Exception ex)
        {
            try
            {
                File.AppendAllText(LogPath,
                    string.Format("[{0}] {1}: {2}\r\n{3}\r\n",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        tag,
                        ex == null ? "(null)" : ex.Message,
                        ex == null ? "" : ex.ToString()));
            }
            catch { }
        }
    }
}
