using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 图标入场闸门的回归测试。语义是【每个页面，本次启动第一次展现时播一次】。
    ///
    /// <para>两次踩坑记录：
    /// ① 状态存在 IconPage 实例字段 → 主界面重建（改设置/增删页面）销毁实例后丢失，看过的页面重播；
    /// ② 状态虽挪到进程级按 PageId 记，但<b>记账条件是"动画真的播了"</b> ——
    ///    页面在图标就绪前被重建/关闭就漏记，增删页面触发的全量重建恰好撞上这条路径，
    ///    于是"没动过的页面又渐显一遍"。
    /// 现在改为：<b>打开瞬间</b>由 <see cref="IconEntranceGate.TryConsume"/> 原子抢占并记账，
    /// 动画是否真的播出去不再影响记账结果。</para>
    ///
    /// <para>用例各自 new 独立闸门实例，不碰静态 <see cref="IconEntranceGate.Process"/>。</para>
    /// </summary>
    public class IconEntranceGateTests
    {
        [Fact]
        public void FirstOpen_Consumes_SecondOpenDoesNot()
        {
            var gate = new IconEntranceGate();

            Assert.False(gate.HasPlayed("page_a"));
            Assert.True(gate.TryConsume("page_a"));    // 首次展现：由它播
            Assert.True(gate.HasPlayed("page_a"));
            Assert.False(gate.TryConsume("page_a"));   // 同页再打开：不播
        }

        /// <summary>
        /// ★ 核心回归：增删页面会全量重建 IconPage 实例。重建后同一页面再打开，
        /// 必须还能记住"这一页本次启动已经展现过"。
        /// </summary>
        [Fact]
        public void PageStaysMarked_AfterInstanceRebuild()
        {
            var gate = new IconEntranceGate();

            // 实例 1：打开 → 消费
            Assert.True(gate.TryConsume("page_desc"));

            // 模拟 DisposeAllIconPages + 重建：新实例只查同一个闸门
            Assert.True(gate.HasPlayed("page_desc"));
            Assert.False(gate.TryConsume("page_desc"));
        }

        [Fact]
        public void ConsumingOnePage_DoesNotAffectAnother()
        {
            // 每个页面各播一次，不是全局总共一次
            var gate = new IconEntranceGate();

            Assert.True(gate.TryConsume("page_a"));
            Assert.True(gate.TryConsume("page_b"));
            Assert.True(gate.TryConsume("page_c"));

            Assert.False(gate.TryConsume("page_a"));
            Assert.False(gate.TryConsume("page_b"));
            Assert.Equal(3, gate.PlayedCount);
        }

        [Fact]
        public void PlayedCount_TracksDistinctPages()
        {
            var gate = new IconEntranceGate();

            gate.TryConsume("page_a");
            gate.TryConsume("page_a");
            gate.TryConsume("page_b");

            Assert.Equal(2, gate.PlayedCount);
        }

        [Theory]
        [InlineData("")]
        [InlineData(null)]
        public void EmptyPageId_IsNeverConsumable(string? pageId)
        {
            // 缺 ID 的页面不能共用一个空键，否则第一个缺 ID 的页面会把其它页面的机会吃掉
            var gate = new IconEntranceGate();
            Assert.False(gate.TryConsume(pageId!));
            Assert.False(gate.HasPlayed(pageId!));
            Assert.Equal(0, gate.PlayedCount);
        }

        [Fact]
        public void Clear_AllowsPlayingAgain()
        {
            var gate = new IconEntranceGate();

            Assert.True(gate.TryConsume("page_a"));
            gate.Clear();
            Assert.False(gate.HasPlayed("page_a"));
            Assert.True(gate.TryConsume("page_a"));
        }

        /// <summary>启动时多个实例可能并发走到消费点，同一页只能有一路拿到机会。</summary>
        [Fact]
        public void TryConsume_IsAtomic_OneWinnerPerPage()
        {
            var gate = new IconEntranceGate();
            int winners = 0;
            var start = new ManualResetEventSlim(false);

            var threads = Enumerable.Range(0, 16).Select(_ => new Thread(() =>
            {
                start.Wait();
                if (gate.TryConsume("page_race")) Interlocked.Increment(ref winners);
            })).ToList();

            foreach (var t in threads) t.Start();
            start.Set();
            foreach (var t in threads) t.Join();

            Assert.Equal(1, winners);
            Assert.Equal(1, gate.PlayedCount);
        }

        [Fact]
        public void ProcessGate_IsSharedSingleton()
        {
            Assert.Same(IconEntranceGate.Process, IconEntranceGate.Process);
        }
    }
}
