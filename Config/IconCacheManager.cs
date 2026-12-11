using NiceDockCad.Core.Helpers;
using NiceDockCad.UI;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Media.Imaging;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 图标缓存数据实体
    /// </summary>
    public class CachedIcon
    {
        public string Name { get; set; } = string.Empty;
        /// <summary>解析后的目标路径（用于双击启动程序）</summary>
        public string ExePath { get; set; } = string.Empty;
        /// <summary>原始文件系统路径（用于 Shell 右键菜单）；内置图标为 null。也作为布局持久化的稳定标识键。</summary>
        public string? FilePath { get; set; }
        /// <summary>是否为文件系统对象（有真实路径则为 true，内置图标为 false）</summary>
        public bool IsFileSystemItem => !string.IsNullOrEmpty(FilePath);

        /// <summary>IShellItem COM 指针（运行时使用，不序列化）</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public IntPtr ShellItemPtr { get; set; } = IntPtr.Zero;

        /// <summary>
        /// 后台预提取并冻结的图标位图（运行时使用，不序列化）。
        /// <para>冷加载时在后台线程提取 Shell 图标并 Freeze，回 UI 渲染直接贴现成的位图，
        /// 避免 CreateIconItem 在 UI 线程逐个同步调 SHGetFileInfo 占满消息泵；
        /// 冻结后可跨线程共享，且随 IconData 内存缓存复用 → 二次打开秒显。</para>
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public BitmapSource? IconBitmap { get; set; }

        /// <summary>系统排序键（如 PKEY_ItemNameDisplay），用于与资源管理器一致的排序</summary>
        public string SortKey { get; set; } = string.Empty;

        // ── 拖拽排序相关（序列化到布局文件） ──
        /// <summary>当前所在行（从 0 开始）</summary>
        public int GridRow { get; set; }
        /// <summary>当前所在列（从 0 开始）</summary>
        public int GridColumn { get; set; }
        /// <summary>在集合中的顺序索引（0-first），用于持久化和重排一致性</summary>
        public int OrderIndex { get; set; }
        /// <summary>是否正在拖动（驱动 UI 视觉反馈），不持久化</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsDragging { get; set; }
    }

    /// <summary>
    /// 图标内存缓存管理器（线程安全）。
    /// ★ 页面实例与位图缓存的清理入口已拆开：旧实现 CleanupUnused 把「图标路径」
    ///   当作 pageId 传入，导致每次刷新都 Dispose 并移除全部 IconPage 实例。
    /// </summary>
    public static class IconCacheManager
    {
        // 缓存所有图标页实例（需手动释放）
        public static ConcurrentDictionary<string, IconPage> PageInstances { get; } = new();
        // 缓存所有图标数据（字节级缓存）
        public static ConcurrentDictionary<string, List<CachedIcon>> IconData { get; } = new();

        /// <summary>位图缓存上限：长期运行不再单调增长，超出按最近使用时间淘汰（LRU）。</summary>
        private const int MaxBitmapCacheEntries = 256;
        /// <summary>值里的 LastUsed 是访问序号（Interlocked 自增），越大越新。</summary>
        private static readonly ConcurrentDictionary<string, (BitmapSource Bitmap, long LastUsed)> _iconBitmapCache = new();
        private static long _accessCounter;

        /// <summary>
        /// 获取缓存的图标BitmapSource（如果不存在则加载并缓存）
        /// </summary>
        public static BitmapSource? GetCachedIcon(string iconPath)
        {
            if (string.IsNullOrWhiteSpace(iconPath))
                return null;

            if (_iconBitmapCache.TryGetValue(iconPath, out var entry))
            {
                _iconBitmapCache.TryUpdate(iconPath,
                    (entry.Bitmap, Interlocked.Increment(ref _accessCounter)), entry);
                return entry.Bitmap;
            }

            var bitmap = IconHelper.LoadBitmapSource(iconPath);
            if (bitmap == null) return null;

            // 冻结BitmapSource以便跨线程/跨元素安全共享
            if (bitmap.CanFreeze && !bitmap.IsFrozen)
                bitmap.Freeze();

            _iconBitmapCache.TryAdd(iconPath, (bitmap, Interlocked.Increment(ref _accessCounter)));
            TrimBitmapCache();
            return bitmap;
        }

        private static void TrimBitmapCache()
        {
            if (_iconBitmapCache.Count <= MaxBitmapCacheEntries) return;
            int overflow = _iconBitmapCache.Count - MaxBitmapCacheEntries;
            foreach (var key in _iconBitmapCache
                         .OrderBy(kv => kv.Value.LastUsed)
                         .Take(overflow)
                         .Select(kv => kv.Key)
                         .ToList())
            {
                _iconBitmapCache.TryRemove(key, out _);
            }
        }

        /// <summary>清理不再使用的 IconPage 实例。参数必须是 <b>pageId</b> 集合。</summary>
        public static void CleanupUnusedPages(IEnumerable<string> activePageIds)
        {
            var activeSet = new HashSet<string>(activePageIds);
            foreach (var key in PageInstances.Keys.ToList())
            {
                if (!activeSet.Contains(key) ||
                    (PageInstances.TryGetValue(key, out var page) &&
                     (page.OwnerButton == null || !page.OwnerButton.IsVisible || page.IsDisposed)))
                {
                    if (PageInstances.TryRemove(key, out var removedPage))
                    {
                        removedPage.Dispose();
                        Debug.WriteLine($"[IconCacheManager] 清理无效图标页缓存。PageId={key}");
                    }
                }
            }
        }

        /// <summary>清理不再使用的图标位图缓存。参数必须是 <b>图标路径</b> 集合。</summary>
        public static void CleanupUnusedBitmaps(IEnumerable<string> activeIconPaths)
        {
            var activeSet = new HashSet<string>(activeIconPaths, StringComparer.OrdinalIgnoreCase);
            foreach (var key in _iconBitmapCache.Keys.ToList())
            {
                if (!activeSet.Contains(key))
                    _iconBitmapCache.TryRemove(key, out _);
            }
        }

        /// <summary>
        /// 清空全部内存图标缓存（IconPage 实例 / 图标数据 / 位图缓存）。
        /// 供「清空图标缓存」类强制重置场景调用，需与磁盘缓存清理（IconCacheService.ClearAllCache）配合。
        /// </summary>
        public static void ClearAll()
        {
            foreach (var page in PageInstances.Values.ToList())
            {
                try { page.Dispose(); }
                catch (Exception ex) { Debug.WriteLine($"[IconCacheManager] 释放图标页失败：{ex.Message}"); }
            }
            PageInstances.Clear();
            IconData.Clear();
            _iconBitmapCache.Clear();
            Debug.WriteLine("[IconCacheManager] 已清空全部内存图标缓存");
        }
    }
}
