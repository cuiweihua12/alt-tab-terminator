using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace AltTabPlus
{
    internal static class Program
    {
        internal static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "AltTabPlus.log");

        /// <summary>单实例互斥体：两个实例会互相抢 Alt+Tab 接管，也可能互相占用同名窗口类。</summary>
        private static Mutex _singleInstance;

        [STAThread]
        private static void Main(string[] args)
        {
            // 内部命令（供提权子进程调用）必须放在最前处理：它需要独立于主实例运行，
            // 若先创建单实例互斥体，会被正在运行的主实例挡在门外，表现为自启任务永远注册不上。
            if (args != null && args.Length > 0)
            {
                if (string.Equals(args[0], StartupTask.InstallSwitch, StringComparison.OrdinalIgnoreCase))
                {
                    Environment.ExitCode = StartupTask.RunInstallCommand();
                    return;
                }
                if (string.Equals(args[0], StartupTask.RemoveSwitch, StringComparison.OrdinalIgnoreCase))
                {
                    Environment.ExitCode = StartupTask.RunRemoveCommand();
                    return;
                }
            }

            // 单实例保护放在最前：第二个实例若继续创建窗口，会与第一个实例争抢同一个
            // 窗口类名（窗口类名在同一会话内唯一），注册时抛 1410「类已存在」。
            bool createdNew = false;
            try
            {
                _singleInstance = new Mutex(true, @"Local\AltTabPlus.SingleInstance", out createdNew);
            }
            catch { createdNew = true; }

            if (!createdNew)
            {
                MessageBox.Show(
                    "同屏 Alt+Tab 切换器已经在运行。\n\n"
                    + "请先在托盘图标上右键「退出」，再启动新版本。\n"
                    + "两个实例同时运行会互相抢 Alt+Tab，也可能报「类已存在」。",
                    "同屏 Alt+Tab 切换器", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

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

        /// <summary>
        /// 释放单实例互斥体（「以管理员身份重启」前调用，否则新进程会被自己挡在门外）。
        /// </summary>
        internal static void ReleaseSingleInstance()
        {
            try
            {
                if (_singleInstance != null)
                {
                    _singleInstance.ReleaseMutex();
                    _singleInstance.Dispose();
                    _singleInstance = null;
                }
            }
            catch { }
        }

        /// <summary>
        /// 收集本进程全部窗口（含 message-only）的窗口类名，用于排查 Win32 1410「类已存在」。
        /// </summary>
        internal static string ClassDiagnostics()
        {
            try { return Native.DumpOwnWindowClasses(); }
            catch (Exception ex) { return "(窗口类诊断失败：" + ex.Message + ")"; }
        }
    }
}
