using System;
using System.IO;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 文件/文件夹重名处理工具。遵循 Windows 资源管理器 Ctrl+C / Ctrl+V 的重名规则：
    ///   文件：name.ext → name (2).ext → name (3).ext ...
    ///   文件夹：name → name (2) → name (3) ...
    /// <para>
    /// 早期实现使用 <c>Guid.NewGuid():N[..8]</c> 拼接后缀，但 <c>[..8]</c> 不是合法的复合格式字符串，
    /// 运行时会抛出 <see cref="FormatException"/>，导致同页面复制粘贴时无法生成新图标。本工具用于取代该写法。
    /// </para>
    /// </summary>
    public static class UniqueNameHelper
    {
        /// <summary>
        /// 在指定目录内计算不与现有文件/文件夹冲突的唯一目标全路径。
        /// 若 <paramref name="itemName"/> 在 <paramref name="directory"/> 中不存在冲突，直接返回原路径。
        /// </summary>
        /// <param name="directory">目标目录</param>
        /// <param name="itemName">目标文件/文件夹名（不含目录）</param>
        /// <param name="isDirectory">true=按文件夹规则命名，false=按文件规则命名</param>
        /// <returns>唯一的目标全路径</returns>
        public static string GetUniquePath(string directory, string itemName, bool isDirectory)
        {
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(itemName))
                return Path.Combine(directory ?? string.Empty, itemName ?? string.Empty);

            string candidate = Path.Combine(directory, itemName);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;

            string baseName = isDirectory ? itemName : Path.GetFileNameWithoutExtension(itemName);
            string ext = isDirectory ? string.Empty : Path.GetExtension(itemName);

            // ★ 按 Windows 资源管理器规则递增：(2)、(3)、...
            for (int i = 2; i < 10000; i++)
            {
                string nextName = isDirectory
                    ? $"{baseName} ({i})"
                    : $"{baseName} ({i}){ext}";
                candidate = Path.Combine(directory, nextName);
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                    return candidate;
            }

            // ★ 极端兜底（序号用尽）：使用 GUID 后缀，避免抛异常
            return Path.Combine(directory, $"{baseName} ({Guid.NewGuid():N}){ext}");
        }
    }
}
