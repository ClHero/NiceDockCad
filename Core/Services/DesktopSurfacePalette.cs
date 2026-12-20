using System.Windows.Media;
using NiceDockCad.Core.Services;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 3D 桌面场景的派生配色：桌面台面 / 前沿 / 边线 / 图标瓦片 / 投影强度。
    /// <para>
    /// ★ 唯一输入是主界面皮肤底色（<see cref="SkinThemeManager.ResolveDockBase"/> 的结果），
    ///   也就是 2D 停靠栏用的同一份 tint —— 浅色 / 深色 / 跟随系统 / 四款皮肤 / 自定义色都会
    ///   自动作用到 3D 桌面上，不再写死棕色，也不会出现“换了皮肤 3D 桌面不变”。
    /// </para>
    /// </summary>
    public readonly record struct DesktopSurfacePalette
    {
        public required Color SurfaceTop { get; init; }
        public required Color SurfaceMid { get; init; }
        public required Color SurfaceBottom { get; init; }
        public required Color FrontTop { get; init; }
        public required Color FrontBottom { get; init; }
        public required Color FarEdge { get; init; }
        public required Color NearHighlight { get; init; }

        /// <summary>图标瓦片底色（延续 2D 图标的半透明圆角底板，按底色明暗自适应）。</summary>
        public required Color TileBackground { get; init; }

        /// <summary>图标瓦片描边。</summary>
        public required Color TileBorder { get; init; }

        /// <summary>图标接触阴影的叠加不透明度（浅色台面上减轻，避免脏黑）。</summary>
        public required double ShadowOpacity { get; init; }

        /// <summary>
        /// 从皮肤底色派生 3D 桌面配色（纯函数）。
        /// 深色底：台面顶部略提亮 → 底部压暗，前沿比台面更深，近边高光取提亮色；
        /// 浅色底：台面顶接近白 → 底逐级压灰，前沿更深一档，边线与瓦片改用深色半透明以保证可见。
        /// </summary>
        public static DesktopSurfacePalette Resolve(Color tint)
        {
            bool light = SkinThemeManager.Luminance(tint) >= 0.55;
            if (light)
            {
                return new DesktopSurfacePalette
                {
                    SurfaceTop = SkinThemeManager.Mix(tint, Colors.White, 0.55),
                    SurfaceMid = SkinThemeManager.Mix(tint, Colors.Black, 0.05),
                    SurfaceBottom = SkinThemeManager.Mix(tint, Colors.Black, 0.15),
                    FrontTop = SkinThemeManager.Mix(tint, Colors.Black, 0.22),
                    FrontBottom = SkinThemeManager.Mix(tint, Colors.Black, 0.36),
                    FarEdge = SkinThemeManager.Mix(tint, Colors.Black, 0.42),
                    NearHighlight = Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF),
                    TileBackground = Color.FromArgb(0x12, 0x15, 0x1A, 0x20),
                    TileBorder = Color.FromArgb(0x30, 0x15, 0x1A, 0x20),
                    ShadowOpacity = 0.26
                };
            }

            return new DesktopSurfacePalette
            {
                SurfaceTop = SkinThemeManager.Mix(tint, Colors.White, 0.26),
                SurfaceMid = SkinThemeManager.Mix(tint, Colors.Black, 0.10),
                SurfaceBottom = SkinThemeManager.Mix(tint, Colors.Black, 0.32),
                FrontTop = SkinThemeManager.Mix(tint, Colors.Black, 0.42),
                FrontBottom = SkinThemeManager.Mix(tint, Colors.Black, 0.62),
                FarEdge = SkinThemeManager.Mix(tint, Colors.Black, 0.70),
                NearHighlight = ToArgb(0x66, SkinThemeManager.Mix(tint, Colors.White, 0.60)),
                TileBackground = Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
                TileBorder = Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
                ShadowOpacity = 0.78
            };
        }

        private static Color ToArgb(byte alpha, Color c) => Color.FromArgb(alpha, c.R, c.G, c.B);
    }
}