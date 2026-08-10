using NiceDockCad.Config;
using System.Diagnostics;
using System.IO;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 图标二进制缓存服务
    /// 文件格式：版本号(4B) + 条目数(4B) + 逐条(路径+名称+时间+图标PNG)
    /// 支持增量刷新、缓存自愈、闲置释放
    /// </summary>
    public class IconCacheService
    {
        private const int CacheVersion = 1;
        private readonly IConfigService _configService;
        private readonly FolderScanService _folderScan;
        private readonly IconExtractService _iconExtract;

        // 内存缓存：pageId -> 缓存条目列表
        private readonly Dictionary<string, List<CacheEntry>> _memoryCache = new();
        // 闲置释放计时器
        private readonly Dictionary<string, DateTime> _lastAccessTime = new();
        private const int CacheIdleMinutes = 5;

        public class CacheEntry
        {
            public string FilePath { get; set; } = string.Empty;
            public string DisplayName { get; set; } = string.Empty;
            public DateTime LastWriteTime { get; set; }
            public byte[] IconPng { get; set; } = Array.Empty<byte>();
        }

        public IconCacheService(IConfigService configService, FolderScanService folderScan, IconExtractService iconExtract)
        {
            _configService = configService;
            _folderScan = folderScan;
            _iconExtract = iconExtract;
        }

        /// <summary>
        /// 获取页面图标缓存（优先内存，其次文件，都没有返回空）
        /// </summary>
        public async Task<List<CacheEntry>> GetPageCacheAsync(string pageId, string folderPath)
        {
            _lastAccessTime[pageId] = DateTime.Now;

            // 1. 内存命中
            if (_memoryCache.TryGetValue(pageId, out var cached))
                return cached;

            // 2. 从文件加载
            var fileData = await _configService.LoadPageCacheAsync(pageId);
            if (fileData.Length > 0)
            {
                try
                {
                    var entries = DeserializeCache(fileData);
                    if (entries != null)
                    {
                        _memoryCache[pageId] = entries;
                        return entries;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconCache] 读取缓存损坏 pageId={pageId}：{ex.Message}，自动重建");
                    _configService.DeletePageCache(pageId);
                }
            }

            // 3. 缓存不存在，全量扫描构建
            return await RebuildCacheAsync(pageId, folderPath);
        }

        /// <summary>
        /// 增量刷新：对比当前文件夹与缓存，只更新变化项
        /// </summary>
        public async Task<List<CacheEntry>> RefreshIncrementalAsync(string pageId, string folderPath)
        {
            var currentCache = await GetPageCacheAsync(pageId, folderPath);
            var scanResult = _folderScan.ScanFolder(folderPath);

            if (!scanResult.FolderAvailable)
                return currentCache;

            var (added, removed, modified) = _folderScan.Diff(
                currentCache.Select(e => new FolderScanService.FileEntry
                {
                    FilePath = e.FilePath,
                    DisplayName = e.DisplayName,
                    LastWriteTime = e.LastWriteTime
                }).ToList(),
                scanResult.AllFiles);

            // 删除
            foreach (var path in removed)
            {
                currentCache.RemoveAll(e => e.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
            }

            // 修改
            foreach (var file in modified)
            {
                var existing = currentCache.FirstOrDefault(e =>
                    e.FilePath.Equals(file.FilePath, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    var iconBytes = _iconExtract.ExtractIconPng(file.FilePath)
                        ?? IconExtractService.GeneratePlaceholderIcon();
                    existing.DisplayName = file.DisplayName;
                    existing.LastWriteTime = file.LastWriteTime;
                    existing.IconPng = iconBytes;
                }
            }

            // 新增
            foreach (var file in added)
            {
                var iconBytes = _iconExtract.ExtractIconPng(file.FilePath)
                    ?? IconExtractService.GeneratePlaceholderIcon();
                currentCache.Add(new CacheEntry
                {
                    FilePath = file.FilePath,
                    DisplayName = file.DisplayName,
                    LastWriteTime = file.LastWriteTime,
                    IconPng = iconBytes
                });
            }

            // 保存到内存和文件
            _memoryCache[pageId] = currentCache;
            await SaveCacheToFileAsync(pageId, currentCache);

            Debug.WriteLine($"[IconCache] 增量刷新完成 pageId={pageId}：新增{added.Count}，删除{removed.Count}，修改{modified.Count}");
            return currentCache;
        }

        /// <summary>
        /// 全量重建缓存（缓存损坏或首次使用时调用）
        /// </summary>
        public async Task<List<CacheEntry>> RebuildCacheAsync(string pageId, string folderPath)
        {
            var scanResult = _folderScan.ScanFolder(folderPath);
            var entries = new List<CacheEntry>();

            if (scanResult.FolderAvailable)
            {
                foreach (var file in scanResult.AllFiles)
                {
                    var iconBytes = _iconExtract.ExtractIconPng(file.FilePath)
                        ?? IconExtractService.GeneratePlaceholderIcon();
                    entries.Add(new CacheEntry
                    {
                        FilePath = file.FilePath,
                        DisplayName = file.DisplayName,
                        LastWriteTime = file.LastWriteTime,
                        IconPng = iconBytes
                    });
                }
            }

            _memoryCache[pageId] = entries;
            await SaveCacheToFileAsync(pageId, entries);

            Debug.WriteLine($"[IconCache] 全量重建 pageId={pageId}：{entries.Count}个图标");
            return entries;
        }

        /// <summary>
        /// 清理闲置超过5分钟的内存缓存
        /// </summary>
        public void CleanupIdleCache()
        {
            var cutoff = DateTime.Now.AddMinutes(-CacheIdleMinutes);
            var toRemove = _lastAccessTime
                .Where(kvp => kvp.Value < cutoff)
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var pageId in toRemove)
            {
                _memoryCache.Remove(pageId);
                _lastAccessTime.Remove(pageId);
                Debug.WriteLine($"[IconCache] 释放闲置缓存 pageId={pageId}");
            }
        }

        /// <summary>
        /// 清空所有图标缓存（设置面板一键清空 / 页面增删后自动调用）。
        /// 同时清理磁盘 *.bin 与内存两层，并连带清空 IconCacheManager 的内存缓存
        /// （IconPage 实例 / 图标数据 / 位图缓存），保证重开页面时必然重新扫描。
        /// </summary>
        public void ClearAllCache()
        {
            _memoryCache.Clear();
            _lastAccessTime.Clear();
            var cacheDir = _configService.GetCacheFolderPath();
            if (Directory.Exists(cacheDir))
            {
                foreach (var file in Directory.GetFiles(cacheDir, "*.bin"))
                {
                    try { File.Delete(file); } catch { }
                }
            }
            // 内存层：IconPage 打开时优先命中 IconCacheManager.IconData，必须一并清空
            IconCacheManager.ClearAll();
            Debug.WriteLine("[IconCache] 已清空全部图标缓存");
        }

        #region 二进制序列化
        private async Task SaveCacheToFileAsync(string pageId, List<CacheEntry> entries)
        {
            try
            {
                var data = SerializeCache(entries);
                await _configService.SavePageCacheAsync(pageId, data);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconCache] 保存缓存失败 pageId={pageId}：{ex.Message}");
            }
        }

        private static byte[] SerializeCache(List<CacheEntry> entries)
        {
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms);

            writer.Write(CacheVersion);
            writer.Write(entries.Count);

            foreach (var entry in entries)
            {
                var pathBytes = System.Text.Encoding.UTF8.GetBytes(entry.FilePath);
                var nameBytes = System.Text.Encoding.UTF8.GetBytes(entry.DisplayName);

                writer.Write(pathBytes.Length);
                writer.Write(pathBytes);
                writer.Write(nameBytes.Length);
                writer.Write(nameBytes);
                writer.Write(entry.LastWriteTime.Ticks);
                writer.Write(entry.IconPng.Length);
                writer.Write(entry.IconPng);
            }

            return ms.ToArray();
        }

        private static List<CacheEntry>? DeserializeCache(byte[] data)
        {
            using var ms = new MemoryStream(data);
            using var reader = new BinaryReader(ms);

            int version = reader.ReadInt32();
            if (version != CacheVersion) return null; // 版本不兼容

            int count = reader.ReadInt32();
            var entries = new List<CacheEntry>(count);

            for (int i = 0; i < count; i++)
            {
                int pathLen = reader.ReadInt32();
                string path = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(pathLen));

                int nameLen = reader.ReadInt32();
                string name = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nameLen));

                long ticks = reader.ReadInt64();
                int iconLen = reader.ReadInt32();
                byte[] icon = reader.ReadBytes(iconLen);

                entries.Add(new CacheEntry
                {
                    FilePath = path,
                    DisplayName = name,
                    LastWriteTime = new DateTime(ticks),
                    IconPng = icon
                });
            }

            return entries;
        }
        #endregion
    }
}
