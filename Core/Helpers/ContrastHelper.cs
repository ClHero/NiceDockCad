using System.Windows.Media;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 对比度守卫（WCAG 2.1）：回答"这段文字压在那种底色上，还看得见吗"。
    ///
    /// <para><b>为什么需要它</b>：肤色体系（<see cref="Services.SkinThemeManager"/>）会用皮肤底色
    /// 重新派生整套 <c>Surface.*</c> / <c>Text.*</c>，但用户在设置里选的"浅色 / 深色"主题仍然
    /// 决定另一部分令牌的值。两者一旦错配（例如深色皮肤 + 浅色主题），就会出现
    /// "底色按皮肤走、某个填充色仍按主题走"的撞色 —— 2026-12 的实际事故是
    /// 左侧导航选中项：填充取到浅色主题的 <c>Accent.50</c>（近白），文字取到深色皮肤的
    /// <c>Text.Primary</c>（近白），白底白字，文字消失。</para>
    ///
    /// <para><b>规则</b>（本项目统一约定，新增任何"填充 + 文字"组合都必须过一遍）：
    /// 文字与底色的对比度低于 <see cref="TextMinRatio"/>（4.5:1）时，
    /// 不再微调字色，而是<b>整体反色</b>到近黑 / 近白里对比更高的一支。
    /// 反色而不是"调亮一点"的原因：调亮度在中间灰底色上永远调不出来，
    /// 而近黑 / 近白在任意底色上必有一支能把对比度顶到 4.5:1 以上。</para>
    /// </summary>
    public static class ContrastHelper
    {
        /// <summary>正文可读性下限（WCAG AA，普通字号）。</summary>
        public const double TextMinRatio = 4.5;

        /// <summary>图形 / 大字号下限（WCAG AA，UI 组件边界与图标）。</summary>
        public const double GraphicMinRatio = 3.0;

        /// <summary>反色候选之一：近黑（非纯黑，纯黑在浅底上过于生硬）。</summary>
        public static readonly Color Ink = Color.FromRgb(0x16, 0x1A, 0x20);

        /// <summary>反色候选之二：近白（非纯白，纯白在深底上略微发晕）。</summary>
        public static readonly Color Paper = Color.FromRgb(0xF2, 0xF5, 0xF9);

        /// <summary>
        /// WCAG 相对亮度（0=黑，1=白）。注意这是<b>线性化后的 sRGB</b>，
        /// 与 <see cref="Services.SkinThemeManager.Luminance"/> 的 Rec.601 近似值不同：
        /// 后者只用来判定"这个底色算亮还是暗"（阈值判定足够），
        /// 而对比度必须用这里的精确公式，否则深色区域会被高估。
        /// </summary>
        public static double RelativeLuminance(Color c)
            => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);

        private static double Linear(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        /// <summary>两色的对比度，1.0（同色）～ 21.0（纯黑对纯白）。参数顺序无关。</summary>
        public static double Ratio(Color a, Color b)
        {
            double la = RelativeLuminance(a);
            double lb = RelativeLuminance(b);
            double hi = Math.Max(la, lb);
            double lo = Math.Min(la, lb);
            return (hi + 0.05) / (lo + 0.05);
        }

        /// <summary>文字压在底色上是否达标（默认 4.5:1）。</summary>
        public static bool IsReadable(Color foreground, Color background, double minRatio = TextMinRatio)
            => Ratio(foreground, background) >= minRatio;

        /// <summary>
        /// 单一底色上的反色守卫：够读就原样返回，不够读则返回反色候选里对比最高的一支。
        /// </summary>
        public static Color EnsureReadable(Color background, Color foreground, double minRatio = TextMinRatio)
            => PickTextForBackgrounds(new[] { background }, foreground, minRatio);

        /// <summary>
        /// 多底色上的反色守卫：一段文字可能同时压在多个面上（卡片底 + 选中态 + 浮层），
        /// 此时要选"在这些底色里最差的那个上也够读"的颜色。
        ///
        /// <para>顺序：优先保留 <paramref name="preferred"/>（保住色彩语义，例如强调色文字）；
        /// 只要它在任一底色上跌破阈值，就在候选里取「最差对比度最高」的那一支 ——
        /// 这就是统一的反色规则。</para>
        ///
        /// <para>★ 候选里保留纯黑 / 纯白作最后手段：中间灰底（L≈0.2）上近黑 / 近白只能到
        /// 4.2:1 左右，达不到 4.5:1；此时宁可牺牲"不那么生硬"的美学偏好，也不能让字读不清。</para>
        /// </summary>
        public static Color PickTextForBackgrounds(IEnumerable<Color> backgrounds, Color preferred,
            double minRatio = TextMinRatio)
        {
            var list = backgrounds as IReadOnlyList<Color> ?? backgrounds.ToList();
            if (list.Count == 0) return preferred;
            if (list.All(bg => IsReadable(preferred, bg, minRatio))) return preferred;

            double Worst(Color c) => list.Min(bg => Ratio(c, bg));

            var best = Ink;
            foreach (var candidate in new[] { Paper, Ink, Colors.White, Colors.Black })
            {
                if (Worst(candidate) > Worst(best)) best = candidate;
            }
            if (Worst(preferred) > Worst(best)) best = preferred;
            return best;
        }
    }
}
