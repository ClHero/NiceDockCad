using NiceDockCad.UI;
using System;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 页面切换动画编排（单框架纯滑入）。
    /// <para>每页仍是一个缓存的 Popup 实例，不改成共享单实例，因此各页滚动位置、选中态、
    /// 文件夹监听、键盘钩子都无需快照/恢复。切换时<b>旧页在新页起滑的同一帧立即隐藏</b>，
    /// 新页从旧页位置以 100% 不透明度滑到自己的最终位置 —— 任何时刻只有一个框架可见，
    /// 视觉上就是「同一个框架移动到新按钮」。</para>
    /// <para>★ 不再做交叉淡出：旧页原地不动、新页滑走时，两页位置差（约 92 DIP）会让
    /// 旧页右侧露出一条半透明残影，且旧页必然比新页起滑晚 160ms 才消失。
    /// 单框架方案从根上消除这层残影，也去掉了两层半透明面板叠在一起的重影。</para>
    /// <para>★ 起点布置与动画启动都在 <c>IsOpen=true</c> 之后<b>同步</b>完成：
    /// 新页不会先在最终位置闪一帧，旧页也不会因动画排队而多停留一截。</para>
    /// </summary>
    public static class IconPageTransitionService
    {
        /// <summary>新页滑入 / 淡入时长（CubicEase EaseOut）。</summary>
        public static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(200);
        /// <summary>超过该距离不做滑动（避免弹窗横穿整块屏幕）。</summary>
        private const double MaxSlideDistanceDip = 1400;

        private sealed class Plan
        {
            public bool Slide;
            public double StartLeft;
            public double StartTop;
            public double Distance;
            public bool SameWorkArea;
            public int OldPlacement;
            public int NewPlacement;
        }

        /// <summary>
        /// 由 ButtonBuilder 的页面按钮 MouseEnter 调用（新页 IsOpen=true 之后）。
        /// 同步完成判定、起点布置与动画启动（起点已由 PrepareTransition 写入，动画带显式 From）。
        /// </summary>
        /// <param name="previous">切换前已打开、已由 ButtonBuilder 打「让位」标记的旧页</param>
        /// <param name="next">刚打开的新页</param>
        /// <param name="enabled">配置开关；关闭时立即关掉旧页，退化为原来的「隐藏→显示」</param>
        public static void BeginSwitch(IconPage? previous, IconPage? next, bool enabled)
        {
            // 1. 任一实例不可用 → 不做动画，且绝不能把旧页留在过渡状态挂住。
            if (!enabled || previous == null || previous.IsDisposed || !previous.IsOpen
                || next == null || next.IsDisposed || !next.IsOpen)
            {
                if (previous != null && !previous.IsDisposed)
                    previous.AbortTransition(true);
                return;
            }

            // 2. 新页若还带着上一次的过渡状态（快速切回该页），先清干净。
            if (next.IsTransitioning)
                next.AbortTransition(false);

            Plan? plan = BuildPlan(previous, next);
            if (plan == null)
            {
                // 尚未定位过：不位移，直接关旧页。
                previous.AbortTransition(true);
                return;
            }

            // 3. 同步把新页放到旧页位置、按路径定好起始不透明度。
            //    滑入恒为 1.0（旧页已隐藏，半透明起点会透出桌面），降级路径为 0（纯淡入）。
            next.PrepareTransition(plan.Slide, plan.StartLeft, plan.StartTop,
                IconPageMetrics.TransitionStartOpacity(plan.Slide));

            // ★ 同步启动，不再用 BeginInvoke(DispatcherPriority.Loaded) 延后一帧：
            //   Loaded(6) 优先级低于 Normal(9)/Render(7)，图标加载 / 缩略图解码 /
            //   亚克力重绘等 Normal 任务排队时，动画会晚几十~几百 ms 才起跑。
            //   PrepareTransition 已同步布置起点，无需等起点先渲染一帧。
            try
            {
                StartAnimations(previous, next, plan);
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"页面切换过渡启动失败，已退化为直接切换：{ex.Message}");
                Recover(previous, next);
            }
        }

        private static void StartAnimations(IconPage previous, IconPage next, Plan plan)
        {
            // 同步启动前再做一次实例有效性复查：极端情况下页面可能已被其它路径关掉或释放。
            if (previous.IsDisposed || !previous.IsOpen
                || next.IsDisposed || !next.IsOpen)
            {
                Recover(previous, next);
                return;
            }

            // ★ 单框架的关键：旧页必须在这一帧立即隐藏，不启动任何淡出动画。
            //   新页此刻已由 PrepareTransition 放在旧页位置且完全不透明（滑入路径），
            //   因此隐藏旧页不会产生空档，视觉上就是同一个框架开始移动。
            previous.AbortTransition(true);

            if (plan.Slide)
                next.StartSlideTransition(plan.StartLeft, plan.StartTop, SlideDuration,
                    IconPageMetrics.TransitionStartOpacity(true));
            else
                next.StartFadeInTransition(SlideDuration);

            AppLog.Info(LogCategory.Icon,
                $"页面切换过渡：{(plan.Slide ? "单框架滑入" : "淡入")}，旧页立即隐藏，" +
                $"距离={plan.Distance:F0}DIP，方向={plan.OldPlacement}→{plan.NewPlacement}，" +
                $"同工作区={plan.SameWorkArea}");
        }

        /// <summary>异常/提前关闭路径：清掉两侧动画与状态，旧页立即关闭，保证不留两层弹窗。</summary>
        private static void Recover(IconPage previous, IconPage next)
        {
            if (!previous.IsDisposed) previous.AbortTransition(true);
            if (!next.IsDisposed) next.AbortTransition(false);
        }

        private static Plan? BuildPlan(IconPage previous, IconPage next)
        {
            if (!previous.TryGetTransitionSnapshot(out var pl, out var pt, out var pw, out var ph,
                    out var pp, out var pwa)
                || !next.TryGetTransitionSnapshot(out var nl, out var nt, out var nw, out var nh,
                    out var np, out var nwa))
                return null;

            double dx = nl - pl, dy = nt - pt;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            bool sameWorkArea = NearlySame(pwa.Left, nwa.Left)
                                && NearlySame(pwa.Top, nwa.Top)
                                && NearlySame(pwa.Width, nwa.Width)
                                && NearlySame(pwa.Height, nwa.Height);

            bool slide = IconPageMetrics.CanSlideBetween(
                pp, np, sameWorkArea, distance, MaxSlideDistanceDip);

            var (startLeft, startTop) = slide
                ? IconPageMetrics.SlideStartOffset(pl, pt, pw, ph, nw, nh)
                : (nl, nt);

            return new Plan
            {
                Slide = slide,
                StartLeft = startLeft,
                StartTop = startTop,
                Distance = distance,
                SameWorkArea = sameWorkArea,
                OldPlacement = pp,
                NewPlacement = np,
            };
        }

        /// <summary>工作区坐标容差比较（DIP；不同 DPI 屏幕换算后可能有小数误差）。</summary>
        private static bool NearlySame(double a, double b) => Math.Abs(a - b) < 1.0;
    }
}
