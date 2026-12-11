using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 设置页左侧导航高亮的纯判定回归：右侧滚动时选中项必须跟随，
    /// 且短尾区块滚到底时不能被跳过。
    /// </summary>
    public class SettingsNavMetricsTests
    {
        // 模拟 4 个区块顶部：基础 0 / 动画 420 / 皮肤 560 / 运维 1200
        private static readonly double[] Tops = { 0, 420, 560, 1200 };

        [Fact]
        public void AtTop_FirstSectionActive()
        {
            Assert.Equal(0, SettingsNavMetrics.ResolveActiveIndex(Tops, 0, 500, 1500));
            // 探针缓冲内仍算首项，标题刚露头不抢焦
            Assert.Equal(0, SettingsNavMetrics.ResolveActiveIndex(Tops, 20, 500, 1500));
        }

        [Fact]
        public void ScrolledPastSectionTop_SelectsThatSection()
        {
            // 动画区顶部 420：offset 400 + probe 40 = 440 → 命中动画
            Assert.Equal(1, SettingsNavMetrics.ResolveActiveIndex(Tops, 400, 500, 1500));
            // 皮肤区顶部 560：offset 540 + probe 40 = 580 → 命中皮肤
            Assert.Equal(2, SettingsNavMetrics.ResolveActiveIndex(Tops, 540, 500, 1500));
        }

        [Fact]
        public void AtBottom_ShortTailSectionStillActivates()
        {
            // 运维区很短：滚到底部时 offset=1000，探针 1040 < 顶部 1200，
            // 常规规则会停在皮肤；触底特例必须切到运维。
            Assert.Equal(3, SettingsNavMetrics.ResolveActiveIndex(Tops, 1000, 500, 1500));
        }

        [Fact]
        public void EmptySections_ReturnsMinusOne()
        {
            Assert.Equal(-1, SettingsNavMetrics.ResolveActiveIndex(
                System.Array.Empty<double>(), 0, 500, 1500));
            Assert.Equal(-1, SettingsNavMetrics.ResolveActiveIndex(null!, 0, 500, 1500));
        }

        [Fact]
        public void NonFiniteMetrics_DoNotThrow()
        {
            Assert.Equal(0, SettingsNavMetrics.ResolveActiveIndex(
                Tops, double.NaN, double.PositiveInfinity, double.NaN));
            Assert.InRange(
                SettingsNavMetrics.ResolveActiveIndex(Tops, 400, double.NaN, double.NaN),
                0, Tops.Length - 1);
        }
    }
}
