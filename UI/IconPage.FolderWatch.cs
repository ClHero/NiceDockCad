using NiceDockCad.Core.Services;
using System.IO;
using System.Windows.Threading;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：文件夹变更监听与增量同步（#5「把结果画回来」）。
    /// 删除 / 改名直接改内存里的那一个 CachedIcon（零扫描）；
    /// 新增 / 内容变化需要重取系统图标与显示名，走 250ms 节流的静默刷新，避免复制大文件时连发事件刷屏。
    /// </summary>
    public partial class IconPage
    {
        private ShellFolderWatcher? _folderWatcher;
        private DispatcherTimer? _watchDebounce;

        /// <summary>Popup 打开时按需创建并启动监听；构造期不启动，避免后台空转。</summary>
        private void EnsureFolderWatcher()
        {
            if (_folderWatcher != null || _disposed) return;
            _folderWatcher = new ShellFolderWatcher(_pageMeta?.FolderPath, OnFolderChanged);
        }

        /// <summary>页面绑定的文件夹被改动后，重建监听器（旧目录的事件不再有意义）。</summary>
        private void RestartFolderWatcher()
        {
            DisposeFolderWatcher();
            if (_disposed) return;
            EnsureFolderWatcher();
            if (IsOpen) _folderWatcher?.Start();
        }

        private void DisposeFolderWatcher()
        {
            _folderWatcher?.Dispose();
            _folderWatcher = null;
            if (_watchDebounce != null)
            {
                _watchDebounce.Stop();
                _watchDebounce.Tick -= OnWatchDebounceTick;
                _watchDebounce = null;
            }
        }

        /// <summary>
        /// FileSystemWatcher 的回调在 IOCP 线程上，必须切回 UI 线程再碰 _iconData / 可视树。
        /// </summary>
        private void OnFolderChanged(ShellFolderWatcher.FolderChange change)
        {
            if (_disposed) return;
            try
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (_disposed) return;
                    switch (change.Kind)
                    {
                        case ShellFolderWatcher.ChangeKind.Deleted:
                            ApplyRemoved(change.Path);
                            break;
                        case ShellFolderWatcher.ChangeKind.Renamed:
                            ApplyRenamed(change.OldPath, change.Path);
                            break;
                        default:
                            ScheduleRescan();
                            break;
                    }
                }));
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"处理文件夹变更失败：{ex.Message}");
            }
        }

        /// <summary>外部删除：只从列表里摘掉那一个图标，重排位置后局部重绘。</summary>
        private void ApplyRemoved(string path)
        {
            string pageId = _pageMeta?.Id ?? string.Empty;
            if (pageId.Length == 0 || !_iconData.TryGetValue(pageId, out var icons)) return;

            int index = icons.FindIndex(i =>
                string.Equals(i.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return;

            // 释放被摘掉图标的 IShellItem COM 指针，避免长期运行泄漏
            ReleaseIcons(new[] { icons[index] });
            if (_selectedIcon == icons[index]) _selectedIcon = null;
            if (_cutIcon == icons[index]) _cutIcon = null;
            icons.RemoveAt(index);
            _dataRevision++;

            ReindexIcons(icons);
            if (IsOpen) RenderIcons(icons);
            SaveLayout();
            _ = SaveIconCacheAsync(icons);
            AppLog.Action(LogCategory.Icon, $"外部删除已同步「{Path.GetFileName(path)}」｜页面(ID={pageId})");
        }

        /// <summary>
        /// 外部改名：只更新那一个图标的路径 / 显示名 / 排序键，不重扫目录。
        /// 若宿主自己已经同步过（CommitRename 先改了 FilePath），这里直接跳过。
        /// </summary>
        private void ApplyRenamed(string? oldPath, string newPath)
        {
            string pageId = _pageMeta?.Id ?? string.Empty;
            if (pageId.Length == 0 || string.IsNullOrEmpty(oldPath)
                || !_iconData.TryGetValue(pageId, out var icons)) return;

            // 宿主正在提交自己的重命名：由 CommitRename 统一更新内存与界面，不重复处理
            if (_isCommittingRename) return;

            // 宿主已同步：新路径已存在，无需重复处理
            if (icons.Exists(i => string.Equals(i.FilePath, newPath, StringComparison.OrdinalIgnoreCase)))
                return;

            var icon = icons.Find(i =>
                string.Equals(i.FilePath, oldPath, StringComparison.OrdinalIgnoreCase));
            if (icon == null)
            {
                // 拿不到旧项（例如外部一次性改名多个文件）→ 交给节流重扫兜底
                ScheduleRescan();
                return;
            }

            // ★ 布局以 FilePath 为键：外部 Explorer 改名同样要迁移，
            //   否则下面 RenderIcons 用新键查不到槽位，图标会被重新分配到别的格子。
            Config.IconLayoutStore.RenameKey(pageId, oldPath, newPath);

            bool oldWasLnk = string.Equals(Path.GetExtension(oldPath), ".lnk", StringComparison.OrdinalIgnoreCase);
            icon.FilePath = newPath;
            // 快捷方式的 ExePath 保存的是目标程序，不能跟着 .lnk 文件名走
            if (!oldWasLnk) icon.ExePath = newPath;
            icon.Name = Path.GetFileNameWithoutExtension(newPath);

            IntPtr shellItem = ShellItemService.Instance.CreateShellItem(newPath);
            if (shellItem != IntPtr.Zero)
            {
                try
                {
                    string name = ShellItemService.Instance.GetDisplayName(shellItem);
                    if (!string.IsNullOrEmpty(name)) icon.Name = name;
                    icon.SortKey = ShellItemService.Instance.GetSortKey(shellItem);
                }
                finally
                {
                    ShellItemService.Instance.ReleaseShellItem(shellItem);
                }
            }

            icons.Sort((a, b) => string.Compare(a.SortKey, b.SortKey, StringComparison.OrdinalIgnoreCase));
            ReindexIcons(icons);
            _dataRevision++;
            if (IsOpen) RenderIcons(icons);
            SaveLayout();
            _ = SaveIconCacheAsync(icons);
            AppLog.Action(LogCategory.Icon, $"外部改名已同步「{Path.GetFileName(newPath)}」｜页面(ID={pageId})");
        }

        private static void ReindexIcons(System.Collections.Generic.List<Config.CachedIcon> icons)
        {
            for (int i = 0; i < icons.Count; i++)
            {
                icons[i].GridRow = i / GridColumns;
                icons[i].GridColumn = i % GridColumns;
                icons[i].OrderIndex = i;
            }
        }

        /// <summary>新增 / 内容变化：250ms 节流后才重扫，避免一批事件触发多次扫描。</summary>
        private void ScheduleRescan()
        {
            if (_watchDebounce == null)
            {
                _watchDebounce = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(250)
                };
                _watchDebounce.Tick += OnWatchDebounceTick;
            }
            _watchDebounce.Stop();
            _watchDebounce.Start();
        }

        private void OnWatchDebounceTick(object? sender, EventArgs e)
        {
            _watchDebounce?.Stop();
            if (_disposed) return;
            _ = SilentRefreshAsync();
        }
    }
}
