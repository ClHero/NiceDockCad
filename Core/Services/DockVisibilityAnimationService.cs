using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面显隐滑入滑出：显示时从布局方向外侧滑入 + 淡入，隐藏时反向滑出 + 淡出。
    /// <para>
    /// ★ 只动 <see cref="GlassBorder"/> 的 RenderTransform(TranslateTransform) + Opacity，
    ///   不改 window.Left/Top —— 持久化的真实坐标不能被动画污染（多屏 DIP 铁律）。
    ///   动画结束一律归零，PointToScreen 定位不受残留变换影响。
    /// </para>
    /// ★ 隐藏动画先播完再真正 Hide()：期间窗口仍可见、仍可被热键再次唤出，
    ///   用 _hideToken 代数确保"快速连按"时旧的隐藏动画不会把新显示的窗口关掉。
    /// </summary>
    public sealed class DockVisibilityAnimationService
    {
        private Window? _window;
        private FrameworkElement? _shell;
        private bool _enabled = true;
        private int _hideToken;
        private bool _hideAnimating;

        /// <summary>隐藏动画期间为 true：主界面按钮 hover 应暂缓弹出 IconPage。</summary>
        internal bool IsHideAnimating => _hideAnimating;

        public void Attach(Window window, FrameworkElement shell)
        {
            _window = window;
            _shell = shell;
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            if (!enabled) Reset();
        }

        /// <summary>
        /// 显示：先 Show() 再播滑入。动画中的 render transform 会被 StartSlide 的显式 From 覆盖，
        /// 因此重复调用不会叠加位移。
        /// </summary>
        public void AnimatedShow(LayoutMode mode)
        {
            var window = _window;
            var shell = _shell;
            if (window == null || shell == null) { window?.Show(); return; }

            // 新一次显示作废旧隐藏动画的 Completed 回调。
            _hideToken++;
            _hideAnimating = false;

            if (!_enabled || !SystemParameters.ClientAreaAnimation)
            {
                Reset();
                window.Show();
                return;
            }

            var (dx, dy) = DockMetrics.VisibilitySlideOffset(mode);
            shell.Opacity = 0;
            var translate = EnsureTranslate(shell);
            translate.X = dx;
            translate.Y = dy;

            window.Show();

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = AnimationFrameRate.Apply(new DoubleAnimation(0, 1,
                TimeSpan.FromSeconds(DockMetrics.VisibilityDurationSeconds)) { EasingFunction = ease });
            var animX = AnimationFrameRate.Apply(new DoubleAnimation(dx, 0,
                TimeSpan.FromSeconds(DockMetrics.VisibilityDurationSeconds)) { EasingFunction = ease });
            var animY = AnimationFrameRate.Apply(new DoubleAnimation(dy, 0,
                TimeSpan.FromSeconds(DockMetrics.VisibilityDurationSeconds)) { EasingFunction = ease });
            animY.Completed += (_, _) => Reset();
            shell.BeginAnimation(UIElement.OpacityProperty, fade);
            translate.BeginAnimation(TranslateTransform.XProperty, animX);
            translate.BeginAnimation(TranslateTransform.YProperty, animY);
        }

        /// <summary>
        /// 隐藏：先播滑出淡出，动画结束才真正 Hide()。若期间再次显示，token 失效不会误关。
        /// </summary>
        public void AnimatedHide(LayoutMode mode)
        {
            var window = _window;
            var shell = _shell;
            if (window == null || shell == null) { window?.Hide(); return; }

            int token = ++_hideToken;
            if (!_enabled || !SystemParameters.ClientAreaAnimation)
            {
                Reset();
                window.Hide();
                return;
            }

            var (dx, dy) = DockMetrics.VisibilitySlideOffset(mode);
            var translate = EnsureTranslate(shell);
            // 起点用当前值：连续触发时从当前可见位置继续，不会跳回 0。
            double fromX = translate.X;
            double fromY = translate.Y;

            _hideAnimating = true;
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
            var duration = TimeSpan.FromSeconds(DockMetrics.VisibilityDurationSeconds);
            var fade = AnimationFrameRate.Apply(new DoubleAnimation(shell.Opacity, 0, duration) { EasingFunction = ease });
            var animX = AnimationFrameRate.Apply(new DoubleAnimation(fromX, dx, duration) { EasingFunction = ease });
            var animY = AnimationFrameRate.Apply(new DoubleAnimation(fromY, dy, duration) { EasingFunction = ease });
            animY.Completed += (_, _) =>
            {
                // token 校验：期间若有新的显示 / 隐藏，本次回调直接作废。
                if (token == _hideToken && window.Visibility == Visibility.Visible)
                {
                    Reset();
                    window.Hide();
                }
                _hideAnimating = false;
            };
            shell.BeginAnimation(UIElement.OpacityProperty, fade);
            translate.BeginAnimation(TranslateTransform.XProperty, animX);
            translate.BeginAnimation(TranslateTransform.YProperty, animY);
        }

        /// <summary>立即复位所有变换与透明度（总开关关闭 / 窗口关闭）。</summary>
        public void Reset()
        {
            if (_shell == null) return;
            _shell.BeginAnimation(UIElement.OpacityProperty, null);
            _shell.Opacity = 1;
            if (_shell.RenderTransform is TranslateTransform t)
            {
                t.BeginAnimation(TranslateTransform.XProperty, null);
                t.BeginAnimation(TranslateTransform.YProperty, null);
                t.X = 0;
                t.Y = 0;
            }
            _shell.RenderTransform = null;
            _hideAnimating = false;
        }

        /// <summary>取得（或创建）专用的滑入变换；不与扫描光线 / 悬停变换共用。</summary>
        private static TranslateTransform EnsureTranslate(FrameworkElement element)
        {
            if (element.RenderTransform is TranslateTransform existing) return existing;
            var t = new TranslateTransform(0, 0);
            element.RenderTransform = t;
            return t;
        }
    }
}
