using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 页面按钮拖放目标注册表（静态全局）。
    ///
    /// 职责：
    /// 1. 注册/注销页面按钮及其屏幕矩形和拖放回调
    /// 2. 根据屏幕坐标命中检测：鼠标是否在某页面按钮上
    /// 3. 管理拖拽悬停高亮状态
    ///
    /// 使用场景：
    /// - 用户从桌面/资源管理器拖文件到页面按钮 → Drop 事件添加图标到该页面
    /// - 用户从 IconPage 内拖拽图标到其他页面按钮 → 跨页面移动图标
    /// </summary>
    public static class PageButtonDropRegistry
    {
        private sealed class Entry
        {
            public Button Button = null!;
            public string PageId = null!;
            /// <summary>文件拖入回调：收到文件路径列表</summary>
            public Action<string[]>? OnFilesDropped;
            /// <summary>原始背景画刷（用于高亮恢复）</summary>
            public Brush? OriginalBg;
            /// <summary>原始 RenderTransform（用于缩放恢复）</summary>
            public Transform? OriginalRenderTransform;
            /// <summary>原始 RenderTransformOrigin</summary>
            public Point OriginalRenderTransformOrigin;
            /// <summary>
            /// 悬停动画专用的持久 ScaleTransform（首帧创建后复用）。
            /// ★ 必须持久：每次悬停 new 一个新变换会让 DoubleAnimation 的起点丢失、动画无法连贯播放。
            /// </summary>
            public ScaleTransform? HoverScale;
            /// <summary>最近一次挂到按钮上的 HoverScale 实例（用于识别拖拽服务是否已夺回 RenderTransform）。</summary>
            public ScaleTransform? InstalledHoverScale;
            /// <summary>模板内选中环 Border（保留字段仅供兼容；蓝边已停用，恒不显示）。</summary>
            public Border? SelectionRing;
            /// <summary>悬停叠加 Border（模板内元素，独立于图标与背景，避免高亮盖掉玻璃质感）</summary>
            public Border? HoverOverlay;
        }

        private static readonly List<Entry> _entries = new();
        private static readonly object _lock = new object();

        /// <summary>
        /// 动画总开关（由 MainWindow 在加载 / 设置变更时同步）。
        /// 关闭后悬停放大仍生效，只是瞬时到位——用户关的是"动画"不是"反馈"。
        /// </summary>
        private static bool _animationsEnabled = true;

        public static void SetAnimationsEnabled(bool enabled) => _animationsEnabled = enabled;

        /// <summary>
        /// 注册一个页面按钮为拖放目标。
        /// </summary>
        /// <param name="btn">页面按钮控件</param>
        /// <param name="pageId">页面唯一标识</param>
        /// <param name="onFilesDropped">收到拖入文件时的回调（文件路径列表）</param>
        public static void Register(Button btn, string pageId, Action<string[]>? onFilesDropped = null)
        {
            if (btn == null || string.IsNullOrEmpty(pageId)) return;

            lock (_lock)
            {
                // 防止重复注册
                if (_entries.Exists(e => e.Button == btn)) return;

                var entry = new Entry
                {
                    Button = btn,
                    PageId = pageId,
                    OnFilesDropped = onFilesDropped,
                };

                // 记录原始外观（用于高亮恢复）
                // 注意：Button 的 Background 可能在模板内部，这里记录 Button 自身的属性
                entry.OriginalBg = btn.Background;
                entry.OriginalRenderTransform = btn.RenderTransform;
                entry.OriginalRenderTransformOrigin = btn.RenderTransformOrigin;

                _entries.Add(entry);
                Debug.WriteLine($"[PageButtonDrop] 注册页面按钮：{pageId}");
            }
        }

        /// <summary>
        /// 注销页面按钮。
        /// </summary>
        public static void Unregister(Button btn)
        {
            if (btn == null) return;

            lock (_lock)
            {
                _entries.RemoveAll(e => e.Button == btn);
            }
        }

        /// <summary>
        /// 根据屏幕坐标命中检测：是否在某个页面按钮上。
        /// </summary>
        /// <param name="screenPoint">屏幕坐标</param>
        /// <param name="pageId">输出命中的页面ID</param>
        /// <param name="onFilesDropped">输出该页面的文件拖入回调</param>
        /// <returns>是否命中</returns>
        public static bool HitTest(Point screenPoint, out string pageId, out Action<string[]>? onFilesDropped)
        {
            pageId = string.Empty;
            onFilesDropped = null;

            lock (_lock)
            {
                foreach (var entry in _entries)
                {
                    try
                    {
                        if (!entry.Button.IsVisible) continue;

                        // 获取按钮的屏幕矩形
                        var btnScreenPos = entry.Button.PointToScreen(new Point(0, 0));
                        var btnRect = new Rect(
                            btnScreenPos.X,
                            btnScreenPos.Y,
                            entry.Button.ActualWidth,
                            entry.Button.ActualHeight);

                        // 扩展一点碰撞区域，更容易命中
                        btnRect.Inflate(8, 8);

                        if (btnRect.Contains(screenPoint))
                        {
                            pageId = entry.PageId;
                            onFilesDropped = entry.OnFilesDropped;
                            return true;
                        }
                    }
                    catch
                    {
                        // 按钮可能已从视觉树移除
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 根据页面ID查找对应的按钮控件。
        /// </summary>
        public static Button? FindButton(string pageId)
        {
            lock (_lock)
            {
                var entry = _entries.Find(e => e.PageId == pageId);
                return entry?.Button;
            }
        }

        /// <summary>
        /// 对指定页面按钮设置高亮状态（叠加层显隐 + 底边锚定的放大/缩回动画）。
        /// 蓝色描边已从悬停路径移除；放大时按钮向上弹出且命中区只扩不缩。
        /// </summary>
        public static void SetHighlight(string pageId, bool highlight)
        {
            // 页面按钮处于「按住进入拖拽候选/拖拽中」时，禁止改写其 RenderTransform，
            // 否则会覆盖 PageButtonDragService 的 TransformGroup（含图标跟随位移），导致拖拽时按钮原地不动。
            if (PageButtonDragService.IsDragModeActive || PageButtonDragService.IsArming)
                return;

            lock (_lock)
            {
                var entry = _entries.Find(e => e.PageId == pageId);
                if (entry == null) return;

                try
                {
                    if (highlight)
                    {
                        // ★ 高亮走独立的 HoverOverlay 叠加层，不再替换 Button.Background ——
                        //   直接换背景会把半透明玻璃盖成一块实色，交互瞬间质感断裂。
                        SetOverlayVisual(entry, true);
                        // ★ 蓝边已移除：用户明确要求去掉悬停时的蓝色描边。
                        //   放大动画以【底边】为锚点（原点 Y=1）：底边固定、顶边上移，
                        //   视觉上按钮变大并向上弹出，且命中区只向上扩展、不会缩水，
                        //   从根上避免"按钮上移导致鼠标脱离 → IconPage 误关"（扫光层踩过的同类坑）。
                        InstallHoverTransform(entry);
                        AnimateHoverScale(entry, DockMetrics.HoverScale);
                    }
                    else
                    {
                        SetOverlayVisual(entry, false);

                        // 缩回动画：从当前倍率平滑回到 1.0，再交还给拖拽服务/原始变换。
                        AnimateHoverScale(entry, 1.0);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PageButtonDrop] 高亮设置失败：{ex.Message}");
                }
            }
        }

        /// <summary>
        /// 清除所有页面按钮的高亮状态。
        /// </summary>
        public static void ClearAllHighlight()
        {
            lock (_lock)
            {
                foreach (var entry in _entries)
                {
                    try
                    {
                        SetOverlayVisual(entry, false);
                        // 全局清理走即时复位（拖拽中断场景不需要动画），并停掉可能正在播放的悬停动画。
                        StopHoverAnimation(entry);
                        entry.Button.RenderTransform = entry.OriginalRenderTransform;
                        entry.Button.RenderTransformOrigin = entry.OriginalRenderTransformOrigin;
                        entry.InstalledHoverScale = null;
                        SetRingVisual(entry, false);
                    }
                    catch { }
                }
            }
        }

        #region 悬停放大动画（底边锚定）
        /// <summary>
        /// 把持久 ScaleTransform 挂到按钮，并把原点设为底边中心。
        /// ★ 每次 highligh=true 都重新检查：拖拽服务在 armed 时会把 RenderTransform 换成自己的
        ///   TransformGroup，此时必须把我们的变换重新挂回，动画才能生效。
        /// </summary>
        private static void InstallHoverTransform(Entry entry)
        {
            var scale = entry.HoverScale ??= new ScaleTransform(1.0, 1.0);
            // 自校验：拖拽服务在 armed 时会换成自己的 TransformGroup，不能用布尔标志记忆状态。
            // 只要当前 RenderTransform 不是我们这一个实例，就重新挂回并设底边原点。
            if (!ReferenceEquals(entry.Button.RenderTransform, scale))
            {
                entry.Button.RenderTransformOrigin = new Point(0.5, 1.0); // 底边锚点：向上弹出
                entry.Button.RenderTransform = scale;
            }
            entry.InstalledHoverScale = scale;
        }

        /// <summary>
        /// 把悬停缩放平滑动画到目标倍率。只动 ScaleX/ScaleY（合成路径，不触发布局）。
        /// 系统开启「减少动态效果」时退化为即时赋值。
        /// </summary>
        private static void AnimateHoverScale(Entry entry, double target)
        {
            if (entry.HoverScale == null) return;
            // 动画只作用于确实挂在按钮上的变换；拖拽服务已夺回时不做无害的空动画。
            // 这里直接校验挂载实例，不依赖 InstalledHoverScale 标志 —— 拖拽 restore 清标志后
            // 若 transform 仍是本实例，缩回动画必须照常生效，否则会卡在放大态。
            if (!ReferenceEquals(entry.Button.RenderTransform, entry.HoverScale)) return;
            var scale = entry.HoverScale;

            if (!SystemParameters.ClientAreaAnimation || !_animationsEnabled)
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                scale.ScaleX = scale.ScaleY = target;
                return;
            }

            var duration = TimeSpan.FromSeconds(DockMetrics.HoverAnimationSeconds);
            var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(target, duration) { EasingFunction = easing });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(target, duration) { EasingFunction = easing });
        }

        /// <summary>停掉正在播放的悬停动画并固化当前值（拖拽接管前调用）。</summary>
        private static void StopHoverAnimation(Entry entry)
        {
            if (entry.HoverScale == null) return;
            var scale = entry.HoverScale;
            double currentX = scale.ScaleX;
            double currentY = scale.ScaleY;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = currentX;
            scale.ScaleY = currentY;
        }
        #endregion

        #region 外围选中环（模板内 Border，替代会被 ClipToBounds 裁切的内边框）
        /// <summary>
        /// ★ 蓝边已按用户要求彻底停用：无论 show 为何值，都保持选中环隐藏。
        /// 保留该方法与 SelectionRing 字段仅为兼容既有调用点（EnsureRing/HideRing/清理路径），
        /// 不再绘制任何描边。放大反馈改由底边锚定的 ScaleTransform 动画提供。
        /// </summary>
        private static void SetRingVisual(Entry entry, bool show)
        {
            var ring = entry.SelectionRing ??= FindSelectionRing(entry.Button);
            if (ring == null) return;
            ring.BorderBrush = Brushes.Transparent;
            ring.BorderThickness = new Thickness(0);
        }

        /// <summary>
        /// 从按钮模板中获取外围选中环 Border（首次访问时缓存到 entry.SelectionRing）。
        /// </summary>
        private static Border? FindSelectionRing(Button btn)
        {
            try { return btn.Template?.FindName("SelectionRing", btn) as Border; }
            catch { return null; }
        }

        /// <summary>
        /// 显示 / 隐藏悬停叠加层（模板内 HoverOverlay Border，背景走 Glass.Hover 动态资源）。
        /// <para>
        /// 只改 Opacity，不改 Button.Background —— 玻璃质感在交互全程保持不变。
        /// 找不到叠加层（模板未套用 / 旧按钮）时静默跳过，不影响其余反馈（选中环 + 缩放）。
        /// </para>
        /// </summary>
        private static void SetOverlayVisual(Entry entry, bool show)
        {
            var overlay = entry.HoverOverlay ??= FindHoverOverlay(entry.Button);
            if (overlay == null) return;
            overlay.Opacity = show ? 1.0 : 0.0;
        }

        private static Border? FindHoverOverlay(Button btn)
        {
            try { return btn.Template?.FindName("HoverOverlay", btn) as Border; }
            catch { return null; }
        }

        /// <summary>
        /// 确保某页面按钮显示外围选中环（拖拽开始/悬停时调用，不受 IsDragModeActive 抑制）。
        /// </summary>
        public static void EnsureRing(string pageId)
        {
            lock (_lock)
            {
                var entry = _entries.Find(e => e.PageId == pageId);
                if (entry != null) SetRingVisual(entry, true);
            }
        }

        /// <summary>
        /// 移除某页面按钮的外围选中环（拖拽结束/取消时调用，不受 IsDragModeActive 抑制）。
        /// </summary>
        public static void HideRing(string pageId)
        {
            lock (_lock)
            {
                var entry = _entries.Find(e => e.PageId == pageId);
                if (entry != null) SetRingVisual(entry, false);
            }
        }

        /// <summary>
        /// 仅清除悬停视觉残留（叠加层），不改写 RenderTransform——
        /// 拖拽服务需自行管理变换（TransformGroup 含跟随位移），此处不应覆盖它。
        /// 选中环保留（拖拽中仍需显示，且由拖拽服务的 TransformGroup 接管变换使其跟随）。
        /// </summary>
        public static void ClearHighlightVisual(string pageId)
        {
            lock (_lock)
            {
                var entry = _entries.Find(e => e.PageId == pageId);
                if (entry == null) return;
                try
                {
                    SetOverlayVisual(entry, false);
                }
                catch { }
            }
        }

        /// <summary>
        /// 完整还原某页面按钮的原始外观（叠加高亮 + 变换 Origin）。
        /// 注意：不强制重置 RenderTransform 为 OriginalRenderTransform，以免破坏拖拽服务的 TransformGroup；
        /// 变换由拖拽服务按状态自行复位。
        /// </summary>
        public static void RestoreOriginal(string pageId)
        {
            lock (_lock)
            {
                var entry = _entries.Find(e => e.PageId == pageId);
                if (entry == null) return;
                try
                {
                    SetOverlayVisual(entry, false);
                    // 拖拽结束的还原：停掉悬停动画，交由拖拽服务按状态重新缩放/复位。
                    StopHoverAnimation(entry);
                    entry.Button.RenderTransformOrigin = new Point(0.5, 0.5);
                    entry.InstalledHoverScale = null;
                    SetRingVisual(entry, false);
                }
                catch { }
            }
        }
        #endregion
    }
}
