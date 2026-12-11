using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System.Windows.Media;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 对比度守卫与皮肤调色板的可读性契约。
    ///
    /// 背景：2026-12 的事故是「深色皮肤 + 浅色主题」时，左侧导航选中项
    /// 填充取浅色主题的近白、文字取深色皮肤的近白 → 白底白字，文字消失。
    /// 根因是皮肤调色板漏派生了 Surface.Selected / Accent.Subtle。
    ///
    /// 这组测试把"任何底色上文字都必须读得清"变成可执行契约：
    /// 以后往调色板里加键、或改混合系数，只要撞色就会红。
    /// </summary>
    public class ContrastAndPaletteTests
    {
        // 主题里实际会用到强调色：浅色主题 600 级、深色主题 400 级
        private static readonly Color Accent600 = Color.FromRgb(0x25, 0x63, 0xEB);
        private static readonly Color Accent400 = Color.FromRgb(0x60, 0xA5, 0xFA);

        private static IEnumerable<Color> AllSkinBases()
        {
            foreach (var skin in SkinCatalog.BuiltInSkins)
                yield return skin.BackgroundColor;

            // 「跟随系统」与「自定义取色」的极端值：近白、近黑、中性灰
            yield return SkinThemeManager.SystemLightBase;
            yield return SkinThemeManager.SystemDarkBase;
            yield return Color.FromRgb(0xFF, 0xFF, 0xFF);
            yield return Color.FromRgb(0x00, 0x00, 0x00);
            yield return Color.FromRgb(0x80, 0x80, 0x80);
            yield return Color.FromRgb(0xC5, 0xDC, 0xFF); // 默认皮肤旧配色，浅蓝
        }

        [Fact]
        public void RelativeLuminance_MatchesKnownAnchors()
        {
            Assert.Equal(0.0, ContrastHelper.RelativeLuminance(Colors.Black), 3);
            Assert.Equal(1.0, ContrastHelper.RelativeLuminance(Colors.White), 3);
        }

        [Fact]
        public void Ratio_BlackOnWhite_Is21()
        {
            Assert.Equal(21.0, ContrastHelper.Ratio(Colors.Black, Colors.White), 1);
            Assert.Equal(1.0, ContrastHelper.Ratio(Colors.Black, Colors.Black), 3);
            // 参数顺序无关
            Assert.Equal(ContrastHelper.Ratio(Colors.Black, Colors.White),
                         ContrastHelper.Ratio(Colors.White, Colors.Black), 6);
        }

        [Theory]
        [InlineData(0xF2, 0xF5, 0xF9)] // 近白
        [InlineData(0xFF, 0xFF, 0xFF)]
        [InlineData(0xE0, 0xE0, 0xE0)]
        [InlineData(0x20, 0x24, 0x2B)] // 近黑
        [InlineData(0x00, 0x00, 0x00)]
        [InlineData(0x7A, 0x7A, 0x7A)] // 中间灰：最容易调不出来的区间
        public void PickTextForBackgrounds_NeverReturnsUnreadableColor(byte r, byte g, byte b)
        {
            var bg = Color.FromRgb(r, g, b);
            // preferred 故意选一个与底色几乎同色的颜色（撞色）
            var preferred = Color.FromRgb((byte)(r + 2), (byte)(g + 2), (byte)(b + 2));

            var picked = ContrastHelper.PickTextForBackgrounds(new[] { bg }, preferred);

            Assert.True(ContrastHelper.Ratio(picked, bg) >= ContrastHelper.TextMinRatio,
                $"底色 #{r:X2}{g:X2}{b:X2} 上取到的 {picked} 对比度只有 " +
                $"{ContrastHelper.Ratio(picked, bg):F2}:1");
        }

        [Fact]
        public void EnsureReadable_KeepsAlreadyReadableColor()
        {
            var kept = ContrastHelper.EnsureReadable(Colors.White, Colors.Black);
            Assert.Equal(Colors.Black, kept);
        }

        [Fact]
        public void EnsureReadable_InvertsWhenColliding()
        {
            var bg = Color.FromRgb(0xF2, 0xF5, 0xF9);
            var white = Color.FromRgb(0xFF, 0xFF, 0xFF);
            var fixedUp = ContrastHelper.EnsureReadable(bg, white);
            Assert.NotEqual(white, fixedUp);
            Assert.True(ContrastHelper.IsReadable(fixedUp, bg));
        }

        /// <summary>
        /// ★ 死守的契约：主文字在「卡片底 / 浮层 / 选中底」三种面上都必须 ≥ 4.5:1。
        /// 这正是本次事故的判定条件（选中底 + 主文字）。
        /// </summary>
        [Theory]
        [MemberData(nameof(PaletteCases))]
        public void PrimaryText_IsReadableOnEveryShellSurface(Color skinBase, Color accent)
        {
            var palette = SkinThemeManager.ComputeShellPalette(skinBase, accent);
            var text = palette["Text.Primary"];

            foreach (var key in new[] { "Surface.Base", "Surface.Dialog", "Surface.Raised", "Surface.Selected" })
            {
                Assert.True(ContrastHelper.Ratio(text, palette[key]) >= ContrastHelper.TextMinRatio,
                    $"皮肤 #{skinBase.R:X2}{skinBase.G:X2}{skinBase.B:X2} 下 {key} 上的主文字对比度只有 " +
                    $"{ContrastHelper.Ratio(text, palette[key]):F2}:1（要求 ≥ 4.5:1）");
            }
        }

        [Theory]
        [MemberData(nameof(PaletteCases))]
        public void SecondaryText_StaysReadable(Color skinBase, Color accent)
        {
            var palette = SkinThemeManager.ComputeShellPalette(skinBase, accent);
            double ratio = ContrastHelper.Ratio(palette["Text.Secondary"], palette["Surface.Base"]);
            // 次级文字用于说明行，按大字号/辅助信息处理，取 3:1（WCAG AA large text）
            Assert.True(ratio >= ContrastHelper.GraphicMinRatio,
                $"次级文字对比度只有 {ratio:F2}:1");
        }

        /// <summary>下拉框选中项：Accent.Text 压在 Accent.Subtle 上。</summary>
        [Theory]
        [MemberData(nameof(PaletteCases))]
        public void AccentText_IsReadableOnAccentSubtle(Color skinBase, Color accent)
        {
            var palette = SkinThemeManager.ComputeShellPalette(skinBase, accent);
            double ratio = ContrastHelper.Ratio(palette["Accent.Text"], palette["Accent.Subtle"]);
            Assert.True(ratio >= ContrastHelper.TextMinRatio,
                $"强调文字压在被强调色染过的底上只有 {ratio:F2}:1");
        }

        /// <summary>
        /// 选中底必须与卡片底**可区分**（否则"选中"没有视觉反馈）。
        /// ★ 判定用"是否有肉眼可见的染色"而不是亮度比：浅底上的强调染色亮度几乎不变
        ///   （Accent.50 相对白只有 1.05:1），却完全看得见 —— 用亮度比卡会误判。
        /// </summary>
        [Theory]
        [MemberData(nameof(PaletteCases))]
        public void SelectedSurface_IsDistinguishableFromBase(Color skinBase, Color accent)
        {
            var palette = SkinThemeManager.ComputeShellPalette(skinBase, accent);
            var baseColor = palette["Surface.Base"];
            var selected = palette["Surface.Selected"];

            Assert.NotEqual(baseColor, selected);
            int channelDelta = Math.Max(
                Math.Abs(selected.R - baseColor.R),
                Math.Max(Math.Abs(selected.G - baseColor.G), Math.Abs(selected.B - baseColor.B)));
            Assert.True(channelDelta >= 8,
                $"选中底与卡片底几乎同色（最大通道差 {channelDelta}）");
        }

        public static IEnumerable<object[]> PaletteCases()
        {
            foreach (var skinBase in AllSkinBases())
            {
                yield return new object[] { skinBase, Accent600 };
                yield return new object[] { skinBase, Accent400 };
            }
        }
    }
}
