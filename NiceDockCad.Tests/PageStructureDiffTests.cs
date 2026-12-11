using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System.IO;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 页面「结构变化 → 差分刷新」的纯逻辑回归。
    ///
    /// <para>背景：新增 / 删除 / 改属性 / 上移下移页面时，旧实现走
    /// <c>DisposeAllIconPages</c> + 整块面板重建，并顺手 <c>ClearAllCache()</c>，
    /// 导致<b>没被动过的页面</b>下次打开也要重建网格、重新扫描文件夹、重新提取图标
    /// （用户看到的"其它页面在重载图标"）。现在只有"真正变了"的页面才重建，
    /// 判定规则就集中在这里。</para>
    /// </summary>
    public class PageStructureDiffTests
    {
        private static PageMeta Meta(string id, string title = "页面", string icon = @"Resources\Icons\default.png",
                                     string folder = @"D:\Icons")
            => new() { Id = id, Title = title, ButtonIconPath = icon, FolderPath = folder };

        #region 元数据等价判定
        [Fact]
        public void VisualEquals_SameContent_IsTrue()
        {
            // 重新从磁盘读出来的新对象：引用不同但内容一致 → 必须判等（否则每次刷新都重建按钮）
            Assert.True(PageStructureDiff.VisualEquals(Meta("p1"), Meta("p1")));
        }

        [Fact]
        public void VisualEquals_TitleChanged_IsFalse()
            => Assert.False(PageStructureDiff.VisualEquals(Meta("p1", title: "旧名"), Meta("p1", title: "新名")));

        [Fact]
        public void VisualEquals_IconChanged_IsFalse()
            => Assert.False(PageStructureDiff.VisualEquals(Meta("p1", icon: @"a.png"), Meta("p1", icon: @"b.png")));

        [Fact]
        public void VisualEquals_FolderChanged_IsFalse()
            => Assert.False(PageStructureDiff.VisualEquals(Meta("p1", folder: @"D:\A"), Meta("p1", folder: @"D:\B")));

        [Fact]
        public void VisualEquals_FolderFormatting_IsNotAChange()
        {
            // 末尾分隔符 / 首尾空白差异不该触发重建（EditPageDialog 会 TrimEnd，历史数据未必）
            Assert.True(PageStructureDiff.VisualEquals(
                Meta("p1", folder: @"D:\Icons\ "), Meta("p1", folder: @"D:\Icons")));
        }

        [Fact]
        public void VisualEquals_IconPathCaseInsensitive()
            => Assert.True(PageStructureDiff.VisualEquals(
                Meta("p1", icon: @"Resources\Icons\Default.PNG"),
                Meta("p1", icon: @"resources\icons\default.png")));

        [Fact]
        public void VisualEquals_MissingOldMeta_IsFalse()
            => Assert.False(PageStructureDiff.VisualEquals(null, Meta("p1")));

        [Theory]
        [InlineData(@"D:\Icons\", @"D:\Icons")]
        [InlineData("  D:\\Icons  ", @"D:\Icons")]
        [InlineData(@"D:\Icons\\", @"D:\Icons")]
        [InlineData(null, "")]
        public void NormalizeFolder_TrimsWhitespaceAndTrailingSeparators(string? input, string expected)
            => Assert.Equal(expected, PageStructureDiff.NormalizeFolder(input));
        #endregion

        #region 插入下标
        [Fact]
        public void InsertIndex_NewPageAppendedAtEnd()
        {
            // 顺序表 [a,b,c]，面板已有 [a,b] → 新页 c 插在末尾
            Assert.Equal(2, PageStructureDiff.InsertIndex(
                new[] { "a", "b", "c" }, new[] { "a", "b" }, "c"));
        }

        [Fact]
        public void InsertIndex_NewPageInsertedBeforeFollowingExistingPage()
        {
            // 顺序表 [a,new,b,c]，面板已有 [a,b,c] → new 插在 b 之前（下标 1）
            Assert.Equal(1, PageStructureDiff.InsertIndex(
                new[] { "a", "new", "b", "c" }, new[] { "a", "b", "c" }, "new"));
        }

        [Fact]
        public void InsertIndex_FollowingPagesNotBuiltYet_FallsBackToEnd()
        {
            // 后面几页都没加载出按钮（元数据读取失败）→ 退化为追加，不能算到别人前面去
            Assert.Equal(1, PageStructureDiff.InsertIndex(
                new[] { "a", "new", "broken" }, new[] { "a" }, "new"));
        }

        [Fact]
        public void InsertIndex_EmptyPanel_IsZero()
            => Assert.Equal(0, PageStructureDiff.InsertIndex(new[] { "a" }, Array.Empty<string>(), "a"));
        #endregion

        #region 顺序对齐
        [Fact]
        public void IsOrderAligned_SameSequence_IsTrue()
            => Assert.True(PageStructureDiff.IsOrderAligned(new[] { "a", "b", "c" }, new[] { "a", "b", "c" }));

        [Fact]
        public void IsOrderAligned_SubsetOfDesired_IsTrue()
        {
            // 顺序表里还有读不到元数据的页面，只要已建按钮的相对顺序一致就算对齐
            Assert.True(PageStructureDiff.IsOrderAligned(new[] { "a", "c" }, new[] { "a", "b", "c" }));
        }

        [Fact]
        public void IsOrderAligned_Swapped_IsFalse()
            => Assert.False(PageStructureDiff.IsOrderAligned(new[] { "b", "a" }, new[] { "a", "b" }));

        [Fact]
        public void IsOrderAligned_UnknownButton_IsFalse()
        {
            // 面板里出现了顺序表里没有的按钮（异常残留）→ 需要按顺序表重排 / 清理
            Assert.False(PageStructureDiff.IsOrderAligned(new[] { "a", "ghost" }, new[] { "a" }));
        }

        [Fact]
        public void IsOrderAligned_EmptyPanel_IsTrue()
            => Assert.True(PageStructureDiff.IsOrderAligned(Array.Empty<string>(), new[] { "a", "b" }));

        [Fact]
        public void ExpectedOrder_FiltersDesiredKeepingTheirOrder()
            => Assert.Equal(new[] { "c", "a" },
                PageStructureDiff.ExpectedOrder(new[] { "a", "c" }, new[] { "c", "b", "a" }));
        #endregion

        #region 单页缓存清理（"删一个页面，其它页面不能跟着重扫"）
        [Fact]
        public void ClearPageCache_OnlyTouchesTargetPage()
        {
            var config = new RecordingConfigService();
            var service = new IconCacheService(config);

            string target = $"page_clear_test_{Guid.NewGuid():N}";
            string bystander = $"page_keep_test_{Guid.NewGuid():N}";
            IconCacheManager.IconData[target] = new List<CachedIcon>();
            IconCacheManager.IconData[bystander] = new List<CachedIcon>();

            try
            {
                service.ClearPageCache(target);

                Assert.False(IconCacheManager.IconData.ContainsKey(target), "目标页的内存图标数据必须被清掉");
                Assert.True(IconCacheManager.IconData.ContainsKey(bystander), "★ 其它页面的缓存不得被连带清空");
                Assert.Equal(target, config.LastDeletedCachePageId);
            }
            finally
            {
                IconCacheManager.IconData.TryRemove(target, out _);
                IconCacheManager.IconData.TryRemove(bystander, out _);
            }
        }

        /// <summary>只记录"删了哪个页面的缓存"，不真的写盘。</summary>
        private sealed class RecordingConfigService : IConfigService
        {
            public string? LastDeletedCachePageId { get; private set; }

            public Task<AppConfig> LoadAppConfigAsync() => Task.FromResult(new AppConfig());
            public Task SaveAppConfigAsync(AppConfig config) => Task.CompletedTask;
            public Task<PageMeta?> LoadPageMetaAsync(string pageId) => Task.FromResult<PageMeta?>(null);
            public Task SavePageMetaAsync(PageMeta pageMeta) => Task.CompletedTask;
            public Task DeletePageMetaAsync(string pageId) => Task.CompletedTask;
            public Task<byte[]> LoadPageCacheAsync(string pageId) => Task.FromResult(Array.Empty<byte>());
            public Task SavePageCacheAsync(string pageId, byte[] cacheData) => Task.CompletedTask;
            public void DeletePageCache(string pageId) => LastDeletedCachePageId = pageId;
            public string GetConfigFolderPath() => Path.GetTempPath();
            public string GetCacheFolderPath() => Path.GetTempPath();
            public string GetLogFolderPath() => Path.GetTempPath();
        }
        #endregion
    }
}
