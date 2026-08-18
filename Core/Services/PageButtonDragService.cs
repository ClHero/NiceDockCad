using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.UI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面「页面按钮」拖拽排序服务（仿 IconDragService 范式）。
    /// <para>
    /// 交互约定（来自需求）：
    /// 1. 仅当页面数 &gt; 3 且未锁定主界面时才允许拖拽；
    /// 2. 必须<b>按住页面按钮满 3 秒</b>才进入可拖拽状态（armed），之后移动即开始拖拽；
    /// 3. 拖拽过程中在主 StackPanel 显示一条<b>竖线</b>（水平排列时）/ 横线（垂直排列时）指示停放位置；
    /// 4. 松手后重排 AppConfig.PagesOrder 并<b>实时持久化</b>，回调刷新主界面。
    /// </para>
    /// 视觉：使用 RenderTransform（TranslateTransform）让被拖按钮跟随鼠标，禁止直接改布局；
    /// ESC 取消拖拽；Mouse.Capture + try-finally 确保释放。
    /// </summary>
    public static class PageButtonDragService
    {
        #region 常量
        /// <summary>按住满 1 秒即进入可拖拽状态</summary>
        private const int LongPressMs = 1000;
        /// <summary>已 armed 后移动超过此像素 → 真正开始拖拽</summary>
        private const double DragStartThreshold = 3;
        /// <summary>拖拽时按钮缩放倍率</summary>
        private const double DragScale = 1.08;
        /// <summary>拖拽时按钮不透明度</summary>
        private const double DragOpacity = 0.8;
        /// <summary>停放指示线粗细（像素）</summary>
        private const int IndicatorThickness = 3;
        /// <summary>图标内进度条（从下往上填充，表示「可拖拽」进度）填充色的不透明度</summary>
        private const double ProgressBarOpacity = 0.5;
        /// <summary>图标内进度条填充色（半透明蓝，与悬停高亮边框区分）</summary>
        private static readonly Color ProgressBarColor = Color.FromRgb(0x33, 0x99, 0xFF);
        #endregion

        /// <summary>当前是否有页面按钮正在拖拽（供 IconPage 悬停逻辑判断是否抑制弹窗）</summary>
        public static bool IsDraggingActive { get; private set; }

        /// <summary>当前是否处于「按住进入拖拽候选」阶段（蓝色进度条正在前进，尚未 armed）。
        /// 用于禁止悬停高亮与 IconPage 弹窗在此期间抢走事件或改写 RenderTransform。</summary>
        public static bool IsArming => _isArming;
        private static bool _isArming;

        /// <summary>当前是否处于「已按住进入拖拽候选/拖拽中」状态（含 1 秒长按已达成但尚未移动）。
        /// 用于禁止悬停高亮（PageButtonDropRegistry.SetHighlight）在此期间改写按钮 RenderTransform，
        /// 以免覆盖拖拽用的 TransformGroup（含跟随位移）。</summary>
        public static bool IsDragModeActive { get; private set; }

        #region 状态
        private sealed class DragState
        {
            public Button Button = null!;
            public string PageId = null!;
            public AppConfig AppConfig = null!;
            public IConfigService ConfigService = null!;
            public Func<Task>? OnReordered;

            public EventHandler? RenderHandler; // 帧渲染回调（替代 DispatcherTimer，保证进度条平滑）
            public bool IsPressed;
            public bool Armed;          // 3 秒长按已达成，可拖拽
            public bool IsDragging;

            public Point MouseDownPoint;

            public TranslateTransform? Translate;
            public ScaleTransform? Scale;
            public TransformGroup? TransformGroup; // 含 Scale+Translate，拖拽时挂回按钮 RenderTransform
            public int OldZIndex;
            public double OldOpacity;
            public Cursor? OldCursor;

            public StackPanel? Panel;
            public WpfOrientation PanelOrientation;
            public Rectangle? Indicator;
            public int CurrentIndicatorSlot = -1; // 当前竖线在「非拖拽页面按钮列表」中的插入位（-1 未显示）

            // 进度条（图标内从下往上填充的半透明蓝条，充满即「可拖拽」）
            public Rectangle? ProgressBar;                  // 进度条矩形（按钮内容内的叠加层，随按钮一起位移）
            public Border? ProgressBarHost;                 // 进度条挂载的容器（按钮 Content 的 Border）
            public UIElement? ProgressBarOriginalContent;   // 挂载前的原始子元素（用于还原）
            public DateTime ArmingStart;                    // 按住起点，用于计算进度
        }

        private static readonly Dictionary<Button, DragState> _states = new();
        #endregion

        #region 公开 API
        /// <summary>
        /// 为页面按钮附加「长按 + 拖拽排序」行为。Logo / 添加按钮（无 pageId）会被忽略。
        /// </summary>
        /// <param name="btn">页面按钮</param>
        /// <param name="appConfig">应用配置（用于读取页面数与锁定态、并就地重排 PagesOrder）</param>
        /// <param name="configService">配置服务（用于实时保存）</param>
        /// <param name="onReordered">重排并保存后的刷新回调（通常接 MainWindow 的无感刷新）</param>
        public static void Attach(Button btn, AppConfig appConfig, IConfigService configService, Func<Task>? onReordered)
        {
            if (btn == null || appConfig == null || configService == null) return;
            var pageId = btn.Tag as string;
            if (string.IsNullOrEmpty(pageId)) return; // 仅真正的页面按钮（排除 Logo / 添加按钮）

            var state = new DragState
            {
                Button = btn,
                PageId = pageId,
                AppConfig = appConfig,
                ConfigService = configService,
                OnReordered = onReordered,
            };
            _states[btn] = state;

            btn.PreviewMouseLeftButtonDown += OnMouseDown;
            btn.PreviewMouseMove += OnMouseMove;
            btn.PreviewMouseLeftButtonUp += OnMouseUp;
            btn.PreviewKeyDown += OnKeyDown;
            btn.Loaded += (s, e) => SetupRenderTransform(btn, state);
            btn.Unloaded += (s, e) =>
            {
                StopArmingAnimation(state);
                _states.Remove(btn);
            };
        }
        #endregion

        #region 初始化
        private static void SetupRenderTransform(Button btn, DragState state)
        {
            var group = new TransformGroup();
            // 缩放中心用实际尺寸，避免在 Loaded 时 Width 尚未就绪导致 NaN 使整个变换矩阵失效
            double cx = (!double.IsNaN(btn.Width) && btn.Width > 0) ? btn.Width / 2
                      : (btn.ActualWidth > 0 ? btn.ActualWidth / 2 : 1);
            double cy = (!double.IsNaN(btn.Height) && btn.Height > 0) ? btn.Height / 2
                      : (btn.ActualHeight > 0 ? btn.ActualHeight / 2 : 1);
            state.Scale = new ScaleTransform(1.0, 1.0, cx, cy);
            state.Translate = new TranslateTransform(0, 0);
            group.Children.Add(state.Scale);
            group.Children.Add(state.Translate);
            state.TransformGroup = group;
            btn.RenderTransform = group;
            btn.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        #endregion

        #region 鼠标事件
        private static void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            var btn = (Button)sender;
            if (!_states.TryGetValue(btn, out var state)) return;

            state.IsPressed = true;
            state.MouseDownPoint = e.GetPosition(null); // 屏幕相对坐标

            // 仅当页面数 > 3 且未锁定才启动长按计时
            if (state.AppConfig.IsLocked || state.AppConfig.PagesOrder.Count <= 3)
                return;

            // 可拖拽候选：立即捕获鼠标，确保按住期间所有 move/up 都路由到本按钮，
            // 即便该页 IconPage 已因悬停打开并覆盖在上方，也不会抢走事件（避免 IsPressed 卡死）。
            Mouse.Capture(btn, CaptureMode.Element);

            // 进入「按住候选」阶段：在图标内显示从下往上的半透明进度条，并抑制悬停高亮改写 RenderTransform
            _isArming = true;
            IsDragModeActive = true;
            EnsureProgressBar(btn, state);
            state.ArmingStart = DateTime.Now;

            // 用 CompositionTarget.Rendering（每帧，约 60fps）推进进度条，帧同步、不会被后台任务饿死，
            // 避免 DispatcherTimer(Background 优先级) 在高负载下被合并/延后导致的“卡顿/跳变”。满 1 秒即 armed。
            StartArmingAnimation(btn, state);
        }

        private static void OnMouseMove(object sender, MouseEventArgs e)
        {
            var btn = (Button)sender;
            if (!_states.TryGetValue(btn, out var state)) return;
            if (!state.IsPressed) return;

            if (!state.Armed)
            {
                // 长按未达成：不取消计时。需求是「按住满 1 秒」而非「按住不动 1 秒」，
                // 允许按住期间有手抖/小幅移动；计时器到点即 armed，其后移动才开始拖拽。
                return;
            }

            if (!state.IsDragging)
            {
                Point cur = e.GetPosition(null);
                if (Math.Abs(cur.X - state.MouseDownPoint.X) < DragStartThreshold &&
                    Math.Abs(cur.Y - state.MouseDownPoint.Y) < DragStartThreshold)
                    return;
                StartDrag(btn, state);
            }

            // 跟随鼠标（屏幕坐标差值直接作为 RenderTransform 位移，等价于面板坐标差值）
            if (state.Translate != null)
            {
                Point cur = e.GetPosition(null);
                state.Translate.X = cur.X - state.MouseDownPoint.X;
                state.Translate.Y = cur.Y - state.MouseDownPoint.Y;
            }
            e.Handled = true;

            if (state.Panel != null)
                UpdateIndicator(state, state.Panel, e.GetPosition(state.Panel));
        }

        private static void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            var btn = (Button)sender;
            if (!_states.TryGetValue(btn, out var state)) return;

            StopArmingAnimation(state);
            state.IsPressed = false;
            // 任何松开都必须结束「按住候选」阶段：否则若按住未满 1 秒即松手，
            // _isArming 会卡在 true，导致后续所有按钮的 IconPage 不弹、进度条流程被污染。
            _isArming = false;

            // 无论是否真正拖拽，都释放 mousedown 时取得的鼠标捕获，避免卡住后续交互
            Mouse.Capture(null);

            if (!state.IsDragging)
            {
                // 未真正拖拽：若已 armed 但未移动（松手即取消），还原视觉；普通点击不拦截
                if (state.Armed)
                {
                    if (state.Scale != null) { state.Scale.ScaleX = 1; state.Scale.ScaleY = 1; }
                    Mouse.OverrideCursor = state.OldCursor;
                }
                state.Armed = false;
                IsDragModeActive = false;
                RemoveProgressBar(btn, state);
                // 若鼠标仍悬停在按钮上，恢复悬停高亮（背景 + 外围环 + 放大）；否则清理残留
                PageButtonDropRegistry.SetHighlight(state.PageId, btn.IsMouseOver);
                return;
            }

            e.Handled = true;
            IsDraggingActive = false;
            IsDragModeActive = false;
            // 释放鼠标捕获，避免重建过程中捕获残留影响其它交互
            Mouse.Capture(null);
            // 还原应用级光标（SizeAll → 原光标，通常为手型/箭头），避免「拖完后光标一直停在四向箭头」
            Mouse.OverrideCursor = state.OldCursor;
            // 注意：此处【不】调用 ResetVisuals 把被拖按钮闪回原位——重建会销毁旧按钮并以新顺序重新生成，
            // 若先闪回原位再重建会出现明显顿挫。保持按钮停在落点，待重建完成后自然替换，过渡更顺。
            _ = CommitReorder(state);
        }

        private static void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            var btn = (Button)sender;
            if (!_states.TryGetValue(btn, out var state)) return;
            if (!state.IsPressed) return; // 仅在按住候选/拖拽中响应 ESC

            // 尚在按住候选阶段（未真正拖拽）：仅取消计时与进度条，不触发重排
            if (!state.IsDragging)
            {
                Debug.WriteLine("[PageButtonDrag] ESC 取消按住候选");
                StopArmingAnimation(state);
                state.Armed = false;
                _isArming = false;
                IsDragModeActive = false;
                RemoveProgressBar(btn, state);
                Mouse.Capture(null);
                Mouse.OverrideCursor = state.OldCursor;
                PageButtonDropRegistry.SetHighlight(state.PageId, btn.IsMouseOver);
                state.IsPressed = false;
                e.Handled = true;
                return;
            }

            Debug.WriteLine("[PageButtonDrag] ESC 取消拖拽");
            ResetVisuals(btn, state);
            IsDraggingActive = false;
            IsDragModeActive = false;
            e.Handled = true;
        }
        #endregion

        #region 长按达成 / 开始拖拽
        /// <summary>
        /// 按住候选阶段：订阅 CompositionTarget.Rendering（每帧触发），用「已流逝时间 / 长按阈值」推进进度条；
        /// 进度满即进入可拖拽状态（armed）。帧同步渲染，进度条平滑、不会因后台负载被合并跳变。
        /// </summary>
        private static void StartArmingAnimation(Button btn, DragState state)
        {
            if (state.RenderHandler != null) return;
            EventHandler handler = (_, _) => OnRenderTick(btn, state);
            state.RenderHandler = handler;
            CompositionTarget.Rendering += handler;
        }

        private static void StopArmingAnimation(DragState state)
        {
            if (state.RenderHandler != null)
            {
                CompositionTarget.Rendering -= state.RenderHandler;
                state.RenderHandler = null;
            }
        }

        private static void OnRenderTick(Button btn, DragState state)
        {
            if (_isArming && state.IsPressed)
            {
                double elapsed = (DateTime.Now - state.ArmingStart).TotalMilliseconds;
                double p = Math.Min(1.0, elapsed / LongPressMs);
                UpdateProgressBar(state, p);
                if (p >= 1.0)
                {
                    _isArming = false;
                    StopArmingAnimation(state);
                    OnArmed(btn, state);
                }
                return;
            }

            // 已不再处于「按住候选」阶段（松手/取消，或已 armed 进入拖拽）：停止帧回调
            StopArmingAnimation(state);
            // 若已松开且未 armed → 移除进度条；若已 armed/拖拽中则保留（由 OnMouseUp / 重建清理）
            if (!state.IsPressed && !state.Armed)
                RemoveProgressBar(btn, state);
        }

        /// <summary>
        /// 进度条已充满图标 → 进入可拖拽状态 armed。保留进度条（全满）作为「可拖拽」指示；
        /// 并重新夺回 RenderTransform，确保后续缩放与「图标跟随鼠标」生效。
        /// </summary>
        private static void OnArmed(Button btn, DragState state)
        {
            // 再次确认（期间可能锁定或页面数变化）
            if (state.AppConfig.IsLocked || state.AppConfig.PagesOrder.Count <= 3)
            {
                IsDragModeActive = false;
                RemoveProgressBar(btn, state);
                return;
            }

            state.Armed = true;
            IsDragModeActive = true;

            // 清除悬停高亮残留背景色（蓝色背景）；选中环（模板内 SelectionRing Border）由悬停
            // SetHighlight(true) 已经显示，且作为按钮子元素会跟随本服务的 TransformGroup（含位移），无需额外处理。
            PageButtonDropRegistry.ClearHighlightVisual(state.PageId);

            // 重新夺回 RenderTransform：悬停高亮（PageButtonDropRegistry.SetHighlight）会用单独的
            // ScaleTransform 整体覆盖按钮的 RenderTransform，导致我们的 TransformGroup（含跟随位移）脱离按钮。
            // 这里把包含 Scale+Translate 的 Group 重新挂回，确保后续缩放与「图标跟随鼠标」真正生效。
            if (state.TransformGroup != null) state.Button.RenderTransform = state.TransformGroup;
            state.Button.RenderTransformOrigin = new Point(0.5, 0.5);

            // 视觉提示：轻微放大 + 抓取光标，告知用户已进入可拖拽状态
            if (state.Scale != null) { state.Scale.ScaleX = DragScale; state.Scale.ScaleY = DragScale; }
            state.OldCursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.SizeAll;

            // 进度条保留全满（p=1），作为「可拖拽」状态指示（位于图标内容内，随按钮一起位移）
            UpdateProgressBar(state, 1.0);

            // 关闭该页已打开的 IconPage，避免遮挡
            if (IconCacheManager.PageInstances.TryGetValue(state.PageId, out var page))
                page.IsOpen = false;
        }

        private static void StartDrag(Button btn, DragState state)
        {
            state.IsDragging = true;
            IsDraggingActive = true;

            state.OldZIndex = Panel.GetZIndex(btn);
            Panel.SetZIndex(btn, 9999);

            state.OldOpacity = btn.Opacity;
            btn.Opacity = DragOpacity;

            state.Panel = btn.Parent as StackPanel;
            state.PanelOrientation = state.Panel?.Orientation ?? WpfOrientation.Horizontal;

            Mouse.Capture(btn, CaptureMode.Element);
            // 进度条是按钮内容内的子元素，随按钮 RenderTransform 一起位移，无需额外处理
            EnsureIndicator(state);
        }
        #endregion

        #region 指示线
        private static void EnsureIndicator(DragState state)
        {
            if (state.Indicator != null) return;
            var rect = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromRgb(0x33, 0x99, 0xFF)), // 蓝色停放指示线
                RadiusX = 1.5,
                RadiusY = 1.5,
                SnapsToDevicePixels = true,
                IsHitTestVisible = false,
            };
            Panel.SetZIndex(rect, 1000);
            state.Indicator = rect;
        }

        private static void RemoveIndicator(DragState state)
        {
            if (state.Indicator != null && state.Panel != null &&
                state.Panel.Children.Contains(state.Indicator))
            {
                state.Panel.Children.Remove(state.Indicator);
            }
            state.CurrentIndicatorSlot = -1;
        }

        /// <summary>
        /// 计算停放位（在「非拖拽页面按钮」列表中的插入序号）并放置指示线。
        /// </summary>
        private static void UpdateIndicator(DragState state, StackPanel panel, Point mouseInPanel)
        {
            var pageIds = state.AppConfig.PagesOrder;
            var nonDragged = panel.Children.OfType<Button>()
                .Where(b => b != state.Button && b.Tag is string id && pageIds.Contains(id))
                .ToList();

            int slot;
            if (state.PanelOrientation == WpfOrientation.Horizontal)
            {
                slot = nonDragged.Count;
                for (int i = 0; i < nonDragged.Count; i++)
                {
                    double center = nonDragged[i].TranslatePoint(
                        new Point(nonDragged[i].ActualWidth / 2, nonDragged[i].ActualHeight / 2), panel).X;
                    if (mouseInPanel.X < center) { slot = i; break; }
                }
            }
            else
            {
                slot = nonDragged.Count;
                for (int i = 0; i < nonDragged.Count; i++)
                {
                    double center = nonDragged[i].TranslatePoint(
                        new Point(nonDragged[i].ActualWidth / 2, nonDragged[i].ActualHeight / 2), panel).Y;
                    if (mouseInPanel.Y < center) { slot = i; break; }
                }
            }

            if (slot == state.CurrentIndicatorSlot) return; // 未跨越边界，避免抖动
            state.CurrentIndicatorSlot = slot;
            PlaceIndicator(state, panel, slot);
        }

        private static void PlaceIndicator(DragState state, StackPanel panel, int slot)
        {
            EnsureIndicator(state);
            var indicator = state.Indicator!;

            double refH = state.Button.ActualHeight > 0 ? state.Button.ActualHeight : 60;
            double refW = state.Button.ActualWidth > 0 ? state.Button.ActualWidth : 60;
            if (state.PanelOrientation == WpfOrientation.Horizontal)
            {
                // 水平排列 → 竖线（高度等于按钮）
                indicator.Width = IndicatorThickness;
                indicator.Height = refH;
                indicator.HorizontalAlignment = HorizontalAlignment.Left;
                indicator.VerticalAlignment = VerticalAlignment.Center;
                // 负右尾边距：让指示线不占布局空间，跨边界插拔时不挤动后续按钮（消除抖动）
                indicator.Margin = new Thickness(0, 0, -IndicatorThickness, 0);
            }
            else
            {
                // 垂直排列 → 横线（宽度等于按钮），与「竖线」对称，保证停放位可读
                indicator.Height = IndicatorThickness;
                indicator.Width = refW;
                indicator.VerticalAlignment = VerticalAlignment.Top;
                indicator.HorizontalAlignment = HorizontalAlignment.Center;
                // 负下尾边距：同上，避免布局抖动
                indicator.Margin = new Thickness(0, 0, 0, -IndicatorThickness);
            }

            var pageIds = state.AppConfig.PagesOrder;
            int fromIndex = pageIds.IndexOf(state.PageId);
            // 在「移除被拖拽项之后」的列表中的插入索引
            int insertAt = slot <= fromIndex ? slot : slot + 1;

            // 先移除旧指示线，恢复干净布局后再计算插入位置
            if (panel.Children.Contains(indicator)) panel.Children.Remove(indicator);

            int firstPageChild = -1;
            for (int i = 0; i < panel.Children.Count; i++)
            {
                if (panel.Children[i] is Button b && b.Tag is string id && pageIds.Contains(id))
                {
                    firstPageChild = i;
                    break;
                }
            }
            if (firstPageChild < 0) firstPageChild = 0;

            int panelChildIndex = firstPageChild + insertAt;
            panelChildIndex = Math.Max(0, Math.Min(panelChildIndex, panel.Children.Count));
            panel.Children.Insert(panelChildIndex, indicator);
        }
        #endregion

        #region 提交重排
        private static async Task CommitReorder(DragState state)
        {
            var panel = state.Panel;
            int slot = state.CurrentIndicatorSlot;
            RemoveIndicator(state);

            if (panel == null || slot < 0)
            {
                ResetVisuals(state.Button, state);
                return;
            }

            var pageIds = state.AppConfig.PagesOrder;
            int fromIndex = pageIds.IndexOf(state.PageId);
            if (fromIndex < 0) return;

            // slot 是「移除被拖拽项之后」其余页面按钮列表中的插入位（见 UpdateIndicator），
            // 直接用它即可；切勿再叠加 +1，否则向后移动会整体错后一格。
            int insertAt = slot;
            insertAt = Math.Max(0, Math.Min(insertAt, pageIds.Count - 1));
            pageIds.Remove(state.PageId);
            if (insertAt > pageIds.Count) insertAt = pageIds.Count;
            pageIds.Insert(insertAt, state.PageId);

            // 实时保存
            try
            {
                await state.ConfigService.SaveAppConfigAsync(state.AppConfig);
                AppLog.Action(LogCategory.Page,
                    $"页面拖拽排序｜ID={state.PageId}｜目标位置={insertAt}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PageButtonDrag] 保存 PagesOrder 失败：{ex.Message}");
            }

            // 刷新主界面（无感重建按钮，新顺序生效）
            if (state.OnReordered != null)
            {
                try { await state.OnReordered(); }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PageButtonDrag] 刷新主界面失败：{ex.Message}");
                }
            }

            // 重建会销毁旧按钮（含进度条/指示线残留）：兜底清理拖拽态与进度条引用
            CleanupAfterReorder(state);
        }

        private static void CleanupAfterReorder(DragState state)
        {
            state.IsDragging = false;
            state.Armed = false;
            state.IsPressed = false;
            _isArming = false;
            IsDragModeActive = false;
            IsDraggingActive = false;
            StopArmingAnimation(state);
            // 旧按钮若仍挂载在可视化树（未重建），还原其内容；否则直接清空引用（已被丢弃）
            if (state.ProgressBarHost != null && state.ProgressBarHost.IsLoaded)
                RemoveProgressBar(state.Button, state);
            else
            {
                state.ProgressBar = null;
                state.ProgressBarHost = null;
                state.ProgressBarOriginalContent = null;
            }

            // 兜底：应用级光标必须复位（重建会销毁旧按钮，但光标是应用级需显式清理）
            Mouse.OverrideCursor = state.OldCursor;
        }
        #endregion

        #region 视觉还原
        private static void ResetVisuals(Button btn, DragState state)
        {
            try
            {
                Mouse.Capture(null);
                Mouse.OverrideCursor = state.OldCursor;
                Panel.SetZIndex(btn, state.OldZIndex);
                btn.Opacity = state.OldOpacity;
                if (state.Scale != null) { state.Scale.ScaleX = 1; state.Scale.ScaleY = 1; }
                if (state.Translate != null) { state.Translate.X = 0; state.Translate.Y = 0; }
            }
            catch
            {
                // 尽力还原
            }
            state.IsDragging = false;
            state.Armed = false;
            state.IsPressed = false;
            _isArming = false;
            IsDragModeActive = false;
            RemoveIndicator(state);
            RemoveProgressBar(btn, state);
            // 按当前悬停状态恢复高亮（若鼠标仍悬停在按钮上，恢复放大+外围环；否则清理）
            PageButtonDropRegistry.SetHighlight(state.PageId, btn.IsMouseOver);
        }
        #endregion

        #region 进度条（图标内从下往上填充）
        /// <summary>
        /// 在图标内容内叠加一个从下往上填充的半透明进度条（直接作为按钮内容网格的子元素），
        /// 因此它会随按钮的 RenderTransform 一起位移，绝不与图标脱节；不改变图标位置 / 大小 / 功能。
        /// 进度 p∈[0,1]，p=1 即充满图标，表示「可拖拽」。
        /// </summary>
        private static void EnsureProgressBar(Button btn, DragState state)
        {
            if (state.ProgressBar != null) return;
            if (btn.Content is not Border host) return;
            var original = host.Child;
            if (original == null) return;

            // 用 Grid 同时承载原内容（图标）与进度条，保证进度条始终位于图标内容层内。
            // 注意顺序：先把原内容从 host 中断开（host.Child = grid 会自动移除旧 Child），
            // 再把它加进 grid，避免“已是另一个元素的逻辑子元素”异常。
            var grid = new Grid { IsHitTestVisible = false, ClipToBounds = true };
            host.Child = grid;
            grid.Children.Add(original);
            var rect = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(
                    (byte)(ProgressBarOpacity * 255), ProgressBarColor.R, ProgressBarColor.G, ProgressBarColor.B)),
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 0,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
            };
            grid.Children.Add(rect);

            state.ProgressBar = rect;
            state.ProgressBarHost = host;
            state.ProgressBarOriginalContent = original;
        }

        private static void UpdateProgressBar(DragState state, double p)
        {
            if (state.ProgressBar == null) return;
            double h = state.ProgressBarHost?.ActualHeight ?? 0;
            if (h <= 0) h = state.Button.ActualHeight; // 首帧布局未完成时回退到按钮自身高度
            if (h <= 0) return;
            double clamped = p < 0 ? 0 : p > 1 ? 1 : p;
            state.ProgressBar.Height = clamped * h;
        }

        private static void RemoveProgressBar(Button btn, DragState state)
        {
            // 还原按钮内容的原始子元素（把 Grid 换回原图标），并清空引用。
            // 必须先把 original 从当前父(Grid 包装)中断开，否则 host.Child = original 会因
            // “已是另一个元素的逻辑子元素”而抛 InvalidOperationException。
            if (state.ProgressBarHost is Border host && state.ProgressBarOriginalContent != null)
            {
                var original = state.ProgressBarOriginalContent;
                if (original is FrameworkElement fe && fe.Parent is Panel p) p.Children.Remove(fe);
                host.Child = original;
            }
            state.ProgressBar = null;
            state.ProgressBarHost = null;
            state.ProgressBarOriginalContent = null;
        }
        #endregion
    }
}
