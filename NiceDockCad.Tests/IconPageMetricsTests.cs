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
        public void Calculate_Height_IsIndependentOfIconCount()
        {
            // 弹窗高度固定 6 行：图标再多也不增高（超出在区内滚动）
            // 通过公式本身不含 iconCount 来保证 —— 这里锁定 6 行常量语义
            Assert.Equal(6, IconPageMetrics.GridRows);
            Assert.Equal(6, IconPageMetrics.GridColumns);
        }
    }
}
