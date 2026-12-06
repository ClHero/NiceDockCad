using System.Diagnostics;
using System.IO;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 分级日志服务 - Debug/Info/Action/Warn/Error 五级
    /// 输出到 %LOCALAPPDATA%\NiceDockCad\Logs\yyyyMMdd.log，设置面板可直接打开日志文件夹。
    ///
    /// 设计要点：
    /// 1. Action 级别专用于「用户操作审计」（新增/删除了哪个页面、移动到哪里、切换了什么主题），
    ///    与 Info（程序状态）区分开，方便事后按级别筛查用户到底做了什么。
    /// 2. 每条日志可带「分类」（见 <see cref="LogCategory"/>）。
    /// 3. MinLevel 控制写入门槛，默认 Info（Debug 仅进调试器输出，不落盘）。
    /// 4. 常驻 StreamWriter + 1 秒定时 Flush，避免每条日志开关一次文件（QuickLook 诊断等高频路径）。
    /// 5. Error 完整写出 ex.ToString()（堆栈 + InnerException），用户反馈附日志时可直接定位根因。
    /// </summary>
    public class LoggerService : IDisposable
    {
        private readonly string _logDir;
        private readonly object _lockObj = new();
        private string _currentLogFile = string.Empty;
        private string _currentDate = string.Empty;
        private StreamWriter? _writer;
        private readonly Timer _flushTimer;
        private bool _disposed;

        /// <summary>日志保留天数，超过则在启动时自动清理</summary>
        private const int RetainDays = 30;

        public enum LogLevel
        {
            /// <summary>调试细节，默认不落盘</summary>
            Debug = 0,
            /// <summary>程序状态（启动、加载、退出等）</summary>
            Info = 1,
            /// <summary>用户操作审计（增删改、切换主题等）</summary>
            Action = 2,
            /// <summary>可继续运行的异常情况</summary>
            Warn = 3,
            /// <summary>错误</summary>
            Error = 4
        }

        public LogLevel MinLevel { get; set; } = LogLevel.Info;

        public LoggerService(string logDir)
        {
            _logDir = logDir;
            Directory.CreateDirectory(_logDir);
            _flushTimer = new Timer(_ => Flush(), null, 1000, 1000);
            // 后台清理旧日志，不阻塞启动
            _ = Task.Run(CleanupOldLogs);
        }

        #region 无分类重载（向后兼容）
        public void Info(string message) => WriteLog(LogLevel.Info, null, message);
        public void Debug(string message) => WriteLog(LogLevel.Debug, null, message);
        public void Warn(string message) => WriteLog(LogLevel.Warn, null, message);
        public void Error(string message, Exception? ex = null)
            => WriteLog(LogLevel.Error, null, message + FormatException(ex));
        #endregion

        #region 带分类重载
        /// <summary>记录一次用户操作（审计用）。category 见 <see cref="LogCategory"/>。</summary>
        public void Action(string category, string message) => WriteLog(LogLevel.Action, category, message);

        public void Info(string category, string message) => WriteLog(LogLevel.Info, category, message);
        public void Debug(string category, string message) => WriteLog(LogLevel.Debug, category, message);
        public void Warn(string category, string message) => WriteLog(LogLevel.Warn, category, message);
        public void Error(string category, string message, Exception? ex)
            => WriteLog(LogLevel.Error, category, message + FormatException(ex));
        #endregion

        /// <summary>
        /// ★ 旧实现只写 ex.Message，日志没有堆栈 / InnerException，用户反馈附日志也定位不到根因。
        /// </summary>
        private static string FormatException(Exception? ex)
            => ex == null ? string.Empty : $" | 异常：{ex}";

        /// <summary>
        /// 写入一条会话启动分隔横幅，便于在同一天的日志里区分多次启动。
        /// </summary>
        public void LogSessionStart(string summary)
        {
            WriteRaw($"{Environment.NewLine}===== 会话开始 {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====");
            WriteLog(LogLevel.Info, LogCategory.System, summary);
        }

        private void WriteLog(LogLevel level, string? category, string message)
        {
            if (level == LogLevel.Debug || level == LogLevel.Error)
                System.Diagnostics.Debug.WriteLine($"[Logger:{level}] {message}");

            if (level < MinLevel) return;

            var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
            var tag = string.IsNullOrEmpty(category) ? string.Empty : $"[{category}] ";
            WriteRaw($"[{timestamp}] [{level}] {tag}{message}");
        }

        /// <summary>原样写入一行（自动按日期切换文件）。写入失败不影响主流程。</summary>
        private void WriteRaw(string line)
        {
            try
            {
                lock (_lockObj)
                {
                    // ★ 日期切换与 _currentDate/_currentLogFile 一并放进锁内，消除旧实现的竞态
                    string today = DateTime.Now.ToString("yyyyMMdd");
                    if (_writer == null || !string.Equals(_currentDate, today, StringComparison.Ordinal))
                    {
                        CloseWriter();
                        _currentDate = today;
                        _currentLogFile = Path.Combine(_logDir, $"{today}.log");
                        var stream = new FileStream(_currentLogFile, FileMode.Append,
                            FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                        _writer = new StreamWriter(stream) { AutoFlush = false };
                    }
                    _writer.WriteLine(line);
                }
            }
            catch
            {
                // 日志写入失败不影响主流程
            }
        }

        private void CloseWriter()
        {
            if (_writer == null) return;
            try { _writer.Flush(); } catch { }
            try { _writer.Dispose(); } catch { }
            _writer = null;
        }

        /// <summary>显式刷新缓冲区（退出 / 打开日志文件夹前调用）。</summary>
        public void Flush()
        {
            lock (_lockObj)
            {
                try { _writer?.Flush(); } catch { }
            }
        }

        /// <summary>清理超过保留天数的历史日志文件（仅处理本目录下的 yyyyMMdd.log）。</summary>
        private void CleanupOldLogs()
        {
            try
            {
                var cutoff = DateTime.Now.Date.AddDays(-RetainDays);
                foreach (var file in Directory.GetFiles(_logDir, "*.log"))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (!DateTime.TryParseExact(name, "yyyyMMdd", null,
                            System.Globalization.DateTimeStyles.None, out var fileDate))
                        continue;

                    if (fileDate < cutoff)
                        File.Delete(file);
                }
            }
            catch
            {
                // 清理失败不影响主流程
            }
        }

        /// <summary>打开日志文件夹（设置面板调用）</summary>
        public void OpenLogFolder()
        {
            Flush();
            try
            {
                Directory.CreateDirectory(_logDir);
                Process.Start("explorer.exe", _logDir);
            }
            catch { }
        }

        public string GetLogFolderPath() => _logDir;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _flushTimer.Dispose();
            lock (_lockObj) { CloseWriter(); }
        }
    }
}
