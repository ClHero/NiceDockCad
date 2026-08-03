using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// Windows 快捷方式(.lnk)解析帮助类
    /// 统一处理快捷方式目标路径解析，避免代码重复
    /// </summary>
    public static class ShortcutHelper
    {
        /// <summary>
        /// 解析 .lnk 快捷方式，返回目标文件路径
        /// </summary>
        /// <param name="shortcutPath">快捷方式文件路径</param>
        /// <returns>目标文件路径；解析失败返回原始路径</returns>
        public static string ResolveTargetPath(string shortcutPath)
        {
            if (string.IsNullOrEmpty(shortcutPath))
                return shortcutPath;

            // 非 .lnk 文件直接返回
            if (!shortcutPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                return shortcutPath;

            try
            {
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null)
                    return shortcutPath;

                dynamic? shell = Activator.CreateInstance(shellType);
                if (shell == null)
                    return shortcutPath;

                try
                {
                    dynamic shortcut = shell.CreateShortcut(shortcutPath);
                    string targetPath = shortcut.TargetPath;
                    Marshal.ReleaseComObject(shortcut);
                    return string.IsNullOrEmpty(targetPath) ? shortcutPath : targetPath;
                }
                finally
                {
                    Marshal.ReleaseComObject(shell);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShortcutHelper] 解析快捷方式失败: {shortcutPath}, {ex.Message}");
                return shortcutPath;
            }
        }

        /// <summary>
        /// 从文件路径获取友好显示名称（去掉扩展名）
        /// </summary>
        /// <param name="filePath">文件路径</param>
        /// <returns>不带扩展名的文件名</returns>
        public static string GetDisplayName(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return string.Empty;

            try
            {
                // 如果是快捷方式，先解析目标路径再取名
                string targetPath = ResolveTargetPath(filePath);
                return System.IO.Path.GetFileNameWithoutExtension(targetPath);
            }
            catch
            {
                return System.IO.Path.GetFileNameWithoutExtension(filePath);
            }
        }
    }
}
