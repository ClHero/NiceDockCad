using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// IconPage 弹窗的布局度量 —— 网格规格与弹窗尺寸公式的<b>唯一</b>来源。
    /// <para>
    /// 供 <c>UI/IconPage</c>（实际渲染）与 <see cref="LayoutCacheService"/>（后台预计算）共用。
    /// 此前两边各写一份常量与公式，且 <c>LayoutCacheService</c> 那份把行数写死、
    /// 忽略了 iconCount 参数，一旦任一侧调整网格规格就会静默分叉。
    /// </para>
    /// </summary>
    public static class IconPageMetrics
    {
        /// <summary>固定网格列数</summary>
        public const int GridColumns = 6;

        /// <summary>
        /// 固定网格行数。滚动区恒定容纳 6 行，图标超出 6×6 时在区内滚动，
        /// 因此<b>弹窗高度与图标总数无关</b>——不要试图按 iconCount 推算高度。
        /// </summary>
        public const int GridRows = 6;

        /// <summary>单个图标格子的基准边长（DIP，未缩放）</summary>
        public const int ItemBaseSize = 80;

        /// <summary>顶部标题区高度（DIP）</summary>
        public const int HeaderAreaHeight = 34;

        /// <summary>弹窗根容器四周内边距（DIP）</summary>
        public const int RootPadding = 20;

        /// <summary>
        /// 解析有效的图标缩放比例：配置值非法（≤0 / NaN / Infinity）时回退 1.0。
        /// 渲染与预计算都必须经此取缩放，否则非法配置下两处会算出不同尺寸。
        /// </summary>
        public static double ResolveScale(AppConfig config)
            => config.IconScale <= 0 || double.IsNaN(config.IconScale) || double.IsInfinity(config.IconScale)
                ? 1.0
                : config.IconScale;

        /// <summary>
        /// 物理像素 → DIP（WPF 逻辑像素）。
        /// <para>
        /// ★ 弹窗定位链路的<b>唯一</b>换算入口：<c>Visual.PointToScreen</c> 返回物理像素，
        /// 而按钮尺寸 / 弹窗尺寸 / 工作区 / Popup.Offset 全部是 DIP。
        /// 统一在这里换算，杜绝「物理 + DIP」混用（旧实现在 125%/150% 缩放下会偏移越界）。
        /// 缩放非法时退化为原值，保证定位仍可用。
        /// </para>
        /// </summary>
        public static double PhysicalToDip(double physical, double scale)
            => scale > 0 && !double.IsNaN(scale) && !double.IsInfinity(scale)
                ? physical / scale
                : physical;

        /// <summary>
        /// 按当前缩放计算 IconPage 弹窗尺寸（DIP）。
        /// </summary>
        /// <param name="config">应用配置（仅取 <see cref="AppConfig.IconScale"/>）</param>
        /// <param name="scrollBarWidth">
        /// 垂直滚动条宽度。传 <c>SystemParameters.VerticalScrollBarWidth</c> 以与真实渲染一致；
        /// 不要在调用处另填近似常量，否则预计算与实际渲染会产生偏差。
        /// </param>
        public static (double Width, double Height) Calculate(AppConfig config, double scrollBarWidth)
        {
            double itemSize = ItemBaseSize * ResolveScale(config);

            double width = RootPadding * 2 + GridColumns * itemSize + scrollBarWidth;
            double height = RootPadding * 2 + HeaderAreaHeight + GridRows * itemSize;

            return (width, height);
        }
    }
}
