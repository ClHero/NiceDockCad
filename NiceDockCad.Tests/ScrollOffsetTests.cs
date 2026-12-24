using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// IconPage 滚动位置的纯几何回归。
    /// <para>真实缺陷：图标超过 36 个（6×6 一屏）后，选中 / 右击第 7 行及以后的图标，
    /// FitScrollViewerToSelectedButton 把「内容绝对坐标 top+height」当成「视口高度」，
    /// 480 的视口被撑到 554，ScrollViewer 把 VerticalOffset 从 80 夹到 6，视图弹回顶部。</para>
    /// ★ 全部为纯数值判定，不创建 WPF 控件、不需要 UI 线程。
    /// </summary>
    public class ScrollOffsetTests
    {
        private const double ItemSize = 80;
        private const double Viewport = 6 * ItemSize;   // 480：6 行视口
        private const double Extent = 7 * ItemSize;     // 560：39 个图标 = 7 行内容
        private const double Margin = 4;

        private static double Needed(double top, double height, double offset)
            => IconPageMetrics.RequiredViewportHeight(top, height, offset, Margin);

        [Fact]
        public void IconBeyondFirstScreen_DoesNotGrowViewport()
        {
            // 第 39 个图标：第 7 行第 3 个，top=480；视图已滚到 offset=80 才能看见它。
            const double top = 6 * ItemSize;
            const double height = 70;
            const double offset = Extent - Viewport; // 80

            double needed = Needed(top, height, offset);
            Assert.Equal(474, needed);
            Assert.True(needed <= Viewport, "按视口坐标换算后不应撑大视口");

            // 视口不变 → 滚动位置保持；这正是修复后用户应看到的结果。
            Assert.Equal(80, IconPageMetrics.ClampVerticalOffset(offset, Extent, Viewport));
        }

        [Fact]
        public void OldAbsoluteCoordinateFormula_WouldClampOffsetToTop()
        {
            // 回归证据：旧公式 top+height+4 = 554 撑大视口，可滚动范围只剩 6，
            // offset=80 被夹到 6（≈0）—— 即「滚到最上面」。
            double oldNeeded = 6 * ItemSize + 70 + Margin;
            Assert.Equal(554, oldNeeded);
            Assert.Equal(6, IconPageMetrics.ClampVerticalOffset(80, Extent, oldNeeded));
        }

        [Fact]
        public void IconsOnFirstScreen_AlsoStayWithinViewport()
        {
            // 第 36 个图标（第 6 行，top=400, offset=0）：旧公式 474 < 480，本来就不会触发，
            // 这解释了缺陷为何恰好在「超过 36 个」后才出现。
            Assert.Equal(474, Needed(5 * ItemSize, 70, 0));
            Assert.True(Needed(5 * ItemSize, 70, 0) <= Viewport);
            Assert.True(6 * ItemSize + 70 + Margin > Viewport); // 第 7 行起旧公式越界
        }

        [Fact]
        public void ButtonFullyAboveViewport_NeedsNoExtraHeight()
        {
            // 按钮整体在视口上方时，底部换算为负 → 只需最小余量，不应扩展视口。
            Assert.Equal(Margin, Needed(0, 70, 400));
            Assert.Equal(Margin, Needed(100, 70, 1000));
        }

        [Fact]
        public void LongNameAtViewportBottom_GrowsOnlyByVisiblePart()
        {
            // 选中态完整显示长文件名（按钮高 120）：只按「视口内的那一段」扩展，
            // 而不是把行号一并算进去。
            double needed = Needed(6 * ItemSize, 120, 80);
            Assert.Equal(524, needed);
            Assert.True(needed > Viewport);
            Assert.True(needed < 6 * ItemSize + 120 + Margin); // 远小于旧公式的 604
        }

        [Fact]
        public void ScaledAt150Percent_StillDoesNotGrowViewport()
        {
            // 150% 缩放：itemSize=120、视口=720、7 行内容=840、offset=120。
            const double item = 120;
            const double viewport = 6 * item;
            const double extent = 7 * item;
            const double offset = extent - viewport;

            double needed = Needed(6 * item, 105, offset);
            Assert.Equal(709, needed);
            Assert.True(needed <= viewport);
            Assert.Equal(120, IconPageMetrics.ClampVerticalOffset(offset, extent, viewport));
        }

        [Fact]
        public void ClampVerticalOffset_HandlesBoundaryCases()
        {
            Assert.Equal(0, IconPageMetrics.ClampVerticalOffset(80, 400, 480));  // 内容比视口短
            Assert.Equal(80, IconPageMetrics.ClampVerticalOffset(999, 560, 480)); // 超出上限
            Assert.Equal(0, IconPageMetrics.ClampVerticalOffset(-10, 560, 480));  // 负偏移
            Assert.Equal(0, IconPageMetrics.ClampVerticalOffset(80, 480, 480));   // 刚好一屏
        }

        /// <summary>
        /// 断言：按给定安全视口高度完成布局后，WPF 夹取结果仍等于原滚动位置。
        /// </summary>
        private static void AssertOffsetPreserved(
            double top, double buttonHeight, double offset, double viewport, double extent)
        {
            double target = IconPageMetrics.SafeViewportHeightForSelectedButton(
                top, buttonHeight, offset, viewport, extent, Margin);
            Assert.Equal(offset, IconPageMetrics.ClampVerticalOffset(offset, extent, target));
        }

        [Fact]
        public void ScrolledOneRow_ClickDisplayFirstRow_DoesNotJumpToTop()
        {
            // 40 个图标（7 行，extent=560）、6 行视口=480、向下滚 1 行 offset=80；
            // 显示首行是真实第 2 行（top=80）。即使名称超长（按钮高 600），
            // 视口扩展也必须被截到 extent-offset=480，offset 保持 80，行位置不变。
            AssertOffsetPreserved(ItemSize, 600, ItemSize, Viewport, Extent);
            Assert.Equal(Viewport, IconPageMetrics.SafeViewportHeightForSelectedButton(
                ItemSize, 600, ItemSize, Viewport, Extent, Margin));
        }

        [Fact]
        public void ScrolledOneRow_ClickDisplaySecondToLastRow_DoesNotJump()
        {
            // 同上场景：显示倒数第二行是真实第 6 行（top=400），长名按钮高 600。
            AssertOffsetPreserved(5 * ItemSize, 600, ItemSize, Viewport, Extent);

            // 内容更多（10 行 extent=800）且按钮高度刚好会撑过 extent-offset 时同样不跳。
            AssertOffsetPreserved(5 * ItemSize, 600, ItemSize, Viewport, 10 * ItemSize);
        }

        [Fact]
        public void ScrolledOneRow_LastVisibleRowWithRoom_StillGrowsViewportToShowLongName()
        {
            // 48 个图标（8 行 extent=640），offset=80，显示末行是真实第 7 行（top=480）。
            // 按钮高 110：需要 480+110-80+4=514，未超过上限 extent-offset=560 → 正常撑高且不跳。
            double target = IconPageMetrics.SafeViewportHeightForSelectedButton(
                6 * ItemSize, 110, ItemSize, Viewport, 8 * ItemSize, Margin);
            Assert.Equal(514, target);
            Assert.Equal(ItemSize, IconPageMetrics.ClampVerticalOffset(ItemSize, 8 * ItemSize, target));

            // 若内容只剩 7 行（extent=560），同样按钮会把上限压到 480 → 不撑高、offset 不变。
            AssertOffsetPreserved(6 * ItemSize, 110, ItemSize, Viewport, Extent);
        }

        [Fact]
        public void NotScrolled_KeepsLegacyGrowthBehavior()
        {
            // ≤36 个图标（offset=0）时没有可丢失的滚动位置，长名撑高维持原样。
            double target = IconPageMetrics.SafeViewportHeightForSelectedButton(
                5 * ItemSize, 160, 0, Viewport, Viewport, Margin);
            Assert.Equal(564, target);
            Assert.Equal(0, IconPageMetrics.ClampVerticalOffset(0, Viewport, target));
        }

        [Fact]
        public void ScaledAt150Percent_ScrolledSelectionNeverJumps()
        {
            const double item = 120;
            const double viewport = 6 * item;   // 720
            const double extent = 8 * item;     // 960
            const double offset = item;         // 120

            // 显示首行（真实第 2 行 top=120）、显示倒数第二行（真实第 6 行 top=600）、
            // 显示末行（真实第 7 行 top=720）在超长名称下均不跳动。
            AssertOffsetPreserved(item, 607, offset, viewport, extent);
            AssertOffsetPreserved(5 * item, 607, offset, viewport, extent);
            AssertOffsetPreserved(6 * item, 607, offset, viewport, extent);
        }

        [Fact]
        public void RestoringBaseViewportAfterUserScrolled_NeverClampsCurrentOffset()
        {
            // 7 行内容（1.5 缩放：extent=840）、6 行视口（720）、最大 offset=120。
            // 选中前记录的旧 offset 可能在用户滚动后过期，但「撑高 + 还原高度」两端
            // 都不会夹取当前 offset，因此 RestoreSelectedButton 无需（也不能）写回旧 offset。
            const double item = 120;
            const double viewport = 6 * item;
            const double extent = 7 * item;
            for (double offset = 0; offset <= extent - viewport; offset += 40)
            {
                double target = IconPageMetrics.SafeViewportHeightForSelectedButton(
                    item, 607, offset, viewport, extent, Margin);
                // FitScrollViewerToSelectedButton 只在 Height < target 时才撑高，
                // 因此实际视口 = max(基准视口, target)，绝不会被缩小。
                double grownViewport = Math.Max(viewport, target);
                // 选中时与还原到基准视口后，当前 offset 都不被夹取：
                // 不需要（也不能）记住并写回选中前的旧 offset。
                Assert.Equal(offset, IconPageMetrics.ClampVerticalOffset(offset, extent, grownViewport));
                Assert.Equal(offset, IconPageMetrics.ClampVerticalOffset(offset, extent, viewport));
            }
        }
    }
}
