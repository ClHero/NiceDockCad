using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 布局缓存服务：预计算 IconPage 尺寸，后台预读不阻塞 UI。
    /// ★ 所有 _cache 读写统一在 _lock 内；写盘用独立临时文件 + 静态写锁串行化。
    /// </summary>
    public class LayoutCacheService
    {
        private readonly IConfigService _configService;
        private readonly string _cacheFilePath;
        private LayoutCache _cache = new();
        private readonly object _lock = new();
        /// <summary>写盘串行锁（static：多处可能各自 new 出本服务实例，实例锁管不住彼此）。</summary>
        private static readonly SemaphoreSlim SaveLock = new(1, 1);

        public LayoutCacheService(IConfigService configService)
        {
            _configService = configService;
            var dir = _configService.GetConfigFolderPath();
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            _cacheFilePath = Path.Combine(dir, "layout_cache.json");
        }

        #region 加载与保存
        public async Task LoadAsync()
        {
            LayoutCache? data = null;
            try
            {
                if (File.Exists(_cacheFilePath))
                {
                    var json = await File.ReadAllTextAsync(_cacheFilePath);
                    data = JsonSerializer.Deserialize<LayoutCache>(json, JsonOptionsCache.Indented);
                    if (data != null && data.Version != _cache.Version) data = null;
                }
            }
            catch
            {
                // 缓存损坏，忽略，将重新计算
            }
            lock (_lock) { _cache = data ?? new LayoutCache(); }
        }

        private async Task SaveAsync()
        {
            // 在锁内取快照后立即释放，避免序列化期间阻塞其它读写
            string json;
            lock (_lock)
                json = JsonSerializer.Serialize(_cache, JsonOptionsCache.Indented);

            // ★ 独立临时文件名 + 静态写锁：旧实现固定 ".tmp" 且无锁，
            //   多个调用方（刷新 / 偏移更新 / 配置失效）并发时会互相删除临时文件并静默吞异常。
            string tmp = _cacheFilePath + $".{Guid.NewGuid():N}.tmp";
            await SaveLock.WaitAsync();
            try
            {
                await File.WriteAllTextAsync(tmp, json);
                File.Move(tmp, _cacheFilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                AppLog.Warn(LogCategory.Config, $"保存布局缓存失败：{ex.Message}");
            }
            finally
            {
                SaveLock.Release();
            }
        }
        #endregion

        #region 尺寸计算（纯公式，零UI元素）
        /// <summary>
        /// 根据配置公式计算 IconPage 尺寸（DIP）。
        /// 委托给 <see cref="IconPageMetrics"/>，与 IconPage 实际渲染使用同一套常量与公式。
        /// </summary>
        public (double width, double height) CalculatePageSize(AppConfig config)
            => IconPageMetrics.Calculate(config, SystemParameters.VerticalScrollBarWidth);

        /// <summary>
        /// 后台预计算所有页面尺寸，不阻塞UI。
        /// 弹窗高度固定为 6 行（超出滚动），与页面内图标数量无关，故无需传入 iconCounts。
        /// </summary>
        public async Task RecalculateAllAsync(AppConfig config)
        {
            bool changed = false;
            lock (_lock)
            {
                var pages = config.PagesOrder ?? new List<string>();
                var active = new HashSet<string>(pages);

                // 清理已删除页面的残留条目，避免缓存随页面增删无限增长
                foreach (var stale in _cache.Pages.Keys.Where(k => !active.Contains(k)).ToList())
                {
                    _cache.Pages.Remove(stale);
                    changed = true;
                }

                var (w, h) = CalculatePageSize(config);
                foreach (var pageId in pages)
                {
                    if (!_cache.Pages.TryGetValue(pageId, out var p))
                    {
                        p = new PageLayoutCache();
                        _cache.Pages[pageId] = p;
                    }
                    if (p.IsMeasured && p.Width == w && p.Height == h)
                        continue;

                    p.Width = w;
                    p.Height = h;
                    // ★ 旧实现从未把 IsMeasured 置 true，命中分支永远不生效、
                    //   InvalidateAllSizesAsync 的「失效 → 重算」语义也是空的，这里补齐。
                    p.IsMeasured = true;
                    changed = true;
                }
            }

            if (changed)
                await SaveAsync();
        }
        #endregion

        #region 缓存读取
        /// <summary>获取缓存的页面尺寸，无缓存返回 null</summary>
        public (double width, double height)? GetPageSize(string pageId)
        {
            lock (_lock)
            {
                if (_cache.Pages.TryGetValue(pageId, out var p) && p.Width > 0 && p.Height > 0)
                    return (p.Width, p.Height);
                return null;
            }
        }
        #endregion

        #region 缓存更新
        /// <summary>批量更新所有页面按钮的相对偏移（主窗口重排后调用）</summary>
        public async Task UpdateButtonOffsetsAsync(Dictionary<string, (double x, double y)> offsets)
        {
            lock (_lock)
            {
                foreach (var kv in offsets)
                {
                    if (!_cache.Pages.ContainsKey(kv.Key))
                        _cache.Pages[kv.Key] = new PageLayoutCache();
                    _cache.Pages[kv.Key].ButtonOffsetX = kv.Value.x;
                    _cache.Pages[kv.Key].ButtonOffsetY = kv.Value.y;
                }
            }
            await SaveAsync();
        }

        /// <summary>配置变更时清除所有已测量标记，触发重新估算</summary>
        public async Task InvalidateAllSizesAsync()
        {
            lock (_lock)
            {
                foreach (var p in _cache.Pages.Values)
                    p.IsMeasured = false;
            }
            await SaveAsync();
        }
        #endregion
    }
}
