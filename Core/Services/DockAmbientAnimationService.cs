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
        private Path? _flowPath;                     // 渐变流动：正弦色带几何
        private TranslateTransform? _flowWaveTransform;  // 波形横向漂移（相位）
        private TranslateTransform? _flowDropTransform;  // 整条色带向下流动
        // ★ 动的是画刷的相对平移，不是元素的 RenderTransform：
        //   平移一个相对单位 = 一个渐变周期，配合 SpreadMethod=Repeat 首尾同色实现无缝循环。
        private TranslateTransform? _auroraBrushTransform;
        private TranslateTransform? _flowBrushTransform;

        /// <summary>
        /// 星尘光点的运行时状态。★ 光点在一次明灭周期内【绝不动位置】：
        /// 只在透明度回到 0 后换到新的随机点，用户看到的才是“原地闪烁、随机出现”。
        /// </summary>
        private sealed class StardustDot
        {
            public FrameworkElement Element = null!;
            /// <summary>核心（最亮小球）直径。</summary>
            public double Size;
            /// <summary>含光晕的外接直径 —— 布点与换位都按它居中，否则光晕会被画布边缘裁掉。</summary>
            public double Extent;
        }

        // ★ 正在动画的「目标 + 属性」：停帧时把当前值固化成基值，然后切断时钟。
        //   不能只 Pause 时钟——暂停后属性会回落到基值，而图层的基值是 Opacity=0，会闪。
        private readonly List<AnimatedProperty> _animated = new();

        private readonly List<StardustDot> _stardustDots = new();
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
            TranslateTransform flowBrushTransform,
            Path flowPath,
            TranslateTransform flowWaveTransform,
            TranslateTransform flowDropTransform)
        {
            _host = host;
            _glow = glow;
            _glowBrush = glowBrush;
            _aurora = aurora;
            _flow = flow;
            _stardust = stardust;
            _auroraBrushTransform = auroraBrushTransform;
            _flowBrushTransform = flowBrushTransform;
            _flowPath = flowPath;
            _flowWaveTransform = flowWaveTransform;
            _flowDropTransform = flowDropTransform;
            _host.SizeChanged += OnHostSizeChanged;
            // 帧率上限变化时重启（已在跑的 timeline 不会自动变速）
            AnimationFrameRate.Changed += OnFrameRateChanged;
            BackgroundAnimationPause.Changed += SyncClockState;
        }

        private void OnFrameRateChanged() => Apply();

        /// <summary>把动画挂到元素属性上，并记下「目标 + 属性」，以便停帧时把当前值固化成基值。</summary>
        private void BeginTracked(UIElement target, DependencyProperty property, AnimationTimeline animation)
            => Track(target, property, animation);

        /// <summary>画刷 / 变换（Freezable）没有 BeginAnimation(clock) 重载，只能用 ApplyAnimationClock。</summary>
        private void BeginTracked(Animatable target, DependencyProperty property, AnimationTimeline animation)
            => Track(target, property, animation);

        private void Track(DependencyObject target, DependencyProperty property, AnimationTimeline animation)
        {
            var clock = animation.CreateClock();
            switch (target)
            {
                case UIElement element:
                    element.ApplyAnimationClock(property, clock);
                    break;
                case Animatable animatable:
                    animatable.ApplyAnimationClock(property, clock);
                    break;
                default:
                    return;
            }

            // 同一属性只保留最后一个时钟（星尘每轮都会重建，不清理会无限增长）。
            _animated.RemoveAll(e => ReferenceEquals(e.Target, target) && e.Property == property);
            _animated.Add(new AnimatedProperty(target, property, clock));
        }

        /// <summary>
        /// 停帧：**先把基值对齐当前显示值，再暂停时钟**。
        /// <para>
        /// ★「掉一帧」的真正机制：暂停的时钟退出逐帧求值，WPF 在随后某次属性失效 / 重绘时
        ///   按<b>基值</b>取值。这些图层的 XAML 基值是兜底的 <c>Opacity="0"</c>，
        ///   于是那一帧整层透明——下一帧时钟又被拉起来求值，层又出现。
        ///   于是画面在「当前相位」和「整层消失」之间来回跳，
        ///   实测约 250~300ms 一次、帧差 0 → 37 → 0 的方波。
        /// </para>
        /// <para>
        /// ★ 根治点不是"别暂停"，而是**让回落目标等于正在显示的画面**：
        ///   基值写成当前动画值后，无论求值走动画路径还是回落路径，看到的像素完全一致，闪的条件消失。
        /// </para>
        /// <para>
        /// ★ 保留时钟（Pause 而不是断开）是为了恢复时能原地续播：相位连续，不会从起点跳一下。
        /// </para>
        /// </summary>
        private void FreezeAnimated()
        {
            foreach (var entry in _animated)
            {
                // 先取当前生效值（此刻动画仍在跑，GetValue 拿到的就是屏上那一帧的值）。
                object current = entry.Target.GetValue(entry.Property);
                // 基值对齐：动画仍覆盖它，显示不变；一旦回落，回落到的也是同一画面。
                entry.Target.SetValue(entry.Property, current);
                entry.Clock.Controller?.Pause();
            }
        }

        /// <summary>恢复：原相位续播（基值已被对齐，恢复瞬间像素不变）。</summary>
        private void ResumeAnimated()
        {
            foreach (var entry in _animated)
                entry.Clock.Controller?.Resume();
        }

        private readonly struct AnimatedProperty
        {
            public AnimatedProperty(DependencyObject target, DependencyProperty property, AnimationClock clock)
            {
                Target = target;
                Property = property;
                Clock = clock;
            }

            public DependencyObject Target { get; }
            public DependencyProperty Property { get; }
            public AnimationClock Clock { get; }
        }

        /// <summary>
        /// 暂停门变化：暂停时冻结在当前画面（不闪、相位不丢），恢复时原地续播。
        /// <para>★ 根因与修法见 <see cref="FreezeAnimated"/>：不是"别暂停"，而是让基值等于显示值。</para>
        /// </summary>
        private void SyncClockState()
        {
            if (BackgroundAnimationPause.IsPaused)
                FreezeAnimated();
            else if (_animated.Count > 0)
                ResumeAnimated();
            else
                Apply();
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

        // ★ 尺寸变化只跟新裁剪，不重建动画：
        //   启动阶段 SizeToContent 会连发多次 SizeChanged，若每次 StopAll + 重建，
        //   背景层会在极短时间内「隐藏→显示」多次，肉眼就是启动时闪一下；
        //   而且重建会把呼吸/流动复位到起点。除星尘（布点依赖尺寸）外，动画本身与尺寸无关。
        private double _clipWidth = double.NaN;
        private double _clipHeight = double.NaN;

        private void OnHostSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (_host == null) return;
            UpdateHostClip();

            // 星尘的位置是绝对坐标，尺寸变了必须重新布点，否则会挤在角落。
            if (_applied && _enabled && _kind == DockAnimationKind.Stardust && AnimationGate.ShouldAnimate)
            {
                StopAll();
                StartStardust(_host.ActualWidth, _host.ActualHeight);
                SyncClockState();
            }
            // 正弦色带的几何按宿主尺寸生成，尺寸变了必须重建（含启动时首次完成布局）。
            else if (_applied && _enabled && _kind == DockAnimationKind.FlowingGradient && AnimationGate.ShouldAnimate)
            {
                StopAll();
                StartFlow();
                SyncClockState();
            }
        }

        private void UpdateHostClip()
        {
            if (_host == null) return;
            double w = _host.ActualWidth;
            double h = _host.ActualHeight;
            if (_clipWidth.Equals(w) && _clipHeight.Equals(h)) return;
            _clipWidth = w;
            _clipHeight = h;
            // 圆角 Clip：防止背景动画从外壳四角冒出（Border 的 CornerRadius 不裁剪子元素）。
            _host.Clip = w > 0 && h > 0
                ? new RectangleGeometry(new Rect(0, 0, w, h), DockMetrics.ShellCornerRadius, DockMetrics.ShellCornerRadius)
                : null;
        }

        private void Apply()
        {
            if (_host == null) return;
            _applied = true;

            double w = _host.ActualWidth;
            double h = _host.ActualHeight;

            UpdateHostClip();

            // 停掉所有旧动画（无论接下来是否启用，都先归位，杜绝叠加）
            StopAll();

            if (!_enabled || !AnimationGate.ShouldAnimate)
                return;

            // ★ 空闲停帧期间不建动画：恢复时 SyncClockState 会再调一次 Apply。
            if (BackgroundAnimationPause.IsPaused)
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
            var anim = AnimationFrameRate.Apply(
                new DoubleAnimation(0.28, 0.78, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            BeginTracked(_glow, UIElement.OpacityProperty, anim);
            // 色彩：每个完整呼吸换一次调色板颜色。DiscreteColorKeyFrame 让换色发生在
            // 呼吸的明暗周期边界，而不是渐变到一半才变，观感更像“一呼一吸换一种颜色”。
            if (_glowBrush != null)
            {
                int n = DockAmbientPalette.Colors.Length;
                double breath = DockMetrics.AmbientSlowSeconds * 2;
                var colors = AnimationFrameRate.Apply(new ColorAnimationUsingKeyFrames
                {
                    Duration = TimeSpan.FromSeconds(breath * n),
                    RepeatBehavior = RepeatBehavior.Forever
                });
                for (int i = 0; i < n; i++)
                    colors.KeyFrames.Add(new DiscreteColorKeyFrame(
                        DockAmbientPalette.At(i), KeyTime.FromTimeSpan(TimeSpan.FromSeconds(breath * i))));
                BeginTracked(_glowBrush, SolidColorBrush.ColorProperty, colors);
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
            var move = AnimationFrameRate.Apply(
                new DoubleAnimation(0, -1, TimeSpan.FromSeconds(DockMetrics.AmbientAuroraSeconds))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                });
            BeginTracked(_auroraBrushTransform, TranslateTransform.XProperty, move);

            var breathe = AnimationFrameRate.Apply(
                new DoubleAnimation(0.42, 0.82, TimeSpan.FromSeconds(DockMetrics.AmbientAuroraSeconds / 2))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            BeginTracked(_aurora, UIElement.OpacityProperty, breathe);
        }
        #endregion

        #region 渐变流动
        private void StartFlow()
        {
            if (_flow == null || _flowPath == null
                || _flowWaveTransform == null || _flowDropTransform == null) return;

            double w = _host?.ActualWidth ?? 0;
            double h = _host?.ActualHeight ?? 0;
            if (w <= 0 || h <= 0) return;

            _flow.Visibility = Visibility.Visible;

            // ★ 形态：若干条**平行正弦带**从上往下流。
            //   几何按宿主尺寸一次生成：横向多画一个波长（供相位漂移循环），
            //   纵向按 spacing 排满并多画一条（供整条下移一个 spacing 后无缝跳回）。
            double thickness = Math.Clamp(h * 0.15, 7, 20);
            double amplitude = Math.Clamp(h * 0.085, 3, 12);
            double wavelength = Math.Clamp(w * 0.42, 180, 420);
            double spacing = thickness + amplitude * 2 + Math.Clamp(h * 0.17, 8, 22);

            _flowPath.Data = BuildFlowRibbons(w, h, thickness, amplitude, wavelength, spacing);

            // 1) 整条向下流动：起点 0 → 一个 spacing，循环回跳时图案完全重合，看不到接缝。
            var drop = AnimationFrameRate.Apply(
                new DoubleAnimation(0, spacing, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                });
            BeginTracked(_flowDropTransform, TranslateTransform.YProperty, drop);

            // 2) 波形横向漂移：正弦以 wavelength 为周期，位移一个波长即无缝 → 波峰看起来在原地起伏。
            var wave = AnimationFrameRate.Apply(
                new DoubleAnimation(0, -wavelength, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds * 2.2))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                });
            BeginTracked(_flowWaveTransform, TranslateTransform.XProperty, wave);

            // 3) 色相沿色带流动（横向平移画刷一个相对周期）
            if (_flowBrushTransform != null)
            {
                var hue = AnimationFrameRate.Apply(
                    new DoubleAnimation(0, -1, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds * 3))
                    {
                        RepeatBehavior = RepeatBehavior.Forever
                    });
                BeginTracked(_flowBrushTransform, TranslateTransform.XProperty, hue);
            }

            var breathe = AnimationFrameRate.Apply(
                new DoubleAnimation(0.30, 0.56, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds / 2))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            BeginTracked(_flow, UIElement.OpacityProperty, breathe);
        }

        /// <summary>
        /// 生成「多条平行正弦带」几何：横向覆盖 [-wavelength, w + wavelength]，
        /// 纵向从 -spacing 排到 h + spacing，每条带宽 thickness、以 amplitude 起伏。
        /// </summary>
        private static Geometry BuildFlowRibbons(
            double width, double height,
            double thickness, double amplitude, double wavelength, double spacing)
        {
            var geometry = new StreamGeometry();

            using (var ctx = geometry.Open())
            {
                // 横向只多画一个波长：波形最多横向左移一个波长，够覆盖整块面板，面积尽量小。
                double x0 = 0;
                double x1 = width + wavelength;
                int bands = (int)Math.Ceiling((height + spacing * 2) / spacing) + 1;

                for (int band = 0; band < bands; band++)
                {
                    double centerY = -spacing + band * spacing;

                    // 上沿：左 → 右
                    bool started = false;
                    for (double x = x0; x <= x1; x += 6)
                    {
                        double y = centerY + amplitude * Math.Sin(2 * Math.PI * (x - x0) / wavelength) - thickness / 2;
                        if (!started)
                        {
                            ctx.BeginFigure(new Point(x, y), isFilled: true, isClosed: true);
                            started = true;
                        }
                        else
                        {
                            ctx.LineTo(new Point(x, y), isStroked: false, isSmoothJoin: true);
                        }
                    }

                    // 下沿：右 → 左，闭合出一条带
                    for (double x = x1; x >= x0; x -= 6)
                    {
                        double y = centerY + amplitude * Math.Sin(2 * Math.PI * (x - x0) / wavelength) + thickness / 2;
                        ctx.LineTo(new Point(x, y), isStroked: false, isSmoothJoin: true);
                    }
                }
            }

            geometry.Freeze();
            return geometry;
        }
        #endregion

        #region 星尘闪烁
        private void StartStardust(double hostWidth, double hostHeight)
        {
            if (_stardust == null) return;
            _stardust.Visibility = Visibility.Visible;
            _stardust.Children.Clear();
            _stardustDots.Clear();

            // ★ 每次「显示 / 重新切回」都换种子：初始位置不固定，隐藏后再出现必然不同。
            //   Guid 保证短时间内连续切换也不会撞种子；同一 seed 同时驱动尺寸/相位/颜色随机。
            int seed = HashCode.Combine(Environment.TickCount, Guid.NewGuid().GetHashCode());
            var positions = DockMetrics.StardustRandomPositions(DockMetrics.StardustCount, seed);
            var rng = new Random(seed ^ 0x5F3759DF);
            _stardustRng = rng;
            _stardustWidth = Math.Max(0, hostWidth);
            _stardustHeight = Math.Max(0, hostHeight);

            foreach (var (nx, ny) in positions)
            {
                // ★ 直径随机且明显分层：多数是小点、偶尔一颗大的。
                //   上限由 DockMetrics 按宿主高度收口（用户要求"最大不超过主界面高度"）。
                double size = DockMetrics.StardustDiameter(_stardustHeight, rng.NextDouble());
                double extent = size * DockMetrics.StardustHaloScale;
                double left = Math.Max(0, nx * _stardustWidth - extent / 2);
                double top = Math.Max(0, ny * _stardustHeight - extent / 2);

                // ★ 光点 = 光晕 + 核心 + 中心高光，三层径向渐变叠出来。
                //   不用 BlurEffect / DropShadowEffect：Effect 会在每帧透明度变化时重新光栅化整层，
                //   18 颗 × 144fps 直接吃掉一个核心；径向渐变是矢量填充，视觉上就是"被模糊的光源"，成本接近 0。
                var dot = CreateGlowDot(size, DockAmbientPalette.Pick(rng));
                Canvas.SetLeft(dot, left);
                Canvas.SetTop(dot, top);
                _stardust.Children.Add(dot);
                var state = new StardustDot { Element = dot, Size = size, Extent = extent };
                _stardustDots.Add(state);

                // 首轮用随机 BeginTime 错峰；之后每点按自己的节奏循环。
                StartTwinkle(state, firstRound: true);
            }
        }

        /// <summary>构造一颗带光晕的星尘：外层柔光、内核亮球、中心高光。</summary>
        private static Grid CreateGlowDot(double coreSize, Color color)
        {
            double halo = coreSize * DockMetrics.StardustHaloScale;
            double hot = Math.Max(1.5, coreSize * 0.42);

            var container = new Grid
            {
                Width = halo,
                Height = halo,
                Opacity = 0,
                IsHitTestVisible = false
            };

            container.Children.Add(new Ellipse { Width = halo, Height = halo, Fill = CreateHaloBrush(color) });
            container.Children.Add(new Ellipse
            {
                Width = coreSize,
                Height = coreSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = CreateCoreBrush(color)
            });
            container.Children.Add(new Ellipse
            {
                Width = hot,
                Height = hot,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = CreateHotspotBrush()
            });

            return container;
        }

        /// <summary>
        /// 外层光晕：多段停靠点模拟高斯衰减（这是"模糊感"的来源，而不是 BlurEffect）。
        /// 段数越多过渡越顺，两段式会出现肉眼可见的环。
        /// </summary>
        private static Brush CreateHaloBrush(Color color)
        {
            var brush = NewRadialBrush();
            brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0x78), 0.0));
            brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0x58), 0.25));
            brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0x30), 0.50));
            brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0x10), 0.75));
            brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0x00), 1.0));
            brush.Freeze();
            return brush;
        }

        /// <summary>核心亮球：中段仍是实色，边缘柔化，避免"硬边小圆点"。</summary>
        private static Brush CreateCoreBrush(Color color)
        {
            var brush = NewRadialBrush();
            brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0xF0), 0.0));
            brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0xB4), 0.35));
            brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0x50), 0.70));
            brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0x00), 1.0));
            brush.Freeze();
            return brush;
        }

        /// <summary>中心高光：偏白的一点，让光点有"光源"感而不是一块色斑。</summary>
        private static Brush CreateHotspotBrush()
        {
            var brush = NewRadialBrush();
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), 0.55));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
            brush.Freeze();
            return brush;
        }

        private static RadialGradientBrush NewRadialBrush()
            => new()
            {
                GradientOrigin = new Point(0.5, 0.5),
                Center = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };

        private static Color WithAlpha(Color color, byte alpha)
            => Color.FromArgb(alpha, color.R, color.G, color.B);

        /// <summary>
        /// 播放一次「淡入 → 最亮 → 淡出」。★ RepeatBehavior 故意不设 Forever：
        /// 必须在淡出结束时拿到 Completed，才能在【透明度为 0】这一刻换位。
        /// </summary>
        private void StartTwinkle(StardustDot dot, bool firstRound)
        {
            var rng = _stardustRng;
            if (rng == null || !_stardustDots.Contains(dot)) return;

            double jitter = DockMetrics.StardustTwinkleJitterMin
                          + rng.NextDouble() * (DockMetrics.StardustTwinkleJitterMax - DockMetrics.StardustTwinkleJitterMin);
            double half = DockMetrics.StardustCycleSeconds(jitter);   // 0.77~1.43s，单程
            double peak = 0.65 + rng.NextDouble() * 0.35;             // 亮度也逐轮微调

            var twinkle = AnimationFrameRate.Apply(
                new DoubleAnimation(0, peak, TimeSpan.FromSeconds(half))
                {
                    BeginTime = firstRound
                        ? TimeSpan.FromSeconds(rng.NextDouble() * DockMetrics.StardustTwinkleSeconds)
                        : TimeSpan.Zero,
                    AutoReverse = true,   // 正向淡入、反向淡出，总时长 2×half，结束时 Opacity=0
                    FillBehavior = FillBehavior.HoldEnd,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });

            // 换位的唯一入口：本轮完全淡出后，先挪到新随机点，再开始下一轮闪烁。
            twinkle.Completed += (_, _) => OnTwinkleCompleted(dot);
            // 换轮时 Track 会自动替换同一属性的旧记录，跟踪表不会随闪烁次数无限增长。
            Track(dot.Element, UIElement.OpacityProperty, twinkle);
        }

        private void OnTwinkleCompleted(StardustDot dot)
        {
            // 已经切走动画类型 / 释放时，旧动画的 Completed 可能迟到，直接忽略。
            if (_stardust == null || !_stardustDots.Contains(dot) || _stardustRng == null) return;
            // ★ 硬门槛：没完全淡出就绝不换位，杜绝“最亮时飘走”。
            if (!DockMetrics.StardustCanRelocate(dot.Element.Opacity)) return;

            // 延后一帧再重启，避免在动画 Completed 回调内部 BeginAnimation 引发重入。
            // 服务本身不是 DispatcherObject，借宿主元素的 Dispatcher 延后一帧。
            _stardust.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_stardustDots.Contains(dot) || _stardustRng == null) return;

                // ★ 此刻 Opacity 仍为 0（淡出终值被 HoldEnd 保持），搬位置用户看不见。
                //   绝不用 TranslateTransform 做可见位移——那会变成“最亮时飘走再消失”。
                var target = DockMetrics.StardustRandomPositions(1, _stardustRng.Next())[0];
                Canvas.SetLeft(dot.Element, Math.Max(0, target.Nx * _stardustWidth - dot.Extent / 2));
                Canvas.SetTop(dot.Element, Math.Max(0, target.Ny * _stardustHeight - dot.Extent / 2));

                StartTwinkle(dot, firstRound: false);
            }), DispatcherPriority.Render);
        }
        #endregion

        /// <summary>停掉所有背景动画、隐藏所有层并归位。互斥切换的第一步。</summary>
        private void StopAll()
        {
            // 跟踪表只服务于停帧；这里所有时钟都会随 HideAndStop 被切断，必须清空，
            // 否则停帧时会去固化一批已经不再驱动任何属性的记录。
            _animated.Clear();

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
            if (_flowWaveTransform != null)
            {
                _flowWaveTransform.BeginAnimation(TranslateTransform.XProperty, null);
                _flowWaveTransform.X = 0;
            }
            if (_flowDropTransform != null)
            {
                _flowDropTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _flowDropTransform.Y = 0;
            }

            // 先清空点集合：让已排队的 Completed 回调自检失败、不会重启闪烁。
            _stardustDots.Clear();
            _stardustRng = null;
            if (_stardust != null)
            {
                // UIElementCollection 枚举出 object，必须显式声明 UIElement，否则无法调 BeginAnimation。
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
            AnimationFrameRate.Changed -= OnFrameRateChanged;
            BackgroundAnimationPause.Changed -= SyncClockState;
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
            _flowPath = null;
            _flowWaveTransform = null;
            _flowDropTransform = null;
        }
    }
}
