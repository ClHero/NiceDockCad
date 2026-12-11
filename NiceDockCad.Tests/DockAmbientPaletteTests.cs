using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 主界面背景动画的调色板与节奏回归：
    /// 浅色主题下颜色不能被白底吃掉；扫描光线要边走边变色；星尘换位不能打断自身动画。
    /// </summary>
    public class DockAmbientPaletteTests
    {
        [Fact]
        public void PaletteColors_AreMidToneAndOpaque()
        {
            Assert.True(DockAmbientPalette.Colors.Length >= 4);
            foreach (var c in DockAmbientPalette.Colors)
            {
                Assert.Equal((byte)255, c.A);
                // 至少一个通道足够深（浅色底上可见），至少一个通道足够亮（深色底上可见）。
                Assert.True(Math.Max(c.R, Math.Max(c.G, c.B)) >= 0x90,
                    $"颜色 #{c.R:X2}{c.G:X2}{c.B:X2} 在深色主题下太暗");
                Assert.True(Math.Min(c.R, Math.Min(c.G, c.B)) <= 0x80,
                    $"颜色 #{c.R:X2}{c.G:X2}{c.B:X2} 在浅色主题下太淡");
            }
        }

        [Fact]
        public void PaletteAt_WrapsAndIsDeterministic()
        {
            int n = DockAmbientPalette.Colors.Length;
            Assert.Equal(DockAmbientPalette.At(0), DockAmbientPalette.At(n));
            Assert.Equal(DockAmbientPalette.At(1), DockAmbientPalette.At(1 - n));
            Assert.Equal(DockAmbientPalette.Colors[2], DockAmbientPalette.At(2));
        }

        [Fact]
        public void SweepColorCycle_IsFasterThanTravel()
        {
            Assert.True(DockMetrics.SweepColorCycleSeconds > 0);
            Assert.True(DockMetrics.SweepColorCycleSeconds < DockMetrics.SweepDurationSeconds,
                "换色周期必须短于前进周期，才能表现为边走边变色");
        }

        [Fact]
        public void StardustCycleSeconds_TracksJitterAndHandlesNonFinite()
        {
            Assert.Equal(0.77, DockMetrics.StardustCycleSeconds(DockMetrics.StardustTwinkleJitterMin), 6);
            Assert.Equal(1.43, DockMetrics.StardustCycleSeconds(DockMetrics.StardustTwinkleJitterMax), 6);
            Assert.Equal(DockMetrics.StardustTwinkleSeconds, DockMetrics.StardustCycleSeconds(double.NaN), 6);
        }

        [Fact]
        public void StardustRelocate_OnlyWhenFullyInvisible()
        {
            // 用户明确否定的观感：光点最亮时移动到别处再渐隐。
            Assert.True(DockMetrics.StardustCanRelocate(0));
            Assert.True(DockMetrics.StardustCanRelocate(0.0005));
            Assert.False(DockMetrics.StardustCanRelocate(0.2));
            Assert.False(DockMetrics.StardustCanRelocate(0.95));  // 最亮时禁止换位
            Assert.False(DockMetrics.StardustCanRelocate(double.NaN));
        }
    }
}
