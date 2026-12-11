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

        /// <summary>
        /// 星尘光点的运行时状态。★ 光点在一次明灭周期内【绝不动位置】：
        /// 只在透明度回到 0 后换到新的随机点，用户看到的才是“原地闪烁、随机出现”。
        /// </summary>
        private sealed class StardustDot
        {
            public Ellipse Element = null!;
            public double Size;
            /// <summary>当前这一轮闪烁的时钟，换轮时替换并回收。</summary>
            public AnimationClock? Clock;
        }

        // ★ 所有正在跑的时钟：暂停门关闭时统一 Pause，恢复时统一 Resume。
        //   持有时钟而不是重启动画，才能让呼吸 / 极光停在当前相位而不是跳回起点。
        private readonly List<AnimationClock> _clocks = new();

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
            // 帧率上限变化时重启（已在跑的 timeline 不会自动变速）
            AnimationFrameRate.Changed += OnFrameRateChanged;
            BackgroundAnimationPause.Changed += SyncClockState;
        }

        private void OnFrameRateChanged() => Apply();

        /// <summary>把动画挂到元素属性上，并记下可控时钟以便暂停。</summary>
        private void BeginTracked(UIElement target, DependencyProperty property, AnimationTimeline animation)
        {
            var clock = animation.CreateClock();
            target.ApplyAnimationClock(property, clock);
            _clocks.Add(clock);
        }

        /// <summary>画刷 / 变换（Freezable）没有 BeginAnimation(clock) 重载，只能用 ApplyAnimationClock。</summary>
        private void BeginTracked(Animatable target, DependencyProperty property, AnimationTimeline animation)
        {
            var clock = animation.CreateClock();
            target.ApplyAnimationClock(property, clock);
            _clocks.Add(clock);
        }

        /// <summary>
        /// 暂停门变化：**停掉整个动画层**，而不是把时钟 Pause 住。
        /// <para>★ 实测结论（踩过坑）：在 <c>AllowsTransparency=True</c> 的分层窗口里，
        ///   保留一个已 Pause 的透明动画层，DWM 合成会周期性把这一层"丢一帧"，
        ///   表现为背景每 ~300ms 闪一下（帧差 37 vs 静止 0）。直接移除动画、隐藏图层就完全没有该现象。</para>
        /// <para>★ 代价：恢复时动画从起点重来。用户此时才刚把鼠标移回 dock，看不出相位差。</para>
        /// </summary>
        private void SyncClockState()
        {
            if (BackgroundAnimationPause.IsPaused)
            {
                StopAll();
            }
            else
            {
                Apply();
                FadeInAfterResume();
            }
        }

        /// <summary>
        /// 恢复时用 180ms 淡入，遮掉"图层从无到有"的那一下突兀变化（实测会有一帧帧差 37 的跳变）。
        /// </summary>
        private void FadeInAfterResume()
        {
            if (_host == null || !AnimationGate.ShouldAnimate) return;

            // 基值保持 1（动画结束回落到基值），动画本身只是 0 → 1 的一次性过渡。
            _host.BeginAnimation(UIElement.OpacityProperty, null);
            _host.Opacity = 1;
            _host.BeginAnimation(UIElement.OpacityProperty,
                AnimationFrameRate.Apply(new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.18))
                {
                    FillBehavior = FillBehavior.Stop
                }));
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
            if (_flow == null || _flowBrushTransform == null) return;
            _flow.Visibility = Visibility.Visible;

            // ★ 与极光流带区分：极光横向平移 X，渐变流动只平移 Y —— 色带自上而下流动。
            //   XAML 里 Fill 的渐变轴已改为垂直(0,0→0,1)、遮罩改为横向淡出，
            //   否则上下淡出遮罩会把纵向流动的色带吃掉。
            // 旧实现把矩形 Width 设为 hostWidth*2 是撑宽根因，已彻底移除。
            var moveY = AnimationFrameRate.Apply(
                new DoubleAnimation(0, -1, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                });
            BeginTracked(_flowBrushTransform, TranslateTransform.YProperty, moveY);

            var breathe = AnimationFrameRate.Apply(
                new DoubleAnimation(0.36, 0.64, TimeSpan.FromSeconds(DockMetrics.AmbientSlowSeconds / 2))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            BeginTracked(_flow, UIElement.OpacityProperty, breathe);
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
                Canvas.SetLeft(dot, left);
                Canvas.SetTop(dot, top);
                _stardust.Children.Add(dot);
                var state = new StardustDot { Element = dot, Size = size };
                _stardustDots.Add(state);

                // 首轮用随机 BeginTime 错峰；之后每点按自己的节奏循环。
                StartTwinkle(state, firstRound: true);
            }
        }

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
            // 换轮时回收上一轮的时钟，跟踪表不会随闪烁次数无限增长。
            if (dot.Clock != null) _clocks.Remove(dot.Clock);
            var clock = twinkle.CreateClock();
            dot.Clock = clock;
            _clocks.Add(clock);
            dot.Element.ApplyAnimationClock(UIElement.OpacityProperty, clock);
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
                Canvas.SetLeft(dot.Element, Math.Max(0, target.Nx * _stardustWidth - dot.Size / 2));
                Canvas.SetTop(dot.Element, Math.Max(0, target.Ny * _stardustHeight - dot.Size / 2));

                StartTwinkle(dot, firstRound: false);
            }), DispatcherPriority.Render);
        }
        #endregion

        /// <summary>停掉所有背景动画、隐藏所有层并归位。互斥切换的第一步。</summary>
        private void StopAll()
        {
            // 跟踪表只服务于暂停门；停表后旧时钟全部作废，必须清空，
            // 否则暂停门恢复时会去 Resume 一批已经不再驱动任何属性的时钟。
            _clocks.Clear();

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
        }
    }
}
