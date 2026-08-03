using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace NiceDockCad.Core.ErrorHandling
{
    /// <summary>
    /// 全局错误收集器（线程安全，集中收集所有加载阶段错误）
    /// </summary>
    public static class ErrorCollector
    {
        private static readonly List<string> _errors = new();
        private static readonly object _lock = new();

        /// <summary>
        /// 收集错误信息
        /// </summary>
        public static void Collect(string error)
        {
            lock (_lock)
            {
                _errors.Add($"[{DateTime.Now:HH:mm:ss}] {error}");
                Debug.WriteLine($"[ErrorCollector] 收集错误：{error}");
            }
        }

        /// <summary>
        /// 获取所有收集的错误
        /// </summary>
        public static IReadOnlyList<string> GetAllErrors()
        {
            lock (_lock)
            {
                return new List<string>(_errors);
            }
        }

        /// <summary>
        /// 清空错误缓存
        /// </summary>
        public static void Clear()
        {
            lock (_lock)
            {
                _errors.Clear();
            }
        }
    }
}