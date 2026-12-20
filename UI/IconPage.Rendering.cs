using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using NiceDockCad.Help;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinBrush = System.Windows.Media.Brushes;
using WinImage = System.Windows.Controls.Image;
using WinPoint = System.Windows.Point;
using WinProcess = System.Diagnostics.Process;
using WpfPlacementMode = System.Windows.Controls.Primitives.PlacementMode;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：异步图标加载与图标渲染（Canvas 绝对定位、布局恢复、拖入/拖出集成）。
    /// </summary>
    public partial class IconPage
    {
        /// <summary>
        /// 渲染代数：每次 RenderIcons 进入时自增。冷加载分批泵消息期间，
        /// 若用户切换页面触发了重绘 / 关闭，代数变化会让旧批次立即中止，
        /// 防止旧的同步循环往已被清空重建的 Children 里继续添加按钮。
        /// </summary>
        private int _renderGeneration;

        /// <summary>
        /// 图标列表数据代数：任何「提交列表变更」（重命名 / 删除 / 刷新 / 静默刷新落盘）时自增。
        /// 后台扫描在开始时记录代数，回来时代数变了就丢弃旧快照，防止扫描结果覆盖
        /// 用户在扫描期间完成的改名 / 删除，或让界面按钮持有已不在 _iconData 里的旧对象。
        /// </summary>
        private int _dataRevision;

        /// <summary>上一次渲染时的图标尺寸：与当前 _itemSize 不一致时禁止复用按钮（尺寸已变，必须重建）。</summary>
        private double _renderedItemSize = -1;

        #region 异步图标加载（Opened后立即触发，无延迟）
        private async Task LoadIconsAsync()
        {
            try
            {
                List<CachedIcon> icons;

                if (_iconData.TryGetValue(_pageMeta.Id, out var cachedIcons))
                {
                    icons = cachedIcons;
                }
                else
                {
                    byte[]? cacheBytes = await _configService.LoadPageCacheAsync(_pageMeta.Id);
                    if (cacheBytes?.Length > 0)
                    {
                        try
                        {
                            using var ms = new MemoryStream(cacheBytes);
                            var deserialized = System.Text.Json.JsonSerializer.Deserialize<List<CachedIcon>>(ms);
                            if (deserialized?.Count > 0)
                            {
                                _iconData[_pageMeta.Id] = deserialized;
                                icons = deserialized;
                            }
                            else
                            {
                                icons = await ScanIconsBackgroundAsync();
                            }
                        }
                        catch
                        {
                            icons = await ScanIconsBackgroundAsync();
                        }
                    }
                    else
                    {
                        icons = await ScanIconsBackgroundAsync();
                    }
                }

                // ★ 扫描结果统一在这里提交到内存缓存：ScanIconsCoreAsync 只负责扫描，
                //   不再偷偷替换 _iconData（否则同一批对象与界面按钮会脱节）。
                if (!_iconData.TryGetValue(_pageMeta.Id, out _) && icons.Count > 0)
                {
                    _iconData[_pageMeta.Id] = icons;
                    _dataRevision++;
                }

                // ★ 图标总数此刻已知：切到确定进度（几毫秒就完成的命中缓存路径，进度卡只会闪一下，可忽略）。
                PrepareLoadingProgress(icons.Count);

                // ★ 后台并行预提取图标位图并冻结：把原本要占住 UI 线程的 N 次 Shell 图标提取
                //   移到后台完成。冷加载（磁盘缓存 / 首次扫描）时这里并行提取；内存缓存命中时
                //   IconBitmap 已在位、PrefetchAsync 会跳过，二次打开近乎零成本。
                //   提取全程尊重 _scanCts：页面切换 / 弹窗关闭后可立即中止。
                await IconBitmapPrefetchService.PrefetchAsync(
                    icons,
                    (int)(DefaultIconSize * _scale),
                    ShellItemService.Instance.GetIconForBackground,
                    _scanCts.Token,
                    OnIconPrefetchProgress);

                // 预提取期间弹窗可能已关闭；回 UI 前再确认一次
                if (_disposed || _scanCts.IsCancellationRequested) return;

                // 使用Render优先级：图标数据就绪后立即渲染到UI，无延迟
                await Dispatcher.InvokeAsync(() =>
                {
                    // #9：扫描是 await 出来的，回 UI 前弹窗可能已被 Dispose
                    if (_disposed) return;
                    // ★ 首次冷加载分批泵消息：图标多时用户仍能在加载期间即时切换页面。
                    //   RenderIcons 返回 false = 渲染被页面切换/关闭中途打断，此时
                    //   绝不能标记「已加载」——否则再次打开会走缓存分支跳过渲染，
                    //   页面停在「加载中」或只有半截图标，必须点刷新才恢复。
                    if (RenderIcons(icons, pumpMessages: true))
                        _iconsLoaded = true;
                }, DispatcherPriority.Render);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 加载图标失败: {ex.Message}");
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed) return;
                    ClearLoadingVisuals();
                    ShowEmptyTip("加载失败，请点击刷新");
                });
            }
        }

        /// <summary>
        /// 后台静默刷新：不显示加载中，在后台扫描最新数据，有变化才更新UI。
        /// 用于页面再次打开时自动获取最新状态，无需手动点刷新。
        /// </summary>
        private async Task SilentRefreshAsync()
        {
            // 如果没有绑定文件夹，不需要扫描（内置图标不会变）
            if (string.IsNullOrEmpty(_pageMeta.FolderPath) || !Directory.Exists(_pageMeta.FolderPath))
                return;

            if (_isScanning)
                return;

            int revisionAtStart = _dataRevision;
            List<CachedIcon>? newIcons = null;
            bool committed = false;
            try
            {
                // ★ 在扫描前捕获旧列表引用与数据代数；扫描只读磁盘、不碰 _iconData。
                List<CachedIcon>? oldIcons = null;
                if (_iconData.TryGetValue(_pageMeta.Id, out var oldCached))
                    oldIcons = oldCached;

                // 后台扫描文件夹
                newIcons = await ScanIconsBackgroundAsync();
                // #9：扫描期间弹窗可能已释放，取消后的空结果不得触发缓存写入 / 渲染
                if (_disposed || _scanCts.IsCancellationRequested) return;

                // ★ 扫描期间用户做了重命名 / 删除 / 刷新 → 本次扫描是旧快照，丢弃并释放 COM 指针。
                if (revisionAtStart != _dataRevision) return;

                bool hasChanged = HasIconListChanged(oldIcons, newIcons);
                if (!hasChanged) return;

                // 恢复布局位置（合并已有布局信息）
                var savedLayout = IconLayoutStore.Load(_pageMeta.Id);
                foreach (var icon in newIcons)
                {
                    string key = icon.FilePath ?? icon.Name;
                    if (savedLayout.TryGetValue(key, out var pos))
                    {
                        icon.GridRow = pos.Row;
                        icon.GridColumn = pos.Col;
                        icon.OrderIndex = pos.Order;
                    }
                    else
                    {
                        icon.GridRow = -1;
                        icon.GridColumn = -1;
                    }
                }

                // ★ 后台并行预提取新增图标的位图；此期间仍不改 _iconData / 不重绘，
                //   界面继续操作旧列表，避免按钮标签指向已被替换的旧对象。
                await IconBitmapPrefetchService.PrefetchAsync(
                    newIcons,
                    (int)(DefaultIconSize * _scale),
                    ShellItemService.Instance.GetIconForBackground,
                    _scanCts.Token);
                if (_disposed || _scanCts.IsCancellationRequested) return;
                if (revisionAtStart != _dataRevision) return;

                // ★ 原子提交：同一 UI 时刻完成「释放旧列表 → 换 _iconData → 重绘」。
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || revisionAtStart != _dataRevision)
                        return;

                    List<CachedIcon>? current = null;
                    _iconData.TryGetValue(_pageMeta.Id, out current);
                    if (!ReferenceEquals(current, oldIcons))
                        return; // 期间列表已被其他路径替换，放弃本次旧快照

                    if (oldIcons != null) ReleaseIcons(oldIcons);
                    _iconData[_pageMeta.Id] = newIcons;
                    _dataRevision++;
                    committed = true;

                    // 只保存图标缓存，不在这里 SaveLayout（RenderIcons 内会分配布局并保存）
                    _ = SaveIconCacheAsync(newIcons);
                    RenderIcons(newIcons);
                    Debug.WriteLine($"[IconPage] 静默刷新：数据已更新，共 {newIcons.Count} 个图标。PageId={_pageMeta.Id}");
                }, DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 静默刷新失败（已忽略，不影响使用）：{ex.Message}");
            }
            finally
            {
                if (!committed && newIcons != null)
                    ReleaseIcons(newIcons);
            }
        }

        /// <summary>
        /// 比较两个图标列表是否有变化（数量、文件路径、名称）。
        /// </summary>
        private static bool HasIconListChanged(List<CachedIcon>? oldList, List<CachedIcon> newList)
        {
            if (oldList == null)
                return newList.Count > 0;

            if (oldList.Count != newList.Count)
                return true;

            // 按文件路径排序后比较
            var oldKeys = oldList.Select(i => i.FilePath ?? i.Name).OrderBy(k => k).ToList();
            var newKeys = newList.Select(i => i.FilePath ?? i.Name).OrderBy(k => k).ToList();

            return !oldKeys.SequenceEqual(newKeys, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 并发复用：扫描期间再次请求时返回「同一个进行中的 Task」。
        /// ★ 旧实现在 _isScanning 时直接返回空列表，调用方会据此渲染空页面并把空列表
        ///   写入 _iconData 与磁盘缓存，表现为快速刷新 / 重开弹窗后图标「消失」。
        /// </summary>
        private Task<List<CachedIcon>> ScanIconsBackgroundAsync()
        {
            lock (_scanGate)
            {
                if (_inFlightScan != null) return _inFlightScan;
                var task = ScanIconsCoreAsync(_scanCts.Token);
                _inFlightScan = task;
                _ = task.ContinueWith(_ =>
                {
                    lock (_scanGate) { _inFlightScan = null; }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return task;
            }
        }

        private async Task<List<CachedIcon>> ScanIconsCoreAsync(CancellationToken cancellationToken)
        {
            // #9：弹窗已释放 / 已被取消时，连目录枚举都不必开始。
            if (_disposed || cancellationToken.IsCancellationRequested
                || string.IsNullOrEmpty(_pageMeta.FolderPath) || !Directory.Exists(_pageMeta.FolderPath))
                return new List<CachedIcon>();

            _isScanning = true;
            try
            {
                // 本轮若被取消，统一走这个收尾：释放已建 COM 指针并返回空列表，
                // 绝不把「半截扫描结果」写回 _iconData / 磁盘缓存。
                static bool Aborted(CancellationToken t, bool disposed) => disposed || t.IsCancellationRequested;

                var icons = await Task.Run(() =>
                {
                    var result = new List<CachedIcon>();

                    // 扫描随时可能因弹窗 Dispose 而失去意义；循环内每轮检查一次，
                    // 提前退出时把本轮已创建的 IShellItem 全部释放，避免 COM 泄漏。
                    List<CachedIcon> AbortNow()
                    {
                        ReleaseIcons(result);
                        result.Clear();
                        return result;
                    }

                    // 1. 先扫描子文件夹（只扫描一级，不递归）
                    try
                    {
                        var directories = Directory.GetDirectories(_pageMeta.FolderPath);
                        foreach (var dir in directories)
                        {
                            if (Aborted(cancellationToken, _disposed)) return AbortNow();
                            IntPtr shellItem = IntPtr.Zero;
                            try
                            {
                                var dirInfo = new DirectoryInfo(dir);
                                // 跳过隐藏文件夹和系统文件夹
                                if (dirInfo.Attributes.HasFlag(FileAttributes.Hidden) ||
                                    dirInfo.Attributes.HasFlag(FileAttributes.System))
                                    continue;

                                // ★ 使用 ShellItemService 创建 IShellItem
                                shellItem = ShellItemService.Instance.CreateShellItem(dir);
                                if (shellItem == IntPtr.Zero) continue;

                                string displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                                string fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                                string sortKey = ShellItemService.Instance.GetSortKey(shellItem);

                                if (string.IsNullOrEmpty(displayName))
                                    displayName = dirInfo.Name;

                                result.Add(new CachedIcon
                                {
                                    Name = displayName,
                                    ExePath = string.IsNullOrEmpty(fsPath) ? dir : fsPath,
                                    FilePath = string.IsNullOrEmpty(fsPath) ? dir : fsPath,
                                    ShellItemPtr = shellItem,
                                    SortKey = sortKey
                                });
                            }
                            catch (Exception ex)
                            {
                                // ★ 中途失败也要释放已创建的 COM 指针，否则持续泄漏
                                if (shellItem != IntPtr.Zero)
                                {
                                    ShellItemService.Instance.ReleaseShellItem(shellItem);
                                    shellItem = IntPtr.Zero;
                                }
                                Debug.WriteLine($"[IconPage] 扫描文件夹失败：{dir}，{ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 扫描文件夹失败：{ex.Message}");
                    }

                    // 2. 再扫描所有类型的文件
                    try
                    {
                        var files = Directory.GetFiles(_pageMeta.FolderPath, "*.*");

                        foreach (var file in files)
                        {
                            if (Aborted(cancellationToken, _disposed)) return AbortNow();
                            IntPtr shellItem = IntPtr.Zero;
                            try
                            {
                                var fileInfo = new FileInfo(file);
                                // 跳过隐藏文件和系统文件
                                if (fileInfo.Attributes.HasFlag(FileAttributes.Hidden) ||
                                    fileInfo.Attributes.HasFlag(FileAttributes.System))
                                    continue;

                                // ★ 使用 ShellItemService 创建 IShellItem
                                shellItem = ShellItemService.Instance.CreateShellItem(file);
                                if (shellItem == IntPtr.Zero) continue;

                                string displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                                string fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                                string sortKey = ShellItemService.Instance.GetSortKey(shellItem);

                                if (string.IsNullOrEmpty(displayName))
                                    displayName = fileInfo.Name;

                                result.Add(new CachedIcon
                                {
                                    Name = displayName,
                                    ExePath = string.IsNullOrEmpty(fsPath) ? file : fsPath,
                                    FilePath = string.IsNullOrEmpty(fsPath) ? file : fsPath,
                                    ShellItemPtr = shellItem,
                                    SortKey = sortKey
                                });
                            }
                            catch (Exception ex)
                            {
                                if (shellItem != IntPtr.Zero)
                                {
                                    ShellItemService.Instance.ReleaseShellItem(shellItem);
                                    shellItem = IntPtr.Zero;
                                }
                                Debug.WriteLine($"[IconPage] 扫描文件失败：{file}，{ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 扫描文件失败：{ex.Message}");
                    }

                    // ★ 按 SortKey 排序（与资源管理器一致）
                    result.Sort((a, b) => string.Compare(a.SortKey, b.SortKey, StringComparison.OrdinalIgnoreCase));

                    // Dispose 可能恰好发生在排序期间，此处再兜一次
                    if (Aborted(cancellationToken, _disposed)) return AbortNow();
                    return result;
                });

                // #9：异步返回后弹窗可能已被释放。此时不得写缓存、不得回 UI，
                //     并释放本轮扫描创建的所有 COM 指针。
                if (Aborted(cancellationToken, _disposed))
                {
                    ReleaseIcons(icons);
                    return new List<CachedIcon>();
                }

                // ★ 扫描只返回结果，不在这里替换 _iconData：由调用方（冷加载 / 静默刷新）在确认数据代数
                //   未变后统一提交，避免扫描结果覆盖用户在扫描期间完成的改名 / 删除。
                return icons;
            }
            finally
            {
                _isScanning = false;
            }
        }

        #region 图标渲染（Canvas 绝对定位 + 布局恢复 + 拖拽集成 + 拖入/拖出）
        /// <summary>
        /// 渲染图标到 Canvas 面板。
        /// </summary>
        /// <param name="icons">待渲染图标。</param>
        /// <param name="pumpMessages">
        /// 冷加载首次渲染传 true：每批添加后同步泵一次 UI 消息，
        /// 让"加载期间切换页面"的点击能即时处理，消除卡顿。
        /// 其他重绘（重命名/拖拽/刷新）保持默认 false，同步契约与行为完全不变。
        /// </param>
        /// <returns>
        /// true = 完整渲染到底（含空列表）；false = 分批泵消息期间被页面切换/关闭打断。
        /// 调用方（冷加载）据此决定是否标记 _iconsLoaded：被打断时保持 false，
        /// 下次打开重新走完整加载，避免停在「加载中 / 半截图标」。
        /// </returns>
        private bool RenderIcons(List<CachedIcon> icons, bool pumpMessages = false)
        {
            int generation = System.Threading.Interlocked.Increment(ref _renderGeneration);

            // ★ 全量重建前先记住滚动位置：下面 Children.Clear() 会让 ExtentHeight 归零，
            //   ScrollViewer 随即把 VerticalOffset 夹到 0；文件夹监听 / 静默刷新 / Shell 命令同步
            //   因此会把视图弹回顶部（图标超过一屏时尤其明显）。
            double savedOffset = IconScrollViewer.VerticalOffset;

            // ★ 增量复用：同一批 CachedIcon 对象再次渲染（拖入、整理、重命名、拖拽重排）时，
            //   按钮的视觉树、位图缓存、事件闭包全部原样可用，没必要销毁重建。
            //   只有"扫描产生了新对象"的路径（刷新 / 静默刷新）才会拿不到旧按钮，走完整重建。
            //   ★ 复用要求按钮尺寸未变：缩放设置改动后 _itemSize 变了，旧按钮尺寸不对，必须重建。
            bool canReuse = Math.Abs(_renderedItemSize - _itemSize) < 0.01;
            // 有选中项时选中环 / 加高视觉挂在具体按钮上，复用会把它带到新布局里，直接全量重建最稳。
            if (_selectedIcon != null) canReuse = false;
            var reusable = new Dictionary<CachedIcon, Button>(ReferenceEqualityComparer.Instance);
            if (canReuse)
            {
                foreach (UIElement child in IconContainer.Children)
                    if (child is Button b && b.Tag is CachedIcon ci)
                        reusable[ci] = b;
            }

            // ★ 防御：_itemSize 必须为正数，否则所有图标位置都为 0 导致重叠
            if (_itemSize <= 0 || double.IsNaN(_itemSize))
            {
                Debug.WriteLine($"[IconPage] _itemSize 异常({_itemSize})，重新计算");
                CalculateFixedSize();
                if (_itemSize <= 0 || double.IsNaN(_itemSize))
                {
                    Debug.WriteLine("[IconPage] _itemSize 仍异常，使用默认值 80");
                    _itemSize = ItemBaseSize;
                    _scale = 1.0;
                }
            }

            IconContainer.Children.Clear();
            _selectedIcon = null; // 清除选中状态

            // ★ 视觉树已重建：旧的「选中加高」基准不再对应任何按钮，
            //   还原视口高度并清掉基准，避免后续 RestoreSelectedButton 误用旧 offset。
            if (_svHeightBeforeGrow.HasValue)
            {
                IconScrollViewer.Height = _svHeightBeforeGrow.Value;
                _svHeightBeforeGrow = null;
            }
            _svOffsetBeforeGrow = null;

            if (icons.Count == 0)
            {
                ClearLoadingVisuals();
                EmptyTip.Visibility = Visibility.Visible;
                // ★ 保持最小高度，确保空页面也能接收拖放
                IconContainer.Height = GridRows * _itemSize;
                // ★ 确保拖放目标已注册
                AttachDropTargetIfNeeded();
                RestoreScrollOffset(savedOffset);
                return true; // 空列表也是一次完整渲染
            }

            // ★ 注册跨页面移动处理器（每个 IconPage 实例注册自己的）
            // handler 仅负责目标端：移动文件 + 更新目标缓存 + 刷��目标页面
            // 源端清理（从列表移除、移除按钮、保存缓存）由 IconDragService 的 BeginInvoke 直接影响
            IconDragService.MoveToOtherPageHandlers[_pageMeta.Id] = async (icon, targetPageId) =>
            {
                await MoveIconToOtherPage(icon, targetPageId);
            };

            var savedLayout = IconLayoutStore.Load(_pageMeta.Id);

            int maxOccupiedIndex = -1;
            var occupiedSlots = new HashSet<(int Row, int Col)>();

            foreach (var icon in icons)
            {
                string key = icon.FilePath ?? icon.Name;
                if (savedLayout.TryGetValue(key, out var pos))
                {
                    // ★ 冲突检测：如果该位置已被其他图标占用，视为无布局，重新分配
                    //    防止布局文件中多个图标在同一位置（数据损坏/竞态导致）
                    if (pos.Row >= 0 && pos.Col >= 0 && pos.Col < GridColumns && occupiedSlots.Add((pos.Row, pos.Col)))
                    {
                        icon.GridRow = pos.Row;
                        icon.GridColumn = pos.Col;
                        icon.OrderIndex = pos.Order;
                        if (pos.Order > maxOccupiedIndex)
                            maxOccupiedIndex = pos.Order;
                    }
                    else
                    {
                        // 位置无效或已被占用 → 重新分配
                        icon.GridRow = -1;
                        icon.GridColumn = -1;
                    }
                }
                else
                {
                    icon.GridRow = -1;
                    icon.GridColumn = -1;
                }
            }

            int nextOrder = maxOccupiedIndex + 1;
            foreach (var icon in icons.Where(i => i.GridRow < 0))
            {
                var (row, col) = FindNextFreeSlot(occupiedSlots);
                icon.GridRow = row;
                icon.GridColumn = col;
                icon.OrderIndex = nextOrder++;
                occupiedSlots.Add((row, col));
            }

            var ordered = icons.OrderBy(i => i.OrderIndex).ToList();
            int batchSize = pumpMessages ? IconPageMetrics.ColdRenderBatchSize : int.MaxValue;

            // ★ 闪现根因修复：入场动画的隐藏起点必须在按钮进视觉树之前写好。
            //   原先只在 PlayIconEntranceIfNeeded 的延迟回调里压 Opacity=0，中间已渲染出一帧
            //   “全部图标全亮”，于是观感是「显示 → 消失 → 渐显」。这里先预置。
            bool hideForEntrance = ShouldPrepareHiddenForEntrance();
            _entrancePreparedHidden = hideForEntrance;

            for (int i = 0; i < ordered.Count; i++)
            {
                // ★ 每批开始前检查代数：泵消息期间若用户切换页面触发了重绘/关闭，
                //   代数已变，旧循环必须立即停手，不能往新重建的 Children 里继续加按钮。
                if (pumpMessages &&
                    (generation != System.Threading.Volatile.Read(ref _renderGeneration) || _disposed || !IsOpen))
                {
                    // 本次不会走到 PlayIconEntranceIfNeeded，预置标记不能留到下一次操作。
                    _entrancePreparedHidden = false;
                    return false; // 被打断：由调用方决定是否稍后重来
                }

                var icon = ordered[i];
                Button btn;
                if (canReuse && reusable.TryGetValue(icon, out var existing))
                {
                    btn = existing;
                    // 名称可能被重命名改过：就地改标签文本，不重建整个按钮。
                    RefreshReusedIconLabel(btn, icon);
                }
                else
                {
                    btn = CreateIconItem(icon);
                }
                if (hideForEntrance) btn.Opacity = 0;
                double left = icon.GridColumn * _itemSize;
                double top = icon.GridRow * _itemSize;
                Canvas.SetLeft(btn, left);
                Canvas.SetTop(btn, top);
                IconContainer.Children.Add(btn);

                // 批末同步泵一次消息泵：让排队的输入（切换页面点击 / 快捷键）得到处理，
                // 否则图标多时 UI 线程会被整段循环独占，用户必须等渲染完才能操作。
                if (pumpMessages && (i + 1) % batchSize == 0 && i + 1 < ordered.Count)
                {
                    Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Input);
                }
            }

            // 分批渲染可能中途因代数变化中止；收尾布局只在完整渲染时执行
            if (pumpMessages &&
                (generation != System.Threading.Volatile.Read(ref _renderGeneration) || _disposed || !IsOpen))
            {
                _entrancePreparedHidden = false;
                return false;
            }

            // ★ Canvas 高度至少覆盖 GridRows 行，确保空行也能拖入（否则拖出检测会误判）
            int maxRow = Math.Max(icons.Max(i => i.GridRow), GridRows - 1);
            IconContainer.Height = (maxRow + 1) * _itemSize;

            SaveLayout();

            // ★ 为 Canvas 附加拖入目标行为（允许从桌面/资源管理器拖入文件）
            AttachDropTargetIfNeeded();

            // ★ 图标已就位：加载卡淡出，剩下的交给入场动画（两张动画在 0.14s 内交叉，不会出现空面板一帧）
            CompleteLoadingAfterRender(ordered.Count, hideForEntrance);
            EmptyTip.Visibility = Visibility.Collapsed;

            // ★ 重新渲染后恢复「剪切」虚化视觉（按钮已重建，需重新应用）
            if (_cutIcon != null)
                ApplyCutVisual(_cutIcon, true);

            RestoreScrollOffset(savedOffset);

            // ★ 入场机会在 Opened 时（RequestIconEntrance）就已按页面抢定，这里只负责"播"；
            //   后续刷新 / 拖拽排序重建不会重播，避免每次操作都满屏闪动。
            PlayIconEntranceIfNeeded();

            // 记住本轮的尺寸基准，供下一次判断能否复用按钮。
            _renderedItemSize = _itemSize;
            return true;
        }

        /// <summary>
        /// 复用旧按钮时同步标签文字（重命名路径会改 icon.Name 后重绘）。
        /// 重命名进行中标签位置是 TextBox，此时不动，等 RestoreTextLabel 收尾。
        /// </summary>
        private static void RefreshReusedIconLabel(Button btn, CachedIcon icon)
        {
            if (btn.Content is not StackPanel panel || panel.Children.Count < 2) return;
            if (panel.Children[1] is not TextBlock label) return;
            if (!string.Equals(label.Text, icon.Name, StringComparison.Ordinal))
                label.Text = icon.Name;
        }

        /// <summary>
        /// 重建图标网格后还原滚动位置。
        /// 必须先 UpdateLayout：Children.Clear() 之后 ExtentHeight 尚未按新 Canvas.Height 生效，
        /// 直接 ScrollToVerticalOffset 会被再次夹到 0。offset 为 0 或弹窗未打开时无需操作。
        /// </summary>
        private void RestoreScrollOffset(double offset)
        {
            if (offset <= 0 || !IsOpen) return;
            this.UpdateLayout();
            IconScrollViewer.ScrollToVerticalOffset(offset);
        }

        /// <summary>
        /// 为 Canvas 附加拖入目标（仅附加一次）。
        /// </summary>
        private bool _dropTargetAttached;
        private void AttachDropTargetIfNeeded()
        {
            if (_dropTargetAttached) return;
            _dropTargetAttached = true;
            IconDragService.AttachDropTarget(IconContainer, HandleFilesDropped);
        }

        /// <summary>
        /// 处理从桌面/资源管理器拖入的文件。
        /// 如果页面尚未绑定文件夹，自动创建并绑定。
        /// 拖入成功后删除源文件（"移入"语义）。
        /// </summary>
        /// <summary>
        /// 处理从桌面/资源管理器拖入的文件。
        /// 如果页面尚未绑定文件夹，自动创建并绑定。
        /// 默认是移动操作。
        /// </summary>
        private void HandleFilesDropped(string[] files)
        {
            HandleFilesDropped(files, isMove: true);
        }

        /// <summary>
        /// 处理从桌面/资源管理器拖入的文件。
        /// 如果页面尚未绑定文件夹，自动创建并绑定。
        /// </summary>
        /// <param name="files">文件路径列表</param>
        /// <param name="isMove">true=移动，false=复制</param>
        private void HandleFilesDropped(string[] files, bool isMove)
        {
            try
            {
                Debug.WriteLine($"[IconPage] HandleFilesDropped 被调用，拖入 {files.Length} 个文件/文件夹");
                foreach (var f in files)
                {
                    Debug.WriteLine($"[IconPage]   - {f}");
                }

                // ★ 确保页面有绑定的文件夹
                string pageFolder = EnsurePageFolder();

                var existingList = _iconData.TryGetValue(_pageMeta.Id, out var list)
                    ? list
                    : new List<CachedIcon>();

                bool addedAny = false;
                foreach (var filePath in files)
                {
                    try
                    {
                        bool isFile = File.Exists(filePath);
                        bool isDir = Directory.Exists(filePath);
                        if (!isFile && !isDir) continue;

                        string destPath;

                        // 先计算目标路径
                        string itemName = Path.GetFileName(filePath.TrimEnd(Path.DirectorySeparatorChar));
                        destPath = Path.Combine(pageFolder, itemName);

                        // ★ 目标已存在（如：同页面内复制粘贴到自身所在文件夹）→ 按 Windows 重名规则生成唯一名称
                        //   文件：name.ext → name (2).ext → name (3).ext ...
                        //   文件夹：name → name (2) → name (3) ...
                        if (File.Exists(destPath) || Directory.Exists(destPath))
                        {
                            destPath = UniqueNameHelper.GetUniquePath(pageFolder, itemName, isDir);
                        }

                        // ★ 先创建 ShellItem（从源路径创建）
                        IntPtr shellItem = ShellItemService.Instance.CreateShellItem(filePath);
                        string displayName = string.Empty;
                        string fsPath = string.Empty;
                        string sortKey = string.Empty;

                        if (shellItem != IntPtr.Zero)
                        {
                            displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                            fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                            sortKey = ShellItemService.Instance.GetSortKey(shellItem);
                        }

                        // ★ 移动或复制文件/文件夹（使用 SHFileOperation，与资源管理器行为一致）
                        bool opSuccess;
                        if (isMove)
                        {
                            opSuccess = ShellItemService.Instance.MoveFile(filePath, destPath, silent: true);
                            Debug.WriteLine($"[IconPage] 文件{(opSuccess ? "已移动" : "移动失败")}：{filePath} → {destPath}");
                        }
                        else
                        {
                            opSuccess = ShellItemService.Instance.CopyFile(filePath, destPath, silent: true);
                            Debug.WriteLine($"[IconPage] 文件{(opSuccess ? "已复制" : "复制失败")}：{filePath} → {destPath}");
                        }

                        if (!opSuccess)
                        {
                            // 操作失败，释放 ShellItem 并跳过
                            if (shellItem != IntPtr.Zero)
                            {
                                ShellItemService.Instance.ReleaseShellItem(shellItem);
                            }
                            continue;
                        }

                        // 移动后，重新创建 ShellItem（因为路径变了）
                        if (shellItem != IntPtr.Zero)
                        {
                            ShellItemService.Instance.ReleaseShellItem(shellItem);
                            shellItem = ShellItemService.Instance.CreateShellItem(destPath);
                            if (shellItem != IntPtr.Zero)
                            {
                                displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                                fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                                sortKey = ShellItemService.Instance.GetSortKey(shellItem);
                            }
                        }

                        // 设置名称和路径
                        if (string.IsNullOrEmpty(displayName))
                        {
                            displayName = Path.GetFileName(destPath.TrimEnd(Path.DirectorySeparatorChar));
                        }
                        if (string.IsNullOrEmpty(fsPath))
                        {
                            fsPath = destPath;
                        }

                        existingList.Add(new CachedIcon
                        {
                            Name = displayName,
                            ExePath = fsPath,
                            FilePath = destPath,    // ★ 使用移动后的路径
                            ShellItemPtr = shellItem,
                            SortKey = sortKey
                        });
                        addedAny = true;
                        Debug.WriteLine($"[IconPage] 拖入成功：{filePath}");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 拖入失败：{filePath}，{ex.Message}");
                    }
                }

                if (addedAny)
                {
                    AppLog.Action(LogCategory.Icon,
                        $"向页面(ID={_pageMeta.Id})拖入新增 {files.Length} 个文件/文件夹");
                    _iconData[_pageMeta.Id] = existingList;
                    // 重新渲染（会重新分配槽位并保存布局）
                    _ = Dispatcher.InvokeAsync(() => { if (!_disposed) RenderIcons(existingList); }, DispatcherPriority.Render);
                    // 持久化图标数据
                    _ = SaveIconCacheAsync(existingList);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 拖入处理异常：{ex.Message}");
            }
        }

        /// <summary>
        /// 确保页面有绑定的文件夹。如果 FolderPath 无效，自动创建并更新 page.json。
        /// </summary>
        private string EnsurePageFolder()
        {
            string folderPath = _pageMeta.FolderPath ?? string.Empty;

            // 已有有效文件夹
            if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
                return folderPath;

            // 创建新文件夹
            string pagesRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NiceDockCad", "Pages", _pageMeta.Id);
            Directory.CreateDirectory(pagesRoot);
            Debug.WriteLine($"[IconPage] 为页面 {_pageMeta.Id} 创建文件夹：{pagesRoot}");

            // 更新内存中的 meta
            _pageMeta.FolderPath = pagesRoot;

            // 异步持久化到 page.json
            _ = Task.Run(async () =>
            {
                try
                {
                    await _configService.SavePageMetaAsync(_pageMeta);
                    Debug.WriteLine($"[IconPage] 页面 {_pageMeta.Id} FolderPath 已更新为：{pagesRoot}");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] 保存 FolderPath 失败：{ex.Message}");
                }
            });

            return pagesRoot;
        }

        /// <summary>
        /// 持久化图标缓存到磁盘。
        /// </summary>
        private async Task SaveIconCacheAsync(List<CachedIcon> icons)
        {
            try
            {
                using var cacheMs = new MemoryStream();
                System.Text.Json.JsonSerializer.Serialize(cacheMs, icons);
                await _configService.SavePageCacheAsync(_pageMeta.Id, cacheMs.ToArray());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 保存图标缓存失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 在当前已占用的槽位集合中，找到第一个空闲的栅格位置。
        /// 从左到右、从上到下扫描。
        /// </summary>
        private (int Row, int Col) FindNextFreeSlot(HashSet<(int Row, int Col)> occupied)
        {
            // 扫描到足够大的范围（最多 100 行）
            for (int row = 0; row < 100; row++)
            {
                for (int col = 0; col < GridColumns; col++)
                {
                    if (!occupied.Contains((row, col)))
                        return (row, col);
                }
            }
            return (0, 0);
        }

        /// <summary>
        /// 保存当前图标布局到本地文件（拖拽结束后调用）。
        /// ★ 跳过无效位置（GridRow < 0 或 GridColumn < 0），防止 -1 被写入布局文件导致下次加载时图标重叠。
        /// </summary>
        private void SaveLayout()
        {
            if (_iconData.TryGetValue(_pageMeta.Id, out var icons))
            {
                // ★ 过滤掉无效位置的图标，只保存有效布局
                var validIcons = icons.Where(i => i.GridRow >= 0 && i.GridColumn >= 0).ToList();
                IconLayoutStore.Save(_pageMeta.Id, validIcons);
            }
        }
        #endregion

        private async Task RefreshIconsAsync()
        {
            if (_disposed) return;
            RefreshBtn.IsEnabled = false;
            RefreshBtn.Content = "刷新中...";

            try
            {
                // ★ 清除内存缓存，强制重新加载（先释放旧列表的 COM 指针）
                if (_iconData.TryRemove(_pageMeta.Id, out var discarded)) ReleaseIcons(discarded);
                _dataRevision++; // 让在途的静默刷新丢弃旧快照

                // ★ 刷新=重新扫描文件夹（反映实际文件系统状态）
                //   独立扫描，不与静默刷新共用同一个 List 实例（各自负责释放自己的 COM 指针）
                if (!string.IsNullOrEmpty(_pageMeta.FolderPath) && Directory.Exists(_pageMeta.FolderPath))
                {
                    var icons = await ScanIconsCoreAsync(_scanCts.Token);
                    if (icons.Count > 0)
                    {
                        // ★ 刷新即整理：扫描结果去重 + 紧凑排列后一次性渲染
                        await Dispatcher.InvokeAsync(() => { if (!_disposed) RenderOrganizedIcons(icons); }, DispatcherPriority.Render);
                        AppLog.Info(LogCategory.Icon, $"刷新页面(ID={_pageMeta.Id})：扫描到 {icons.Count} 个图标");
                        return;
                    }
                    // 文件夹为空：也清空页面显示
                    _iconData[_pageMeta.Id] = new List<CachedIcon>();
                    _dataRevision++;
                    await Dispatcher.InvokeAsync(() => { if (!_disposed) RenderIcons(new List<CachedIcon>()); }, DispatcherPriority.Render);
                    AppLog.Info(LogCategory.Icon, $"刷新页面(ID={_pageMeta.Id})：文件夹为空");
                    return;
                }

                // ★ 文件夹不可用时，回退到缓存文件恢复
                byte[]? cacheBytes = await _configService.LoadPageCacheAsync(_pageMeta.Id);
                if (cacheBytes?.Length > 0)
                {
                    try
                    {
                        using var ms = new MemoryStream(cacheBytes);
                        var deserialized = System.Text.Json.JsonSerializer.Deserialize<List<CachedIcon>>(ms);
                        if (deserialized?.Count > 0)
                        {
                            _iconData[_pageMeta.Id] = deserialized;
                            _dataRevision++;
                            // ★ 缓存恢复同样走「刷新并整理」
                            await Dispatcher.InvokeAsync(() => { if (!_disposed) RenderOrganizedIcons(deserialized); }, DispatcherPriority.Render);
                            AppLog.Info(LogCategory.Icon, $"刷新页面(ID={_pageMeta.Id})：从缓存恢复 {deserialized.Count} 个图标");
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 缓存文件反序列化失败：{ex.Message}");
                    }
                }

                // ★ 都失败了：渲染空列表
                await Dispatcher.InvokeAsync(() => { if (!_disposed) RenderIcons(new List<CachedIcon>()); }, DispatcherPriority.Render);
            }
            catch (Exception ex)
            {
                // async void 链路上的异常无法被调用方捕获：此处必须吞掉并落日志，
                // 否则一次扫描失败就会让异常冒到 Dispatcher 终止进程。
                AppLog.Error(LogCategory.Icon, $"刷新页面(ID={_pageMeta.Id})失败", ex);
                try
                {
                    await Dispatcher.InvokeAsync(() => { if (!_disposed) ShowEmptyTip("刷新失败，请重试"); }, DispatcherPriority.Render);
                }
                catch { /* 弹窗已释放时忽略 UI 回写 */ }
            }
            finally
            {
                // #9：释放后控件虽仍在对象树里，但不应再回写状态
                if (!_disposed)
                {
                    RefreshBtn.IsEnabled = true;
                    RefreshBtn.Content = "刷新";
                }
            }
        }

        /// <summary>
        /// 打开关联的文件夹。
        /// 如果没有关联的文件夹，提示用户添加文件夹或移入图标将自动创建文件夹。
        /// </summary>
        private void OpenFolder()
        {
            try
            {
                string folderPath = _pageMeta.FolderPath ?? string.Empty;

                if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
                {
                    // 有关联的文件夹：在资源管理器中打开
                    WinProcess.Start(new ProcessStartInfo
                    {
                        FileName = folderPath,
                        UseShellExecute = true
                    });
                    Debug.WriteLine($"[IconPage] 打开文件夹：{folderPath}");
                    AppLog.Action(LogCategory.Icon, $"打开页面文件夹(ID={_pageMeta.Id})｜{folderPath}");
                }
                else
                {
                    // 没有关联的文件夹：提示用户
                    ConfirmDialog.Show(
                        "打开文件夹",
                        "当前页面尚未关联文件夹。\n\n" +
                        "您可以：\n" +
                        "1. 选择「修改属性」来设置文件夹路径\n" +
                        "2. 直接将文件/文件夹拖入此页面，系统将自动创建并关联文件夹",
                        showCancel: false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 打开文件夹失败：{ex.Message}");
                ConfirmDialog.Show("打开文件夹", $"打开文件夹失败：{ex.Message}", showCancel: false);

            }
        }

        /// <summary>
        /// 刷新结果的统一渲染入口：先整理（去重 + 紧凑排列）再渲染。
        /// <para>★ 必须先更新 _iconData 并 SaveLayout：RenderIcons 会从 IconLayoutStore 读回槽位，
        /// 只改对象上的 GridRow/GridColumn 会被旧布局覆盖，整理等于没做。</para>
        /// <para>「整理」按钮已并入「刷新」，扫描 / 缓存恢复两条路径都走这里。</para>
        /// </summary>
        private void RenderOrganizedIcons(List<CachedIcon> icons)
        {
            try
            {
                var (organized, removed) = CompactIcons(icons);
                _iconData[_pageMeta.Id] = organized;
                _dataRevision++;
                SaveLayout();
                _ = SaveIconCacheAsync(organized);
                RenderIcons(organized);
                AppLog.Action(LogCategory.Icon,
                    $"刷新并整理页面(ID={_pageMeta.Id})：去除 {removed} 个重复，保留 {organized.Count} 个图标");
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, $"刷新结果整理失败(ID={_pageMeta.Id})", ex);
                // 整理失败也必须把扫描结果显示出来，不能让页面停在「加载中」。
                try { RenderIcons(icons); }
                catch { /* 弹窗已释放时忽略 */ }
            }
        }

        /// <summary>
        /// 整理的数据部分：按 FilePath/Name 去重（释放被丢弃项的 COM 指针）+ 按 6 列紧凑排列。
        /// 不碰 UI / 不落盘，由 <see cref="RenderOrganizedIcons"/> 负责持久化与渲染。
        /// </summary>
        private (List<CachedIcon> Icons, int Removed) CompactIcons(List<CachedIcon> icons)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deduped = new List<CachedIcon>();
            foreach (var icon in icons)
            {
                string key = icon.FilePath ?? icon.Name;
                if (seen.Add(key))
                    deduped.Add(icon);
                else
                    ReleaseIcons(new[] { icon });
            }

            var slots = IconPageMetrics.CompactLayout(deduped.Count, GridColumns);
            for (int i = 0; i < deduped.Count; i++)
            {
                deduped[i].GridRow = slots[i].Row;
                deduped[i].GridColumn = slots[i].Column;
                deduped[i].OrderIndex = i;
            }
            return (deduped, icons.Count - deduped.Count);
        }
        #endregion
    }
}

