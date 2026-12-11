using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面背景动画服务：管理四种互斥的柔和背景动画（呼吸光晕 / 极光流带 / 渐变流动 / 星尘闪烁）。
    /// <para>
    /// ★ 与扫光服务 <see cref="DockSweepAnimationService"/> 平级，二者由 <c>MainWindow</c> 统一调度，
    ///   保证任一时刻最多只有一种背景动画在跑（互斥单选）。
    /// </para>
    /// ★ 安全铁律（踩过坑）：
    ///   1. 只动 <see cref="UIElement.Opacity"/> / <see cref="UIElement.RenderTransform"/>，不碰布局；
    ///   2. 所有层都在 MainContainer 下方且 IsHitTestVisible=False，绝不参与按钮命中；
    ///   3. 每个 host 尺寸变化时重设圆角 Clip，动画不从外壳四角冒出；
    ///   4. 关闭 / 切换时先停表再复位，系统开启「减少动态效果」时全部停表隐藏。
    /// </para>
    /// </summary>
    public sealed class DockAmbientAnimationService : IDisposable
    {
        // XAML 中各动画层的命名引用
        private FrameworkElement? _host;             // 承载所有背景层的 Grid（负责尺寸 + Clip）
        private UIElement? _glow;                    // 呼吸光晕
        private UIElement? _aurora;                  // 极光流带
        private UIElement? _flow;                    // 渐变流动
        private Canvas? _stardust;                   // 星尘容器
        private TranslateTransform? _auroraTransform;
        private TranslateTransform? _flowTransform;

        private DockAnimationKind _kind = DockAnimationKind.Sweep;
        private bool _enabled;
        private bool _applied;

        /// <summary>绑定 XAML 背景层。圆角 Clip 尺寸由 host 驱动。</summary>
        public void Attach(
            FrameworkElement host,
            UIElement glow,
            UIElement aurora,
            UIElement flow,
            Canvas stardust,
            TranslateTransform auroraTransform,
            TranslateTransform flowTransform)
        {
            _host = host;
            _glow = glow;
            _aurora = aurora;
            _flow = flow;
            _stardust = stardust;
            _auroraTransform = auroraTransform;
            _flowTransform = flowTransform;
            _host.SizeChanged += OnHostSizeChanged;
        }

        /// <summary>
        /// 配置变更 / 互斥切换时调用。值未变则不重启，避免设置保存时背景闪一下。
        /// </summary>
        public void SetEnabled(bool enabled, DockAnimationKind kind)
        {
            if (_enabled == enabled && _kind == kind && _applied) return;
            _enabled = enabled;
            _kind = kind;
            Apply();
        }

        private void OnHostSizeChanged(object? sender, SizeChangedEventArgs e) => Apply();

        private void Apply()
        {
            if (_host == null) return;
            _applied = true;

            double w = _host.ActualWidth;
            double h = _host.ActualHeight;
            _host.Clip = w > 0 && h > 0
                ? new RectangleGeometry(new Rect(0, 0, w, h), DockMetrics.ShellCornerRadius, DockMetrics.ShellCornerRadius)
                : null;

            // 停掉所有旧动画（无论接下来是否启用，都先归位，杜绝叠加）
            StopAll();

            if (!_enabled || !SystemParameters.ClientAreaAnimation)
                return;

            switch (_kind)
            {
                case DockAnimationKind.BreathingGlow:
                    StartGlow();
                    break;
                case DockAnimationKind.Aurora:
                    StartAurora(w);
                    break;
                case DockAnimationKind.FlowingGradient:
                    StartFlow(w);
                    break;
                case DockAnimationKind.Stardust:
                    StartStardust(w, h);
                    break;
                // Sweep 由 DockSweepAnimationService 负责，这里保持全部隐藏
            }
        }

        #region 呼吸光晕
        private void StartGlow()
        {
            if (_glow == null) return;
            _glow.Visibility = Visibility.Visible;
            var anim = new DoubleAnimation(0.10, 0.42, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _glow.BeginAnimation(UIElement.OpacityProperty, anim);
        }
        #endregion

        #region 极光流带
        private void StartAurora(double hostWidth)
        {
            if (_aurora == null || _auroraTransform == null) return;
            _aurora.Visibility = Visibility.Visible;
            double bandWidth = Math.Max(24, hostWidth * DockMetrics.AuroraBandRatio);
            if (_aurora is FrameworkElement fe) fe.Width = bandWidth;

            var (from, to) = DockMetrics.AuroraBounds(hostWidth, bandWidth);
            var move = new DoubleAnimation(from, to, TimeSpan.FromSeconds(DockMetrics.AmbientAuroraSeconds))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            _auroraTransform.BeginAnimation(TranslateTransform.XProperty, move);

            var breathe = new DoubleAnimation(0.18, 0.5, TimeSpan.FromSeconds(DockMetrics.AmbientAuroraSeconds / 2))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _aurora.BeginAnimation(UIElement.OpacityProperty, breathe);
        }
        #endregion

        #region 渐变流动
        private void StartFlow(double hostWidth)
        {
            if (_flow == null || _flowTransform == null) return;
            _flow.Visibility = Visibility.Visible;
            // 渐变带比面板宽一倍，左右各伸出半屏；平移一个带宽后循环，两端都在裁剪区外无跳变。
            double bandWidth = Math.Max(48, hostWidth);
            if (_flow is FrameworkElement fe) fe.Width = bandWidth * 2;

            var move = new DoubleAnimation(-bandWidth, 0, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            _flowTransform.BeginAnimation(TranslateTransform.XProperty, move);
        }
        #endregion

        #region 星尘闪烁
        private void StartStardust(double hostWidth, double hostHeight)
        {
            if (_stardust == null) return;
            _stardust.Visibility = Visibility.Visible;
            _stardust.Children.Clear();

            for (int i = 0; i < DockMetrics.StardustCount; i++)
            {
                var (nx, ny) = DockMetrics.StardustPosition(i, DockMetrics.StardustCount);
                double size = i % 2 == 0 ? 4 : 3;
                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = Application.Current?.TryFindResource("Sweep.Brush") as Brush ?? Brushes.White,
                    Opacity = 0
                };
                Canvas.SetLeft(dot, nx * Math.Max(0, hostWidth - size));
                Canvas.SetTop(dot, ny * Math.Max(0, hostHeight - size));
                _stardust.Children.Add(dot);

                var twinkle = new DoubleAnimation(0.12, 0.7,
                    TimeSpan.FromSeconds(DockMetrics.StardustTwinkleSeconds))
                {
                    BeginTime = TimeSpan.FromSeconds(DockMetrics.StardustDelay(i)),
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                dot.BeginAnimation(UIElement.OpacityProperty, twinkle);
            }
        }
        #endregion

        /// <summary>停掉所有背景动画、隐藏所有层并归位。互斥切换的第一步。</summary>
        private void StopAll()
        {
            HideAndStop(_glow);
            HideAndStop(_aurora);
            HideAndStop(_flow);

            if (_auroraTransform != null)
            {
                _auroraTransform.BeginAnimation(TranslateTransform.XProperty, null);
                _auroraTransform.X = -DockMetrics.SweepBarWidth;
            }
            if (_flowTransform != null)
            {
                _flowTransform.BeginAnimation(TranslateTransform.XProperty, null);
                _flowTransform.X = -DockMetrics.SweepBarWidth;
            }
            if (_stardust != null)
            {
                foreach (UIElement child in _stardust.Children)
                    child.BeginAnimation(UIElement.OpacityProperty, null);
                _stardust.Children.Clear();
                _stardust.Visibility = Visibility.Collapsed;
            }
        }

        private static void HideAndStop(UIElement? element)
        {
            if (element == null) return;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Visibility = Visibility.Collapsed;
        }

        public void Dispose()
        {
            if (_host != null) _host.SizeChanged -= OnHostSizeChanged;
            StopAll();
            _host = null;
            _glow = null;
            _aurora = null;
            _flow = null;
            _stardust = null;
            _auroraTransform = null;
            _flowTransform = null;
        }
    }
}
