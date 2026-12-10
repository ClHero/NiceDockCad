namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主 Dock 视觉度量：图标留白、同心圆角、悬停缩放的唯一来源。
    /// <para>
    /// 与 <see cref="IconPageMetrics"/>（弹窗 6×6 网格）职责分离：
    /// 本类只服务主 Dock 的页面按钮 / 加号按钮 / 外壳容器。
    /// 全部为纯函数，便于单元测试锁定数值。
    /// </para>
    /// </summary>
    public static class DockMetrics
    {
        /// <summary>图标绘制边长占按钮边长的比例。留白让不同风格的图标获得一致外轮廓。</summary>
        public const double IconRenderRatio = 0.72;

        /// <summary>按钮圆角占按钮边长的比例（同心圆角，与外壳 16 形成内小外大的层级）。</summary>
        public const double ButtonCornerRatio = 0.20;

        /// <summary>外壳容器（GlassBorder）圆角。</summary>
        public const double ShellCornerRadius = 16;

        /// <summary>悬停放大倍率。当代桌面工具倾向克制反馈，1.06 比原先的 1.10 更精致。</summary>
        public const double HoverScale = 1.06;

        /// <summary>图标实际绘制边长（DIP）。</summary>
        public static double RenderIconSize(double buttonSize) => Resolve(buttonSize) * IconRenderRatio;

        /// <summary>按钮圆角半径（DIP）。</summary>
        public static double TileCornerRadius(double buttonSize)
            => Math.Round(Resolve(buttonSize) * ButtonCornerRatio, 2);

        private static double Resolve(double size) => double.IsFinite(size) && size > 0 ? size : 60.0;
    }
}
