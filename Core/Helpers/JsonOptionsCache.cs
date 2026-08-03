using System.Text.Json;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// JSON序列化选项缓存（全局单例，避免重复创建）
    /// </summary>
    public static class JsonOptionsCache
    {
        public static readonly JsonSerializerOptions Indented = new()
        {
            WriteIndented = true
        };

        public static readonly JsonSerializerOptions Compact = new()
        {
            WriteIndented = false
        };
    }
}