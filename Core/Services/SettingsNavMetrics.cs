namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 设置页「左侧锚点导航 ↔ 右侧连续滚动」的同步判定：纯数值，不触碰 WPF 控件，便于单测。
    /// </summary>
    public static class SettingsNavMetrics
    {
        /// <summary>
        /// 视口顶部往下多少 DIP 作为“当前区块”的探针。
        /// 不用 0：区块标题刚露出 1px 就跳会显得很跳；留一点缓冲更跟手。
        /// </summary>
        public const double TopProbeDip = 40;

        /// <summary>触底判定的容差（DIP），容忍 ScrollViewer 的浮点误差。</summary>
        public const double BottomEpsilonDip = 1.0;

        /// <summary>
        /// 由滚动位置推断当前应高亮的区块索引。
        /// <para>
        /// 常规规则：取顶部不高于「视口顶部 + 探针」的最后一个区块。
        /// 触底特例：最后一个区块往往很短，滚到底时它的顶部仍可能低于探针，
        /// 若不特判则永远轮不到它高亮。
        /// </para>
        /// </summary>
        /// <param name="sectionTops">各可见区块相对内容顶部的 Y 偏移，按界面顺序递增。</param>
        /// <param name="verticalOffset">ScrollViewer.VerticalOffset。</param>
        /// <param name="viewportHeight">ScrollViewer.ViewportHeight。</param>
        /// <param name="extentHeight">ScrollViewer.ExtentHeight。</param>
        /// <returns>区块索引；无区块时 -1。</returns>
        public static int ResolveActiveIndex(
            IReadOnlyList<double> sectionTops, double verticalOffset,
            double viewportHeight, double extentHeight)
        {
            if (sectionTops == null || sectionTops.Count == 0) return -1;

            double offset = double.IsFinite(verticalOffset) ? verticalOffset : 0;
            double probe = offset + TopProbeDip;

            int active = 0;
            for (int i = 0; i < sectionTops.Count; i++)
            {
                if (sectionTops[i] <= probe) active = i;
                else break; // 约定按界面顺序递增，后面的只会更大
            }

            double viewport = double.IsFinite(viewportHeight) ? viewportHeight : 0;
            double extent = double.IsFinite(extentHeight) ? extentHeight : 0;
            // extent=0 代表布局尚未完成（非有限值兜底也为 0），此时不能当作触底，
            // 否则刚打开设置就会错误高亮最后一个区块。
            if (extent > 0 && extent - viewport - offset <= BottomEpsilonDip)
                active = sectionTops.Count - 1;

            return active;
        }
    }
}
