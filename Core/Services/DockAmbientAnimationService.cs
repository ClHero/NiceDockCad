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
    /// ★ 与扫描光线服务 <see cref="DockSweepAnimationService"/> 平级，二者由 <c>MainWindow</c> 统一调度，
    ///   保证任一时刻最多只有一种背景动画在跑（互斥单选）。
    /// </para>
    /// ★ 安全铁律（踩过坑）：
    ///   1. 只动 <see cref="UIElement.Opacity"/> / <see cref="Brush.RelativeTransform"/>，不碰布局；
    ///   2. ★ 绝不设置动画矩形的 Width —— 窗口是 SizeToContent，超宽子元素会把窗口撑大，
    ///      且 ActualWidth 变大 → SizeChanged → 再设更宽的 Width，形成正反馈直到撞到屏幕边界
    ///      （渐变流动曾因此把面板撑到双屏宽）。所有矩形在 XAML 里一律 Stretch 铺满面板；
    ///   3. 所有层都在 MainContainer 下方且 IsHitTestVisible=False，绝不参与按钮命中；
    ///   4. 每个 host 尺寸变化时重设圆角 Clip，动画不从外壳四角冒出；
    ///   5. 关闭 / 切换时先停表再复位，系统开启「减少动态效果」时全部停表隐藏。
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
        // ★ 动的是画刷的相对平移，不是元素的 RenderTransform：
        //   平移一个相对单位 = 一个渐变周期，配合 SpreadMethod=Repeat 首尾同色实现无缝循环。
        private TranslateTransform? _auroraBrushTransform;
        private TranslateTransform? _flowBrushTransform;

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
            TranslateTransform auroraBrushTransform,
            TranslateTransform flowBrushTransform)
        {
            _host = host;
            _glow = glow;
            _aurora = aurora;
            _flow = flow;
            _stardust = stardust;
            _auroraBrushTransform = auroraBrushTransform;
            _flowBrushTransform = flowBrushTransform;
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
            // 圆角 Clip：防止背景动画从外壳四角冒出（Border 的 CornerRadius 不裁剪子元素）。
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
                    StartAurora();
                    break;
                case DockAnimationKind.FlowingGradient:
                    StartFlow();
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
            // Fill 是纯白 + 径向遮罩，透明度直接决定可见强度；
            // 旧值 0.10~0.42 叠上 Sweep.Brush 的 0x40 太弱，这里抬到 0.28~0.78。
            var anim = new DoubleAnimation(0.28, 0.78, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _glow.BeginAnimation(UIElement.OpacityProperty, anim);
        }
        #endregion

        #region 极光流带
        private void StartAurora()
        {
            if (_aurora == null || _auroraBrushTransform == null) return;
            _aurora.Visibility = Visibility.Visible;

            // 平移画刷一个相对周期（X: 0 → -1），Repeat + 首尾同色 → 无缝七彩横流。
            // 只动画 RelativeTransform，矩形本身 Stretch 不动，绝不撑宽窗口。
            var move = new DoubleAnimation(0, -1, TimeSpan.FromSeconds(DockMetrics.AmbientAuroraSeconds))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            _auroraBrushTransform.BeginAnimation(TranslateTransform.XProperty, move);

            var breathe = new DoubleAnimation(0.42, 0.82, TimeSpan.FromSeconds(DockMetrics.AmbientAuroraSeconds / 2))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _aurora.BeginAnimation(UIElement.OpacityProperty, breathe);
        }
        #endregion

        #region 渐变流动
        private void StartFlow()
        {
            if (_flow == null || _flowBrushTransform == null) return;
            _flow.Visibility = Visibility.Visible;

            // 对角平移画刷一个周期（X、Y 同步 0 → -1），Repeat + 首尾同色 → 无缝质感流动。
            // 旧实现把矩形 Width 设为 hostWidth*2 是撑宽根因，已彻底移除。
            var moveX = new DoubleAnimation(0, -1, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            _flowBrushTransform.BeginAnimation(TranslateTransform.XProperty, moveX);
            var moveY = new DoubleAnimation(0, -1, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            _flowBrushTransform.BeginAnimation(TranslateTransform.YProperty, moveY);

            var breathe = new DoubleAnimation(0.36, 0.64, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds / 2))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _flow.BeginAnimation(UIElement.OpacityProperty, breathe);
        }
        #endregion

        #region 星尘闪烁
        private void StartStardust(double hostWidth, double hostHeight)
        {
            if (_stardust == null) return;
            _stardust.Visibility = Visibility.Visible;
            _stardust.Children.Clear();

            // ★ 每次「显示 / 重新切回」都换种子：位置不再固定，隐藏后再出现必然不同。
            //   Guid 保证短时间内连续切换也不会撞种子；同一 seed 同时驱动尺寸/相位随机，
            //   同一次展现内的光点节奏各异，不会整排同步呼吸。
            int seed = HashCode.Combine(Environment.TickCount, Guid.NewGuid().GetHashCode());
            var positions = DockMetrics.StardustRandomPositions(DockMetrics.StardustCount, seed);
            var rng = new Random(seed ^ 0x5F3759DF);

            double width = Math.Max(0, hostWidth);
            double height = Math.Max(0, hostHeight);

            foreach (var (nx, ny) in positions)
            {
                double size = 4 + rng.NextDouble() * 5;   // 4~9px，大小不一更像星尘
                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = Brushes.White,
                    Opacity = 0
                };
                // 以随机点为圆心摆放，再夹回画布内，避免边缘点被圆角 Clip 吃掉一半。
                Canvas.SetLeft(dot, Math.Max(0, nx * width - size / 2));
                Canvas.SetTop(dot, Math.Max(0, ny * height - size / 2));
                _stardust.Children.Add(dot);

                // 基准 1.1s × 0.7~1.3 随机系数：比旧值 2.8s 明显加快，又不至于闪成噪点。
                double seconds = DockMetrics.StardustTwinkleSeconds * (0.7 + rng.NextDouble() * 0.6);
                var twinkle = new DoubleAnimation(0.15, 0.95, TimeSpan.FromSeconds(seconds))
                {
                    BeginTime = TimeSpan.FromSeconds(rng.NextDouble() * DockMetrics.StardustTwinkleSeconds),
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

            if (_auroraBrushTransform != null)
            {
                _auroraBrushTransform.BeginAnimation(TranslateTransform.XProperty, null);
                _auroraBrushTransform.X = 0;
            }
            if (_flowBrushTransform != null)
            {
                _flowBrushTransform.BeginAnimation(TranslateTransform.XProperty, null);
                _flowBrushTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _flowBrushTransform.X = 0;
                _flowBrushTransform.Y = 0;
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
            _auroraBrushTransform = null;
            _flowBrushTransform = null;
        }
    }
}
