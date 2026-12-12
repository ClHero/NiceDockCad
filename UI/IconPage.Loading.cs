using NiceDockCad.Core.Services;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：加载中的视觉反馈。
    /// <para>
    /// ★ 为什么要做：原来只有一行「加载中...」文字，冷加载（首次扫描 / 首次提取 Shell 图标）
    ///   要 0.5~2 秒，用户只能看到静止的文字，不知道到底在动还是卡住了。
    /// </para>
    /// <para>
    /// ★ 现在的形态是三件事：
    ///   1) 网格骨架 —— 在图标真实要落的位置铺占位方块，并整体呼吸（一个 timeline，走合成路径）；
    ///   2) 确定进度 —— 总数已知后走「已提取 / 总数」计数 + 进度条（ScaleX 动画，不触发布局）；
    ///   3) 不确定进度 —— 总数未知时跑马灯 +「正在加载…」，避免假装有进度。
    /// </para>
    /// <para>
    /// ★ 三条硬约束（与项目其它动画一致）：
    ///   - 骨架**延迟 120ms 才出现**：内存缓存命中时加载只要几毫秒，立刻铺骨架会闪一下灰块；
    ///   - 所有动画过 <see cref="AnimationFrameRate.Apply"/>，受全局帧率上限约束；
    ///   - <see cref="AnimationGate.ShouldAnimate"/> 为假时全部退化成静态画面（不闪、不耗电）。
    /// </para>
    /// </summary>
    public partial class IconPage
    {
        /// <summary>骨架延迟出现的时长：短于这个时长的加载不显示骨架，避免"闪一下灰块"。</summary>
        private const int LoadingSkeletonDelayMs = 120;

        /// <summary>骨架最多铺多少块：图标很多时没必要把整页占位块都造出来。</summary>
        private const int LoadingSkeletonMaxTiles = 24;

        /// <summary>进度条轨道宽度（与 XAML 里 StackPanel 宽度一致，代码里也要用它换算）。</summary>
        private const double LoadingTrackWidth = 176;

        private DispatcherTimer? _loadingSkeletonTimer;
        private DispatcherTimer? _skeletonHideTimer;
        private long _loadingProgressStamp;
        private int _loadingDone;
        private int _loadingTotal;

        /// <summary>总数未知时调用：跑马灯 + 「正在加载…」。</summary>
        private void ShowLoadingIndeterminate()
        {
            LoadingTip.BeginAnimation(UIElement.OpacityProperty, null);
            LoadingTip.Opacity = 1;
            LoadingTip.Visibility = Visibility.Visible;
            LoadingTipText.Text = "正在加载…";
            _loadingTotal = 0;
            _loadingDone = 0;

            LoadingProgressFill.Visibility = Visibility.Collapsed;
            LoadingMarquee.Visibility = Visibility.Visible;
            StartMarquee();
        }

        /// <summary>
        /// 总数已知（图标列表已拿到）时调用：切到确定进度，并安排骨架延迟出现。
        /// 必须在 UI 线程调用。
        /// </summary>
        private void PrepareLoadingProgress(int total)
        {
            if (_disposed) return;

            LoadingTip.BeginAnimation(UIElement.OpacityProperty, null);
            LoadingTip.Opacity = 1;
            LoadingTip.Visibility = Visibility.Visible;
            _loadingTotal = Math.Max(0, total);
            _loadingDone = 0;

            if (_loadingTotal <= 0)
            {
                ShowLoadingIndeterminate();
                return;
            }

            LoadingMarquee.Visibility = Visibility.Collapsed;
            LoadingMarqueeTransform.BeginAnimation(TranslateTransform.XProperty, null);
            LoadingProgressFill.Visibility = Visibility.Visible;
            // 进度条归零要"瞬间"完成：上一次加载的 100% 若走动画倒回去，会看到一条反向收缩的蓝条。
            LoadingProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            LoadingProgressScale.ScaleX = 0;
            ApplyLoadingProgress(0, _loadingTotal);

            ScheduleLoadingSkeleton(_loadingTotal);
        }

        /// <summary>
        /// 预提取进度回调：**在 STA 工作线程上被调用**，因此先做节流，再切回 UI 线程。
        /// <para>节流 80ms：30 个图标不会产生 30 次布局/动画重排，肉眼仍连续。</para>
        /// </summary>
        private void OnIconPrefetchProgress(int done, int total)
        {
            if (_disposed || total <= 0) return;

            long now = Environment.TickCount64;
            bool finished = done >= total;
            if (!finished && now - _loadingProgressStamp < 80) return;
            _loadingProgressStamp = now;

            // Render 优先级：比 Background 可靠（见 MainWindow 指针探针的同类坑），
            // 又不抢占用户输入。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed) return;
                ApplyLoadingProgress(done, total);
            }), DispatcherPriority.Render);
        }

        private void ApplyLoadingProgress(int done, int total)
        {
            if (total <= 0) return;

            _loadingDone = Math.Clamp(done, 0, total);
            _loadingTotal = total;
            LoadingTipText.Text = $"正在加载 {_loadingDone} / {total}";

            double target = Math.Clamp((double)_loadingDone / total, 0, 1);

            // ★ 先从基值走：动画结束后回落到基值也等于目标值，不会出现"回退一帧"。
            double from = LoadingProgressScale.ScaleX;
            LoadingProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            LoadingProgressScale.ScaleX = target;

            if (!AnimationGate.ShouldAnimate || Math.Abs(target - from) < 0.001) return;

            LoadingProgressScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                AnimationFrameRate.Apply(new DoubleAnimation(from, target, TimeSpan.FromSeconds(0.18))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                }));
        }

        /// <summary>安排骨架延迟出现：这段时间内加载完成就不会看到灰块。</summary>
        private void ScheduleLoadingSkeleton(int total)
        {
            if (LoadingSkeleton.Visibility == Visibility.Visible) return;

            _loadingSkeletonTimer ??= CreateSkeletonTimer();
            _loadingSkeletonTimer.Stop();
            _loadingSkeletonTimer.Start();
        }

        private DispatcherTimer CreateSkeletonTimer()
        {
            // Normal 优先级：Background 在空闲时会被饿死（见 MainWindow 指针探针），
            // 这里虽然不紧急，但也不能拖到加载都结束了才出来。
            var timer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(LoadingSkeletonDelayMs)
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (_disposed || !IsOpen) return;
                if (_loadingTotal <= 0) return;
                // 已经出图标了（分批渲染抢先完成）就不必再铺骨架
                if (IconContainer.Children.Count > 0) return;
                BuildLoadingSkeleton(_loadingTotal);
            };
            return timer;
        }

        /// <summary>按真实网格位置铺占位方块，并让整层呼吸。</summary>
        /// <remarks>
        /// ★ 占位块必须与「图标底板」（IconPage.Visuals.CreateIconItem 里的 Border tile）
        ///   **同位置、同尺寸、同圆角、同画刷** —— 它是被图标逐个"接替"的，不是另画一套。
        ///   历史版本用的是 0.86 × itemSize 的大方块：比 30px 的底板大一倍，
        ///   图标出现后大灰块还在四周露着，直到入场动画结束才消失，观感就是
        ///   「加载时一大片灰块 → 加载完还多出一块 → 突然没了」。
        ///   几何对齐后，图标淡入等于盖在自己的占位上，收尾时整层淡出也看不出边界。
        /// </remarks>
        private void BuildLoadingSkeleton(int total)
        {
            if (_disposed || GridColumns <= 0 || _itemSize <= 0) return;

            LoadingSkeleton.Children.Clear();

            int shown = Math.Min(total, LoadingSkeletonMaxTiles);

            // 与 CreateIconItem 完全同一套度量：底板边长 / 顶部边距 / 圆角 / 画刷
            double tile = IconPageMetrics.IconTileHeight(_scale);
            if (tile <= 0) return;
            double labelH = (12 * _scale) * 2 + 6;               // 与未选中标签两行高度一致
            double iconTop = IconPageMetrics.IconTopMargin(_itemSize, _scale, labelH);
            double inset = Math.Max(0, (_itemSize - tile) / 2);
            var radius = new CornerRadius(IconPageMetrics.IconTileRadius * _scale);
            var fill = IconTileBackgroundBrush;
            var border = IconTileBorderBrush;

            for (int i = 0; i < shown; i++)
            {
                var block = new Border
                {
                    Width = tile,
                    Height = tile,
                    CornerRadius = radius,
                    Background = fill,
                    BorderBrush = border,
                    BorderThickness = new Thickness(1),
                    SnapsToDevicePixels = true,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(block, (i % GridColumns) * _itemSize + inset);
                Canvas.SetTop(block, (i / GridColumns) * _itemSize + iconTop);
                LoadingSkeleton.Children.Add(block);
            }

            int rows = (shown + GridColumns - 1) / GridColumns;
            LoadingSkeleton.Width = GridColumns * _itemSize;
            LoadingSkeleton.Height = rows * _itemSize;
            LoadingSkeleton.Visibility = Visibility.Visible;
            StartSkeletonPulse();
        }

        /// <summary>骨架整体呼吸：一个 timeline 驱动整层 Opacity，不逐块动画。</summary>
        private void StartSkeletonPulse()
        {
            if (!AnimationGate.ShouldAnimate)
            {
                LoadingSkeleton.BeginAnimation(UIElement.OpacityProperty, null);
                LoadingSkeleton.Opacity = 0.45;
                return;
            }

            LoadingSkeleton.BeginAnimation(
                UIElement.OpacityProperty,
                AnimationFrameRate.Apply(new DoubleAnimation(0.30, 0.62, TimeSpan.FromSeconds(0.9))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                }));
        }

        /// <summary>不确定进度跑马灯。</summary>
        private void StartMarquee()
        {
            if (!AnimationGate.ShouldAnimate)
            {
                LoadingMarqueeTransform.BeginAnimation(TranslateTransform.XProperty, null);
                LoadingMarqueeTransform.X = (LoadingTrackWidth - 48) / 2;
                return;
            }

            LoadingMarqueeTransform.BeginAnimation(
                TranslateTransform.XProperty,
                AnimationFrameRate.Apply(new DoubleAnimation(-48, LoadingTrackWidth, TimeSpan.FromSeconds(1.2))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                }));
        }

        /// <summary>
        /// 收尾：隐藏加载卡、清空骨架、停掉所有加载相关动画。
        /// 「空列表 / 加载失败 / 页面关闭」这类**没有图标会接着出现**的路径都走这里。
        /// </summary>
        private void ClearLoadingVisuals()
        {
            _loadingSkeletonTimer?.Stop();
            _skeletonHideTimer?.Stop();

            LoadingTip.BeginAnimation(UIElement.OpacityProperty, null);
            LoadingTip.Opacity = 1;
            LoadingTip.Visibility = Visibility.Collapsed;

            HideSkeletonNow();
            ResetLoadingState();
        }

        /// <summary>
        /// 渲染完成收尾：**图标马上要接着出现**的路径走这里。
        /// <para>
        /// ★ 踩坑：一开始这里直接调 ClearLoadingVisuals()，结果实测出现一整帧"空面板"——
        ///   加载卡被收掉，而入场动画把按钮预置成 Opacity=0 还没升起来，两边都不显示。
        ///   现在的处理是：
        ///   1) 加载卡 140ms 淡出（基值先落到 0，动画只是过渡，不怕回落）；
        ///   2) 骨架**留到入场动画结束**再撤，占位块正好被淡入的图标逐个盖住，形成"填充"观感。
        /// </para>
        /// </summary>
        private void CompleteLoadingAfterRender(int iconCount, bool entranceWillPlay)
        {
            _loadingSkeletonTimer?.Stop();
            FadeOutLoadingCard();

            // ★ 只保留真的会有图标落进来的槽位：占位块是按"预取总数"铺的，
            //   若有个别图标提取失败 / 数量对不上，末尾会剩下一块永远等不到图标的方块，
            //   它会一直挂到入场动画结束才消失 —— 用户看到的就是"图标下方多出一个空方块"。
            PruneSkeletonTo(iconCount);

            if (!entranceWillPlay || iconCount <= 0)
            {
                HideSkeletonNow();
                _loadingTotal = 0;
                _loadingDone = 0;
                return;
            }

            // 最后一项落位时间 = 首项时长 + (n-1) 个错峰；多留 80ms 余量再撤骨架。
            double last = IconPageMetrics.EntranceItemSeconds
                          + Math.Max(0, iconCount - 1) * IconPageMetrics.EntranceStaggerSeconds;
            ScheduleSkeletonHide(Math.Clamp(last, 0.2, 1.4) + 0.08);
        }

        /// <summary>加载卡淡出：基值落到 0（终态），动画结束后直接收起，不怕属性回落。</summary>
        private void FadeOutLoadingCard()
        {
            if (LoadingTip.Visibility != Visibility.Visible) return;

            LoadingTip.BeginAnimation(UIElement.OpacityProperty, null);
            LoadingTip.Opacity = 0;

            if (!AnimationGate.ShouldAnimate)
            {
                LoadingTip.Visibility = Visibility.Collapsed;
                return;
            }

            var fade = AnimationFrameRate.Apply(new DoubleAnimation(1, 0, TimeSpan.FromSeconds(0.14))
            {
                FillBehavior = FillBehavior.Stop
            });
            fade.Completed += (_, _) =>
            {
                if (_disposed) return;
                LoadingTip.Visibility = Visibility.Collapsed;
            };
            LoadingTip.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>
        /// 只保留前 <paramref name="iconCount"/> 个占位块（对应真实图标占用的槽位）。
        /// <para>骨架块按顺序铺格子，索引与图标落位一一对应，所以按数量裁剪就是精确裁剪。</para>
        /// </summary>
        private void PruneSkeletonTo(int iconCount)
        {
            if (LoadingSkeleton.Visibility != Visibility.Visible) return;

            var children = LoadingSkeleton.Children;
            if (children.Count <= iconCount) return;

            for (int i = children.Count - 1; i >= iconCount; i--)
                children.RemoveAt(i);

            // 一个都不剩（图标数为 0）就别让空层继续呼吸
            if (children.Count == 0) HideSkeletonNow();
        }

        private void ScheduleSkeletonHide(double seconds)
        {
            _skeletonHideTimer ??= CreateSkeletonHideTimer();
            _skeletonHideTimer.Stop();
            _skeletonHideTimer.Interval = TimeSpan.FromSeconds(seconds);
            _skeletonHideTimer.Start();
        }

        private DispatcherTimer CreateSkeletonHideTimer()
        {
            var timer = new DispatcherTimer(DispatcherPriority.Normal);
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (_disposed) return;
                FadeOutSkeletonAndClear();
                _loadingTotal = 0;
                _loadingDone = 0;
            };
            return timer;
        }

        /// <summary>
        /// 收尾时让骨架**淡出**而不是瞬间消失。
        /// <para>
        /// 占位块与图标底板几何完全一致，图标淡入后两者重叠；
        /// 这时如果直接 Remove 掉占位块，半透明底板会突然少掉一层叠加，出现一次轻微的整页"变浅"。
        /// 0.18s 淡出把这个台阶抹平。
        /// </para>
        /// </summary>
        private void FadeOutSkeletonAndClear()
        {
            if (LoadingSkeleton.Visibility != Visibility.Visible)
            {
                HideSkeletonNow();
                return;
            }

            // 呼吸动画跑在 Opacity 上，取当前生效值再接管，避免从基值跳变
            double from = Math.Clamp(LoadingSkeleton.Opacity, 0, 1);
            LoadingSkeleton.BeginAnimation(UIElement.OpacityProperty, null);
            LoadingSkeleton.Opacity = 1;

            if (!AnimationGate.ShouldAnimate || from <= 0.01)
            {
                HideSkeletonNow();
                return;
            }

            var fade = AnimationFrameRate.Apply(
                new DoubleAnimation(from, 0, TimeSpan.FromSeconds(0.18))
                {
                    FillBehavior = FillBehavior.Stop
                });
            fade.Completed += (_, _) =>
            {
                if (_disposed) return;
                HideSkeletonNow();
            };
            LoadingSkeleton.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private void HideSkeletonNow()
        {
            LoadingSkeleton.BeginAnimation(UIElement.OpacityProperty, null);
            LoadingSkeleton.Children.Clear();
            LoadingSkeleton.Visibility = Visibility.Collapsed;
        }

        private void ResetLoadingState()
        {
            LoadingMarqueeTransform.BeginAnimation(TranslateTransform.XProperty, null);
            LoadingMarqueeTransform.X = 0;
            LoadingMarquee.Visibility = Visibility.Collapsed;
            _loadingTotal = 0;
            _loadingDone = 0;
        }
    }
}
