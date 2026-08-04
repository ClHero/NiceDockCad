using System.Diagnostics;
using Microsoft.Win32;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 开机自启辅助类。
    /// 通过写入当前用户（HKEY_CURRENT_USER）的 Run 注册表项实现，无需管理员权限：
    /// 勾选 → 在 Run 项下写入指向当前可执行文件的键值，系统登录后自动启动；
    /// 取消勾选 → 删除该键值。
    /// 使用 HKCU 而非 HKLM，避免 UAC 提权，且只对当前用户生效。
    /// </summary>
    public static class AutoStartHelper
    {
        // 当前用户 Run 键路径（登录时自动启动的程序列表）
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

        // 注册表项名称，作为本程序的唯一标识
        private const string AppKeyName = "NiceDockCad";

        /// <summary>
        /// 设置开机自启状态。
        /// </summary>
        /// <param name="enable">true=启用开机自启；false=取消开机自启</param>
        /// <returns>操作是否成功</returns>
        public static bool SetAutoStart(bool enable)
        {
            try
            {
                // 打开（必要时创建）Run 键，请求写权限
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
                if (key == null) return false;

                if (enable)
                {
                    // 写入指向当前 exe 的完整路径
                    key.SetValue(AppKeyName, GetExePath());
                }
                else
                {
                    // 仅删除属于本程序的项（幂等，不存在也不会抛异常）
                    key.DeleteValue(AppKeyName, false);
                }

                return true;
            }
            catch
            {
                // 注册表操作失败（权限/损坏等）时静默返回失败，由调用方提示
                return false;
            }
        }

        /// <summary>
        /// 读取当前实际的注册表开机自启状态（用于诊断/校验）。
        /// </summary>
        public static bool IsAutoStartEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                if (key == null) return false;
                return key.GetValue(AppKeyName) != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 将注册表状态与配置中的期望状态对齐（应用启动时调用，保证二者一致）。
        /// 即使配置表示“启用”但注册表被外部清理，也会重新写入，确保勾选状态与实际行为一致。
        /// </summary>
        /// <param name="desiredEnabled">配置中期望的开机自启状态</param>
        public static void SyncRegistryWithConfig(bool desiredEnabled)
        {
            try
            {
                SetAutoStart(desiredEnabled);
            }
            catch
            {
                // 启动时的同步失败不应阻断主程序，仅记录
            }
        }

        /// <summary>
        /// 获取当前进程的可执行文件路径（自包含/框架依赖发布均适用）。
        /// </summary>
        private static string GetExePath()
        {
            try
            {
                return Process.GetCurrentProcess().MainModule?.FileName
                       ?? Environment.ProcessPath
                       ?? string.Empty;
            }
            catch
            {
                return Environment.ProcessPath ?? string.Empty;
            }
        }
    }
}
