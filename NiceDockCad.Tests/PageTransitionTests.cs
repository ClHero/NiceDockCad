using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 页面切换动画（方案 B · 双实例交叉过渡）的纯规则回归。
    /// <para>覆盖两类决策：① 什么时候可以滑动、什么时候必须降级为淡入淡出；
    /// ② 滑动起点如何按两页尺寸差居中对齐。全部不创建 WPF 控件、不需要 UI 线程。</para>
    /// </summary>
    public class PageTransitionTests
    {
        private const int Top = 0, Bottom = 1, Left = 2, Right = 3;
        private const double MaxDistance = 1400;

        #region 降级判定
        [Fact]
        public void SamePlacement_SameWorkArea_Slides()
            => Assert.True(IconPageMetrics.CanSlideBetween(Top, Top, true, 180, MaxDistance));

        [Fact]
        public void PlacementFlipped_DegradesToFade()
            => Assert.False(IconPageMetrics.CanSlideBetween(Top, Bottom, true, 180, MaxDistance));

        [Fact]
        public void LeftRightFlipped_DegradesToFade()
            => Assert.False(IconPageMetrics.CanSlideBetween(Left, Right, true, 180, MaxDistance));

        [Fact]
        public void DifferentWorkArea_CrossMonitor_DegradesToFade()
            => Assert.False(IconPageMetrics.CanSlideBetween(Top, Top, false, 180, MaxDistance));

        [Fact]
        public void ZeroDistance_NoAnimationNeeded()
            => Assert.False(IconPageMetrics.CanSlideBetween(Top, Top, true, 0, MaxDistance));

        [Fact]
        public void TooFar_DegradesToFade()
            => Assert.False(IconPageMetrics.CanSlideBetween(Top, Top, true, 2000, MaxDistance));

        [Fact]
        public void ExactlyMaxDistance_StillSlides()
            => Assert.True(IconPageMetrics.CanSlideBetween(Top, Top, true, MaxDistance, MaxDistance));

        [Fact]
        public void DisabledByNonPositiveMaxDistance()
            => Assert.False(IconPageMetrics.CanSlideBetween(Top, Top, true, 100, 0));

        [Fact]
        public void UnresolvedPlacement_DegradesToFade()
            => Assert.False(IconPageMetrics.CanSlideBetween(-1, -1, true, 100, MaxDistance));

        [Fact]
        public void NanDistance_DegradesToFade()
            => Assert.False(IconPageMetrics.CanSlideBetween(Top, Top, true, double.NaN, MaxDistance));
        #endregion

        #region 滑动起点几何
        [Fact]
        public void SameSize_StartsAtOldPageOrigin()
        {
            var (left, top) = IconPageMetrics.SlideStartOffset(100, 200, 500, 500, 500, 500);
            Assert.Equal(100, left);
            Assert.Equal(200, top);
        }

        [Fact]
        public void SmallerNewPage_StartsCenteredInsideOldPage()
        {
            var (left, top) = IconPageMetrics.SlideStartOffset(100, 200, 500, 500, 400, 300);
            Assert.Equal(150, left);
            Assert.Equal(300, top);
        }

        [Fact]
        public void LargerNewPage_StartsOutsideOldPage()
        {
            var (left, top) = IconPageMetrics.SlideStartOffset(100, 200, 400, 300, 500, 500);
            Assert.Equal(50, left);
            Assert.Equal(100, top);
        }

        [Fact]
        public void OnlyWidthDiffers_VerticalOriginUnchanged()
        {
            var (left, top) = IconPageMetrics.SlideStartOffset(-20, 0, 600, 500, 500, 500);
            Assert.Equal(30, left);
            Assert.Equal(0, top);
        }
        #endregion

        #region 配置开关的草稿 / 恢复默认
        [Fact]
        public void CloneCarriesTransitionSwitch()
        {
            var live = new AppConfig { EnablePageTransition = false };
            Assert.False(live.Clone().EnablePageTransition);
        }

        [Fact]
        public void ApplySettingsFromCarriesTransitionSwitch()
        {
            var live = new AppConfig { EnablePageTransition = false };
            var draft = new AppConfig { EnablePageTransition = true };
            live.ApplySettingsFrom(draft);
            Assert.True(live.EnablePageTransition);
        }

        [Fact]
        public void ResetDefaultsTurnsTransitionBackOn()
        {
            var config = new AppConfig { EnablePageTransition = false };
            config.ResetSettingsToDefaults();
            Assert.True(config.EnablePageTransition);
        }
        #endregion
    }
}
