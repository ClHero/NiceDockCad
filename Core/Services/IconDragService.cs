using NiceDockCad.Config;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 图标拖拽 + 槽位吸附重排服务（腾讯桌面整理同款）。
    ///
    /// 封装所有鼠标交互、坐标计算、动画过渡和异常回滚逻辑。
    /// 业务代码只需调用 AttachDragBehavior()，不直接接触鼠标事件。
    ///
    /// 关键约束：
    /// - 使用 RenderTransform (TranslateTransform) 做实时位移，禁止直接改 Canvas.Left/Top
    /// - BitmapCache 提升帧率
    /// - Mouse.Capture + try-finally 确保释放
    /// - Mouse.OverrideCursor 用 try-finally 确保还原
    /// - ESC 取消拖动并回弹到原位
    /// </summary>
    public static class IconDragService
    {
        #region 拖拽状态
        /// <summary>拖出格子面板的阈值距离（像素），超出此距离则触发拖出到桌面</summary>
        private const double DragOutThreshold = 40;
        /// <summary>拖拽触发最小位移（像素），小于此值的鼠标移动视为点击</summary>
        private const double DragStartThreshold = 3;
        /// <summary>拖拽时图标缩放的倍率</summary>
        private const double DragScale = 1.08;
        /// <summary>拖拽时图标不透明度</summary>
        private const double DragOpacity = 0.75;

        /// <summary>跨页面移动回调注册表：pageId → handler(icon, targetPageId)
        /// handler 仅负责目标端更新（文件移动 + 目标缓存保存 + 目标页面刷新），源端清理由调用方独立完成。</summary>
        public static readonly ConcurrentDictionary<string, Func<CachedIcon, string, Task>> MoveToOtherPageHandlers = new();

        private sealed class DragState
        {
            public Button Button = null!;
            public CachedIcon Icon = null!;
            public Canvas Canvas = null!;
            public string SourcePageId = null!; // 源页面 ID（用于跨页面移动时查找处理器）
            public double CellWidth;
            public double CellHeight;
            public int ColumnsCount;
            public IList<CachedIcon> AllIcons = null!;
            public Action? OnDragCompleteSync;
            /// <summary>拖拽完成后的异步回调（如持久化缓存到磁盘）</summary>
            public Func<Task>? OnDragCompleteAsync;
            /// <summary>拖出请求回调：返回 true=移动（从列表删除），false=复制（保留）或取消</summary>
            public Func<bool>? OnDragOut;

            public Point MouseDownPoint;    // 鼠标按下时的屏幕坐标（用于命中检测页面按钮）
            public Point MouseOffset;
            public Point OriginalCanvasPos;
            public bool IsMousePressed;     // ★ 鼠标是否按下（防止未按鼠标就触发拖拽）
            public int OriginalRow;
            public int OriginalCol;
            public int OriginalOrder;

            public bool IsDragging;
            public bool HasMoved;
            public bool DragOutTriggered;   // 已触发拖出，防止重复

            /// <summary>可选谓词：返回 true 时抑制本次拖拽（如鼠标作用于重命名编辑框，应改为文本选择）。</summary>
            public Func<DependencyObject, bool>? SuppressDrag;

            public TranslateTransform? Translate;
            public ScaleTransform? Scale;
            public int OldZIndex;
            public double OldOpacity;
            public Cursor? OldCursor;
        }

        private static readonly Dictionary<Button, DragState> _dragStates = new();
        #endregion

        #region 公开 API
        /// <summary>
        /// 为图标按钮附加拖拽行为（自带拖出到桌面支持）。
        /// </summary>
        /// <param name="btn">图标按钮控件</param>
        /// <param name="icon">图标数据模型</param>
        /// <param name="canvas">包含所有图标的 Canvas 面板</param>
        /// <param name="cellWidth">单个格子宽度（px）</param>
        /// <param name="cellHeight">单个格子高度（px）</param>
        /// <param name="columnsCount">固定列数</param>
        /// <param name="allIcons">页面内的所有图标列表（用于重排）</param>
        /// <param name="onDragComplete">拖拽完成后的回调（如持久化布局）</param>
        /// <param name="onDragOut">拖出回调：应执行 DragDrop.DoDragDrop；返回 true 表示移动（删除源），false 表示复制或取消</param>
        public static void AttachDragBehavior(
            Button btn,
            CachedIcon icon,
            Canvas canvas,
            string sourcePageId,
            double cellWidth,
            double cellHeight,
            int columnsCount,
            IList<CachedIcon> allIcons,
            Action onDragCompleteSync,
            Func<bool>? onDragOut = null,
            Func<Task>? onDragCompleteAsync = null,
            Func<DependencyObject, bool>? suppressDrag = null)
        {
            var state = new DragState
            {
                Button = btn,
                Icon = icon,
                Canvas = canvas,
                SourcePageId = sourcePageId,
                CellWidth = cellWidth,
                CellHeight = cellHeight,
                ColumnsCount = columnsCount,
                AllIcons = allIcons,
                OnDragCompleteSync = onDragCompleteSync,
                OnDragCompleteAsync = onDragCompleteAsync,
                OnDragOut = onDragOut,
                SuppressDrag = suppressDrag,
            };
            _dragStates[btn] = state;

            btn.PreviewMouseLeftButtonDown += OnMouseDown;
            btn.PreviewMouseMove += OnMouseMove;
            btn.PreviewMouseLeftButtonUp += OnMouseUp;
            btn.PreviewKeyDown += OnKeyDown;
            btn.Loaded += (s, e) => SetupRenderTransform(btn, state);
        }

        /// <summary>
        /// 为 Canvas 附加拖入目标行为（接受从桌面/资源管理器拖入的文件）。
        /// </summary>
        /// <param name="canvas">图标容器 Canvas</param>
        /// <param name="onFilesDropped">文件拖入回调：收到文件路径列表，负责处理图标提取和刷新</param>
        public static void AttachDropTarget(Canvas canvas, Action<string[]> onFilesDropped)
        {
            canvas.AllowDrop = true;
            canvas.DragOver += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    // 根据按键状态决定效果：Shift=移动，Ctrl=复制，默认=移动
                    if ((e.KeyStates & DragDropKeyStates.ControlKey) != 0)
                    {
                        e.Effects = DragDropEffects.Copy;
                    }
                    else
                    {
                        e.Effects = DragDropEffects.Move;
                    }
                }
                else
                {
                    e.Effects = DragDropEffects.None;
                }
                e.Handled = true;
            };
            canvas.Drop += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0)
                    {
                        onFilesDropped(files);
                    }
                }
                e.Handled = true;
            };
        }

        /// <summary>
        /// 分离拖拽行为（释放资源）。
        /// </summary>
        public static void DetachDragBehavior(Button btn)
        {
            if (!_dragStates.TryGetValue(btn, out var state)) return;

            btn.PreviewMouseLeftButtonDown -= OnMouseDown;
            btn.PreviewMouseMove -= OnMouseMove;
            btn.PreviewMouseLeftButtonUp -= OnMouseUp;
            btn.PreviewKeyDown -= OnKeyDown;
            _dragStates.Remove(btn);
        }
        #endregion

        #region 初始化
        private static void SetupRenderTransform(Button btn, DragState state)
        {
            // 创建 TransformGroup
            var group = new TransformGroup();
            state.Scale = new ScaleTransform(1.0, 1.0, btn.Width / 2, btn.Height / 2);
            state.Translate = new TranslateTransform(0, 0);
            group.Children.Add(state.Scale);
            group.Children.Add(state.Translate);
            btn.RenderTransform = group;
            btn.RenderTransformOrigin = new Point(0.5, 0.5);

            // BitmapCache 提升拖动帧率
            btn.CacheMode = new BitmapCache { RenderAtScale = 1.0 };
        }
        #endregion

        #region 鼠标事件

        /// <summary>
        /// 鼠标按下：仅记录位置，不捕获鼠标、不标记事件已处理。
        /// 真正的拖拽在 OnMouseMove 移动超过 DragStartThreshold 后才启动。
        /// 这样单击/双击事件可以正常冒泡到 Button.Click / MouseDoubleClick。
        /// </summary>
        private static void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            var btn = (Button)sender;
            if (!_dragStates.TryGetValue(btn, out var state)) return;

            // ★ 编辑框内交互：抑制拖拽，交由 TextBox 处理文本选择（不记录鼠标按下）
            if (state.SuppressDrag != null && state.SuppressDrag((DependencyObject)e.OriginalSource))
                return;

            // 记录起点
            state.IsMousePressed = true;    // ★ 标记鼠标已按下
            state.MouseDownPoint = e.GetPosition(null); // 屏幕相对坐标
            state.MouseOffset = e.GetPosition(btn);
            state.OriginalCanvasPos = new Point(
                Canvas.GetLeft(btn),
                Canvas.GetTop(btn));
            state.OriginalRow = state.Icon.GridRow;
            state.OriginalCol = state.Icon.GridColumn;
            state.OriginalOrder = state.Icon.OrderIndex;
            state.HasMoved = false;
            state.DragOutTriggered = false;

            // 不捕获鼠标、不标记 e.Handled — 让 Click/DoubleClick 正常工作
        }

        private static void OnMouseMove(object sender, MouseEventArgs e)
        {
            var btn = (Button)sender;
            if (!_dragStates.TryGetValue(btn, out var state)) return;
            if (state.DragOutTriggered) return;

            // ★ 编辑框内交互：抑制拖拽（允许 TextBox 文本选择拖动）
            if (state.SuppressDrag != null && state.SuppressDrag((DependencyObject)e.OriginalSource))
                return;

            if (!state.IsDragging)
            {
                // ★ 鼠标未按下：忽略移动事件（防止未按鼠标就触发拖拽）
                if (!state.IsMousePressed) return;

                // 还未开始拖拽：检查是否超过启动阈值
                Point currentPos = e.GetPosition(null);
                double dx = currentPos.X - state.MouseDownPoint.X;
                double dy = currentPos.Y - state.MouseDownPoint.Y;
                if (Math.Abs(dx) < DragStartThreshold && Math.Abs(dy) < DragStartThreshold)
                    return;

                // ★ 超过阈值：启动拖拽
                StartDrag(btn, state);
            }

            Point mouseInCanvas = e.GetPosition(state.Canvas);

            // ★ 拖出检测：鼠标超出 Canvas 边界超过阈值
            double canvasW = state.Canvas.ActualWidth > 0 ? state.Canvas.ActualWidth : state.Canvas.Width;
            double canvasH = state.Canvas.ActualHeight > 0 ? state.Canvas.ActualHeight : state.Canvas.Height;
            bool outsideX = mouseInCanvas.X < -DragOutThreshold || mouseInCanvas.X > canvasW + DragOutThreshold;
            bool outsideY = mouseInCanvas.Y < -DragOutThreshold || mouseInCanvas.Y > canvasH + DragOutThreshold;

            if (outsideX || outsideY)
            {
                // 先检查鼠标是否在其他页面按钮上
                // 修复：使用 Canvas 坐标转屏幕坐标，避免叠加按钮偏移导致命中检测失败
                Point screenPos = state.Canvas.PointToScreen(mouseInCanvas);

                if (PageButtonDropRegistry.HitTest(screenPos, out var targetPageId, out _)
                    && targetPageId != state.SourcePageId)
                {
                    // 鼠标在另一页面按钮上方：高亮提示，暂不拖出
                    PageButtonDropRegistry.SetHighlight(targetPageId, true);
                }
                else if (state.OnDragOut != null)
                {
                    // ★ 拖出到桌面：立即同步启动 DoDragDrop，避免异步时间窗口导致拖放失败
                    PageButtonDropRegistry.ClearAllHighlight();
                    state.DragOutTriggered = true;
                    e.Handled = true;

                    // 先释放我们自己的鼠标捕获，让 DoDragDrop 接管
                    Mouse.Capture(null);
                    Mouse.OverrideCursor = null;

                    try
                    {
                        // 同步调用：DoDragDrop 会阻塞直到用户完成拖放（松开鼠标或ESC）
                        bool removed = state.OnDragOut();
                        EmergencyReset(btn, state);
                        if (removed)
                        {
                            state.AllIcons.Remove(state.Icon);
                            state.OnDragCompleteSync?.Invoke();
                            _ = state.OnDragCompleteAsync?.Invoke();
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconDragService] 拖出处理失败：{ex.Message}");
                        EmergencyReset(btn, state);
                    }
                    return;
                }
            }
            else
            {
                // 鼠标回到 Canvas 内，清除页面按钮高亮
                PageButtonDropRegistry.ClearAllHighlight();
            }

            // 计算位移量
            double deltaX = mouseInCanvas.X - state.OriginalCanvasPos.X - state.MouseOffset.X;
            double deltaY = mouseInCanvas.Y - state.OriginalCanvasPos.Y - state.MouseOffset.Y;

            if (Math.Abs(deltaX) > 2 || Math.Abs(deltaY) > 2)
                state.HasMoved = true;

            if (state.Translate != null)
            {
                state.Translate.X = deltaX;
                state.Translate.Y = deltaY;
            }

            e.Handled = true;
        }

        private static void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            var btn = (Button)sender;
            if (!_dragStates.TryGetValue(btn, out var state)) return;

            try
            {
                // 清除所有页面按钮高亮
                PageButtonDropRegistry.ClearAllHighlight();

                // ★ 清除鼠标按下标记
                state.IsMousePressed = false;

                if (!state.IsDragging)
                {
                    // 没有拖拽（阈值内移动）：不拦截，让 Click/DoubleClick 正常冒泡
                    // ★ 关键：不设 e.Handled，否则 Button 内部 MouseLeftButtonUp 被吞 → Pressed 状态卡死
                    return;
                }

                // ★ 进入拖拽路径，拦截事件防止 Click 误触发
                e.Handled = true;

                state.IsDragging = false;
                state.Icon.IsDragging = false;

                // 释放鼠标捕获
                Mouse.Capture(null);

                // 还原光标
                Mouse.OverrideCursor = state.OldCursor;

                // 还原 ZIndex
                Panel.SetZIndex(btn, state.OldZIndex);

                // 还原焦点（但保持 Focusable=true，因为图标按钮需要支持选中）
                Keyboard.ClearFocus();

                if (state.HasMoved)
                {
                    // ★ 检查鼠标是否在另一个页面按钮上（跨页面移动）
                    // 修复：PointToScreen 已包含 Canvas.Left/Top + RenderTransform，
                    // 原代码额外叠加 finalX/finalY 导致坐标偏移、命中检测失败
                    Point mouseScreenPos = state.Canvas.PointToScreen(e.GetPosition(state.Canvas));
                    // finalX/finalY 表示拖拽后图标在 Canvas 中的位置，用于 SnapToSlot
                    double finalX = state.OriginalCanvasPos.X + (state.Translate?.X ?? 0);
                    double finalY = state.OriginalCanvasPos.Y + (state.Translate?.Y ?? 0);

                    if (PageButtonDropRegistry.HitTest(mouseScreenPos, out var targetPageId, out _)
                        && targetPageId != state.SourcePageId
                        && MoveToOtherPageHandlers.TryGetValue(state.SourcePageId, out var moveHandler))
                    {
                        // 跨页面移动：先做源端清理（立即从UI移除），再异步处理目标端
                        var capturedIcon = state.Icon;
                        var capturedAllIcons = state.AllIcons;
                        var capturedOnCompleteSync = state.OnDragCompleteSync;
                        var capturedOnCompleteAsync = state.OnDragCompleteAsync;

                        // 完整清理拖拽状态和视觉（先重置视觉再移除按钮，避免半透明/放大/偏移残留）
                        state.IsDragging = false;
                        state.Icon.IsDragging = false;
                        state.IsMousePressed = false;
                        Mouse.Capture(null);
                        Mouse.OverrideCursor = state.OldCursor;
                        Panel.SetZIndex(btn, state.OldZIndex);
                        Keyboard.ClearFocus();
                        btn.Opacity = state.OldOpacity;
                        if (state.Scale != null)
                        {
                            state.Scale.ScaleX = 1.0;
                            state.Scale.ScaleY = 1.0;
                        }
                        if (state.Translate != null)
                        {
                            state.Translate.X = 0;
                            state.Translate.Y = 0;
                        }

                        // ★ 立即从源列表移除并更新UI（不等目标端文件操作完成）
                        capturedAllIcons.Remove(capturedIcon);
                        try
                        {
                            capturedOnCompleteSync?.Invoke();
                        }
                        catch (Exception syncEx)
                        {
                            Debug.WriteLine($"[IconDragService] 同步清理失败（已忽略）：{syncEx.Message}");
                        }

                        // 异步处理目标端：移动文件 + 更新目标缓存 + 刷新目标页面 + 源端持久化
                        _ = btn.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal,
                            new Action(async () =>
                            {
                                try
                                {
                                    // ★ moveHandler 仅负责目标端：移动文件 + 更新目标缓存 + 刷新目标页面
                                    await moveHandler(capturedIcon, targetPageId);

                                    // ★ 源端持久化：保存布局 + 落盘缓存文件
                                    if (capturedOnCompleteAsync != null)
                                        await capturedOnCompleteAsync();
                                }
                                catch (Exception ex)
                                {
                                    Debug.WriteLine($"[IconDragService] 跨页面移动失败：{ex.Message}");
                                }
                            }));
                    }
                    else
                    {
                        // 正常吸附到当前页面槽位
                        SnapToSlot(btn, state, finalX, finalY);
                    }
                }
                else
                {
                    // 没有位移（拖拽但没实际移动）→ 清理视觉
                    ResetDragVisuals(btn, state);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconDragService] MouseUp 异常：{ex.Message}");
                EmergencyReset(btn, state);
                e.Handled = true; // 异常时拦截，防止后续处理器误操作
            }
        }

        /// <summary>
        /// 启动拖拽：捕获鼠标、应用视觉特效。
        /// </summary>
        private static void StartDrag(Button btn, DragState state)
        {
            state.IsDragging = true;
            state.Icon.IsDragging = true;

            // ZIndex 置顶
            state.OldZIndex = Panel.GetZIndex(btn);
            Panel.SetZIndex(btn, 9999);

            // 半透明 + 轻微放大
            state.OldOpacity = btn.Opacity;
            btn.Opacity = DragOpacity;
            if (state.Scale != null)
            {
                state.Scale.ScaleX = DragScale;
                state.Scale.ScaleY = DragScale;
            }

            // 捕获鼠标 + 覆盖光标
            state.OldCursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Hand;
            Mouse.Capture(btn, CaptureMode.Element);

            // 为 ESC 监听
            btn.Focusable = true;
            btn.Focus();
            Keyboard.Focus(btn);

            Debug.WriteLine($"[IconDragService] 拖拽启动 threshold={DragStartThreshold}px");
        }
        #endregion

        #region 键盘事件（ESC 取消）
        private static void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;

            var btn = (Button)sender;
            if (!_dragStates.TryGetValue(btn, out var state)) return;
            if (!state.IsDragging) return;

            Debug.WriteLine("[IconDragService] ESC 取消拖拽");
            state.IsDragging = false;
            state.Icon.IsDragging = false;
            state.IsMousePressed = false;

            try
            {
                Mouse.Capture(null);
                Mouse.OverrideCursor = state.OldCursor;
                Panel.SetZIndex(btn, state.OldZIndex);
                Keyboard.ClearFocus();

                // 动画回弹到原位
                AnimateToPosition(btn, state, state.OriginalCanvasPos.X, state.OriginalCanvasPos.Y, 150);
                ResetDragVisuals(btn, state, animateOpacity: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconDragService] ESC 回弹异常：{ex.Message}");
                EmergencyReset(btn, state);
            }

            e.Handled = true;
        }
        #endregion

        #region 槽位吸附
        /// <summary>
        /// 计算目标槽位，执行吸附重排。
        /// </summary>
        private static void SnapToSlot(Button btn, DragState state, double centerX, double centerY)
        {
            double cellW = state.CellWidth;
            double cellH = state.CellHeight;
            int cols = state.ColumnsCount;

            // 计算目标行列
            int targetCol = Math.Max(0, Math.Min(cols - 1, (int)(centerX / cellW)));
            int targetRow = Math.Max(0, (int)(centerY / cellH));

            // 若目标等于原位，直接回弹（无交换）
            if (targetRow == state.OriginalRow && targetCol == state.OriginalCol)
            {
                AnimateToPosition(btn, state,
                    state.OriginalCol * cellW,
                    state.OriginalRow * cellH, 150);
                ResetDragVisuals(btn, state, animateOpacity: true);
                return;
            }

            // 查找目标槽位是否有其他图标
            var occupyingIcon = state.AllIcons
                .FirstOrDefault(i => i != state.Icon
                    && i.GridRow == targetRow
                    && i.GridColumn == targetCol);

            if (occupyingIcon != null)
            {
                // 交换两个图标的槽位
                SwapIcons(btn, state, occupyingIcon, targetRow, targetCol);
            }
            else
            {
                // 目标槽位为空，直接移动
                MoveToEmptySlot(btn, state, targetRow, targetCol);
            }

            // 重排 OrderIndex
            ReorderAll(state.AllIcons);

            // 通知回调（持久化）
            state.OnDragCompleteSync?.Invoke();
            _ = state.OnDragCompleteAsync?.Invoke();
        }

        /// <summary>
        /// 交换两个图标的槽位（带动画）。
        /// </summary>
        private static void SwapIcons(Button draggedBtn, DragState state,
            CachedIcon occupying, int targetRow, int targetCol)
        {
            double cellW = state.CellWidth;
            double cellH = state.CellHeight;

            // 更新数据模型
            state.Icon.GridRow = targetRow;
            state.Icon.GridColumn = targetCol;
            occupying.GridRow = state.OriginalRow;
            occupying.GridColumn = state.OriginalCol;

            // 交换 OrderIndex
            int tmpOrder = state.Icon.OrderIndex;
            state.Icon.OrderIndex = occupying.OrderIndex;
            occupying.OrderIndex = tmpOrder;

            // 动画：拖动图标吸附到新槽位
            AnimateToPosition(draggedBtn, state,
                targetCol * cellW,
                targetRow * cellH, 150);
            ResetDragVisuals(draggedBtn, state, animateOpacity: true);

            // 动画：被交换图标移动到旧槽位
            Button? otherBtn = FindButtonForIcon(state.Canvas, occupying);
            if (otherBtn != null && _dragStates.TryGetValue(otherBtn, out var otherState))
            {
                AnimateToPosition(otherBtn, otherState,
                    state.OriginalCol * cellW,
                    state.OriginalRow * cellH, 200);
            }
            else
            {
                // 找不到按钮对应的 DragState，直接更新 Canvas 属性
                AnimateCanvasPosition(otherBtn,
                    state.OriginalCol * cellW,
                    state.OriginalRow * cellH, 200);
            }
        }

        /// <summary>
        /// 移动到空槽位（带动画），调整后续图标索引。
        /// </summary>
        private static void MoveToEmptySlot(Button btn, DragState state,
            int targetRow, int targetCol)
        {
            double cellW = state.CellWidth;
            double cellH = state.CellHeight;

            // 更新数据模型
            state.Icon.GridRow = targetRow;
            state.Icon.GridColumn = targetCol;

            // 动画吸附
            AnimateToPosition(btn, state,
                targetCol * cellW,
                targetRow * cellH, 150);
            ResetDragVisuals(btn, state, animateOpacity: true);

            // 计算新的 OrderIndex：移到目标位置，后续图标 +1
            // 基于目标行列计算目标 OrderIndex
            int newOrder = targetRow * state.ColumnsCount + targetCol;

            // 调整所有图标的 OrderIndex
            var sorted = state.AllIcons
                .OrderBy(i => i.OrderIndex)
                .ToList();

            // 简化为：重新按 GridRow, GridColumn 计算OrderIndex
            // 这会在 ReorderAll 中统一处理
        }
        #endregion

        #region 重排与动画
        /// <summary>
        /// 按 GridRow/GridColumn 从小到大重新分配 OrderIndex，
        /// 并同步 ObservableCollection（如果支持）。
        /// </summary>
        private static void ReorderAll(IList<CachedIcon> icons)
        {
            int order = 0;
            var sorted = icons
                .OrderBy(i => i.GridRow)
                .ThenBy(i => i.GridColumn)
                .ToList();

            foreach (var icon in sorted)
                icon.OrderIndex = order++;
        }

        /// <summary>
        /// 通过 TranslateTransform 动画平滑过渡图标到目标位置。
        /// 注意：这里移动的是 RenderTransform 偏移，目标位置为 Canvas.Left/Top 的偏移。
        /// </summary>
        private static void AnimateToPosition(Button btn, DragState state, double targetCanvasX, double targetCanvasY,
            int durationMs)
        {
            if (state.Translate == null) return;

            // 当前按钮在 Canvas 上的实际位置
            double currentCanvasX = state.OriginalCanvasPos.X + state.Translate.X;
            double currentCanvasY = state.OriginalCanvasPos.Y + state.Translate.Y;

            // 所需位移（Translate 应调整的量）
            double neededX = targetCanvasX - state.OriginalCanvasPos.X;
            double neededY = targetCanvasY - state.OriginalCanvasPos.Y;

            // 精简模式 / 系统减少动态效果：直接落到终点，不建 timeline
            if (!AnimationGate.ShouldAnimate)
            {
                state.Translate.BeginAnimation(TranslateTransform.XProperty, null);
                state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
                state.Translate.X = 0;
                state.Translate.Y = 0;
                Canvas.SetLeft(btn, targetCanvasX);
                Canvas.SetTop(btn, targetCanvasY);
                state.OriginalCanvasPos = new Point(targetCanvasX, targetCanvasY);
                return;
            }

            var animX = AnimationFrameRate.Apply(new DoubleAnimation(neededX, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });
            var animY = AnimationFrameRate.Apply(new DoubleAnimation(neededY, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });

            // 动画完成后：清除动画 → 设置本地值 → 更新记录位置
            animX.Completed += (_, _) =>
            {
                // 必须先移除动画再设置 CLR 值，否则 HoldEnd 会覆盖 SetValue
                state.Translate.BeginAnimation(TranslateTransform.XProperty, null);
                state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
                state.Translate.X = 0;
                state.Translate.Y = 0;
                Canvas.SetLeft(btn, targetCanvasX);
                Canvas.SetTop(btn, targetCanvasY);
                state.OriginalCanvasPos = new Point(targetCanvasX, targetCanvasY);
            };

            state.Translate.BeginAnimation(TranslateTransform.XProperty, animX);
            state.Translate.BeginAnimation(TranslateTransform.YProperty, animY);
        }

        /// <summary>
        /// 直接通过 Canvas.Left/Top 动画移动（用于没有 DragState 的按钮，如被交换方）。
        /// 动画完成后必须清除动画并设置本地值，否则下次拖拽时 WPF 停止旧动画会回退到原始值。
        /// </summary>
        private static void AnimateCanvasPosition(Button? btn, double targetX, double targetY, int durationMs)
        {
            if (btn == null) return;

            double currentX = Canvas.GetLeft(btn);
            double currentY = Canvas.GetTop(btn);

            if (double.IsNaN(currentX)) currentX = 0;
            if (double.IsNaN(currentY)) currentY = 0;

            // 精简模式 / 系统减少动态效果：直接落位
            if (!AnimationGate.ShouldAnimate)
            {
                btn.BeginAnimation(Canvas.LeftProperty, null);
                btn.BeginAnimation(Canvas.TopProperty, null);
                Canvas.SetLeft(btn, targetX);
                Canvas.SetTop(btn, targetY);
                return;
            }

            var animX = AnimationFrameRate.Apply(new DoubleAnimation(currentX, targetX, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });
            var animY = AnimationFrameRate.Apply(new DoubleAnimation(currentY, targetY, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });

            // 设置目标本地值（动画会在 FillBehavior.Stop 模式下让位给本地值）
            Canvas.SetLeft(btn, targetX);
            Canvas.SetTop(btn, targetY);

            int completedCount = 0;
            EventHandler? onCompleted = null;
            onCompleted = (_, _) =>
            {
                if (++completedCount == 2)
                {
                    btn.BeginAnimation(Canvas.LeftProperty, null);
                    btn.BeginAnimation(Canvas.TopProperty, null);
                    Canvas.SetLeft(btn, targetX);
                    Canvas.SetTop(btn, targetY);
                    animX.Completed -= onCompleted;
                    animY.Completed -= onCompleted;
                }
            };
            animX.Completed += onCompleted;
            animY.Completed += onCompleted;

            btn.BeginAnimation(Canvas.LeftProperty, animX);
            btn.BeginAnimation(Canvas.TopProperty, animY);
        }

        /// <summary>
        /// 还原拖拽视觉状态（半透明、缩放、光标）。
        /// </summary>
        private static void ResetDragVisuals(Button btn, DragState state, bool animateOpacity = false)
        {
            bool animate = animateOpacity && AnimationGate.ShouldAnimate;
            if (animate)
            {
                var opacityAnim = AnimationFrameRate.Apply(new DoubleAnimation(state.OldOpacity, TimeSpan.FromMilliseconds(150)));
                btn.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
            }
            else
            {
                btn.BeginAnimation(UIElement.OpacityProperty, null);
                btn.Opacity = state.OldOpacity;
            }

            if (state.Scale != null)
            {
                if (!AnimationGate.ShouldAnimate)
                {
                    // 精简模式：缩放直接归位，不留动画
                    state.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    state.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    state.Scale.ScaleX = state.Scale.ScaleY = 1.0;
                    return;
                }

                var scaleXAnim = AnimationFrameRate.Apply(new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
                var scaleYAnim = AnimationFrameRate.Apply(new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
                state.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim);
                state.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim);
            }
        }

        /// <summary>
        /// 紧急回滚：发生异常时强制重置所有状态。
        /// </summary>
        private static void EmergencyReset(Button btn, DragState state)
        {
            try
            {
                state.IsDragging = false;
                state.Icon.IsDragging = false;
                state.IsMousePressed = false;
                Mouse.Capture(null);
                Mouse.OverrideCursor = null;
                Panel.SetZIndex(btn, state.OldZIndex);
                btn.Opacity = state.OldOpacity;
                // 保持 Focusable 不变（图标按钮默认 Focusable=true 支持选中）

                if (state.Translate != null)
                {
                    state.Translate.X = 0;
                    state.Translate.Y = 0;
                }
                if (state.Scale != null)
                {
                    state.Scale.ScaleX = 1.0;
                    state.Scale.ScaleY = 1.0;
                }

                Canvas.SetLeft(btn, state.OriginalCanvasPos.X);
                Canvas.SetTop(btn, state.OriginalCanvasPos.Y);
                state.Icon.GridRow = state.OriginalRow;
                state.Icon.GridColumn = state.OriginalCol;
                state.Icon.OrderIndex = state.OriginalOrder;
            }
            catch
            {
                // 尽力而为，不抛异常
            }
        }
        #endregion

        #region 辅助方法
        /// <summary>
        /// 在 Canvas 子元素中查找指定图标对应的按钮。
        /// </summary>
        private static Button? FindButtonForIcon(Canvas canvas, CachedIcon icon)
        {
            foreach (UIElement child in canvas.Children)
            {
                if (child is Button btn && _dragStates.TryGetValue(btn, out var state) && state.Icon == icon)
                    return btn;
            }
            return null;
        }
        #endregion
    }
}
