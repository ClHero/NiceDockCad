using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面启动入场：面板淡入 + 按钮逐个错峰浮现。
    /// <para>
    /// ★ 只动 GlassBorder.Opacity 与 MainContainer 的 <see cref="TranslateTransform"/>，
    ///   按钮只动 Opacity —— 绝不碰按钮的 RenderTransform：那是悬停缩放与拖拽服务的专有通道，
    ///   一旦被入场动画占用，启动瞬间鼠标恰好停在按钮上就会与 hover 服务互相覆盖。
    /// </para>
    /// ★ 只播放一次；动画结束把 RenderTransform / Opacity 还原为干净状态，避免污染
    ///   IconPage 定位锚点（PointToScreen 会读到变换后的坐标）。
    /// </summary>
    public sealed class DockEntranceAnimationService
    {
        private Border? _shell;
        private Panel? _container;
        private bool _played;
        private bool _enabled = true;

        public void Attach(Border shell, Panel container)
        {
            _shell = shell;
            _container = container;
        }

        /// <summary>设置总开关；播放中关闭会立即复位到干净状态。</summary>
        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            if (!enabled) Reset();
        }

        /// <summary>在窗口定位完成后调用一次。重复调用无副作用。</summary>
        public void PlayIfNeeded()
        {
            if (_played || _shell == null || _container == null) return;
            _played = true;
            if (!_enabled || !SystemParameters.ClientAreaAnimation) return;

            var buttons = CollectButtons(_container);
            if (buttons.Count == 0) return;

            // 面板淡入：0 → 1。
            var fade = AnimationFrameRate.Apply(
                new DoubleAnimation(0, 1, TimeSpan.FromSeconds(DockMetrics.EntranceFadeSeconds))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
            _shell.BeginAnimation(UIElement.OpacityProperty, fade);

            // 整体上浮：TranslateTransform.Y 从 rise → 0（RenderTransform，不触发布局）。
            var translate = new TranslateTransform(0, DockMetrics.EntranceRiseDip);
            _container.RenderTransform = translate;
            var rise = AnimationFrameRate.Apply(
                new DoubleAnimation(DockMetrics.EntranceRiseDip, 0,
                    TimeSpan.FromSeconds(DockMetrics.EntranceFadeSeconds))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            rise.Completed += (_, _) =>
            {
                // 结束必须归零并摘掉动画：否则残留的 Translate 会让后续 PointToScreen 定位整体偏移。
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 0;
                _container.RenderTransform = null;
            };
            translate.BeginAnimation(TranslateTransform.YProperty, rise);

            // 按钮错峰浮现：只动 Opacity，BeginTime 逐个递增。
            for (int i = 0; i < buttons.Count; i++)
            {
                var btn = buttons[i];
                btn.Opacity = 0;
                var itemFade = AnimationFrameRate.Apply(
                    new DoubleAnimation(0, 1,
                        TimeSpan.FromSeconds(DockMetrics.EntranceFadeSeconds * 0.8))
                    {
                        BeginTime = TimeSpan.FromSeconds(DockMetrics.EntranceDelay(i)),
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    });
                btn.BeginAnimation(UIElement.OpacityProperty, itemFade);
            }
        }

        /// <summary>复位到干净状态（总开关关闭 / 窗口关闭时调用）。</summary>
        public void Reset()
        {
            if (_shell != null)
            {
                _shell.BeginAnimation(UIElement.OpacityProperty, null);
                _shell.Opacity = 1;
            }
            if (_container != null)
            {
                _container.RenderTransform = null;
                foreach (var btn in CollectButtons(_container))
                {
                    btn.BeginAnimation(UIElement.OpacityProperty, null);
                    btn.Opacity = 1;
                }
            }
        }

        /// <summary>只收集直接子 Button（Logo 是不透明 Image，无需单独淡入）。</summary>
        private static System.Collections.Generic.List<Button> CollectButtons(Panel panel)
        {
            var list = new System.Collections.Generic.List<Button>();
            foreach (UIElement child in panel.Children)
                if (child is Button btn) list.Add(btn);
            return list;
        }
    }
}
