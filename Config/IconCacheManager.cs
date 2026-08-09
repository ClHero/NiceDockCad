using NiceDockCad.Core.Helpers;
using NiceDockCad.UI;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
    /// 图标内存缓存管理器（线程安全）
    /// </summary>
    public static class IconCacheManager
    {
        // 缓存所有图标页实例（需手动释放）
        public static ConcurrentDictionary<string, IconPage> PageInstances { get; } = new();
        // 缓存所有图标数据（字节级缓存）
        public static ConcurrentDictionary<string, List<CachedIcon>> IconData { get; } = new();
        //图标BitmapSource缓存
        private static readonly ConcurrentDictionary<string, BitmapSource> _iconBitmapCache = new();

        /// <summary>
        /// 获取缓存的图标BitmapSource（如果不存在则加载并缓存）
        /// </summary>
        public static BitmapSource? GetCachedIcon(string iconPath)
        {
            if (string.IsNullOrWhiteSpace(iconPath))
                return null;

            // 1. 优先从缓存获取
            if (_iconBitmapCache.TryGetValue(iconPath, out var cachedBitmap))
                return cachedBitmap;

            // 2. 加载图标
            var bitmap = IconHelper.LoadBitmapSource(iconPath);
            if (bitmap != null)
            {
                // 冻结BitmapSource以便跨线程/跨元素安全共享
                if (bitmap.CanFreeze && !bitmap.IsFrozen)
                {
                    bitmap.Freeze();
                }
                _iconBitmapCache.TryAdd(iconPath, bitmap);
            }
            return bitmap;
        }
        /// <summary>
        /// 清理不再使用的IconPage实例（降低内存占用）
        /// </summary>
        public static void CleanupUnused(IEnumerable<string> activePageIds)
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

        /// <summary>
        /// 清空全部内存图标缓存（IconPage 实例 / 图标数据 / 位图缓存）。
        /// 供「清空图标缓存」类强制重置场景调用，需与磁盘缓存清理（IconCacheService.ClearAllCache）配合：
        /// IconPage 打开时优先命中本类的 IconData 内存缓存，若只清磁盘而漏清这里，
        /// 已打开过的页面重开后仍会读到内存旧数据，导致「清了个寂寞」。
        /// </summary>
        public static void ClearAll()
        {
            foreach (var page in PageInstances.Values.ToList())
            {
                try
                {
                    page.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconCacheManager] 释放图标页失败：{ex.Message}");
                }
            }
            PageInstances.Clear();
            IconData.Clear();
            _iconBitmapCache.Clear();
            Debug.WriteLine("[IconCacheManager] 已清空全部内存图标缓存");
        }
    }
}