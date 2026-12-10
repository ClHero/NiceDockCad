using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NiceDockCad.Core.Services;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：图标网格的错峰入场（淡入 + 从下方浮入）。
    /// <para>
    /// ★ 只在【打开弹窗】时播放一次，不在刷新 / 拖拽排序 / 文件夹变更重建时重播 —— 
    ///   否则用户拖一下图标就满屏重新闪一遍，非常吵。用 <see cref="_entrancePending"/> 做一次性闸门：
    ///   Opened 时置位，首次渲染完成或缓存秒开时消费并清零。
    /// </para>
    /// <para>
    /// ★ 绝不动按钮自己的 RenderTransform 引用：图标拖拽服务在 Loaded 时会把 RenderTransform
    ///   换成 TransformGroup(Scale + Translate)，直接覆盖会让拖拽位移失效。这里延迟到 Loaded 之后，
    ///   复用 group 里的那个 TranslateTransform 做 Y 动画，结束归零；拖拽启动时服务会 BeginAnimation(null)
    ///   自行夺回，不会残留半截入场位移。
    /// </para>
    /// </summary>
    public partial class IconPage
    {
        private bool _entrancePending;

        /// <summary>Opened 时调用：标记本次打开需要播放入场。</summary>
        internal void RequestIconEntrance()
        {
            _entrancePending = true;
        }

        /// <summary>
        /// 图标就绪后调用：若本次打开尚未播放，则错峰入场并清零闸门。
        /// 关闭总开关 / 系统「减少动态效果」时直接消费闸门、保持正常显示。
        /// </summary>
        internal void PlayIconEntranceIfNeeded()
        {
            if (!_entrancePending) return;
            _entrancePending = false;
            if (_disposed || !IsOpen) return;
            if (_appConfig == null || !_appConfig.EnableAnimations || !SystemParameters.ClientAreaAnimation)
                return;

            var buttons = CollectIconButtons();
            if (buttons.Count == 0) return;

            // 延迟到 Loaded 之后：此时拖拽服务已把 TransformGroup 挂好，能取到专用 TranslateTransform。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || !IsOpen) return;
                for (int i = 0; i < buttons.Count; i++)
                    AnimateIcon(buttons[i], i);
            }), DispatcherPriority.Loaded);
        }

        private System.Collections.Generic.List<Button> CollectIconButtons()
        {
            var list = new System.Collections.Generic.List<Button>();
            foreach (UIElement child in IconContainer.Children)
                if (child is Button btn) list.Add(btn);
            return list;
        }

        private static void AnimateIcon(Button btn, int order)
        {
            double delay = IconPageMetrics.EntranceDelay(order);
            var duration = TimeSpan.FromSeconds(IconPageMetrics.EntranceItemSeconds);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            var fade = new DoubleAnimation(0, 1, duration)
            {
                BeginTime = TimeSpan.FromSeconds(delay),
                EasingFunction = ease
            };
            btn.BeginAnimation(UIElement.OpacityProperty, fade);

            // 上浮复用拖拽服务的 TranslateTransform；找不到（未 Loaded / 结构变更）则只做淡入。
            TranslateTransform? translate = FindDragTranslate(btn);
            if (translate == null) return;

            double from = IconPageMetrics.EntranceRiseDip;
            var rise = new DoubleAnimation(from, 0, duration)
            {
                BeginTime = TimeSpan.FromSeconds(delay),
                EasingFunction = ease
            };
            rise.Completed += (_, _) =>
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 0;
            };
            translate.BeginAnimation(TranslateTransform.YProperty, rise);
        }

        /// <summary>从拖拽服务安装的 TransformGroup 中取出专用 TranslateTransform。</summary>
        private static TranslateTransform? FindDragTranslate(Button btn)
        {
            if (btn.RenderTransform is TranslateTransform direct) return direct;
            if (btn.RenderTransform is TransformGroup group)
            {
                foreach (var child in group.Children)
                    if (child is TranslateTransform t) return t;
            }
            return null;
        }
    }
}
