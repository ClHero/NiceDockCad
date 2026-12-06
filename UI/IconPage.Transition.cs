using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：页面切换的交叉过渡动画（方案 B · 双实例）。
    /// <para>「新页从旧页位置滑入 + 淡入」「旧页短暂淡出」同时进行，观感近似同一个框架
    /// 连续移动到新按钮，但保留每页一个缓存 Popup 实例的架构（无需状态快照 / 恢复）。</para>
    /// <para>★ 位移必须作用在 <c>Popup.HorizontalOffset/VerticalOffset</c>（移动原生窗口本身），
    /// 不能用 RootBorder.RenderTransform —— 后者会被 Popup 的 HWND 边界裁切，
    /// 横向滑动几百 DIP 时框架根本看不见。</para>
    /// </summary>
    public partial class IconPage
    {
        /// <summary>过渡期间抑制自动关闭：动画中的窗口正在移动，MouseEnter/Leave 会连串误报。</summary>
        private volatile bool _transitionHold;
        /// <summary>本页是否已被标记为「即将/正在淡出」，供其它页 hover 互斥跳过。</summary>
        private volatile bool _transitionFading;

        // 最近一次 UpdatePosition 计算出的最终位置快照（全部 DIP）。
        // 动画必须以「边界钳制之后」的值为终点，否则弹窗被推到屏幕边缘时会飞过头。
        private double _finalLeft;
        private double _finalTop;
        private double _finalWidth;
        private double _finalHeight;
        private int _resolvedPlacement = -1;
        private Rect _lastWorkArea;
        private bool _hasPositionSnapshot;

        internal bool IsTransitioning => _transitionHold;
        internal bool IsTransitionFading => _transitionFading;

        /// <summary>由 UpdatePosition 写入：本页最终位置 / 尺寸 / 方向 / 屏幕工作区。</summary>
        private void RecordPositionSnapshot(double left, double top, double width, double height,
            Config.PlacementMode placement, Rect workArea)
        {
            _finalLeft = left;
            _finalTop = top;
            _finalWidth = width;
            _finalHeight = height;
            _resolvedPlacement = (int)placement;
            _lastWorkArea = workArea;
            _hasPositionSnapshot = true;
        }

        /// <summary>读取位置快照；弹窗尚未定位过时返回 false，调用方应降级为淡入淡出。</summary>
        internal bool TryGetTransitionSnapshot(
            out double left, out double top, out double width, out double height,
            out int placement, out Rect workArea)
        {
            left = _finalLeft; top = _finalTop;
            width = _finalWidth; height = _finalHeight;
            placement = _resolvedPlacement; workArea = _lastWorkArea;
            return _hasPositionSnapshot && _resolvedPlacement >= 0
                   && _finalWidth > 0 && _finalHeight > 0;
        }

        /// <summary>
        /// 切换发生的那一刻同步打标记（动画本身要等 Popup 打开后延后一帧启动）。
        /// <para>必须先打标记：否则这一帧里其它按钮的 hover 互斥会把旧页当成普通弹窗直接关掉，
        /// 淡出就没了；同时要停掉它已经启动的关闭倒计时。</para>
        /// </summary>
        internal void PrepareFadeOut()
        {
            if (IsDisposed) return;
            _transitionFading = true;
            _transitionHold = true;
            CancelCloseDelay();
        }

        /// <summary>
        /// 切换发生的那一刻同步布置起点 / 打标记（动画本身延后一帧启动）。
        /// <para>★ 必须同步：否则新页先在最终位置渲染一帧，再跳回旧位置起滑，会明显闪烁。
        /// 同时抑制这一帧里连串误报的 MouseEnter/Leave 关闭判定。</para>
        /// </summary>
        internal void PrepareTransition(bool slide, double startLeft, double startTop,
            double startOpacity)
        {
            if (IsDisposed || !IsOpen) return;
            _transitionHold = true;
            CancelCloseDelay();
            if (slide)
            {
                // 先把原生窗口放到旧页位置；本地值会被之后的动画覆盖，
                // 动画移除后由 UpdatePosition 重新写回最终位置。
                HorizontalOffset = startLeft;
                VerticalOffset = startTop;
            }
            RootBorder.Opacity = startOpacity;
        }

        /// <summary>新页滑入：从旧页中心位置补间到自己的最终位置，同时轻微淡入。</summary>
        internal void StartSlideTransition(double startLeft, double startTop, TimeSpan duration,
            double startOpacity)
        {
            if (IsDisposed || !IsOpen) { AbortTransition(false); return; }
            _transitionHold = true;
            CancelCloseDelay();

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var animX = new DoubleAnimation(startLeft, _finalLeft, duration) { EasingFunction = ease };
            var animY = new DoubleAnimation(startTop, _finalTop, duration) { EasingFunction = ease };
            animY.Completed += (s, e) => FinishTransitionVisuals();

            BeginAnimation(HorizontalOffsetProperty, animX);
            BeginAnimation(VerticalOffsetProperty, animY);
            StartOpacityAnimation(startOpacity, 1.0, duration, ease, completed: null);
        }

        /// <summary>降级路径（方向翻转 / 跨屏 / 距离过大）：只做淡入，不做位移。</summary>
        internal void StartFadeInTransition(TimeSpan duration)
        {
            if (IsDisposed || !IsOpen) { AbortTransition(false); return; }
            _transitionHold = true;
            CancelCloseDelay();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            StartOpacityAnimation(0.0, 1.0, duration, ease, FinishTransitionVisuals);
        }

        /// <summary>旧页淡出：比新页滑入略短，减少两层半透明面板叠在一起的重影。</summary>
        internal void StartFadeOutTransition(TimeSpan duration)
        {
            if (IsDisposed || !IsOpen) { AbortTransition(true); return; }
            PrepareFadeOut();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            StartOpacityAnimation(1.0, 0.0, duration, ease,
                () => AbortTransition(true));
        }

        private void StartOpacityAnimation(double from, double to, TimeSpan duration,
            EasingFunctionBase ease, Action? completed)
        {
            var anim = new DoubleAnimation(from, to, duration) { EasingFunction = ease };
            if (completed != null)
                anim.Completed += (s, e) => completed();
            RootBorder.BeginAnimation(UIElement.OpacityProperty, anim);
        }

        /// <summary>
        /// 新页动画收尾：移除所有动画（恢复本地值 = Opened 时写入的最终位置），
        /// 再重定位一次以防动画期间主界面被拖动，最后解除抑制并重启关闭判定。
        /// </summary>
        private void FinishTransitionVisuals()
        {
            if (IsDisposed || !_transitionHold) return;
            try
            {
                ClearTransitionVisuals();
                if (IsOpen) UpdatePosition();
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"页面切换过渡收尾失败：{ex.Message}");
            }
            finally
            {
                _transitionHold = false;
                // 动画期间被抑制的关闭判定在这里补一次；内部会检查鼠标是否仍在按钮/弹窗上。
                _ = StartCloseDelay();
            }
        }

        /// <summary>
        /// 移除全部过渡动画并把不透明度还原为 1；只动视觉，不改状态标志、不发日志。
        /// <para>供 <c>Closed</c> 事件兜底：Popup 被任何外部路径关掉时，动画不会有
        /// Completed 收尾，若不清理，下次复用这个缓存实例会看到半透明 / 位置停在旧页处。</para>
        /// </summary>
        internal void ClearTransitionVisuals()
        {
            if (IsDisposed) return;
            BeginAnimation(HorizontalOffsetProperty, null);
            BeginAnimation(VerticalOffsetProperty, null);
            RootBorder.BeginAnimation(UIElement.OpacityProperty, null);
            RootBorder.Opacity = 1.0;
        }

        /// <summary>
        /// 中止过渡并恢复干净状态。<paramref name="close"/> = true 时同时关闭本页（旧页淡出的终点）。
        /// <para>被 Dispose、关闭开关、快速连续切换、退出时的全量清理共用；可重复调用。</para>
        /// </summary>
        internal void AbortTransition(bool close)
        {
            if (IsDisposed) return;
            try
            {
                ClearTransitionVisuals();
                if (close) IsOpen = false;
                else if (IsOpen) UpdatePosition();
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"中止页面切换过渡失败：{ex.Message}");
            }
            finally
            {
                _transitionFading = false;
                _transitionHold = false;
                if (!close) _ = StartCloseDelay();
            }
        }
    }
}
