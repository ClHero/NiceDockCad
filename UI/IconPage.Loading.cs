using NiceDockCad.Core.Services;
using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：加载中的视觉反馈。
    /// <para>
    /// ★ 只保留「一张加载卡」这一种元素：文字（已提取 / 总数）+ 进度条，总数未知时退化为跑马灯。
    ///   曾经还铺过一层网格骨架（占位方块），2026-12 按用户要求整体删除：
    ///   骨架必须随图标数 / 尺寸 / 主题一路对齐才不会"多出一块又消失"，为它付出的对齐成本
    ///   远大于收益；加载卡本身已经给出真实进度，再加一层装饰只是增加视觉噪声。
    /// </para>
    /// <para>
    /// ★ 两条硬约束：
    ///   - 所有动画过 <see cref="AnimationFrameRate.Apply"/>，受全局帧率上限约束；
    ///   - <see cref="AnimationGate.ShouldAnimate"/> 为假时全部退化成静态画面（不闪、不耗电）。
    /// </para>
    /// </summary>
    public partial class IconPage
    {
        /// <summary>进度条轨道宽度（与 XAML 里 StackPanel 宽度一致，代码里也要用它换算）。</summary>
        private const double LoadingTrackWidth = 176;

        private int _loadingDone;
        private int _loadingTotal;

        // 预提取进度「每帧取最新值」合并：工作线程每完成一个图标就写这里，
        // UI 端每帧最多更新一次，既不丢中间数字（旧实现 80ms 节流会把快速加载的
        // 中间进度整批吞掉，只剩 0 和最终数字），也不会为每个图标都排一次调度。
        private int _pendingProgressDone = -1;
        private int _pendingProgressTotal;
        private int _progressUpdateQueued;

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
        /// 总数已知（图标列表已拿到）时调用：切到确定进度。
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
        }

        /// <summary>
        /// 预提取进度回调：**在 STA 工作线程上被调用**。
        /// <para>
        /// 只记录「最新已完成数」，并用一个已排队标记做每帧合并：
        /// 先到的一两个回调立刻排到 Render 优先级，后续同一帧内的回调只刷新记录值，
        /// UI 线程下一次执行时直接显示最新数字 —— 加载快时也能看到逐个/成组的数字递增，
        /// 加载慢时界面也不会被成百上千次调度拖慢。
        /// </para>
        /// </summary>
        private void OnIconPrefetchProgress(int done, int total)
        {
            if (_disposed || total <= 0) return;

            Interlocked.Exchange(ref _pendingProgressDone, done);
            Interlocked.Exchange(ref _pendingProgressTotal, total);

            if (Interlocked.Exchange(ref _progressUpdateQueued, 1) == 1) return;

            // Render 优先级：比 Background 可靠（见 MainWindow 指针探针的同类坑），
            // 又不抢占用户输入。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref _progressUpdateQueued, 0);
                if (_disposed) return;
                int latestDone = Interlocked.Exchange(ref _pendingProgressDone, -1);
                int latestTotal = Interlocked.Exchange(ref _pendingProgressTotal, 0);
                if (latestDone >= 0 && latestTotal > 0)
                    ApplyLoadingProgress(latestDone, latestTotal);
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
        /// 硬收尾：立即隐藏加载卡并停掉所有加载相关动画。
        /// 「空列表 / 加载失败 / 页面关闭」这类**没有图标会接着出现**的路径走这里。
        /// </summary>
        private void ClearLoadingVisuals()
        {
            LoadingTip.BeginAnimation(UIElement.OpacityProperty, null);
            LoadingTip.Opacity = 1;
            LoadingTip.Visibility = Visibility.Collapsed;

            ResetLoadingState();
        }

        /// <summary>
        /// 渲染完成收尾：**图标马上要接着出现**的路径走这里 —— 加载卡淡出，交给入场动画。
        /// </summary>
        private void CompleteLoadingAfterRender(int iconCount, bool entranceWillPlay)
        {
            FadeOutLoadingCard();

            if (!entranceWillPlay || iconCount <= 0)
            {
                _loadingTotal = 0;
                _loadingDone = 0;
            }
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
