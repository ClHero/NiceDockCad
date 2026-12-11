using System.Windows.Media;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面背景动画共用的高饱和调色板。
    /// <para>
    /// ★ 选色原则：浅色主题下不能被白底吃掉，深色主题下也不能发灰。
    ///   所以不用纯白 / 浅粉 / 亮黄，统一取「中明度 + 高饱和」色：
    ///   每个通道既不到 255 也不低于 0，靠色相而非亮度拉开对比。
    /// </para>
    /// 扫描光线 / 呼吸光晕 / 星尘都从这里取色，避免三处各写一套颜色导致浅色主题漏改。
    /// </summary>
    public static class DockAmbientPalette
    {
        /// <summary>顺序固定：渐变首尾同色才能无缝循环，故 At(count) 回到首色。</summary>
        public static readonly Color[] Colors =
        {
            Color.FromRgb(0x2E, 0x6B, 0xE6), // 钴蓝
            Color.FromRgb(0x7A, 0x3F, 0xE0), // 紫罗兰
            Color.FromRgb(0xD6, 0x33, 0x7A), // 玫红
            Color.FromRgb(0x0D, 0x9E, 0x9E), // 青绿
            Color.FromRgb(0xC4, 0x6A, 0x00), // 琥珀
            Color.FromRgb(0x2E, 0x9E, 0x5B)  // 翠绿
        };

        /// <summary>按索引取色，越界 / 负数自动回绕。</summary>
        public static Color At(int index)
        {
            int n = Colors.Length;
            int i = ((index % n) + n) % n;
            return Colors[i];
        }

        /// <summary>从调色板随机取一色。</summary>
        public static Color Pick(Random rng) => At(rng.Next(Colors.Length));
    }
}
