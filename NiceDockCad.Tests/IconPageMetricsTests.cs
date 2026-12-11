using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// IconPage 尺寸公式的回归测试。
    /// 该公式曾长期在 LayoutCacheService（预计算）与 IconPage（渲染）各存一份，
    /// 现收敛到 IconPageMetrics 唯一来源——这些用例锁定其行为，防止后续改动引入偏差。
    /// </summary>
    public class IconPageMetricsTests
    {
        private static AppConfig Config(double scale) => new() { IconScale = scale };

        [Fact]
        public void Calculate_DefaultScale_MatchesFormula()
        {
            // 宽 = 2*RootPadding + GridColumns*itemSize + scrollBarWidth
            // 高 = 2*RootPadding + HeaderAreaHeight + GridRows*itemSize
            var (w, h) = IconPageMetrics.Calculate(Config(1.0), 17.0);
            Assert.Equal(20 * 2 + 6 * 80 + 17, w);
            Assert.Equal(20 * 2 + 34 + 6 * 80, h);
        }

        [Fact]
        public void Calculate_Scale2_DoublesItemSize()
        {
            var (w, h) = IconPageMetrics.Calculate(Config(2.0), 0);
            Assert.Equal(20 * 2 + 6 * 160, w);
            Assert.Equal(20 * 2 + 34 + 6 * 160, h);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void Calculate_InvalidScale_FallsBackTo1(double scale)
        {
            var (w, h) = IconPageMetrics.Calculate(Config(scale), 17.0);
            var (w1, h1) = IconPageMetrics.Calculate(Config(1.0), 17.0);
            Assert.Equal(w1, w);
            Assert.Equal(h1, h);
        }

        [Fact]
        public void ResolveScale_ValidConfig_ReturnsConfigValue()
        {
            Assert.Equal(1.5, IconPageMetrics.ResolveScale(Config(1.5)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-0.5)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void ResolveScale_InvalidConfig_Returns1(double scale)
        {
            Assert.Equal(1.0, IconPageMetrics.ResolveScale(Config(scale)));
        }

        [Fact]
        public void IconTileMetrics_RenderRatio_KeepsIconSmallerThanSource()
        {
            Assert.Equal(32, IconPageMetrics.IconSourceSize);
            Assert.True(IconPageMetrics.IconRenderSize(1.0) < IconPageMetrics.IconSourceSize);
            Assert.Equal(24, IconPageMetrics.IconRenderSize(1.0));
            Assert.Equal(48, IconPageMetrics.IconRenderSize(2.0));
        }

        [Fact]
        public void IconTileMetrics_TileHeight_IncludesPaddingAndBorder()
        {
            // 24(图标) + 2*2(内边距) + 2(上下各 1px 边框) = 30
            Assert.Equal(30, IconPageMetrics.IconTileHeight(1.0));
            // 48 + 2*4 + 2 = 58
            Assert.Equal(58, IconPageMetrics.IconTileHeight(2.0));
        }

        [Fact]
        public void IconTileMetrics_InvalidScale_FallsBackTo1()
        {
            Assert.Equal(IconPageMetrics.IconTileHeight(1.0), IconPageMetrics.IconTileHeight(0));
            Assert.Equal(IconPageMetrics.IconRenderSize(1.0), IconPageMetrics.IconRenderSize(double.NaN));
        }

        [Fact]
        public void IconTileMetrics_TopMargin_NeverNegative()
        {
            // 极小格子下也不应产生负 margin（会把图标顶出按钮）
            double margin = IconPageMetrics.IconTopMargin(10, 1.0, 30);
            Assert.True(margin >= 0);
        }

        [Fact]
        public void IconButtonFloorHeight_EqualsFixedHoverHeight()
        {
            // 地板必须与悬停态固定高度一致：80 格 → 70，160 格 → 150
            Assert.Equal(70, IconPageMetrics.IconButtonFloorHeight(80));
            Assert.Equal(150, IconPageMetrics.IconButtonFloorHeight(160));
        }

        [Theory]
        [InlineData(63, 80, 70)]   // 两行内容低于地板 → 取地板
        [InlineData(70, 80, 70)]   // 恰好地板
        [InlineData(83, 80, 83)]   // 三行内容超过地板 → 按内容增高
        public void SelectedButtonHeight_GrowsOnlyWhenContentExceedsFloor(
            double contentHeight, double itemSize, double expected)
        {
            Assert.Equal(expected, IconPageMetrics.SelectedButtonHeight(contentHeight, itemSize));
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(2.0)]
        public void SelectedButtonHeight_TwoLineName_StaysAtHoverFloor(double scale)
        {
            double itemSize = IconPageMetrics.ItemBaseSize * scale;
            double twoLineLabelHeight = (12 * scale) * 2 + 6;
            double contentHeight = IconPageMetrics.IconTopMargin(itemSize, scale, twoLineLabelHeight)
                                 + IconPageMetrics.IconTileHeight(scale)
                                 + twoLineLabelHeight;
            Assert.True(contentHeight < IconPageMetrics.IconButtonFloorHeight(itemSize));
            Assert.Equal(IconPageMetrics.IconButtonFloorHeight(itemSize),
                IconPageMetrics.SelectedButtonHeight(contentHeight, itemSize));
        }

        [Fact]
        public void LayoutOrigin_HoverScaleBottomAnchor_RestoresUnscaledTopLeft()
        {
            // 按钮 60×60，底边锚点 (0.5,1.0) 放大到 1.15：
            // 视觉左上角 = 布局左上角 + (0.5*60*(1-1.15), 1.0*60*(1-1.15)) = (-4.5, -9)
            // 反解必须精确回到 (100, 200)，与动画前 scale=1.0 时读到的值一致。
            var (left, top) = IconPageMetrics.LayoutOriginFromTransformedTopLeft(
                100 - 4.5, 200 - 9, 60, 60, 1.15, 1.15, 0.5, 1.0);
            Assert.Equal(100, left, 6);
            Assert.Equal(200, top, 6);
        }

        [Fact]
        public void LayoutOrigin_NoScale_IsIdentity()
        {
            var (left, top) = IconPageMetrics.LayoutOriginFromTransformedTopLeft(
                100, 200, 60, 60, 1.0, 1.0, 0.5, 1.0);
            Assert.Equal(100, left, 6);
            Assert.Equal(200, top, 6);
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(0)]
        [InlineData(double.NegativeInfinity)]
        public void LayoutOrigin_InvalidScale_FallsBackToNoCorrection(double scale)
        {
            var (left, top) = IconPageMetrics.LayoutOriginFromTransformedTopLeft(
                100, 200, 60, 60, scale, scale, 0.5, 1.0);
            Assert.Equal(100, left, 6);
            Assert.Equal(200, top, 6);
        }

        [Fact]
        public void LayoutOrigin_CenterAnchor_OnlyTopMoves()
        {
            // 中心锚点 (0.5,0.5) 放大：左右各扩 4.5，上下各扩 4.5（非底边锚点）。
            var (left, top) = IconPageMetrics.LayoutOriginFromTransformedTopLeft(
                100 - 4.5, 200 - 4.5, 60, 60, 1.15, 1.15, 0.5, 0.5);
            Assert.Equal(100, left, 6);
            Assert.Equal(200, top, 6);
        }

        [Fact]
        public void Calculate_Height_IsIndependentOfIconCount()
        {
            // 弹窗高度固定 6 行：图标再多也不增高（超出在区内滚动）
            // 通过公式本身不含 iconCount 来保证 —— 这里锁定 6 行常量语义
            Assert.Equal(6, IconPageMetrics.GridRows);
            Assert.Equal(6, IconPageMetrics.GridColumns);
        }

        [Fact]
        public void EntranceDelay_IncreasesPerOrder_AndClampsNegative()
        {
            Assert.Equal(0, IconPageMetrics.EntranceDelay(0), 6);
            Assert.Equal(IconPageMetrics.EntranceStaggerSeconds, IconPageMetrics.EntranceDelay(1), 6);
            Assert.Equal(IconPageMetrics.EntranceStaggerSeconds * 5,
                IconPageMetrics.EntranceDelay(5), 6);
            Assert.Equal(0, IconPageMetrics.EntranceDelay(-1), 6);
        }

        [Fact]
        public void EntranceDelay_LastGridSlot_StaysUnderOneSecond()
        {
            // 6x6 共 36 项，最后一项延迟不得长到让用户觉得"卡住了"
            double last = IconPageMetrics.EntranceDelay(IconPageMetrics.GridColumns * IconPageMetrics.GridRows - 1);
            Assert.True(last + IconPageMetrics.EntranceItemSeconds < 1.0);
        }

        [Fact]
        public void EntranceConcurrency_StaysAtOrBelowBudget()
        {
            // ★ 性能红线：任一时刻最多 6 个图标在变，否则每帧近似整页重绘，
            //   打开页面会顶出 1~2 秒的 CPU 尖峰（2026-12 实测 14~15 个并发时峰值 7%~14%）。
            Assert.True(IconPageMetrics.EntranceConcurrentPeak <= IconPageMetrics.EntranceMaxConcurrent,
                $"并发峰值 {IconPageMetrics.EntranceConcurrentPeak} 超过上限 {IconPageMetrics.EntranceMaxConcurrent}；" +
                "请缩短 EntranceItemSeconds 或加大 EntranceStaggerSeconds。");
        }

        [Fact]
        public void EntranceTargetOpacity_IsIndependentOfCurrentOpacity()
        {
            // 入场前按钮本地值会被压到 0；目标透明度必须只由“是否剪切”决定，
            // 否则动画会变成 0→0，图标再也显示不出来。
            Assert.Equal(1.0, IconPageMetrics.EntranceTargetOpacity(false), 6);
            Assert.Equal(0.4, IconPageMetrics.EntranceTargetOpacity(true), 6);
            Assert.Equal(IconPageMetrics.CutOpacity, IconPageMetrics.EntranceTargetOpacity(true), 6);
        }

        [Fact]
        public void ColdRenderBatchSize_IsResponsiveButNotTooSmall()
        {
            // 分批泵消息：太小会让批数过多、渲染变慢；太大则点击响应不及时。
            Assert.True(IconPageMetrics.ColdRenderBatchSize >= 4,
                "批太小会导致泵消息次数过多、冷加载变慢");
            Assert.True(IconPageMetrics.ColdRenderBatchSize <= IconPageMetrics.GridColumns,
                "批不得超过一行列数，否则一整屏渲染完才让出消息泵");
        }

        [Fact]
        public void PrefetchConcurrency_IsBounded()
        {
            // Shell 图标调用并发必须受限，避免系统缓存争用与句柄风暴
            Assert.True(IconBitmapPrefetchService.MaxConcurrency >= 1);
            Assert.True(IconBitmapPrefetchService.MaxConcurrency <= 8,
                "预提取并发过高会争用 Shell 图标缓存");
        }
    }
}
