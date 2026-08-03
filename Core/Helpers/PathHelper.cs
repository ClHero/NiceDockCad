using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 路径处理助手（全局通用）
    /// 单文件自包含兼容：
    /// - AppDataDir = %LOCALAPPDATA%\NiceDockCad（持久化数据根目录）
    /// - GetFullPath/GetRelativePath 基于程序基目录（用于内置资源）
    /// </summary>
    public static class PathHelper
    {
        // 持久化数据根目录（单文件自包含模式下不丢失）
        public static readonly string AppDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NiceDockCad");

        // 缓存无效字符数组，避免重复分配
        private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
        /// <summary>
        /// 获取基于程序基目录的绝对路径
        /// </summary>
        /// <param name="relativePath">相对路径（如 Resources/Images/icon.png）</param>
        /// <returns>绝对路径</returns>
        public static string GetFullPath(string relativePath)
        {
            if (string.IsNullOrEmpty(relativePath))
                return string.Empty;

            // 清理路径开头可能存在的斜杠，防止Path.Combine出现异常
            string cleanPath = relativePath.TrimStart('/', '\\');

            // 如果是绝对路径，直接返回
            if (Path.IsPathRooted(cleanPath))
                return cleanPath;

            // 拼接程序基目录
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, cleanPath);
        }

        /// <summary>
        /// 确保文件所在的目录存在
        /// </summary>
        /// <param name="filePath">文件路径</param>
        public static void EnsureDirectoryExists(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return;

            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        /// <summary>
        /// 获取相对于程序基目录的路径（用于存储配置）
        /// </summary>
        /// <param name="fullPath">绝对路径</param>
        /// <returns>相对路径</returns>
        public static string GetRelativePath(string fullPath)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (fullPath.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
            {
                return fullPath[baseDir.Length..].TrimStart('/', '\\');
            }
            return fullPath; // 如果不是基目录下的，返回原路径
        }
        /// <summary>
        /// 获取系统定义的无效路径字符（封装System.IO.Path，保持接口统一）
        /// </summary>
        public static char[] GetInvalidPathChars() => Path.GetInvalidPathChars();

        /// <summary>
        /// 获取系统定义的无效文件名字符（备用，未来可能用到）
        /// </summary>
        public static char[] GetInvalidFileNameChars() => Path.GetInvalidFileNameChars();
        

    }
}