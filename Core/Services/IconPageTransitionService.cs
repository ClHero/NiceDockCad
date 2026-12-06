using NiceDockCad.UI;
using System;
using System.Windows.Threading;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 页面切换动画编排（方案 B · 双实例交叉过渡）。
    /// <para>每页仍是一个缓存的 Popup 实例，不改成共享单实例，因此各页滚动位置、选中态、
    /// 文件夹监听、键盘钩子都无需快照/恢复。切换时旧页延迟淡出、新页从旧页位置滑入，
    /// 视觉上近似「同一个框架移动到新按钮」。</para>
    /// <para>★ 起点必须<b>同步</b>设置（IsOpen=true 之后立刻），只把 Storyboard 延后一帧：
    /// 否则新页会先在最终位置闪一帧、再跳回旧位置起滑，观感反而更差。</para>
    /// </summary>
    public static class IconPageTransitionService
    {
        /// <summary>新页滑入 / 淡入时长（CubicEase EaseOut）。</summary>
        public static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(200);
        /// <summary>旧页淡出略短于滑入，减少两层半透明面板叠在一起的重影。</summary>
        public static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(160);
        /// <summary>滑入起始不透明度（同步准备与动画 From 必须一致，避免起跳时忽明忽暗）。</summary>
        private const double SlideStartOpacity = 0.35;
        /// <summary>超过该距离不做滑动（避免弹窗横穿整块屏幕）。</summary>
        private const double MaxSlideDistanceDip = 1400;

        /// <summary>当前正在淡出的旧页（弱引用，最长存活 160ms，不阻碍 GC）。</summary>
        private static WeakReference<IconPage>? _fadingPage;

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
        /// 同步完成判定与起点布置；动画本身延后一帧，等起点渲染后再起滑。
        /// </summary>
        /// <param name="previous">切换前已打开、已由 PrepareFadeOut 打标记的旧页</param>
        /// <param name="next">刚打开的新页</param>
        /// <param name="enabled">配置开关；关闭时立即关掉旧页，退化为原来的「隐藏→显示」</param>
        public static void BeginSwitch(IconPage? previous, IconPage? next, bool enabled)
        {
            // 1. 上一轮仍在淡出的页先收尾（用户 200ms 内连续划过三个按钮）。
            if (_fadingPage != null && _fadingPage.TryGetTarget(out var stale)
                && stale != previous && stale != next)
                stale.AbortTransition(true);
            _fadingPage = null;

            // 2. 任一实例不可用 → 不做动画，且绝不能把旧页留在 fading 状态挂住。
            if (!enabled || previous == null || previous.IsDisposed || !previous.IsOpen
                || next == null || next.IsDisposed || !next.IsOpen)
            {
                if (previous != null && !previous.IsDisposed)
                    previous.AbortTransition(true);
                return;
            }

            // 3. 新页若还带着上一次的过渡状态（快速切回该页），先清干净。
            if (next.IsTransitioning)
                next.AbortTransition(false);

            Plan? plan = BuildPlan(previous, next);
            if (plan == null)
            {
                // 尚未定位过：不位移，直接关旧页。
                previous.AbortTransition(true);
                return;
            }

            next.PrepareTransition(plan.Slide, plan.StartLeft, plan.StartTop,
                plan.Slide ? SlideStartOpacity : 0.0);
            previous.PrepareFadeOut();

            try
            {
                next.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    try
                    {
                        StartAnimations(previous, next, plan);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn(LogCategory.Icon, $"页面切换过渡失败，已退化为直接切换：{ex.Message}");
                        Recover(previous, next);
                    }
                }));
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"页面切换过渡排队失败：{ex.Message}");
                Recover(previous, next);
            }
        }

        private static void StartAnimations(IconPage previous, IconPage next, Plan plan)
        {
            // 排队期间用户可能已移开 / 退出，实例可能已被关掉或释放。
            if (previous.IsDisposed || !previous.IsOpen
                || next.IsDisposed || !next.IsOpen)
            {
                Recover(previous, next);
                return;
            }

            if (plan.Slide)
                next.StartSlideTransition(plan.StartLeft, plan.StartTop, SlideDuration, SlideStartOpacity);
            else
                next.StartFadeInTransition(SlideDuration);

            previous.StartFadeOutTransition(FadeOutDuration);
            _fadingPage = new WeakReference<IconPage>(previous);

            AppLog.Info(LogCategory.Icon,
                $"页面切换过渡：{(plan.Slide ? "滑入" : "淡入淡出")}，" +
                $"距离={plan.Distance:F0}DIP，方向={plan.OldPlacement}→{plan.NewPlacement}，" +
                $"同工作区={plan.SameWorkArea}");
        }

        /// <summary>异常/提前关闭路径：清掉两侧动画与状态，旧页立即关闭，保证不留两层弹窗。</summary>
        private static void Recover(IconPage previous, IconPage next)
        {
            if (!previous.IsDisposed) previous.AbortTransition(true);
            if (!next.IsDisposed) next.AbortTransition(false);
            _fadingPage = null;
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
