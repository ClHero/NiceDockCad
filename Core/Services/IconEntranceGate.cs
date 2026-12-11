using System.Collections.Concurrent;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 图标错峰入场（淡入 + 上浮）的闸门：<b>进程级、按页面各一次</b>。
    ///
    /// <para><b>语义（2026-12 与用户确认）</b>：每个页面在本次程序运行中<b>第一次展现</b>时
    /// 播一次入场动画；之后无论是再次打开、刷新整理、增删页面 / 改设置导致主界面重建，
    /// 还是切到别的页面，都不再重播。进程退出即清空。</para>
    ///
    /// <para><b>为什么不能是"全局总共一次"</b>：那样第二个页面起就没有入场效果了，
    /// 用户明确要求"每个页面启动后首次展现都要播"。</para>
    ///
    /// <para><b>★ 关键：必须在"打开"那一刻就消费，而不是等动画真的播完才记</b>。
    /// 上一版在 <c>PlayIconEntranceIfNeeded</c> 里判完 <c>_disposed || !IsOpen</c> 才写标记，
    /// 于是"页面在图标就绪前被重建 / 关闭"时标记根本没写；增删页面会触发
    /// <c>DisposeAllIconPages</c> 全量重建，正好撞上这条路径 ——
    /// 用户看到的就是"没动过的页面又渐显一遍"。
    /// 现在由 <see cref="TryConsume"/> 在打开瞬间原子抢占：抢到即记为已消费，
    /// 后续实例重建、关闭、动画被系统动效跳过，都与这个标记无关。</para>
    ///
    /// <para><b>页面的身份</b>：用 <c>PageMeta.Id</c>（页面 json 里持久化，编辑页面也会保留），
    /// 空 ID 直接判为"不可消费"，避免所有缺 ID 的页面共用一个空键。</para>
    /// </summary>
    public sealed class IconEntranceGate
    {
        /// <summary>进程级唯一实例（生产代码只应使用它）。</summary>
        public static IconEntranceGate Process { get; } = new();

        /// <summary>已消费入场机会的页面 ID（值无意义，只用键）。</summary>
        private readonly ConcurrentDictionary<string, byte> _played =
            new(StringComparer.Ordinal);

        /// <summary>该页面在本次运行中是否已经消费过入场机会。</summary>
        public bool HasPlayed(string pageId)
            => !string.IsNullOrEmpty(pageId) && _played.ContainsKey(pageId);

        /// <summary>
        /// 抢占该页面本次运行的入场机会：<b>只有第一次调用返回 true</b>。
        /// <para>返回 true 表示"由你播放"；false 表示这一页本次启动已经展现过了
        /// （或被别的线程抢先），调用方应按"不播放、直接正常显示"处理。</para>
        /// </summary>
        public bool TryConsume(string pageId)
        {
            if (string.IsNullOrEmpty(pageId)) return false;
            return _played.TryAdd(pageId, 0);
        }

        /// <summary>已消费的页面数量（诊断 / 测试用）。</summary>
        public int PlayedCount => _played.Count;

        /// <summary>清空全部记录。仅供单测使用。</summary>
        public void Clear() => _played.Clear();
    }
}
