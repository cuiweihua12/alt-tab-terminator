using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AltTabPlus
{
    /// <summary>
    /// 开机自启：通过「任务计划程序」注册一个「用户登录时触发 + 使用最高权限运行」的任务，
    /// 由系统在登录时直接以管理员令牌静默启动程序，不必每次手动右键「以管理员身份运行」。
    ///
    /// 为什么不用 HKCU\...\Run：注册表自启只能以标准权限启动进程，切不动任务管理器、
    /// 企业微信这类高完整性窗口（被 UIPI 拦截）；而任务计划程序支持“使用最高权限运行”，
    /// 且 LogonType=InteractiveToken（相当于“仅在用户登录时运行”）不需要保存账户密码。
    ///
    /// 任务用 XML 定义后交给 schtasks.exe /Create /XML 注册：XML 才能精确表达
    /// RunLevel=HighestAvailable 与 LogonTrigger，避免命令行参数在不同系统版本上的歧义。
    /// 注册 / 删除都需要管理员权限，未提权时由调用方起一个提权子进程完成（会弹一次 UAC）。
    /// </summary>
    internal static class StartupTask
    {
        internal const string TaskName = "AltTabPlus";

        /// <summary>内部命令行开关：提权子进程用它执行注册 / 删除（见 Program.Main）。</summary>
        internal const string InstallSwitch = "--startup-task-install";
        internal const string RemoveSwitch = "--startup-task-remove";

        /// <summary>计划任务是否已注册（以系统实际状态为准）。</summary>
        public static bool IsInstalled()
        {
            try { return RunSchtasks("/Query /TN \"" + TaskName + "\"") == 0; }
            catch { return false; }
        }

        /// <summary>注册任务（要求当前进程已提权）。</summary>
        public static bool Install(out string error)
        {
            error = null;
            string tmp = null;
            try
            {
                tmp = Path.Combine(Path.GetTempPath(),
                    "AltTabPlus-task-" + Guid.NewGuid().ToString("N") + ".xml");
                // schtasks /XML 要求 Unicode 编码，写成 UTF-16
                File.WriteAllText(tmp, BuildTaskXml(), Encoding.Unicode);

                int rc = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F");
                if (rc != 0)
                {
                    error = "注册计划任务失败（schtasks 返回码 " + rc + "）";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        /// <summary>删除任务（要求当前进程已提权）。任务本就不存在时视为成功。</summary>
        public static bool Remove(out string error)
        {
            error = null;
            try
            {
                int rc = RunSchtasks("/Delete /TN \"" + TaskName + "\" /F");
                // 任务不存在时 schtasks 同样返回非 0，这种情况按成功处理
                if (rc != 0 && IsInstalled())
                {
                    error = "删除计划任务失败（schtasks 返回码 " + rc + "）";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 按需要启用 / 停用开机自启：已提权时直接执行，否则起一个提权子进程执行
        /// （会弹一次 UAC；用户取消则返回 false 并给出可读的提示文字）。
        /// </summary>
        public static bool TryApply(bool enable, out string error)
        {
            error = null;
            if (Native.IsCurrentProcessElevated())
                return enable ? Install(out error) : Remove(out error);

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    Arguments = enable ? InstallSwitch : RemoveSwitch,
                    UseShellExecute = true,
                    Verb = "runas"   // 触发 UAC 提权
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) { error = "无法启动提权进程。"; return false; }
                    if (!p.WaitForExit(60000)) { error = "提权操作超时。"; return false; }
                    if (p.ExitCode != 0)
                    {
                        error = "配置开机自启失败（返回码 " + p.ExitCode + "）。";
                        return false;
                    }
                    return true;
                }
            }
            catch (System.ComponentModel.Win32Exception wex)
            {
                // 1223（ERROR_CANCELLED）：用户在 UAC 提示中点了“否”
                error = wex.NativeErrorCode == 1223
                    ? "已取消管理员授权，未做改动。"
                    : wex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 清理旧版写进 HKCU\...\Run 的自启项：否则会出现「注册表 + 计划任务」双份启动，
        /// 先启动的普通权限实例会占住单实例互斥体，把随后由计划任务拉起的提权实例挡在门外。
        /// </summary>
        public static void RemoveLegacyRunKey()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    // 兼顾更早的项目名，避免改名前的残留值继续生效
                    foreach (var name in new[] { "AltTabPlus", "AltTabTerminator" })
                    {
                        try { if (key.GetValue(name) != null) key.DeleteValue(name, false); }
                        catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>提权子进程入口：注册任务，返回进程退出码。</summary>
        public static int RunInstallCommand()
        {
            string err;
            return Install(out err) ? 0 : 1;
        }

        /// <summary>提权子进程入口：删除任务，返回进程退出码。</summary>
        public static int RunRemoveCommand()
        {
            string err;
            return Remove(out err) ? 0 : 1;
        }

        // ==================== 内部实现 ====================

        /// <summary>
        /// 当前用户标识（形如 COMPUTER\User）：任务触发器与运行主体都按它限定，
        /// 保证只在本人登录时启动，且以本人的交互式令牌运行（无需保存密码）。
        /// </summary>
        private static string CurrentUserId()
        {
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                if (id != null && !string.IsNullOrEmpty(id.Name)) return id.Name;
            }
            catch { }
            return Environment.UserDomainName + "\\" + Environment.UserName;
        }

        private static string BuildTaskXml()
        {
            string user = XmlEscape(CurrentUserId());
            string exe = XmlEscape(Application.ExecutablePath);

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n");
            sb.Append("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n");
            sb.Append("  <RegistrationInfo>\r\n");
            sb.Append("    <Description>AltTabPlus 开机自启（以最高权限运行，切任务管理器等无需手动提权）</Description>\r\n");
            sb.Append("  </RegistrationInfo>\r\n");
            sb.Append("  <Triggers>\r\n");
            sb.Append("    <LogonTrigger>\r\n");
            sb.Append("      <Enabled>true</Enabled>\r\n");
            sb.Append("      <UserId>").Append(user).Append("</UserId>\r\n");
            sb.Append("    </LogonTrigger>\r\n");
            sb.Append("  </Triggers>\r\n");
            sb.Append("  <Principals>\r\n");
            sb.Append("    <Principal id=\"Author\">\r\n");
            sb.Append("      <UserId>").Append(user).Append("</UserId>\r\n");
            // InteractiveToken = “仅在用户登录时运行”，不存密码；HighestAvailable = “使用最高权限运行”
            sb.Append("      <LogonType>InteractiveToken</LogonType>\r\n");
            sb.Append("      <RunLevel>HighestAvailable</RunLevel>\r\n");
            sb.Append("    </Principal>\r\n");
            sb.Append("  </Principals>\r\n");
            sb.Append("  <Settings>\r\n");
            sb.Append("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n");
            // 笔记本电池模式下也要启动，否则会出现“插电自启、拔电不自启”的怪现象
            sb.Append("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n");
            sb.Append("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n");
            sb.Append("    <AllowHardTerminate>true</AllowHardTerminate>\r\n");
            sb.Append("    <StartWhenAvailable>false</StartWhenAvailable>\r\n");
            sb.Append("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n");
            sb.Append("    <IdleSettings>\r\n");
            sb.Append("      <StopOnIdleEnd>false</StopOnIdleEnd>\r\n");
            sb.Append("      <RestartOnIdle>false</RestartOnIdle>\r\n");
            sb.Append("    </IdleSettings>\r\n");
            sb.Append("    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n");
            sb.Append("    <Enabled>true</Enabled>\r\n");
            sb.Append("    <Hidden>false</Hidden>\r\n");
            sb.Append("    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n");
            sb.Append("    <WakeToRun>false</WakeToRun>\r\n");
            // PT0S = 不限制运行时长（常驻程序不能被任务计划按默认 3 天时限杀掉）
            sb.Append("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n");
            sb.Append("    <Priority>7</Priority>\r\n");
            sb.Append("  </Settings>\r\n");
            sb.Append("  <Actions Context=\"Author\">\r\n");
            sb.Append("    <Exec>\r\n");
            sb.Append("      <Command>").Append(exe).Append("</Command>\r\n");
            sb.Append("    </Exec>\r\n");
            sb.Append("  </Actions>\r\n");
            sb.Append("</Task>\r\n");
            return sb.ToString();
        }

        private static string XmlEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;")
                    .Replace("<", "&lt;")
                    .Replace(">", "&gt;")
                    .Replace("\"", "&quot;");
        }

        /// <summary>调用系统 schtasks.exe，返回进程退出码（0 表示成功）。</summary>
        private static int RunSchtasks(string args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) return -1;
                try { p.StandardOutput.ReadToEnd(); } catch { }
                try { p.StandardError.ReadToEnd(); } catch { }
                if (!p.WaitForExit(30000)) return -1;
                return p.ExitCode;
            }
        }
    }
}
