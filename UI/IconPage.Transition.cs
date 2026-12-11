using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：页面切换的单框架滑入动画。
    /// <para>旧页在新页起滑的同一帧立即隐藏，新页从旧页位置以 100% 不透明度滑到自己的
    /// 最终位置；任何时刻只有一个框架可见，观感就是同一个框架连续移动到新按钮，
    /// 同时保留每页一个缓存 Popup 实例的架构（无需状态快照 / 恢复）。</para>
    /// <para>★ 位移必须作用在 <c>Popup.HorizontalOffset/VerticalOffset</c>（移动原生窗口本身），
    /// 不能用 RootBorder.RenderTransform —— 后者会被 Popup 的 HWND 边界裁切，
    /// 横向滑动几百 DIP 时框架根本看不见。</para>
    /// </summary>
    public partial class IconPage
    {
        /// <summary>过渡期间抑制自动关闭：动画中的窗口正在移动，MouseEnter/Leave 会连串误报。</summary>
        private volatile bool _transitionHold;
        /// <summary>本页是否已被标记为「即将让位隐藏」（旧称淡出），供其它页 hover 互斥跳过。</summary>
        private volatile bool _transitionFading;
        /// <summary>
        /// 本页作为旧页隐藏后、尚未再次打开。
        /// <para>期间任何视觉清理（含可能异步到达的 <c>Closed</c>）都必须保持全透明，
        /// 否则已隐藏的页可能在窗口销毁前「回闪」一下。下次 <c>Opened</c> 时复位。</para>
        /// </summary>
        private bool _fadeOutHidden;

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
        /// 切换发生的那一刻同步打「让位」标记（方法名沿用旧称，当前已不再淡出）。
        /// <para>单框架方案下旧页由 <c>IconPageTransitionService.StartAnimations</c> 在
        /// 新页起滑的同一帧调用 <c>AbortTransition(true)</c> 立即隐藏；这个标记只用于
        /// ① 挡住这一帧里其它按钮的 hover 互斥，② 停掉旧页已启动的关闭倒计时，
        /// ③ 让关闭时的视觉清理保持透明。</para>
        /// </summary>
        internal void PrepareFadeOut()
        {
            if (IsDisposed) return;
            _transitionFading = true;
            _transitionHold = true;
            _fadeOutHidden = false; // 本页此刻是可见的，清除上次淡出隐藏留下的透明标记
            CancelCloseDelay();
        }

        /// <summary>
        /// 切换发生的那一刻同步布置起点 / 打标记（动画随后同一帧同步启动）。
        /// <para>★ 必须同步：否则新页先在最终位置渲染一帧，再跳回旧位置起滑，会明显闪烁。
        /// 同时抑制这一帧里连串误报的 MouseEnter/Leave 关闭判定。</para>
        /// </summary>
        internal void PrepareTransition(bool slide, double startLeft, double startTop,
            double startOpacity)
        {
            if (IsDisposed || !IsOpen) return;
            _transitionHold = true;
            _fadeOutHidden = false; // 本页此刻是「新页」，不能继承上次淡出留下的透明状态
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

        /// <summary>
        /// 新页滑入：从旧页中心位置补间到自己的最终位置。
        /// <para>★ 单框架方案下起始不透明度为 1.0，<b>不做淡入</b>：旧页已在同一帧隐藏，
        /// 半透明起点会透出桌面背景。保留分支以便日后若要恢复轻微淡入，只需传 &lt;1 的值。</para>
        /// </summary>
        internal void StartSlideTransition(double startLeft, double startTop, TimeSpan duration,
            double startOpacity)
        {
            if (IsDisposed || !IsOpen) { AbortTransition(false); return; }
            _transitionHold = true;
            CancelCloseDelay();

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var animX = AnimationFrameRate.Apply(new DoubleAnimation(startLeft, _finalLeft, duration) { EasingFunction = ease });
            var animY = AnimationFrameRate.Apply(new DoubleAnimation(startTop, _finalTop, duration) { EasingFunction = ease });
            animY.Completed += (s, e) => FinishTransitionVisuals();

            BeginAnimation(HorizontalOffsetProperty, animX);
            BeginAnimation(VerticalOffsetProperty, animY);
            if (startOpacity < 1.0)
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

        /// <summary>启动不透明度动画（新页淡入 / 可选轻微淡入）。旧页不再淡出，故无需 handoff 分支。</summary>
        private void StartOpacityAnimation(double from, double to, TimeSpan duration,
            EasingFunctionBase ease, Action? completed)
        {
            var anim = AnimationFrameRate.Apply(new DoubleAnimation(from, to, duration) { EasingFunction = ease });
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
        /// 移除全部过渡动画并把视觉本地值同步到「动画终点」；只动视觉，不改状态标志、不发日志。
        /// <para>★ 顺序关键：必须<b>先写本地值、再摘动画</b>。<c>BeginAnimation(dp, null)</c>
        /// 会让 DP 立刻回落到本地值，而本地值此前是 <c>PrepareTransition</c> 写入的「旧页起点」；
        /// Popup 对 Offset 的响应是同步移动原生 HWND，于是新页动画收尾会先跳回旧位置，
        /// 再被 <c>UpdatePosition()</c> 拉回来 —— 用户看到的正是「动画结束后闪一下」。</para>
        /// <para>供 <c>Closed</c> 事件兜底：Popup 被任何外部路径关掉时，动画不会有
        /// Completed 收尾，若不清理，下次复用这个缓存实例会看到半透明 / 位置停在旧页处。</para>
        /// </summary>
        /// <param name="keepTransparent">
        /// 旧页淡出结束、窗口即将隐藏时传 true：本地 Opacity 保持 0，避免淡完的旧页回闪。
        /// </param>
        internal void ClearTransitionVisuals(bool keepTransparent = false)
        {
            if (IsDisposed) return;

            // 1. 先把本地值写成动画终点。动画仍在生效时赋本地值不改变当前有效值，
            //    因此不会触发 Popup 同步移动 HWND。
            if (_hasPositionSnapshot && _resolvedPlacement >= 0)
            {
                HorizontalOffset = _finalLeft;
                VerticalOffset = _finalTop;
            }
            RootBorder.Opacity = IconPageMetrics.TransitionEndOpacity(keepTransparent);

            // 2. 再摘动画：此刻 DP 直接回落到刚写好的终点，无任何跳变。
            BeginAnimation(HorizontalOffsetProperty, null);
            BeginAnimation(VerticalOffsetProperty, null);
            RootBorder.BeginAnimation(UIElement.OpacityProperty, null);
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
                if (close)
                {
                    // ★ 旧写法是「先 ClearTransitionVisuals()（把淡到 0 的 Opacity 恢复成 1.0），
                    //   再 IsOpen=false」。Popup 隐藏 / Closed 可能晚一帧，期间旧页会以
                    //   100% 不透明重新出现在屏幕上，即「旧页残留再消失」。
                    //   现在：淡出中的页先隐藏 HWND（此时动画值仍是 0），隐藏后才清理，
                    //   且清理时保持透明，直到下次 Opened 复位。
                    bool fading = _transitionFading;
                    _fadeOutHidden = fading;
                    IsOpen = false;
                    ClearTransitionVisuals(keepTransparent: fading);
                }
                else
                {
                    _fadeOutHidden = false; // 中止后本页继续可见，不允许保留透明锁
                    ClearTransitionVisuals();
                    if (IsOpen) UpdatePosition();
                }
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
