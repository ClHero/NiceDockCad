using NiceDockCad.Config;
using System.Diagnostics;
using System.Windows;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 窗口定位服务（多屏感知）
    /// 负责计算窗口在屏幕上的位置，处理贴边、居中、边界校正等逻辑。
    /// 所有坐标均基于 MonitorService 提供的“当前屏工作区（DIP）”，不再硬编码主屏。
    /// </summary>
    public class WindowPositionService
    {
        /// <summary>
        /// 居中吸附阈值：拖拽到距离中心线 50 像素以内时，自动居中对齐
        /// </summary>
        private const double CenterSnapThreshold = 50.0;

        /// <summary>
        /// 加载时定位窗口：优先使用保存位置，无保存位置则按策略选屏并默认底部居中
        /// </summary>
        public void PositionWindowOnLoad(Window window, AppConfig config, LayoutDecisionService layoutDecision, MonitorService monitor)
        {
            // 多屏支持关闭且系统有多块屏：主界面必须落在用户选定（或主）屏幕，
            // 忽略/约束保存的跨屏位置，保证“关闭后固定在所选屏幕”。
            if (!config.MultiMonitorEnabled && monitor.IsMultiMonitor)
            {
                var allowed = monitor.ResolvePreferred(config.PreferredScreenDeviceName);
                // ★ 保存位置可能来自另一块屏（用户换过屏 / 上次在多屏开启时保存）。
                //   直接夹回会把窗口压到 allowed 屏最右侧，出现「贴右的怪位置」；
                //   只有窗口中心确实落在允许屏内才沿用，否则回退「底部居中」。
                bool savedOnAllowedScreen = false;
                if (config.WindowLeft.HasValue && config.WindowTop.HasValue)
                {
                    var center = new Point(
                        config.WindowLeft.Value + window.ActualWidth / 2,
                        config.WindowTop.Value + window.ActualHeight / 2);
                    savedOnAllowedScreen = allowed.WorkingArea.Contains(center);
                }

                if (savedOnAllowedScreen)
                {
                    window.Left = config.WindowLeft!.Value;
                    window.Top = config.WindowTop!.Value;
                    // 保留已保存的布局模式，仅把位置夹回所选屏幕
                }
                else
                {
                    var (left, top) = layoutDecision.GetDefaultPosition(window.ActualWidth, window.ActualHeight, allowed.WorkingArea);
                    window.Left = left;
                    window.Top = top;
                    config.CurrentLayoutMode = LayoutMode.Bottom;
                    config.IconOrientation = Orientation.Horizontal;
                    config.IconPagePlacement = PlacementMode.Top;
                }
                ClampToScreen(window, allowed);
                Debug.WriteLine($"[WindowPosition] 多屏关闭，约束到屏幕：{allowed.DeviceName}, Pos=({window.Left:F0},{window.Top:F0})");
                return;
            }

            if (config.WindowLeft.HasValue && config.WindowTop.HasValue)
            {
                // 使用保存的位置
                window.Left = config.WindowLeft.Value;
                window.Top = config.WindowTop.Value;

                // 确定保存位置落在哪块屏（按窗口实时位置经物理 Win32 判定，与拖拽夹取层一致），夹回该屏工作区；
                // 若该屏已断开（如外接显示器拔掉），GetScreenForWindow 会回退主屏
                var screen = monitor.GetScreenForWindow(window);
                ClampToScreen(window, screen);
                Debug.WriteLine($"[WindowPosition] 加载保存的位置：Left={window.Left:F0}, Top={window.Top:F0}, Screen={screen.DeviceName}");
                return; // 保留保存的布局模式，不重置
            }

            // 无保存位置：按策略选屏并默认底部居中
            var target = ChooseDefaultScreen(config, monitor);
            var (left2, top2) = layoutDecision.GetDefaultPosition(window.ActualWidth, window.ActualHeight, target.WorkingArea);
            window.Left = left2;
            window.Top = top2;

            // 更新配置中的默认布局
            config.CurrentLayoutMode = LayoutMode.Bottom;
            config.IconOrientation = Orientation.Horizontal;
            config.IconPagePlacement = PlacementMode.Top;

            Debug.WriteLine($"[WindowPosition] 使用默认位置：Left={window.Left:F0}, Top={window.Top:F0}, Screen={target.DeviceName}");
        }

        /// <summary>
        /// 选择默认屏幕：
        /// - 多屏支持关闭 且 系统有多块屏 → 落在用户选定（PreferredScreenDeviceName）或主屏；
        /// - 其余（开启多屏 / 单屏）→ 主屏。
        /// </summary>
        private static ScreenInfo ChooseDefaultScreen(AppConfig config, MonitorService monitor)
        {
            if (!config.MultiMonitorEnabled && monitor.IsMultiMonitor)
                return monitor.ResolvePreferred(config.PreferredScreenDeviceName);
            return monitor.Primary;
        }

        /// <summary>
        /// 尺寸变化前捕获的“就近边缘锚点”：
        /// 记录窗口离水平方向最近那条边（左/右）与垂直方向最近那条边（上/下）的间距。
        /// 重排后按新尺寸恢复该间距，窗口就不会因为左上角固定而向另一侧漂移一整个窗口长度。
        /// </summary>
        public readonly struct EdgeAnchor
        {
            public EdgeAnchor(bool isValid, bool anchorRight, double gapX, bool anchorBottom, double gapY)
            {
                IsValid = isValid;
                AnchorRight = anchorRight;
                GapX = gapX;
                AnchorBottom = anchorBottom;
                GapY = gapY;
            }

            /// <summary>捕获时窗口尺寸/坐标是否有效（无效则 Apply 时只做边界校正）</summary>
            public bool IsValid { get; }
            /// <summary>水平方向以右边缘为基准（否则以左边缘）</summary>
            public bool AnchorRight { get; }
            /// <summary>窗口该侧边缘与工作区对应边的距离（DIP）</summary>
            public double GapX { get; }
            /// <summary>垂直方向以底边为基准（否则以顶边）</summary>
            public bool AnchorBottom { get; }
            /// <summary>窗口该侧边缘与工作区对应边的距离（DIP）</summary>
            public double GapY { get; }

            public static EdgeAnchor None => new EdgeAnchor(false, false, 0, false, 0);
        }

        /// <summary>
        /// 在窗口尺寸即将变化前，捕获“就近边缘锚点”。
        /// 规则：哪一侧离屏幕边更近就锚哪一侧——窗口停在屏幕右半区就保留右边缘间距，
        /// 停在下半区就保留底边间距。这样横竖排切换（宽高互换）时窗口不会漂移，
        /// 也不会因为漂移出/进吸附阈值而在横排↔竖排之间反复横跳。
        /// </summary>
        public EdgeAnchor CaptureEdgeAnchor(Window window, ScreenInfo screen)
        {
            try
            {
                return ComputeEdgeAnchor(window.Left, window.Top,
                    window.ActualWidth, window.ActualHeight, screen.WorkingArea);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowPosition] CaptureEdgeAnchor失败: {ex.Message}");
                return EdgeAnchor.None;
            }
        }

        /// <summary>
        /// 纯计算版「就近边缘锚点」：不依赖 Window / Win32，供单元测试直接验证。
        /// 哪一侧离工作区边更近就锚哪一侧，保证横竖排切换（宽高互换）时窗口不漂移。
        /// </summary>
        public static EdgeAnchor ComputeEdgeAnchor(
            double left, double top, double width, double height, Rect workArea)
        {
            if (width <= 0 || height <= 0 || double.IsNaN(left) || double.IsNaN(top))
                return EdgeAnchor.None;

            double gapLeft = left - workArea.Left;
            double gapRight = workArea.Right - (left + width);
            double gapTop = top - workArea.Top;
            double gapBottom = workArea.Bottom - (top + height);

            bool anchorRight = gapRight < gapLeft;
            bool anchorBottom = gapBottom < gapTop;
            return new EdgeAnchor(true,
                anchorRight, anchorRight ? gapRight : gapLeft,
                anchorBottom, anchorBottom ? gapBottom : gapTop);
        }

        /// <summary>纯计算版锚点还原：按锚点返回新的窗口左上角（DIP）。</summary>
        public static (double left, double top) ApplyEdgeAnchor(
            EdgeAnchor anchor, double width, double height, Rect workArea)
        {
            if (!anchor.IsValid) return (double.NaN, double.NaN);
            double left = anchor.AnchorRight
                ? workArea.Right - anchor.GapX - width
                : workArea.Left + anchor.GapX;
            double top = anchor.AnchorBottom
                ? workArea.Bottom - anchor.GapY - height
                : workArea.Top + anchor.GapY;
            return (left, top);
        }

        /// <summary>
        /// 内容重排（横竖排切换、增删按钮、缩放变更）导致尺寸变化后的位置校正。
        /// 按捕获的“就近边缘锚点”还原窗口与屏幕边缘的距离，再做边界校正；
        /// 锚点无效时退化为旧行为（保持左上角 + 夹回边界）。
        /// </summary>
        public void ReanchorAfterResize(Window window, EdgeAnchor anchor, AppConfig config, MonitorService monitor)
        {
            try
            {
                double winW = window.ActualWidth;
                double winH = window.ActualHeight;

                if (winW <= 0 || winH <= 0)
                {
                    // 尺寸尚未就绪，延迟一帧再执行
                    window.Dispatcher.BeginInvoke(new Action(() => ReanchorAfterResize(window, anchor, config, monitor)),
                        System.Windows.Threading.DispatcherPriority.Render);
                    return;
                }

                // 基准屏：关闭多屏时恒为被锁定屏，其余按窗口中心实际所在屏（与吸附决策同源）
                var screen = monitor.GetDecisionScreen(config, window);

                if (anchor.IsValid)
                {
                    var (left, top) = ApplyEdgeAnchor(anchor, winW, winH, screen.WorkingArea);
                    window.Left = left;
                    window.Top = top;
                }

                // ★ 边界校正与拖拽夹取层同源：一律按「窗口中心所在屏」的工作区钳制。
                //   旧实现在多屏开启时用 GetTotalWorkArea()（所有屏工作区的外接矩形），
                //   该矩形包含根本没有屏幕的空洞：两屏高度/分辨率不同时，窗口会被钳到
                //   矮屏任务栏以下或屏幕之外。GetDecisionScreen 在多屏开启时本身即
                //   GetScreenForWindow 的结果，与 Win32 拖拽层 GetDragBoundsPhysical 选屏一致。
                ClampToBounds(window, screen.WorkingArea);

                // 保存新位置到配置
                config.WindowLeft = window.Left;
                config.WindowTop = window.Top;

                Debug.WriteLine($"[WindowPosition] Reanchor: Pos=({window.Left:F0},{window.Top:F0}), Size={winW:F0}x{winH:F0}, " +
                                $"锚={(anchor.IsValid ? (anchor.AnchorRight ? "右" : "左") + $"{anchor.GapX:F0}/" + (anchor.AnchorBottom ? "下" : "上") + $"{anchor.GapY:F0}" : "无")}, Screen={screen.DeviceName}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowPosition] ReanchorAfterResize失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 拖拽结束时的边缘吸附：如果窗口在所处屏幕的外侧边区域，自动贴边
        /// 贴边后另一方向保持用户拖拽的位置，仅当距离中心线 50px 以内时才居中吸附。
        /// 主副屏相接的 seam 在“开启多屏”时不作为吸附边界（让窗口可自由跨屏）；
        /// 在“关闭多屏”时窗口已被限制在所选单屏，该屏四条边（含 seam）都是硬边界，均应吸附。
        /// 仅在手动拖拽结束时调用，增删按钮等操作不触发。
        /// </summary>
        public void SnapToEdgeIfNeeded(Window window, LayoutMode mode, ScreenInfo screen, MonitorService monitor, bool multiMonitorEnabled)
        {
            try
            {
                double winW = window.ActualWidth;
                double winH = window.ActualHeight;

                if (winW <= 0 || winH <= 0) return;

                var workArea = screen.WorkingArea;
                double currentLeft = window.Left;
                double currentTop = window.Top;

                switch (mode)
                {
                    case LayoutMode.Bottom:
                        // 底部贴边（开启多屏时仅当该屏底边为外侧边；关闭多屏时该屏任意边均吸附）
                        if (!multiMonitorEnabled || monitor.IsOuterEdge(screen, ScreenEdge.Bottom))
                        {
                            window.Top = workArea.Bottom - winH;
                            // 注意：必须以该屏工作区左边界为基准，副屏的 Left 不为 0
                            double centerX_Bottom = workArea.Left + (workArea.Width - winW) / 2;
                            if (Math.Abs(currentLeft - centerX_Bottom) <= CenterSnapThreshold)
                                window.Left = centerX_Bottom;
                        }
                        break;

                    case LayoutMode.Top:
                        // 顶部贴边（开启多屏时仅当该屏顶边为外侧边；关闭多屏时该屏任意边均吸附）
                        if (!multiMonitorEnabled || monitor.IsOuterEdge(screen, ScreenEdge.Top))
                        {
                            window.Top = workArea.Top;
                            // 注意：必须以该屏工作区左边界为基准，副屏的 Left 不为 0
                            double centerX_Top = workArea.Left + (workArea.Width - winW) / 2;
                            if (Math.Abs(currentLeft - centerX_Top) <= CenterSnapThreshold)
                                window.Left = centerX_Top;
                        }
                        break;

                    case LayoutMode.Left:
                        // 左侧贴边（开启多屏时仅当该屏左边为外侧边；关闭多屏时该屏任意边均吸附）
                        if (!multiMonitorEnabled || monitor.IsOuterEdge(screen, ScreenEdge.Left))
                        {
                            window.Left = workArea.Left;
                            double centerY_Left = (workArea.Height - winH) / 2 + workArea.Top;
                            if (Math.Abs(currentTop - centerY_Left) <= CenterSnapThreshold)
                                window.Top = centerY_Left;
                        }
                        break;

                    case LayoutMode.Right:
                        // 右侧贴边（开启多屏时仅当该屏右边为外侧边；关闭多屏时该屏任意边均吸附）
                        if (!multiMonitorEnabled || monitor.IsOuterEdge(screen, ScreenEdge.Right))
                        {
                            window.Left = workArea.Right - winW;
                            double centerY_Right = (workArea.Height - winH) / 2 + workArea.Top;
                            if (Math.Abs(currentTop - centerY_Right) <= CenterSnapThreshold)
                                window.Top = centerY_Right;
                        }
                        break;

                    default: // Center
                        // 中间区域不吸附
                        break;
                }

                // ★ 同上：夹取口径与拖拽层同源，按决策屏（窗口中心所在屏）工作区钳制，
                //   不再用所有屏工作区的外接矩形（含无屏幕空洞，会把窗口夹到屏幕之外）。
                ClampToBounds(window, screen.WorkingArea);

                Debug.WriteLine($"[WindowPosition] SnapToEdge: Mode={mode}, Pos=({window.Left:F0},{window.Top:F0}), Screen={screen.DeviceName}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowPosition] SnapToEdgeIfNeeded失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 将窗口限制在指定屏幕工作区内
        /// </summary>
        public void ClampToScreen(Window window, ScreenInfo screen)
        {
            ClampToBounds(window, screen.WorkingArea);
        }

        /// <summary>
        /// 将窗口限制在给定矩形边界内（坐标均为 DIP）。ClampToScreen 等逻辑统一复用此实现。
        /// </summary>
        private void ClampToBounds(Window window, Rect bounds)
        {
            if (window.Left < bounds.Left)
                window.Left = bounds.Left;
            if (window.Top < bounds.Top)
                window.Top = bounds.Top;
            if (window.Left + window.ActualWidth > bounds.Right)
                window.Left = bounds.Right - window.ActualWidth;
            if (window.Top + window.ActualHeight > bounds.Bottom)
                window.Top = bounds.Bottom - window.ActualHeight;
        }

        /// <summary>
        /// 当“多屏支持关闭且系统多屏”时，将窗口夹回所选/主屏幕（锁定），禁止跨屏停留。
        /// 返回 (allowed, changed)：未锁定返回 (null, false)；锁定且发生位移返回 (锁定屏, true)。
        /// 调用方据此决定是否记录“锁定在所选屏幕”日志。
        /// </summary>
        public (ScreenInfo? allowed, bool changed) ClampToAllowedScreen(Window window, AppConfig config, MonitorService monitor)
        {
            if (config.MultiMonitorEnabled || !monitor.IsMultiMonitor)
                return (null, false);
            var allowed = monitor.ResolvePreferred(config.PreferredScreenDeviceName);
            var before = new Point(window.Left, window.Top);
            ClampToScreen(window, allowed);
            bool changed = Math.Abs(window.Left - before.X) > 1 || Math.Abs(window.Top - before.Y) > 1;
            return (allowed, changed);
        }
    }
}
