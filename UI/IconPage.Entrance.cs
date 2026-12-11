using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NiceDockCad.Config;
using NiceDockCad.Core.Services;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：图标网格的错峰入场（淡入 + 从下方浮入）。
    /// <para>
    /// ★ 语义：【每个页面，本次启动第一次展现时播一次】。之后再次打开、切换页面、
    ///   刷新整理，以及增删页面 / 改设置引发的全量重建，都不再重播。
    ///   记录在 <see cref="IconEntranceGate.Process"/> 里，与实例生死无关。
    /// </para>
    /// <para>
    /// ★ 消费时机在「打开」而不是「动画播完」：重建会销毁实例，
    ///   凡是以"播放成功"为记账条件，重建过程一打断就漏记 → 页面重播（2026-12 实测）。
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

        /// <summary>
        /// ★ 本次加载/打开是否已经把图标预置为隐藏起点（Opacity=0）。
        /// 必须早于按钮进入视觉树设置，否则会先渲染一帧“全亮”再被动画压到 0（用户看到的闪现）。
        /// </summary>
        private bool _entrancePreparedHidden;

        /// <summary>本次渲染是否要为入场动画预置隐藏起点。纯判定，供 RenderIcons 逐项调用。</summary>
        internal bool ShouldPrepareHiddenForEntrance()
            => _entrancePending && SystemParameters.ClientAreaAnimation && !_disposed && IsOpen;

        /// <summary>
        /// 缓存命中路径（网格不重建）：在 Popup 首次渲染前把已有按钮压到隐藏起点。
        /// 冷加载路径由 RenderIcons 在 CreateIconItem 后逐个预置，不经过这里。
        /// </summary>
        internal void PrepareExistingIconsHiddenForEntrance()
        {
            if (!ShouldPrepareHiddenForEntrance() || IconContainer.Children.Count == 0) return;
            _entrancePreparedHidden = true;
            foreach (UIElement child in IconContainer.Children)
                if (child is Button btn) btn.Opacity = 0;
        }

        /// <summary>入场动画的目标透明度：只认图标状态，不读按钮当前值（当前值已被预置成 0）。</summary>
        private double EntranceTargetOpacity(Button btn)
            => IconPageMetrics.EntranceTargetOpacity(
                btn.Tag is CachedIcon icon && ReferenceEquals(icon, _cutIcon));

        /// <summary>
        /// Opened 时调用：为<b>这一页</b>抢占"本次启动的首次展现机会"。
        ///
        /// <para>★ 消费点必须在这里（打开瞬间），不能推迟到动画真正播出去的时候：
        /// 增删页面 / 改设置会触发 <c>DisposeAllIconPages</c> 全量重建，
        /// 若某一页在图标就绪前就被重建或关闭，等到 Play 里再记标记就永远记不上 ——
        /// 这正是"没动过的页面又渐显一遍"的成因。现在打开即记账，实例怎么重建都不影响。</para>
        ///
        /// <para>抢占失败 = 这一页本次启动已经展现过 → 连隐藏起点都不要预置，
        /// 图标直接正常显示。</para>
        /// </summary>
        internal void RequestIconEntrance()
        {
            if (!IconEntranceGate.Process.TryConsume(_pageMeta.Id)) return;
            _entrancePending = true;
        }

        /// <summary>
        /// 图标就绪后调用：本页本次启动已抢到机会，则错峰入场。
        /// 机会在 <see cref="RequestIconEntrance"/> 就已消费，这里不再重复记账；
        /// 系统「减少动态效果」开着时直接恢复正常显示（机会同样不退回）。
        /// </summary>
        internal void PlayIconEntranceIfNeeded()
        {
            if (!_entrancePending) return;
            _entrancePending = false;
            // 已预置的隐藏起点即将由动画接管；之后 ApplyCutVisual / 重绘不再受它影响。
            _entrancePreparedHidden = false;
            if (_disposed || !IsOpen) return;

            if (!SystemParameters.ClientAreaAnimation)
            {
                RestoreIconsVisible();
                return;
            }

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

        /// <summary>
        /// 放弃播放时把图标恢复成"正常显示"。
        /// ★ 必须做：冷加载路径在 RenderIcons 里把每个按钮预置成了 Opacity=0
        ///   （见 <see cref="ShouldPrepareHiddenForEntrance"/>），一旦不播动画就会整页空白。
        /// </summary>
        private void RestoreIconsVisible()
        {
            foreach (UIElement child in IconContainer.Children)
                if (child is Button btn) btn.Opacity = EntranceTargetOpacity(btn);
        }

        private System.Collections.Generic.List<Button> CollectIconButtons()
        {
            var list = new System.Collections.Generic.List<Button>();
            foreach (UIElement child in IconContainer.Children)
                if (child is Button btn) list.Add(btn);
            return list;
        }

        private void AnimateIcon(Button btn, int order)
        {
            double delay = IconPageMetrics.EntranceDelay(order);
            var duration = TimeSpan.FromSeconds(IconPageMetrics.EntranceItemSeconds);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            // ★ 起始态必须在按钮进视觉树【之前】就写好（见 RenderIcons / PrepareExistingIconsHiddenForEntrance）。
            //   带 BeginTime 的动画在 delay 到达之前并不激活，若等到这里才压 Opacity=0，
            //   中间已经渲染过一帧“全部图标全亮”，于是用户看到：一次性显示 → 消失 → 渐显。
            //   这里只再写一次作为兜底，并依据图标状态算出正确的目标透明度。
            double targetOpacity = EntranceTargetOpacity(btn);
            btn.Opacity = 0;
            var fade = AnimationFrameRate.Apply(new DoubleAnimation(0, targetOpacity, duration)
            {
                BeginTime = TimeSpan.FromSeconds(delay),
                EasingFunction = ease
            });
            // 动画结束必须清掉动画并写回最终本地值：
            // 否则 HoldEnd 只保持动画输出、本地值仍是 0，后续拖拽读取 btn.Opacity 会拿到 0 导致按钮消失。
            fade.Completed += (_, _) =>
            {
                btn.BeginAnimation(UIElement.OpacityProperty, null);
                btn.Opacity = targetOpacity;
            };
            btn.BeginAnimation(UIElement.OpacityProperty, fade);

            // 上浮复用拖拽服务的 TranslateTransform；找不到（未 Loaded / 结构变更）则只做淡入。
            TranslateTransform? translate = FindDragTranslate(btn);
            if (translate == null) return;

            // 位移同样写起始本地值：等待期就停在下方，避免「先到位→跳下→上浮」的闪烁。
            double from = IconPageMetrics.EntranceRiseDip;
            translate.Y = from;
            var rise = AnimationFrameRate.Apply(new DoubleAnimation(from, 0, duration)
            {
                BeginTime = TimeSpan.FromSeconds(delay),
                EasingFunction = ease
            });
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
