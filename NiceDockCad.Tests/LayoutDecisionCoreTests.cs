using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using System.Windows;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 布局决策纯计算核心的回归测试（不需要 Window / Win32 / UI 线程）。
    /// 锁定 #19 的「四边取最近 + 当前边滞回」行为，防止角落翻转问题回归。
    /// </summary>
    public class LayoutDecisionCoreTests
    {
        private static readonly Rect Wa = new(0, 0, 1920, 1080);
        private const double W = 200;
        private const double H = 100;

        private static (LayoutMode Mode, Orientation Orientation, PlacementMode Placement) Decide(
            double left, double top, LayoutMode current,
            bool ol = true, bool or = true, bool ot = true, bool ob = true)
            => LayoutDecisionService.DecideLayoutCore(left, top, W, H, Wa, current, ol, or, ot, ob);

        [Theory]
        [InlineData(10, 500, LayoutMode.Center, LayoutMode.Left, Orientation.Vertical, PlacementMode.Right)]
        [InlineData(1700, 500, LayoutMode.Center, LayoutMode.Right, Orientation.Vertical, PlacementMode.Left)]
        [InlineData(900, 10, LayoutMode.Center, LayoutMode.Top, Orientation.Horizontal, PlacementMode.Bottom)]
        [InlineData(900, 950, LayoutMode.Center, LayoutMode.Bottom, Orientation.Horizontal, PlacementMode.Top)]
        public void Decide_SingleEdge_ReturnsExpected(
            double left, double top, LayoutMode current,
            LayoutMode expectedMode, Orientation expectedOrientation, PlacementMode expectedPlacement)
        {
            var r = Decide(left, top, current);
            Assert.Equal(expectedMode, r.Mode);
            Assert.Equal(expectedOrientation, r.Orientation);
            Assert.Equal(expectedPlacement, r.Placement);
        }

        [Fact]
        public void Decide_Center_KeepsCurrentOrientationAndPlacement()
        {
            var r = Decide(860, 490, LayoutMode.Left);
            Assert.Equal(LayoutMode.Center, r.Mode);
            Assert.Equal(Orientation.Vertical, r.Orientation);
            Assert.Equal(PlacementMode.Right, r.Placement);

            var r2 = Decide(860, 490, LayoutMode.Bottom);
            Assert.Equal(Orientation.Horizontal, r2.Orientation);
            Assert.Equal(PlacementMode.Top, r2.Placement);
        }

        [Fact]
        public void Decide_Corner_PicksNearestEdge()
        {
            // 左下角：左距离 10，下距离 30 → 取左（旧实现顺序命中也是左，但这里是「比较后」的结果）
            Assert.Equal(LayoutMode.Left, Decide(10, 950, LayoutMode.Center).Mode);
            // 右下角：右距离 10，下距离 20 → 取右
            Assert.Equal(LayoutMode.Right, Decide(1710, 960, LayoutMode.Center).Mode);
            // 左上角：上距离 5，左距离 40 → 取上（旧实现会无条件判左）
            Assert.Equal(LayoutMode.Top, Decide(40, 5, LayoutMode.Center).Mode);
        }

        [Fact]
        public void Decide_Corner_HysteresisKeepsCurrentEdge()
        {
            // 左距离 30、下距离 25：无滞回时取下；当前为 Left 时 30*0.8=24 < 25 → 保持左
            Assert.Equal(LayoutMode.Bottom, Decide(30, 955, LayoutMode.Center).Mode);
            Assert.Equal(LayoutMode.Left, Decide(30, 955, LayoutMode.Left).Mode);
        }

        [Fact]
        public void Decide_ExitThreshold_UsesHysteresis()
        {
            // 距离 70 > 进入阈值 50，但 < 退出阈值 80：已在左边缘则保持，否则不吸附
            Assert.Equal(LayoutMode.Left, Decide(70, 500, LayoutMode.Left).Mode);
            Assert.Equal(LayoutMode.Center, Decide(70, 500, LayoutMode.Center).Mode);
        }

        [Fact]
        public void Decide_SeamEdge_DisabledWhenNotOuter()
        {
            var r = Decide(10, 500, LayoutMode.Left, ol: false);
            Assert.Equal(LayoutMode.Center, r.Mode);
            Assert.Equal(Orientation.Vertical, r.Orientation); // 保持当前排列方向
        }

        [Fact]
        public void GetDefaultPosition_IsBottomCentered()
        {
            var svc = new LayoutDecisionService();
            var (left, top) = svc.GetDefaultPosition(W, H, Wa);
            Assert.Equal((1920 - W) / 2, left);
            Assert.Equal(1080 - H - 20, top);
        }
    }
}
