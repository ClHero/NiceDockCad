using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面扫描光线动画服务：用 WPF 原生 <see cref="DoubleAnimation"/> 平移一条彩色渐变高光。
    /// <para>
    /// ★ 只动 <see cref="TranslateTransform.X"/>，不动 Margin / Width / Background：
    ///   RenderTransform 走 WPF 合成路径，不触发布局，常驻 Dock 上长时间循环也几乎无开销。
    ///   不使用 CompositionTarget.Rendering 逐帧驱动，避免把动画压在 UI 线程上。
    /// </para>
    /// ★ 彩色来自 <see cref="DockAmbientPalette"/> 的中明度高饱和色：浅色主题下不会被白底吃掉。
    ///   渐变首尾同色 + 平移画刷一个相对周期 = 光线前进时颜色持续变化且循环无跳变。
    /// ★ 两端都落在裁剪区外（见 <see cref="DockMetrics.SweepBounds"/>），
    ///   Forever 循环跳回时看不到断点。
    /// </summary>
    public sealed class DockSweepAnimationService : IDisposable
    {
        private Border? _host;
        private Rectangle? _bar;
        private TranslateTransform? _transform;
        private TranslateTransform? _brushTransform;   // 画刷自身平移：负责“边走边变色”
        private bool _enabled;
        private bool _applied;

        // ★ 可控时钟：暂停时保留进度，恢复时原地继续（见 BackgroundAnimationPause）。
        private AnimationClock? _moveClock;
        private AnimationClock? _colorClock;

        /// <summary>绑定 XAML 中的扫描光线层；宽度和圆角裁剪均由 DockMetrics 唯一来源驱动。</summary>
        public void Attach(Border host, Rectangle bar, TranslateTransform transform)
        {
            _host = host;
            _bar = bar;
            _transform = transform;
            _bar.Width = DockMetrics.SweepBarWidth;
            // XAML 里的 Sweep.Brush 只是布局前兜底；运行时改用调色板生成的彩色渐变。
            _bar.Fill = CreateRainbowBrush(out _brushTransform);
            _host.SizeChanged += OnHostSizeChanged;
            // 帧率上限变化时重启（已在跑的 timeline 不会自动变速）
            AnimationFrameRate.Changed += OnFrameRateChanged;
            BackgroundAnimationPause.Changed += SyncClockState;
        }

        private void OnFrameRateChanged() => Apply();

        /// <summary>首尾同色的循环渐变；平移 RelativeTransform 一个周期即可无缝换色。</summary>
        private static LinearGradientBrush CreateRainbowBrush(out TranslateTransform brushTransform)
        {
            brushTransform = new TranslateTransform(0, 0);
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                SpreadMethod = GradientSpreadMethod.Repeat,
                RelativeTransform = brushTransform
            };
            int n = DockAmbientPalette.Colors.Length;
            for (int i = 0; i <= n; i++)
                brush.GradientStops.Add(new GradientStop(DockAmbientPalette.At(i), (double)i / n));
            return brush;
        }

        /// <summary>配置变更时调用；值未变则不重启动画，避免设置保存时高光闪一下。</summary>
        public void SetEnabled(bool enabled)
        {
            if (_enabled == enabled && _applied) return;
            _enabled = enabled;
            Apply();
        }

        // ★ 尺寸变化只跟新裁剪，不重建动画：启动阶段 SizeChanged 会连发多次，
        //   每次重建都会把光条复位到起点，视觉上就是闪一下。
        private double _clipWidth = double.NaN;
        private double _clipHeight = double.NaN;

        private void OnHostSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (_host == null) return;
            double w = _host.ActualWidth;
            double h = _host.ActualHeight;
            if (_clipWidth.Equals(w) && _clipHeight.Equals(h)) return;
            _clipWidth = w;
            _clipHeight = h;
            _host.Clip = w > 0 && h > 0
                ? new RectangleGeometry(new Rect(0, 0, w, h), DockMetrics.ShellCornerRadius, DockMetrics.ShellCornerRadius)
                : null;
        }

        private void Apply()
        {
            if (_host == null || _bar == null || _transform == null) return;
            _applied = true;

            double w = _host.ActualWidth;
            double h = _host.ActualHeight;
            _clipWidth = w;
            _clipHeight = h;
            // Border 的 CornerRadius 不会裁剪子元素：必须显式给圆角矩形 Clip，
            // 否则光条会从外壳四角冒出去。
            _host.Clip = w > 0 && h > 0
                ? new RectangleGeometry(new Rect(0, 0, w, h), DockMetrics.ShellCornerRadius, DockMetrics.ShellCornerRadius)
                : null;

            // 配置关闭 / 系统「减少动态效果」/ 空闲停帧：停表并把光条移出视野。
            // ★ 空闲时不是把时钟 Pause 住，而是彻底移除动画（原因见 DockAmbientAnimationService.SyncClockState）。
            if (!_enabled || !AnimationGate.ShouldAnimate || BackgroundAnimationPause.IsPaused)
            {
                ClearClocks();
                _transform.BeginAnimation(TranslateTransform.XProperty, null);
                _transform.X = -DockMetrics.SweepBarWidth;
                if (_brushTransform != null)
                {
                    _brushTransform.BeginAnimation(TranslateTransform.XProperty, null);
                    _brushTransform.X = 0;
                }
                return;
            }

            var (from, to) = DockMetrics.SweepBounds(w);
            var animation = AnimationFrameRate.Apply(
                new DoubleAnimation(from, to, TimeSpan.FromSeconds(DockMetrics.SweepDurationSeconds))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                });
            _moveClock = animation.CreateClock();
            _transform.ApplyAnimationClock(TranslateTransform.XProperty, _moveClock);

            // 颜色周期比位移周期短：光线每前进一段就在换色，而不是整条固定颜色平移。
            _colorClock = AnimationFrameRate.Apply(
                    new DoubleAnimation(0, -1, TimeSpan.FromSeconds(DockMetrics.SweepColorCycleSeconds))
                    {
                        RepeatBehavior = RepeatBehavior.Forever
                    }).CreateClock();
            _brushTransform?.ApplyAnimationClock(TranslateTransform.XProperty, _colorClock);
        }

        /// <summary>
        /// 暂停门变化：停帧 = 移除动画并移出视野，恢复 = 重新 Apply。
        /// <para>★ 保留已 Pause 的动画层会让分层窗口周期性闪一下（实测帧差 37 vs 静止 0），
        ///   所以这里不用 ClockController.Pause。</para>
        /// </summary>
        private void SyncClockState()
        {
            if (BackgroundAnimationPause.IsPaused)
            {
                if (_transform == null) return;
                ClearClocks();
                _transform.BeginAnimation(TranslateTransform.XProperty, null);
                _transform.X = -DockMetrics.SweepBarWidth;
                if (_brushTransform != null)
                {
                    _brushTransform.BeginAnimation(TranslateTransform.XProperty, null);
                    _brushTransform.X = 0;
                }
            }
            else
            {
                Apply();
            }
        }

        private void ClearClocks()
        {
            _moveClock = null;
            _colorClock = null;
        }

        public void Dispose()
        {
            AnimationFrameRate.Changed -= OnFrameRateChanged;
            BackgroundAnimationPause.Changed -= SyncClockState;
            if (_host != null) _host.SizeChanged -= OnHostSizeChanged;
            ClearClocks();
            _transform?.BeginAnimation(TranslateTransform.XProperty, null);
            _brushTransform?.BeginAnimation(TranslateTransform.XProperty, null);
            _host = null;
            _bar = null;
            _transform = null;
            _brushTransform = null;
        }
    }
}
