using System.IO;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 文件夹变更监听：让 IconPage 这个「文件夹视图镜像」与外部 Explorer 保持实时一致。
    ///
    /// 用 FileSystemWatcher 而不是轮询或定时全量重扫；事件在 IOCP 线程上到达，
    /// 由调用方自行切回 UI 线程。Popup 关闭时 Stop，Dispose 时彻底释放。
    ///
    /// ★ 与 SHChangeNotifyRegister 的取舍：后者能收到 Shell 级通知（含回收站操作），
    ///   但需要窗口消息循环 + PIDL 解析，在「Popup 是分层窗口」的场景里接入成本与风险都更高；
    ///   FileSystemWatcher 直接覆盖本页绑定文件夹的增删改名，配合增量更新已能满足「和桌面一样实时」。
    /// </summary>
    public sealed class ShellFolderWatcher : IDisposable
    {
        public enum ChangeKind
        {
            Created,
            Deleted,
            Renamed,
            Changed
        }

        public sealed class FolderChange
        {
            public ChangeKind Kind { get; init; }
            public string Path { get; init; } = string.Empty;
            public string? OldPath { get; init; }
        }

        private readonly Action<FolderChange> _onChange;
        private FileSystemWatcher? _watcher;
        private bool _disposed;

        public ShellFolderWatcher(string? folderPath, Action<FolderChange> onChange)
        {
            _onChange = onChange ?? throw new ArgumentNullException(nameof(onChange));
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;

            try
            {
                _watcher = new FileSystemWatcher(folderPath)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                                 | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                    EnableRaisingEvents = false,
                };
                _watcher.Created += (_, e) => Raise(ChangeKind.Created, e.FullPath, null);
                _watcher.Deleted += (_, e) => Raise(ChangeKind.Deleted, e.FullPath, null);
                _watcher.Changed += (_, e) => Raise(ChangeKind.Changed, e.FullPath, null);
                _watcher.Renamed += (_, e) => Raise(ChangeKind.Renamed, e.FullPath, e.OldFullPath);
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"文件夹监听初始化失败：{ex.Message}");
                _watcher?.Dispose();
                _watcher = null;
            }
        }

        /// <summary>开始监听（Popup 打开时调用）。</summary>
        public void Start()
        {
            if (_disposed || _watcher == null) return;
            try { _watcher.EnableRaisingEvents = true; }
            catch (Exception ex) { AppLog.Warn(LogCategory.Icon, $"启动文件夹监听失败：{ex.Message}"); }
        }

        /// <summary>暂停监听（Popup 关闭时调用，避免后台空转）。</summary>
        public void Stop()
        {
            if (_watcher == null) return;
            try { _watcher.EnableRaisingEvents = false; }
            catch { /* 已释放的 watcher 忽略 */ }
        }

        private void Raise(ChangeKind kind, string path, string? oldPath)
        {
            if (_disposed || _watcher == null) return;
            try
            {
                _onChange(new FolderChange { Kind = kind, Path = path, OldPath = oldPath });
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"派发文件夹变更事件失败：{ex.Message}");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var watcher = _watcher;
            _watcher = null;
            if (watcher == null) return;
            try { watcher.EnableRaisingEvents = false; }
            catch { }
            watcher.Dispose();
        }
    }
}
