using System;
using System.IO;
using System.Windows.Forms;

namespace AltTabTerminator
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            // 全局兜底：任何未处理异常都不再让后台进程直接消失，而是记日志后继续驻留。
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate (object s, System.Threading.ThreadExceptionEventArgs e)
            {
                Log("UI", e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e)
            {
                Log("Domain", e.ExceptionObject as Exception);
            };

            try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                Application.Run(new SwitcherContext());
            }
            catch (Exception ex)
            {
                Log("Run", ex);
            }
        }

        private static void Log(string tag, Exception ex)
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "AltTabTerminator.log");
                using (var w = new StreamWriter(path, true))
                {
                    w.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                        + " [" + tag + "] "
                        + (ex != null ? ex.ToString() : "(null)"));
                }
            }
            catch { }
        }
    }
}
