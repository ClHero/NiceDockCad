using System.Collections.Generic;
using NiceDockCad.Config;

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

        /// <summary>
        /// 悬停放大倍率。以按钮【底边】为锚点放大：底边不动、顶边上移，
        /// 视觉上是"变大并向上弹出"（macOS Dock 的经典反馈）。
        /// 关键：命中区只向上扩展、绝不缩水，鼠标停在按钮下半部不会脱离触发误关弹窗。
        /// </summary>
        public const double HoverScale = 1.15;

        /// <summary>悬停放大/缩回的动画时长（秒）。短到跟手、长到能看出位移。</summary>
        public const double HoverAnimationSeconds = 0.16;

        #region 启动入场动画
        /// <summary>启动入场：整个玻璃面板淡入时长（秒）。</summary>
        public const double EntranceFadeSeconds = 0.42;

        /// <summary>启动入场：每个按钮之间的错峰间隔（秒）。</summary>
        public const double EntranceStaggerSeconds = 0.055;

        /// <summary>启动入场：按钮从下方多少 DIP 处浮入（也用于透明度起点）。</summary>
        public const double EntranceRiseDip = 14;

        /// <summary>
        /// 第 index 个按钮的入场延迟（秒）。负索引按 0 处理，避免动画库抛异常。
        /// 纯函数，供单测锁定「错峰递增、无负值」。
        /// </summary>
        public static double EntranceDelay(int index)
            => (index > 0 ? index : 0) * EntranceStaggerSeconds;
        #endregion

        #region 显隐滑入滑出动画
        /// <summary>显隐滑入滑出：滑动 + 淡入淡出时长（秒）。</summary>
        public const double VisibilityDurationSeconds = 0.20;

        /// <summary>显隐动画：滑入起点相对最终停靠位置的最大偏移（DIP，沿布局轴）。</summary>
        public const double VisibilitySlideDip = 36;

        /// <summary>
        /// 显隐动画起点：从布局方向的外侧滑入（底部停靠从下方、顶部从上方、左侧从左、右侧从右）。
        /// <para>
        /// 返回相对最终 (left, top) 的【偏移量】，不改变窗口持久化的 Left/Top。
        /// 动画只动 GlassBorder 的 RenderTransform，播放结束归零；这样多处代码读取
        /// window.Left/Top 作为持久化真实坐标时完全不受动画污染（多屏 DIP 铁律）。
        /// </para>
        /// </summary>
        public static (double Dx, double Dy) VisibilitySlideOffset(LayoutMode mode)
        {
            double d = VisibilitySlideDip;
            return mode switch
            {
                LayoutMode.Top => (0, -d),
                LayoutMode.Left => (-d, 0),
                LayoutMode.Right => (d, 0),
                _ => (0, d)  // Bottom / Center：从下方浮入
            };
        }
        #endregion

        /// <summary>主界面扫描光线宽度（DIP）。</summary>
        public const double SweepBarWidth = 72;

        /// <summary>扫描光线从左扫到右的时长（秒）。</summary>
        public const double SweepDurationSeconds = 2.6;

        /// <summary>扫描光线自身循环一遍全部颜色的时长（秒）。比前进周期短，才能“边走边变色”。</summary>
        public const double SweepColorCycleSeconds = 1.8;

        /// <summary>
        /// 扫描光线的 X 轴起止点：从容器左外侧开始、到右外侧结束。
        /// 两端都在圆角裁剪区之外，因此 Forever 循环跳回时不可见。
        /// 纯函数，供单测锁定「两端在外」这一不变量。
        /// </summary>
        public static (double From, double To) SweepBounds(double hostWidth)
        {
            double w = double.IsFinite(hostWidth) && hostWidth > 0 ? hostWidth : 0;
            return (-SweepBarWidth, w + SweepBarWidth);
        }

        #region 主界面背景动画（互斥单选：呼吸光晕 / 极光流带 / 渐变流动 / 星尘闪烁）
        /// <summary>呼吸光晕 / 渐变流动的单周期时长（秒）。</summary>
        public const double AmbientSlowSeconds = 4.2;

        /// <summary>
        /// 鼠标离开主界面后多久暂停背景动画（秒）。
        /// 留一点宽限，避免鼠标在 dock 与弹窗之间穿行时画面反复定格。
        /// </summary>
        public const double BackgroundPauseDelaySeconds = 5.0;

        /// <summary>
        /// 指针探针的轮询周期（毫秒）。暂停中要快，才能做到"鼠标一移进来动画就接上"；
        /// 播放中只需判断何时离开（阈值 5 秒），慢一点完全不影响判定，反而少唤醒几次。
        /// </summary>
        public const int PointerProbePausedMs = 120;

        /// <summary>播放中（或窗口隐藏）的探针周期，见 <see cref="PointerProbePausedMs"/>。</summary>
        public const int PointerProbeActiveMs = 600;

        /// <summary>按当前是否停帧选探针周期。</summary>
        public static int PointerProbeIntervalMs(bool paused)
            => paused ? PointerProbePausedMs : PointerProbeActiveMs;

        /// <summary>极光流带横移一个身位的时长（秒）。</summary>
        public const double AmbientAuroraSeconds = 5.0;

        /// <summary>星尘单个光点明灭的基准时长（秒）。实测单点随机系数 0.7~1.3，整体明显快于旧值 2.8。</summary>
        public const double StardustTwinkleSeconds = 1.1;

        /// <summary>星尘光点数量。旧值 7 太稀疏，提到 18 后在窄面板里也能形成“星尘”而不是几颗孤点。</summary>
        public const int StardustCount = 18;

        /// <summary>星尘核心（最亮那颗小球）的最小直径（像素）。</summary>
        public const double StardustMinDiameter = 5.0;

        /// <summary>
        /// 星尘核心直径上限 = 宿主高度 × 该系数。
        /// ★ 用户要求"最大不超过主界面高度"，这里留 10% 余量，保证 2 倍光晕外圈也不会被裁掉。
        /// </summary>
        public const double StardustMaxDiameterRatio = 0.45;

        /// <summary>光晕直径相对核心直径的倍数（径向渐变一直在扩，不靠 Effect）。</summary>
        public const double StardustHaloScale = 2.4;

        /// <summary>
        /// 随机直径：<paramref name="roll"/> ∈ [0,1) 越大越接近上限，用 1.8 次方压偏，
        /// 使多数是小点、每屏总有 2~3 颗明显大的 —— 均匀分布会让每颗都一样大，看起来像装饰而不是星尘。
        /// </summary>
        public static double StardustDiameter(double hostHeight, double roll)
        {
            double height = double.IsFinite(hostHeight) && hostHeight > 0 ? hostHeight : 90;
            double max = Math.Max(StardustMinDiameter, height * StardustMaxDiameterRatio);
            double t = double.IsFinite(roll) ? Math.Clamp(roll, 0, 1) : 0;
            double size = StardustMinDiameter + (max - StardustMinDiameter) * Math.Pow(t, 1.8);
            // 双保险：整颗（核心 + 光晕）不超过宿主高度，否则圆角裁剪会给光晕切出一条硬边
            return Math.Min(size, height / StardustHaloScale);
        }

        /// <summary>相邻星尘光点的错峰间隔（秒）。保留给确定性函数；实际播放改用随机相位，更自然。</summary>
        public const double StardustStaggerSeconds = 0.36;

        /// <summary>随机布点时距离面板边缘的最小归一化留白。</summary>
        public const double StardustRandomMargin = 0.08;

        /// <summary>随机布点期望的最小归一化间距（尽力满足，非硬约束）。</summary>
        public const double StardustMinSeparation = 0.13;

        /// <summary>星尘单次明灭的随机系数下限（乘在 <see cref="StardustTwinkleSeconds"/> 上）。</summary>
        public const double StardustTwinkleJitterMin = 0.7;

        /// <summary>星尘单次明灭的随机系数上限。</summary>
        public const double StardustTwinkleJitterMax = 1.3;

        /// <summary>
        /// ★ 星尘换位的唯一时机：一次「淡入→最亮→淡出」走完、透明度回到 0 时。
        /// 绝不在光点可见期间移动——否则会看到它在最亮时飘到别处再消失（用户明确否定的观感）。
        /// </summary>
        public static double StardustCycleSeconds(double jitter)
            => StardustTwinkleSeconds * (double.IsFinite(jitter) ? jitter : 1.0);

        /// <summary>
        /// 星尘换位的准入判定：只有完全透明（淡出终态）才允许挪窝。
        /// 服务在动画 Completed 回调里用一次，防止未来改动把换位提前到最亮时。
        /// </summary>
        public static bool StardustCanRelocate(double opacity)
            => double.IsFinite(opacity) && opacity <= 0.001;

        /// <summary>极光流带宽度占面板宽度的比例。</summary>
        public const double AuroraBandRatio = 0.6;

        /// <summary>
        /// 第 index 个星尘光点在面板内的归一化坐标 (0.1~0.9)。
        /// 用黄金比小数部分铺开，分布均匀且完全确定 —— 不用随机数，便于单测与视觉回归。
        /// </summary>
        public static (double Nx, double Ny) StardustPosition(int index, int count)
        {
            int n = count > 0 ? count : StardustCount;
            int i = index > 0 ? index : 0;
            double nx = (i * 0.61803398875) % 1.0;
            double ny = (i * 0.38196601125 + 0.25) % 1.0;
            return (0.1 + nx * 0.8, 0.1 + ny * 0.8);
        }

        /// <summary>
        /// 每次展现星尘时重新随机布点：同一 seed 可复现，不同 seed 得到不同位置。
        /// <para>
        /// 用「多次采样取离已布点最远者」代替纯随机，避免 18 个点挤成一团；
        /// 这是尽力而为的分散，不保证严格满足 <see cref="StardustMinSeparation"/>，
        /// 因此单测只锁边界与可复现性，不断言精确间距。
        /// </para>
        /// </summary>
        public static (double Nx, double Ny)[] StardustRandomPositions(int count, int seed)
        {
            int n = count > 0 ? count : StardustCount;
            var rng = new Random(seed);
            var result = new (double Nx, double Ny)[n];
            double span = 1 - 2 * StardustRandomMargin;

            for (int i = 0; i < n; i++)
            {
                double bestX = StardustRandomMargin + span / 2;
                double bestY = StardustRandomMargin + span / 2;
                double bestDistance = -1;

                // 24 次候选取最优：足够分散，又不至于让首次展现有明显计算延迟。
                for (int attempt = 0; attempt < 24; attempt++)
                {
                    double nx = StardustRandomMargin + rng.NextDouble() * span;
                    double ny = StardustRandomMargin + rng.NextDouble() * span;

                    double nearest = double.PositiveInfinity;
                    for (int j = 0; j < i; j++)
                    {
                        double dx = nx - result[j].Nx;
                        double dy = ny - result[j].Ny;
                        nearest = Math.Min(nearest, Math.Sqrt(dx * dx + dy * dy));
                    }

                    if (nearest > bestDistance)
                    {
                        bestDistance = nearest;
                        bestX = nx;
                        bestY = ny;
                    }
                    if (i == 0 || nearest >= StardustMinSeparation) break;
                }

                result[i] = (bestX, bestY);
            }

            return result;
        }

        /// <summary>第 index 个星尘光点的错峰延迟（秒）。确定性播放路径的遗留函数，保留供回归测试。</summary>
        public static double StardustDelay(int index)
            => (index > 0 ? index : 0) * StardustStaggerSeconds;

        /// <summary>
        /// 极光流带的 X 起止点：与扫描光线同理，两端都在裁剪区外，Forever 循环无跳变。
        /// </summary>
        public static (double From, double To) AuroraBounds(double hostWidth, double bandWidth)
        {
            double w = double.IsFinite(hostWidth) && hostWidth > 0 ? hostWidth : 0;
            double bw = double.IsFinite(bandWidth) && bandWidth > 0 ? bandWidth : 0;
            return (-bw, w + bw);
        }
        #endregion

        /// <summary>
        /// 拖拽补位的「一个身位」步长（纯函数，可单测）。
        /// <para>
        /// ★ 关键：<paramref name="neighborOffsets"/> 是<b>去掉被拖按钮之后</b>的邻居槽位序列。
        /// 直接取相邻两项之差，在被拖项恰好夹在中间时（如拖 P2 时序列为 [P1,P3,P4]），
        /// P3−P1 会是<b>两个身位</b>——邻居一次跳过两格，落到别人身上重叠（实测 bug）。
        /// 因此只接受<b>原始列表中真正相邻</b>的一对邻居之差；判断依据是这两个邻居的
        /// 完整索引（ni &lt; fromIndex ? ni : ni+1）是否连续。找不到连续对（只剩一个邻居，
        /// 或邻居都被被拖项隔开）时回退到「按钮尺寸 + 间距」。
        /// </para>
        /// </summary>
        /// <param name="neighborOffsets">去掉被拖项后的邻居槽位起点（主轴坐标，递增）。</param>
        /// <param name="fromIndex">被拖项在完整列表中的索引。</param>
        /// <param name="buttonSize">按钮边长（回退用）。</param>
        /// <param name="spacing">按钮间距（回退用，左右或上下 margin 之和）。</param>
        public static double ResolveReflowStep(
            IReadOnlyList<double> neighborOffsets, int fromIndex, double buttonSize, double spacing)
        {
            double fallback = Resolve(buttonSize)
                            + (double.IsFinite(spacing) && spacing > 0 ? spacing : 0);

            if (neighborOffsets == null || neighborOffsets.Count < 2 || fromIndex < 0)
                return fallback;

            for (int i = 0; i < neighborOffsets.Count - 1; i++)
            {
                // 把「去项后的邻居下标」还原成「完整列表下标」，判断是否真的相邻。
                int fullA = i < fromIndex ? i : i + 1;
                int fullB = (i + 1) < fromIndex ? (i + 1) : (i + 2);
                if (fullB - fullA != 1) continue;   // 中间夹着被拖项 → 这个差是两个身位，跳过

                double delta = neighborOffsets[i + 1] - neighborOffsets[i];
                if (delta > 0 && double.IsFinite(delta))
                    return delta;
            }

            return fallback;
        }

        /// <summary>图标实际绘制边长（DIP）。</summary>
        public static double RenderIconSize(double buttonSize) => Resolve(buttonSize) * IconRenderRatio;

        /// <summary>按钮圆角半径（DIP）。</summary>
        public static double TileCornerRadius(double buttonSize)
            => Math.Round(Resolve(buttonSize) * ButtonCornerRatio, 2);

        private static double Resolve(double size) => double.IsFinite(size) && size > 0 ? size : 60.0;
    }
}
