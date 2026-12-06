using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 「整理」紧凑排列规则的纯几何回归。
    /// <para>「整理」已并入「刷新」按钮：每次刷新都会去重 + 按 6 列从左到右、从上到下重排，
    /// 因此槽位规则必须可回归，尤其是一屏（36 个）之后继续排到第 7 行的情形。</para>
    /// </summary>
    public class CompactLayoutTests
    {
        [Fact]
        public void FirstScreen_FillsSixBySix()
        {
            var slots = IconPageMetrics.CompactLayout(36, 6);
            Assert.Equal(36, slots.Length);

            Assert.Equal(0, slots[0].Row);
            Assert.Equal(0, slots[0].Column);
            Assert.Equal(0, slots[5].Row);
            Assert.Equal(5, slots[5].Column);
            Assert.Equal(1, slots[6].Row);
            Assert.Equal(0, slots[6].Column);
            Assert.Equal(5, slots[35].Row);
            Assert.Equal(5, slots[35].Column);
        }

        [Fact]
        public void BeyondFirstScreen_ContinuesToSeventhRow()
        {
            var slots = IconPageMetrics.CompactLayout(39, 6);
            Assert.Equal(39, slots.Length);
            Assert.Equal(6, slots[36].Row);
            Assert.Equal(0, slots[36].Column);
            Assert.Equal(6, slots[38].Row);  // 第 39 个图标
            Assert.Equal(2, slots[38].Column);
        }

        [Fact]
        public void EmptyOrInvalidColumns_ReturnEmptyArray()
        {
            Assert.Empty(IconPageMetrics.CompactLayout(0, 6));
            Assert.Empty(IconPageMetrics.CompactLayout(-1, 6));
            Assert.Empty(IconPageMetrics.CompactLayout(10, 0));
            Assert.Empty(IconPageMetrics.CompactLayout(10, -3));
        }

        [Fact]
        public void CustomColumnCount_IsRespected()
        {
            var slots = IconPageMetrics.CompactLayout(5, 2);
            Assert.Equal(5, slots.Length);
            Assert.Equal(0, slots[0].Row);
            Assert.Equal(0, slots[0].Column);
            Assert.Equal(0, slots[1].Row);
            Assert.Equal(1, slots[1].Column);
            Assert.Equal(1, slots[2].Row);
            Assert.Equal(0, slots[2].Column);
            Assert.Equal(2, slots[4].Row);
            Assert.Equal(0, slots[4].Column);
        }
    }
}
