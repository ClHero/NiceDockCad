using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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
            /// <summary>外围选中环 Border（模板内元素，向外留白绘制完整蓝环，不被 ClipToBounds 裁切）</summary>
            public Border? SelectionRing;
            /// <summary>悬停叠加 Border（模板内元素，独立于图标与背景，避免高亮盖掉玻璃质感）</summary>
            public Border? HoverOverlay;
        }

        private static readonly List<Entry> _entries = new();
        private static readonly object _lock = new object();

        /// <summary>外围选中环线宽（像素）</summary>
        private const double RingThickness = 2.0;
        /// <summary>资源解析失败时的回退色（原硬编码值，保证任何情况下都看得见反馈）</summary>
        private static readonly Color FallbackAccent = Color.FromRgb(0x33, 0x99, 0xFF);

        /// <summary>
        /// 解析当前主题的强调色 <c>Accent.Default</c>（浅色 #2563EB / 深色 #60A5FA）。
        /// </summary>
        /// <remarks>
        /// ★ 每次调用都重新解析，不缓存：主题切换时 ThemeManager 会整体替换 Application 资源里的
        /// 画刷对象，若这里把画刷缓存成 static readonly，切换主题后高亮与选中环会一直停在旧颜色上。
        /// 解析失败（资源缺失 / 类型不符 / Application 已关闭）时回退固定蓝，保证反馈始终可见。
        ///
        /// 背景：原先 RingColor 硬编码 #3399FF、HighlightBg 硬编码 #5040A0FF，
        /// 与对话框里刚迁移过去的 Accent.Default 是两个不同的蓝 —— 全应用强调色不统一，
        /// 这正是设计系统要消灭的问题。
        /// </remarks>
        private static Color ResolveAccentColor()
        {
            try
            {
                if (Application.Current?.TryFindResource("Accent.Default") is SolidColorBrush brush)
                    return brush.Color;
            }
            catch
            {
                // 资源查找异常时静默回退
            }
            return FallbackAccent;
        }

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
        /// 对指定页面按钮设置高亮状态（叠加层显隐 + 克制放大）。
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
                        // 克制放大（以按钮中心为原点）；选中环由 SetRingVisual 在外围 Border 绘制，不会被 ClipToBounds 裁切
                        entry.Button.RenderTransformOrigin = new Point(0.5, 0.5);
                        entry.Button.RenderTransform = new ScaleTransform(DockMetrics.HoverScale, DockMetrics.HoverScale);
                        SetRingVisual(entry, true);
                    }
                    else
                    {
                        SetOverlayVisual(entry, false);

                        // 恢复原始变换
                        entry.Button.RenderTransform = entry.OriginalRenderTransform;
                        entry.Button.RenderTransformOrigin = entry.OriginalRenderTransformOrigin;
                        SetRingVisual(entry, false);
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
                        entry.Button.RenderTransform = entry.OriginalRenderTransform;
                        entry.Button.RenderTransformOrigin = entry.OriginalRenderTransformOrigin;
                        SetRingVisual(entry, false);
                    }
                    catch { }
                }
            }
        }

        #region 外围选中环（模板内 Border，替代会被 ClipToBounds 裁切的内边框）
        /// <summary>
        /// 显示/隐藏某页面按钮的外围选中环（模板内 SelectionRing Border，向外留白绘制完整蓝环）。
        /// 该 Border 是按钮子元素，天然跟随按钮的 RenderTransform（含悬停放大/拖拽平移），
        /// 且 IsHitTestVisible=false 不影响命中测试（不会误触发主窗口拖拽）。
        /// </summary>
        private static void SetRingVisual(Entry entry, bool show)
        {
            var ring = entry.SelectionRing ??= FindSelectionRing(entry.Button);
            if (ring == null) return;
            if (show)
            {
                ring.BorderBrush = new SolidColorBrush(ResolveAccentColor());
                ring.BorderThickness = new Thickness(RingThickness);
            }
            else
            {
                ring.BorderBrush = Brushes.Transparent;
                ring.BorderThickness = new Thickness(0);
            }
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
                    entry.Button.RenderTransformOrigin = new Point(0.5, 0.5);
                    SetRingVisual(entry, false);
                }
                catch { }
            }
        }
        #endregion
    }
}
