using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// IconPage「主界面按钮 ↔ 弹窗」过渡黑区的纯几何回归。
    /// <para>两个真实缺陷：① 黑区曾被 50ms 关闭倒计时误判为「鼠标已离开」；
    /// ② 走廊若按完整包围盒算，鼠标横向划过一排页面按钮时旧弹窗不关，叠出多层。</para>
    /// ★ 全部为纯数值判定，不创建 WPF 控件、不读光标、不需要 UI 线程。
    /// </summary>
    public class HoverTransitZoneTests
    {
        // 典型「向上弹出」布局：弹窗在上方，页面按钮在下方，中间 20 DIP 黑区。
        private const double PopupLeft = 100, PopupTop = 100, PopupRight = 600, PopupBottom = 600;
        private const double ButtonLeft = 300, ButtonTop = 620, ButtonRight = 360, ButtonBottom = 680;
        private const double Margin = 4;

        private static bool InZone(double x, double y, double margin = Margin)
            => IconPageMetrics.IsInTransitZone(
                PopupLeft, PopupTop, PopupRight, PopupBottom,
                ButtonLeft, ButtonTop, ButtonRight, ButtonBottom,
                x, y, margin);

        [Fact]
        public void GapBetweenPopupAndButton_IsInside()
        {
            // 光标正走在 PopupGap 黑区里：修复前会被当作「已离开」而关掉弹窗。
            Assert.True(InZone(320, 610));
            Assert.True(InZone(150, 615));  // 斜着走、落在按钮宽度之外也算过渡
            Assert.True(InZone(580, 605));
        }

        [Fact]
        public void InsidePopupOrButton_IsOutside()
        {
            // 两个本体由 IsMouseOver / _popupHasMouse 负责，走廊判定必须排除，
            // 否则鼠标仍在按钮条上就会被误判成「正在走向弹窗」而迟迟不关。
            Assert.False(InZone(200, 200));  // 弹窗内
            Assert.False(InZone(330, 650)); // 页面按钮内
        }

        [Fact]
        public void MouseOnButtonRow_IsOutside()
        {
            // ★ 多层叠加的回归用例：从按钮 A 横向划到按钮 B，A 必须立刻关。
            Assert.False(InZone(420, 640));  // 同一排、另一个按钮的位置
            Assert.False(InZone(320, 625));  // 刚离开按钮向下一点
            Assert.False(InZone(320, 660));
        }

        [Fact]
        public void OutsideGap_IsOutside()
        {
            Assert.False(InZone(50, 610));   // 水平已离开包围盒
            Assert.False(InZone(320, 700));  // 按钮下方远处
            Assert.False(InZone(700, 610));
            Assert.False(InZone(320, 300));  // 弹窗内部、远离黑区
        }

        [Fact]
        public void MarginExpandsGapByExactAmount()
        {
            Assert.True(InZone(96, 610));      // 左边界含容差
            Assert.False(InZone(95.9, 610));
            Assert.True(InZone(604, 610));     // 右边界含容差
            Assert.False(InZone(604.1, 610));
            Assert.True(InZone(320, 624));     // 下边界含容差
            Assert.False(InZone(320, 624.1));
            Assert.True(InZone(320, 596));     // 上边界含容差
            Assert.False(InZone(320, 595.9));
        }

        [Fact]
        public void ZeroMargin_UsesExactGap()
        {
            Assert.True(InZone(320, 600, 0));   // 弹窗下沿
            Assert.False(InZone(320, 599, 0));
            Assert.True(InZone(320, 620, 0));   // 按钮上沿
            Assert.False(InZone(320, 621, 0));
        }

        [Fact]
        public void WorksForHorizontalPlacementToo()
        {
            // 弹窗在左、按钮在右：走廊变成水平方向。
            Assert.True(IconPageMetrics.IsInTransitZone(
                100, 100, 400, 400,      // popup
                420, 220, 480, 280,      // button
                410, 250, Margin));       // gap 中点
            Assert.False(IconPageMetrics.IsInTransitZone(
                100, 100, 400, 400, 420, 220, 480, 280,
                450, 250, Margin));       // 按钮本体
        }

        [Fact]
        public void WorksForBottomPlacement()
        {
            // 按钮在上、弹窗在下（向下弹出）。
            Assert.True(IconPageMetrics.IsInTransitZone(
                100, 300, 600, 800,      // popup
                300, 100, 360, 160,      // button
                320, 200, Margin));       // 垂直黑区
            Assert.False(IconPageMetrics.IsInTransitZone(
                100, 300, 600, 800, 300, 100, 360, 160,
                320, 500, Margin));       // 弹窗本体
        }

        [Fact]
        public void OverlappingRects_NeedNoGrace()
        {
            // 两矩形重叠（边界钳制后的极端情况）→ 没有真空带，直接不宽限。
            Assert.False(IconPageMetrics.IsInTransitZone(
                100, 100, 600, 600, 300, 550, 360, 610,
                320, 580, Margin));
        }

        [Fact]
        public void PhysicalPixelsAreConvertedToDipBeforeJudgement()
        {
            // 150% DPI：物理 (480, 915) 对应 DIP (320, 610)，正落在黑区。
            const double scale = 1.5;
            double x = IconPageMetrics.PhysicalToDip(480, scale);
            double y = IconPageMetrics.PhysicalToDip(915, scale);
            Assert.True(InZone(x, y));

            // 若误把物理像素当 DIP 直接判定，就会落到黑区之外。
            Assert.False(InZone(480, 915));
        }
    }
}
