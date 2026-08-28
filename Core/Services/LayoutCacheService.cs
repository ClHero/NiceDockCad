using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 布局缓存服务：预计算IconPage尺寸，后台预读不阻塞UI
    /// </summary>
    public class LayoutCacheService
    {
        private readonly IConfigService _configService;
        private readonly string _cacheFilePath;
        private LayoutCache _cache = new();
        private readonly object _lock = new();

        // 尺寸常量与公式统一由 IconPageMetrics 提供，本类不再各存一份

        public LayoutCacheService(IConfigService configService)
        {
            _configService = configService;
            _cacheFilePath = Path.Combine(_configService.GetConfigFolderPath(), "layout_cache.json");
        }

        #region 加载与保存
        public async Task LoadAsync()
        {
            try
            {
                if (File.Exists(_cacheFilePath))
                {
                    var json = await File.ReadAllTextAsync(_cacheFilePath);
                    var data = JsonSerializer.Deserialize<LayoutCache>(json, JsonOptionsCache.Indented);
                    if (data != null && data.Version == _cache.Version)
                    {
                        _cache = data;
                        return;
                    }
                }
            }
            catch
            {
                // 缓存损坏，忽略，将重新计算
            }
            _cache = new LayoutCache();
        }

        private async Task SaveAsync()
        {
            try
            {
                var json = JsonSerializer.Serialize(_cache, JsonOptionsCache.Indented);
                var tmp = _cacheFilePath + ".tmp";
                await File.WriteAllTextAsync(tmp, json);
                File.Move(tmp, _cacheFilePath, true);
            }
            catch
            {
                // 保存失败不影响主流程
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
            foreach (var pageId in config.PagesOrder)
            {
                if (_cache.Pages.ContainsKey(pageId) && _cache.Pages[pageId].IsMeasured)
                    continue;

                var (w, h) = CalculatePageSize(config);

                if (!_cache.Pages.ContainsKey(pageId))
                    _cache.Pages[pageId] = new PageLayoutCache();

                _cache.Pages[pageId].Width = w;
                _cache.Pages[pageId].Height = h;
                changed = true;
            }

            if (changed)
                await SaveAsync();
        }
        #endregion

        #region 缓存读取
        /// <summary>
        /// 获取缓存的页面尺寸，无缓存返回 null
        /// </summary>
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
        /// <summary>
        /// 批量更新所有页面按钮的相对偏移（主窗口重排后调用）
        /// </summary>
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

        /// <summary>
        /// 配置变更时清除所有已测量标记，触发重新估算
        /// </summary>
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
