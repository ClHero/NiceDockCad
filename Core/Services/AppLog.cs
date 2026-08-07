namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 日志分类常量。统一分类便于在日志文件里按模块检索（如搜索 "[图标]"）。
    /// </summary>
    public static class LogCategory
    {
        /// <summary>程序启动、退出、初始化等</summary>
        public const string System = "系统";
        /// <summary>页面按钮的新增/修改/删除/排序</summary>
        public const string Page = "页面";
        /// <summary>图标的新增/删除/重命名/移动/打开</summary>
        public const string Icon = "图标";
        /// <summary>皮肤/主题切换</summary>
        public const string Skin = "皮肤";
        /// <summary>设置项变更</summary>
        public const string Settings = "设置";
        /// <summary>主窗口显隐、锁定、位置</summary>
        public const string Window = "窗口";
        /// <summary>全局快捷键</summary>
        public const string Hotkey = "热键";
        /// <summary>配置文件读写、导入导出</summary>
        public const string Config = "配置";
    }

    /// <summary>
    /// 日志静态门面。
    ///
    /// 项目中大量业务类（PageManagerService、IconPage、ButtonBuilder 等）是静态方法或未注入
    /// LoggerService，为避免大规模改造构造函数签名，这里提供一个进程级门面：
    /// MainWindow 启动时调用 <see cref="Initialize"/> 绑定唯一实例，其余地方直接 AppLog.Action(...)。
    ///
    /// 未初始化时所有调用都是安全空操作，不会抛异常。
    /// </summary>
    public static class AppLog
    {
        private static LoggerService? _logger;

        /// <summary>是否已绑定日志实例</summary>
        public static bool IsReady => _logger != null;

        /// <summary>绑定日志实例（由 MainWindow 构造时调用一次）</summary>
        public static void Initialize(LoggerService logger) => _logger = logger;

        /// <summary>记录一次用户操作（审计用）</summary>
        public static void Action(string category, string message) => _logger?.Action(category, message);

        public static void Info(string category, string message) => _logger?.Info(category, message);
        public static void Warn(string category, string message) => _logger?.Warn(category, message);
        public static void Debug(string category, string message) => _logger?.Debug(category, message);
        public static void Error(string category, string message, Exception? ex = null)
            => _logger?.Error(category, message, ex);
    }
}
