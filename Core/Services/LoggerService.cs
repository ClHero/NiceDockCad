using System.Diagnostics;
using System.IO;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 分级日志服务 - Info/Debug/Warn/Error 四级
    /// 输出到 logs/yyyyMMdd.log，设置面板可直接打开日志文件夹
    /// </summary>
    public class LoggerService
    {
        private readonly string _logDir;
        private readonly object _lockObj = new();
        private string _currentLogFile = string.Empty;
        private string _currentDate = string.Empty;

        public enum LogLevel
        {
            Info,
            Debug,
            Warn,
            Error
        }

        public LoggerService(string logDir)
        {
            _logDir = logDir;
            Directory.CreateDirectory(_logDir);
        }

        public void Info(string message) => WriteLog(LogLevel.Info, message);
        public void Debug(string message) => WriteLog(LogLevel.Debug, message);
        public void Warn(string message) => WriteLog(LogLevel.Warn, message);
        public void Error(string message, Exception? ex = null)
        {
            var fullMsg = ex != null ? $"{message} | 异常：{ex.Message}" : message;
            WriteLog(LogLevel.Error, fullMsg);
        }

        private void WriteLog(LogLevel level, string message)
        {
            try
            {
                var today = DateTime.Now.ToString("yyyyMMdd");
                if (_currentDate != today)
                {
                    _currentDate = today;
                    _currentLogFile = Path.Combine(_logDir, $"{today}.log");
                }

                var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
                var line = $"[{timestamp}] [{level}] {message}{Environment.NewLine}";

                lock (_lockObj)
                {
                    File.AppendAllText(_currentLogFile, line);
                }

                // Debug级别同时输出到调试器
                if (level == LogLevel.Debug || level == LogLevel.Error)
                    System.Diagnostics.Debug.WriteLine($"[Logger:{level}] {message}");
            }
            catch
            {
                // 日志写入失败不影响主流程
            }
        }

        /// <summary>
        /// 打开日志文件夹（设置面板调用）
        /// </summary>
        public void OpenLogFolder()
        {
            try
            {
                Directory.CreateDirectory(_logDir);
                Process.Start("explorer.exe", _logDir);
            }
            catch { }
        }

        public string GetLogFolderPath() => _logDir;
    }
}
