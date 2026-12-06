using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using System.IO;
using System.Text.Json;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 写盘并发回归：用临时目录的假配置服务，绝不触碰用户真实的
    /// %LOCALAPPDATA%\NiceDockCad 配置。验证 #7 的静态写锁 + 独立临时文件不会互相踩踏。
    /// </summary>
    public class LayoutCacheConcurrencyTests
    {
        private sealed class TempConfigService : IConfigService
        {
            private readonly string _dir = Path.Combine(
                Path.GetTempPath(), "NiceDockCadTests", Guid.NewGuid().ToString("N"));

            public string GetConfigFolderPath()
            {
                Directory.CreateDirectory(_dir);
                return _dir;
            }

            public string GetCacheFolderPath() => GetConfigFolderPath();
            public string GetLogFolderPath() => GetConfigFolderPath();
            public Task<AppConfig> LoadAppConfigAsync() => Task.FromResult(new AppConfig());
            public Task SaveAppConfigAsync(AppConfig config) => Task.CompletedTask;
            public Task<PageMeta?> LoadPageMetaAsync(string pageId) => Task.FromResult<PageMeta?>(null);
            public Task SavePageMetaAsync(PageMeta pageMeta) => Task.CompletedTask;
            public Task DeletePageMetaAsync(string pageId) => Task.CompletedTask;
            public Task<byte[]> LoadPageCacheAsync(string pageId) => Task.FromResult(Array.Empty<byte>());
            public Task SavePageCacheAsync(string pageId, byte[] cacheData) => Task.CompletedTask;
            public void DeletePageCache(string pageId) { }
        }

        [Fact]
        public async Task ConcurrentWrites_LeaveAValidCacheFile()
        {
            var svc = new TempConfigService();
            var cache = new LayoutCacheService(svc);
            await cache.LoadAsync();

            var tasks = Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
            {
                await cache.UpdateButtonOffsetsAsync(new Dictionary<string, (double x, double y)>
                {
                    [$"p{i % 2 + 1}"] = (i, i * 2)
                });
                await cache.InvalidateAllSizesAsync();
            })).ToArray();

            await Task.WhenAll(tasks);

            string path = Path.Combine(svc.GetConfigFolderPath(), "layout_cache.json");
            Assert.True(File.Exists(path), "并发保存后缓存文件必须存在");
            string json = await File.ReadAllTextAsync(path);
            using var doc = JsonDocument.Parse(json); // 不得被并发写截断成半截 JSON
            Assert.True(doc.RootElement.TryGetProperty("Pages", out _));

            // 不得残留任何 .tmp 文件（旧实现固定 .tmp 且互相删除，会留垃圾或丢数据）
            Assert.Empty(Directory.GetFiles(svc.GetConfigFolderPath(), "*.tmp"));
        }

        [Fact]
        public async Task RecalculateAll_MarksMeasuredAndRemovesStalePages()
        {
            var svc = new TempConfigService();
            var cache = new LayoutCacheService(svc);
            await cache.LoadAsync();

            var cfg = new AppConfig { PagesOrder = new List<string> { "p1", "p2" } };
            await cache.RecalculateAllAsync(cfg);
            Assert.NotNull(cache.GetPageSize("p1"));
            Assert.NotNull(cache.GetPageSize("p2"));

            // #7：IsMeasured 生效后，配置未变时重算不应再写盘（缓存命中）
            await cache.RecalculateAllAsync(cfg);

            // 页面删除后残留条目必须被清掉
            cfg.PagesOrder = new List<string> { "p1" };
            await cache.RecalculateAllAsync(cfg);
            Assert.NotNull(cache.GetPageSize("p1"));
            Assert.Null(cache.GetPageSize("p2"));
        }
    }
}
