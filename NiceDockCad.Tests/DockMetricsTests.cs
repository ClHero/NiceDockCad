using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 主 Dock 视觉度量的回归测试：图标留白比例、同心圆角、悬停缩放。
    /// 这些常量此前散落在 ButtonBuilder / PageButtonDropRegistry 的魔法数字里，
    /// 现收敛到 DockMetrics 唯一来源，用例锁定数值防止视觉回归。
    /// </summary>
    public class DockMetricsTests
    {
        [Theory]
        [InlineData(48, 34.56)]
        [InlineData(60, 43.2)]
        [InlineData(72, 51.84)]
        public void RenderIconSize_LeavesPadding(double buttonSize, double expected)
            => Assert.Equal(expected, DockMetrics.RenderIconSize(buttonSize), 6);

        [Theory]
        [InlineData(48, 9.6)]
        [InlineData(60, 12)]
        [InlineData(72, 14.4)]
        public void TileCornerRadius_IsConcentricWithShell(double buttonSize, double expected)
        {
            var r = DockMetrics.TileCornerRadius(buttonSize);
            Assert.Equal(expected, r, 6);
            Assert.True(r < DockMetrics.ShellCornerRadius, "按钮圆角须小于外壳圆角（同心层级）");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-60)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void InvalidSize_FallsBackToMedium(double size)
        {
            Assert.Equal(60 * DockMetrics.IconRenderRatio, DockMetrics.RenderIconSize(size), 6);
            Assert.Equal(60 * DockMetrics.ButtonCornerRatio, DockMetrics.TileCornerRadius(size), 6);
        }

        [Fact]
        public void SweepBounds_StartsAndEndsOutsideHost()
        {
            var (from, to) = DockMetrics.SweepBounds(400);
            Assert.Equal(-DockMetrics.SweepBarWidth, from);
            Assert.Equal(400 + DockMetrics.SweepBarWidth, to);
            Assert.True(to > from);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-100)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void SweepBounds_InvalidWidth_FallsBackToZero(double width)
        {
            var (from, to) = DockMetrics.SweepBounds(width);
            Assert.Equal(-DockMetrics.SweepBarWidth, from);
            Assert.Equal(DockMetrics.SweepBarWidth, to);
        }

        [Fact]
        public void SweepDuration_IsShortEnoughToFeelLikeHighlight()
        {
            Assert.True(DockMetrics.SweepDurationSeconds > 1.0);
            Assert.True(DockMetrics.SweepDurationSeconds < 5.0);
        }

        [Fact]
        public void HoverScale_ProducesVisibleUpwardGrowth()
        {
            Assert.True(DockMetrics.HoverScale > 1.0);
            // 底边锚定：60px 按钮放大后顶边上移约 9px，肉眼可辨但不夸张。
            double lift = 60.0 * (DockMetrics.HoverScale - 1.0);
            Assert.True(lift >= 6.0 && lift <= 12.0, "向上弹出高度应落在 6~12px 的感知区间");
        }

        [Fact]
        public void HoverAnimation_IsSnappy()
        {
            Assert.True(DockMetrics.HoverAnimationSeconds > 0.0);
            Assert.True(DockMetrics.HoverAnimationSeconds <= 0.3, "悬停动画须短到跟手");
        }
    }
}
