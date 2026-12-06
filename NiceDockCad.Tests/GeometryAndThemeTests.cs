using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using System.Windows;
using System.Windows.Media;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 几何 / 配色纯函数回归：DPI 换算、就近边缘锚点、皮肤配色派生对比度。
    /// </summary>
    public class GeometryAndThemeTests
    {
        [Theory]
        [InlineData(1.0)]
        [InlineData(1.25)]
        [InlineData(1.5)]
        [InlineData(2.0)]
        public void PhysicalToDip_RoundTrips(double scale)
        {
            // #5：定位链路统一走「物理 → DIP」的唯一入口，100%/125%/150% 缩放都需无损往返
            const double physical = 1920;
            double dip = IconPageMetrics.PhysicalToDip(physical, scale);
            Assert.Equal(physical, dip * scale, 6);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void PhysicalToDip_InvalidScale_FallsBackToIdentity(double scale)
            => Assert.Equal(100, IconPageMetrics.PhysicalToDip(100, scale));

        [Fact]
        public void Mix_RespectsBoundariesAndClamps()
        {
            var black = Color.FromRgb(0, 0, 0);
            var white = Color.FromRgb(255, 255, 255);
            Assert.Equal(black, SkinThemeManager.Mix(black, white, 0));
            Assert.Equal(white, SkinThemeManager.Mix(black, white, 1));
            Assert.Equal(white, SkinThemeManager.Mix(black, white, 2));   // t>1 被 clamp
            Assert.Equal(black, SkinThemeManager.Mix(black, white, -1));  // t<0 被 clamp
            var mid = SkinThemeManager.Mix(black, white, 0.5);
            Assert.Equal(127, mid.R);
            Assert.Equal(127, mid.G);
            Assert.Equal(127, mid.B);
        }

        [Fact]
        public void TextOn_KeepsReadableContrastOnLightAndDark()
        {
            var light = SkinThemeManager.SystemLightBase;
            var dark = SkinThemeManager.SystemDarkBase;
            var onLight = SkinThemeManager.TextOn(light);
            var onDark = SkinThemeManager.TextOn(dark);

            Assert.True(SkinThemeManager.Luminance(onLight) < 0.2, "亮底应使用深色文字");
            Assert.True(SkinThemeManager.Luminance(onDark) > 0.8, "暗底应使用浅色文字");
            Assert.True(Math.Abs(SkinThemeManager.Luminance(light) - SkinThemeManager.Luminance(onLight)) > 0.5);
            Assert.True(Math.Abs(SkinThemeManager.Luminance(dark) - SkinThemeManager.Luminance(onDark)) > 0.5);
        }

        [Fact]
        public void ComputeEdgeAnchor_PicksNearestSides()
        {
            var wa = new Rect(0, 0, 1920, 1080);
            var bottomRight = WindowPositionService.ComputeEdgeAnchor(1600, 900, 200, 100, wa);
            Assert.True(bottomRight.IsValid);
            Assert.True(bottomRight.AnchorRight);
            Assert.True(bottomRight.AnchorBottom);
            Assert.Equal(120, bottomRight.GapX);
            Assert.Equal(80, bottomRight.GapY);

            var topLeft = WindowPositionService.ComputeEdgeAnchor(100, 50, 200, 100, wa);
            Assert.False(topLeft.AnchorRight);
            Assert.False(topLeft.AnchorBottom);
            Assert.Equal(100, topLeft.GapX);
            Assert.Equal(50, topLeft.GapY);

            Assert.False(WindowPositionService.ComputeEdgeAnchor(0, 0, 0, 100, wa).IsValid);
        }

        [Fact]
        public void ApplyEdgeAnchor_KeepsGapsWhenWidthHeightSwap()
        {
            var wa = new Rect(0, 0, 1920, 1080);
            // 横排 200x100 停靠右下 → 切换为竖排 100x200 后，右/下边距必须保持不变
            var anchor = WindowPositionService.ComputeEdgeAnchor(1600, 900, 200, 100, wa);
            var (left, top) = WindowPositionService.ApplyEdgeAnchor(anchor, 100, 200, wa);
            Assert.Equal(120, wa.Right - (left + 100), 6);
            Assert.Equal(80, wa.Bottom - (top + 200), 6);
        }

        [Theory]
        [InlineData(1.0, 80)]
        [InlineData(1.25, 100)]
        [InlineData(1.5, 120)]
        [InlineData(2.0, 160)]
        public void IconPageMetrics_Scale_IsLinear(double scale, double itemSize)
        {
            var cfg = new AppConfig { IconScale = scale };
            var (w, h) = IconPageMetrics.Calculate(cfg, 0);
            Assert.Equal(20 * 2 + 6 * itemSize, w);
            Assert.Equal(20 * 2 + 34 + 6 * itemSize, h);
        }
    }
}
