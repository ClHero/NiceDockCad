using NiceDockCad.Config;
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

        [Theory]
        // 拖 P1(0)：邻居 [P2,P3,P4] 槽位 [80,160,240]，首对连续 → 80
        [InlineData(0, 80)]
        // 拖 P2(1)：邻居 [P1,P3,P4] 槽位 [0,160,240]，首对被隔开(0→2)须跳过，P3/P4 连续 → 80
        [InlineData(1, 80)]
        // 拖 P3(2)：邻居 [P1,P2,P4] 槽位 [0,80,240]，首对连续 → 80
        [InlineData(2, 80)]
        // 拖 P4(3)：邻居 [P1,P2,P3] 槽位 [0,80,160]，首对连续 → 80
        [InlineData(3, 80)]
        public void ReflowStep_IsOneSlot_ForEveryDragSource(int fromIndex, double expected)
        {
            // 4 个按钮 + 间距 20 → 每格 80；被拖项移除后邻居序列少一项。
            double[] all = { 0, 80, 160, 240 };
            var neighbors = new System.Collections.Generic.List<double>();
            for (int i = 0; i < all.Length; i++)
                if (i != fromIndex) neighbors.Add(all[i]);

            Assert.Equal(expected, DockMetrics.ResolveReflowStep(neighbors, fromIndex, 60, 20), 6);
        }

        [Fact]
        public void ReflowStep_SkipsGapCreatedByDraggedItem()
        {
            // 回归用例：拖 P2 时 [P1,P3,P4]=[0,160,240]，旧算法直接取首对得 160（两个身位）→ 重叠。
            var neighbors = new System.Collections.Generic.List<double> { 0, 160, 240 };
            double step = DockMetrics.ResolveReflowStep(neighbors, 1, 60, 20);
            Assert.Equal(80, step, 6);
            Assert.True(step < 160, "步长必须是一个身位，不能跨过被拖项取到两格");
        }

        [Fact]
        public void ReflowStep_FallsBackToSizePlusSpacing()
        {
            // 只有一个邻居：没有可比较的一对，回退「按钮宽 + 间距」。
            var one = new System.Collections.Generic.List<double> { 0 };
            Assert.Equal(80, DockMetrics.ResolveReflowStep(one, 0, 60, 20), 6);
            // 空 / null 同样回退。
            Assert.Equal(80, DockMetrics.ResolveReflowStep(
                new System.Collections.Generic.List<double>(), 1, 60, 20), 6);
            Assert.Equal(80, DockMetrics.ResolveReflowStep(null!, 1, 60, 20), 6);
        }

        [Fact]
        public void ReflowStep_InvalidSpacing_FallsBackToSize()
        {
            var neighbors = new System.Collections.Generic.List<double> { 0 };
            Assert.Equal(60, DockMetrics.ResolveReflowStep(neighbors, 0, 60, double.NaN), 6);
            Assert.Equal(60, DockMetrics.ResolveReflowStep(neighbors, 0, 60, -10), 6);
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

        [Fact]
        public void EntranceDelay_IncreasesWithoutNegative()
        {
            Assert.Equal(0, DockMetrics.EntranceDelay(0), 6);
            Assert.Equal(DockMetrics.EntranceStaggerSeconds, DockMetrics.EntranceDelay(1), 6);
            Assert.Equal(3 * DockMetrics.EntranceStaggerSeconds, DockMetrics.EntranceDelay(3), 6);
            // 负索引不得产生负延迟（动画库会抛异常）
            Assert.Equal(0, DockMetrics.EntranceDelay(-2), 6);
        }

        [Fact]
        public void VisibilitySlideOffset_ComesFromLayoutOuterSide()
        {
            var bottom = DockMetrics.VisibilitySlideOffset(LayoutMode.Bottom);
            Assert.Equal(0, bottom.Dx);
            Assert.True(bottom.Dy > 0, "底部停靠：从下方滑入");

            var top = DockMetrics.VisibilitySlideOffset(LayoutMode.Top);
            Assert.Equal(0, top.Dx);
            Assert.True(top.Dy < 0, "顶部停靠：从上方滑入");

            var left = DockMetrics.VisibilitySlideOffset(LayoutMode.Left);
            Assert.True(left.Dx < 0);
            Assert.Equal(0, left.Dy);

            var right = DockMetrics.VisibilitySlideOffset(LayoutMode.Right);
            Assert.True(right.Dx > 0);
            Assert.Equal(0, right.Dy);
        }

        [Fact]
        public void AnimationConfig_DefaultOn_AndCopiedToLive()
        {
            var defaults = new Config.AppConfig();
            Assert.True(defaults.EnableAnimations);
            Assert.Equal(Config.DockAnimationKind.Sweep, defaults.ActiveDockAnimation);

            var draft = new Config.AppConfig
            {
                EnableAnimations = false,
                ActiveDockAnimation = Config.DockAnimationKind.Stardust
            };
            var live = new Config.AppConfig();
            live.ApplySettingsFrom(draft);
            Assert.False(live.EnableAnimations);
            Assert.Equal(Config.DockAnimationKind.Stardust, live.ActiveDockAnimation);
        }

        [Fact]
        public void StardustPosition_IsDeterministicAndInsidePanel()
        {
            int count = DockMetrics.StardustCount;
            for (int i = 0; i < count; i++)
            {
                var (nx, ny) = DockMetrics.StardustPosition(i, count);
                Assert.InRange(nx, 0.1, 0.9);
                Assert.InRange(ny, 0.1, 0.9);
                Assert.Equal((nx, ny), DockMetrics.StardustPosition(i, count)); // 确定性：无随机数
            }
        }

        [Fact]
        public void StardustDelay_StrictlyIncreases()
        {
            Assert.Equal(0, DockMetrics.StardustDelay(0));
            Assert.True(DockMetrics.StardustDelay(3) > DockMetrics.StardustDelay(2));
            Assert.Equal(0, DockMetrics.StardustDelay(-1)); // 负索引兜底
        }

        [Fact]
        public void StardustRandomPositions_AreReproducibleAndInsidePanel()
        {
            const int seed = 20261211;
            var a = DockMetrics.StardustRandomPositions(DockMetrics.StardustCount, seed);
            var b = DockMetrics.StardustRandomPositions(DockMetrics.StardustCount, seed);

            Assert.Equal(DockMetrics.StardustCount, a.Length);
            for (int i = 0; i < a.Length; i++)
            {
                Assert.InRange(a[i].Nx, DockMetrics.StardustRandomMargin, 1 - DockMetrics.StardustRandomMargin);
                Assert.InRange(a[i].Ny, DockMetrics.StardustRandomMargin, 1 - DockMetrics.StardustRandomMargin);
                Assert.Equal(a[i], b[i]); // 同种子必须可复现
            }
        }

        [Fact]
        public void StardustRandomPositions_DifferentSeeds_Differ()
        {
            var a = DockMetrics.StardustRandomPositions(18, 1);
            var b = DockMetrics.StardustRandomPositions(18, 2);

            // 至少要有若干点位置不同——用户要求每次显示位置随机且不同。
            int changed = 0;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) changed++;
            Assert.True(changed >= a.Length / 2, $"只变了 {changed} 个点，随机性不足");
        }

        [Fact]
        public void Stardust_RenderMetricsAreFasterAndDenser()
        {
            Assert.Equal(18, DockMetrics.StardustCount);
            Assert.True(DockMetrics.StardustTwinkleSeconds < 1.5, "明灭周期必须明显快于旧的 2.8 秒");
        }

        [Fact]
        public void AuroraBounds_BothEndsOutsideClip()
        {
            var (from, to) = DockMetrics.AuroraBounds(500, 120);
            Assert.True(from < 0);
            Assert.True(to > 500);
        }

        [Fact]
        public void PointerProbeInterval_IsFasterWhilePaused()
        {
            int paused = DockMetrics.PointerProbeIntervalMs(true);
            int active = DockMetrics.PointerProbeIntervalMs(false);

            Assert.Equal(DockMetrics.PointerProbePausedMs, paused);
            Assert.Equal(DockMetrics.PointerProbeActiveMs, active);
            Assert.True(paused < active, "停帧时必须用更短的周期，才能快速接上动画");
            // 停帧周期要明显短于一次"离开满 5 秒"的判定窗口，否则恢复延迟会变成肉眼可见的顿挫。
            Assert.True(paused <= 150, "停帧周期应 ≤150ms，恢复延迟才不明显");
            Assert.True(active <= 700, "播放中周期也不应太长，离开后要能及时停帧");
        }

        [Theory]
        [InlineData(90)]
        [InlineData(64)]
        [InlineData(120)]
        public void StardustDiameter_NeverExceedsHostHeight(double hostHeight)
        {
            // 含光晕的外接直径也不能超过宿主高度，否则会被圆角裁剪出硬边。
            for (int i = 0; i <= 100; i++)
            {
                double size = DockMetrics.StardustDiameter(hostHeight, i / 100.0);
                Assert.True(size >= DockMetrics.StardustMinDiameter, "直径不应小于最小核心");
                Assert.True(size * DockMetrics.StardustHaloScale <= hostHeight + 0.001,
                    $"光晕外径 {size * DockMetrics.StardustHaloScale} 超过了宿主高度 {hostHeight}");
            }
        }

        [Fact]
        public void StardustDiameter_IsSkewedSmall_ButHasVariation()
        {
            // 视觉要求：多数是小点、偶尔一颗明显大的，不能"每个都一样大"。
            double small = DockMetrics.StardustDiameter(90, 0.3);
            double medium = DockMetrics.StardustDiameter(90, 0.7);
            double large = DockMetrics.StardustDiameter(90, 1.0);

            Assert.True(small < medium && medium < large, "直径必须随 roll 单调递增");
            // roll=0.7 仍应落在最大值的 70% 以内（次方压偏：多数偏小、少数明显大）
            Assert.True(medium < large * 0.70, "中段应仍然偏小（次方压偏）");
            Assert.True(large / small > 3.0, "最大与最小必须拉开差距，否则又是一堆同样大小的圆");
        }

        [Theory]
        [InlineData(0, double.NaN)]
        [InlineData(90, -5)]
        [InlineData(0, 2)]
        public void StardustDiameter_HandlesInvalidInput(double hostHeight, double roll)
        {
            double size = DockMetrics.StardustDiameter(hostHeight, roll);
            Assert.True(double.IsFinite(size) && size >= DockMetrics.StardustMinDiameter);
        }
    }
}
