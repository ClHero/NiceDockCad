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

        #region 单框架过渡（旧页残影 / 起始不透明度）
        /// <summary>
        /// 滑入路径必须全程 100% 不透明：旧页已在同一帧隐藏，任何半透明起点都会
        /// 透出桌面背景，形成「框架闪一下」；这也是旧页残影被彻底消除的前提。
        /// </summary>
        [Fact]
        public void SlideStartsFullyOpaque()
            => Assert.Equal(1.0, IconPageMetrics.TransitionStartOpacity(true));

        /// <summary>降级路径（方向翻转 / 跨屏 / 超距）无位移可做，只能 0→1 纯淡入。</summary>
        [Fact]
        public void FadeInStartsTransparent()
            => Assert.Equal(0.0, IconPageMetrics.TransitionStartOpacity(false));

        /// <summary>滑入时长为正（确实有动画，不是硬切）。</summary>
        [Fact]
        public void SlideDurationIsPositive()
            => Assert.True(IconPageTransitionService.SlideDuration > TimeSpan.Zero);

        /// <summary>
        /// 旧页关闭时的视觉清理必须保持全透明：摘动画后 DP 会回落到本地值，
        /// 若本地值恢复成 1.0，窗口销毁前可能「回闪」一下。
        /// </summary>
        [Fact]
        public void OldPageCleanupKeepsPageTransparent()
            => Assert.Equal(0.0, IconPageMetrics.TransitionEndOpacity(true));

        /// <summary>新页收尾 / 中止 / 下次打开时恢复正常不透明。</summary>
        [Fact]
        public void NormalCleanupRestoresOpaquePage()
            => Assert.Equal(1.0, IconPageMetrics.TransitionEndOpacity(false));
        #endregion

        #region 动画配置的草稿 / 恢复默认（页面过渡已改为恒开，仅背景动画保留配置）
        [Fact]
        public void DefaultBackgroundAnimationIsSweep()
        {
            // 旧配置没有本字段时反序列化得到 0 = Sweep，历史行为不变
            Assert.Equal(0, (int)DockAnimationKind.Sweep);
            Assert.Equal(DockAnimationKind.Sweep, new AppConfig().ActiveDockAnimation);
        }

        [Fact]
        public void CloneCarriesBackgroundAnimationChoice()
        {
            var live = new AppConfig { ActiveDockAnimation = DockAnimationKind.Stardust };
            Assert.Equal(DockAnimationKind.Stardust, live.Clone().ActiveDockAnimation);
        }

        [Fact]
        public void ApplySettingsFromCarriesBackgroundAnimationChoice()
        {
            var live = new AppConfig { ActiveDockAnimation = DockAnimationKind.Sweep };
            var draft = new AppConfig { ActiveDockAnimation = DockAnimationKind.Aurora };
            live.ApplySettingsFrom(draft);
            Assert.Equal(DockAnimationKind.Aurora, live.ActiveDockAnimation);
        }

        [Fact]
        public void ResetDefaultsRestoresSweepAnimation()
        {
            var config = new AppConfig { ActiveDockAnimation = DockAnimationKind.FlowingGradient };
            config.ResetSettingsToDefaults();
            Assert.Equal(DockAnimationKind.Sweep, config.ActiveDockAnimation);
        }
        #endregion
    }
}
