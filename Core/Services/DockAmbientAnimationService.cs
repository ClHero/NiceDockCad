using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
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
        private SolidColorBrush? _glowBrush;         // 呼吸光晕的 Fill：每次呼吸换一个颜色
        private UIElement? _aurora;                  // 极光流带
        private UIElement? _flow;                    // 渐变流动
        private Canvas? _stardust;                   // 星尘容器
        // ★ 动的是画刷的相对平移，不是元素的 RenderTransform：
        //   平移一个相对单位 = 一个渐变周期，配合 SpreadMethod=Repeat 首尾同色实现无缝循环。
        private TranslateTransform? _auroraBrushTransform;
        private TranslateTransform? _flowBrushTransform;

        /// <summary>星尘光点的运行时状态：位移用 TranslateTransform，只走合成不触发布局。</summary>
        private sealed class StardustDot
        {
            public Ellipse Element = null!;
            public TranslateTransform Transform = null!;
            public double BaseX;   // 当前视觉位置的基准（Canvas.Left）
            public double BaseY;
            public double Size;
        }

        private readonly List<StardustDot> _stardustDots = new();
        private DispatcherTimer? _stardustMoveTimer;
        private Random? _stardustRng;
        private double _stardustWidth;
        private double _stardustHeight;

        private DockAnimationKind _kind = DockAnimationKind.Sweep;
        private bool _enabled;
        private bool _applied;

        /// <summary>绑定 XAML 背景层。圆角 Clip 尺寸由 host 驱动。</summary>
        public void Attach(
            FrameworkElement host,
            UIElement glow,
            SolidColorBrush glowBrush,
            UIElement aurora,
            UIElement flow,
            Canvas stardust,
            TranslateTransform auroraBrushTransform,
            TranslateTransform flowBrushTransform)
        {
            _host = host;
            _glow = glow;
            _glowBrush = glowBrush;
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

            // 明灭：一次“亮起→熄灭→亮起”为一个完整呼吸，时长 2 × AmbientSlowSeconds。
            var anim = new DoubleAnimation(0.28, 0.78, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _glow.BeginAnimation(UIElement.OpacityProperty, anim);

            // 色彩：每个完整呼吸换一次调色板颜色。DiscreteColorKeyFrame 让换色发生在
            // 呼吸的明暗周期边界，而不是渐变到一半才变，观感更像“一呼一吸换一种颜色”。
            if (_glowBrush != null)
            {
                int n = DockAmbientPalette.Colors.Length;
                double breath = DockMetrics.AmbientSlowSeconds * 2;
                var colors = new ColorAnimationUsingKeyFrames
                {
                    Duration = TimeSpan.FromSeconds(breath * n),
                    RepeatBehavior = RepeatBehavior.Forever
                };
                for (int i = 0; i < n; i++)
                    colors.KeyFrames.Add(new DiscreteColorKeyFrame(
                        DockAmbientPalette.At(i), KeyTime.FromTimeSpan(TimeSpan.FromSeconds(breath * i))));
                _glowBrush.BeginAnimation(SolidColorBrush.ColorProperty, colors);
            }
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

            // ★ 与极光流带区分：极光横向平移 X，渐变流动只平移 Y —— 色带自上而下流动。
            //   XAML 里 Fill 的渐变轴已改为垂直(0,0→0,1)、遮罩改为横向淡出，
            //   否则上下淡出遮罩会把纵向流动的色带吃掉。
            // 旧实现把矩形 Width 设为 hostWidth*2 是撑宽根因，已彻底移除。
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
            _stardustDots.Clear();

            // ★ 每次「显示 / 重新切回」都换种子：位置不再固定，隐藏后再出现必然不同。
            //   Guid 保证短时间内连续切换也不会撞种子；同一 seed 同时驱动尺寸/相位/颜色随机。
            int seed = HashCode.Combine(Environment.TickCount, Guid.NewGuid().GetHashCode());
            var positions = DockMetrics.StardustRandomPositions(DockMetrics.StardustCount, seed);
            var rng = new Random(seed ^ 0x5F3759DF);
            _stardustRng = rng;
            _stardustWidth = Math.Max(0, hostWidth);
            _stardustHeight = Math.Max(0, hostHeight);

            foreach (var (nx, ny) in positions)
            {
                double size = 4 + rng.NextDouble() * 5;   // 4~9px，大小不一更像星尘
                double left = Math.Max(0, nx * _stardustWidth - size / 2);
                double top = Math.Max(0, ny * _stardustHeight - size / 2);

                // ★ 彩色光点：取自共用调色板，浅色主题下也不会被白底吃掉。
                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = new SolidColorBrush(DockAmbientPalette.Pick(rng)),
                    Opacity = 0
                };
                var translate = new TranslateTransform(0, 0);
                dot.RenderTransform = translate;
                Canvas.SetLeft(dot, left);
                Canvas.SetTop(dot, top);
                _stardust.Children.Add(dot);
                _stardustDots.Add(new StardustDot
                {
                    Element = dot,
                    Transform = translate,
                    BaseX = left,
                    BaseY = top,
                    Size = size
                });

                // 基准 1.1s × 0.7~1.3 随机系数：比旧值 2.8s 明显加快，又不至于闪成噪点。
                double seconds = DockMetrics.StardustTwinkleSeconds * (0.7 + rng.NextDouble() * 0.6);
                var twinkle = new DoubleAnimation(0.25, 0.95, TimeSpan.FromSeconds(seconds))
                {
                    BeginTime = TimeSpan.FromSeconds(rng.NextDouble() * DockMetrics.StardustTwinkleSeconds),
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                dot.BeginAnimation(UIElement.OpacityProperty, twinkle);
            }

            // ★ 用户反馈的重点：位置不能只在切换动画类型时随机，播放期间也要持续变化。
            StartStardustMoveTimer();
        }

        /// <summary>启动“播放中持续换位”的定时器；重排用位移动画过渡，不瞬移。</summary>
        private void StartStardustMoveTimer()
        {
            StopStardustMoveTimer();
            _stardustMoveTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromSeconds(DockMetrics.StardustMoveIntervalSeconds)
            };
            _stardustMoveTimer.Tick += OnStardustMoveTick;
            _stardustMoveTimer.Start();
        }

        private void StopStardustMoveTimer()
        {
            if (_stardustMoveTimer == null) return;
            _stardustMoveTimer.Stop();
            _stardustMoveTimer.Tick -= OnStardustMoveTick;
            _stardustMoveTimer = null;
        }

        private void OnStardustMoveTick(object? sender, EventArgs e) => MoveStardustDots();

        /// <summary>
        /// 播放期间重新随机全部光点位置。
        /// ★ 只动 TranslateTransform：先“重定基准”到当前视觉位置（画面不跳），
        ///   再把位移从 0 缓动到新目标，避免直接改 Canvas.Left/Top 触发布局。
        /// </summary>
        private void MoveStardustDots()
        {
            if (_stardustRng == null || _stardustDots.Count == 0) return;

            var targets = DockMetrics.StardustRandomPositions(_stardustDots.Count, _stardustRng.Next());
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            var duration = TimeSpan.FromSeconds(DockMetrics.StardustMoveDurationSeconds);

            for (int i = 0; i < _stardustDots.Count; i++)
            {
                var dot = _stardustDots[i];
                // 关键：先读取动画中的当前位移，再停表重定基准，视觉位置保持连续。
                double visualX = dot.BaseX + dot.Transform.X;
                double visualY = dot.BaseY + dot.Transform.Y;
                dot.Transform.BeginAnimation(TranslateTransform.XProperty, null);
                dot.Transform.BeginAnimation(TranslateTransform.YProperty, null);
                dot.BaseX = visualX;
                dot.BaseY = visualY;
                dot.Transform.X = 0;
                dot.Transform.Y = 0;

                double targetX = Math.Max(0, targets[i].Nx * _stardustWidth - dot.Size / 2);
                double targetY = Math.Max(0, targets[i].Ny * _stardustHeight - dot.Size / 2);

                dot.Transform.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(0, targetX - visualX, duration) { EasingFunction = ease });
                dot.Transform.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, targetY - visualY, duration) { EasingFunction = ease });
            }
        }
        #endregion

        /// <summary>停掉所有背景动画、隐藏所有层并归位。互斥切换的第一步。</summary>
        private void StopAll()
        {
            HideAndStop(_glow);
            HideAndStop(_aurora);
            HideAndStop(_flow);

            // 呼吸光晕的换色动画与明灭动画必须一起停，否则互斥切走后画刷仍在后台跳色。
            if (_glowBrush != null)
            {
                _glowBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _glowBrush.Color = DockAmbientPalette.At(0);
            }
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

            StopStardustMoveTimer();
            _stardustRng = null;
            if (_stardust != null)
            {
                // UIElementCollection 枚举出 object，必须显式声明 UIElement，否则无法调 BeginAnimation。
                foreach (UIElement child in _stardust.Children)
                {
                    child.BeginAnimation(UIElement.OpacityProperty, null);
                    if (child.RenderTransform is TranslateTransform t)
                    {
                        t.BeginAnimation(TranslateTransform.XProperty, null);
                        t.BeginAnimation(TranslateTransform.YProperty, null);
                    }
                }
                _stardust.Children.Clear();
                _stardustDots.Clear();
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
            _glowBrush = null;
            _aurora = null;
            _flow = null;
            _stardust = null;
            _stardustRng = null;
            _auroraBrushTransform = null;
            _flowBrushTransform = null;
        }
    }
}
