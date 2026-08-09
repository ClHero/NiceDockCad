using NiceDockCad.Config;
using System;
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
                if (config.WindowLeft.HasValue && config.WindowTop.HasValue)
                {
                    window.Left = config.WindowLeft.Value;
                    window.Top = config.WindowTop.Value;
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
                double winW = window.ActualWidth;
                double winH = window.ActualHeight;
                if (winW <= 0 || winH <= 0 || double.IsNaN(window.Left) || double.IsNaN(window.Top))
                    return EdgeAnchor.None;

                var wa = screen.WorkingArea;
                double gapLeft = window.Left - wa.Left;
                double gapRight = wa.Right - (window.Left + winW);
                double gapTop = window.Top - wa.Top;
                double gapBottom = wa.Bottom - (window.Top + winH);

                bool anchorRight = gapRight < gapLeft;
                bool anchorBottom = gapBottom < gapTop;
                return new EdgeAnchor(
                    true,
                    anchorRight, anchorRight ? gapRight : gapLeft,
                    anchorBottom, anchorBottom ? gapBottom : gapTop);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowPosition] CaptureEdgeAnchor失败: {ex.Message}");
                return EdgeAnchor.None;
            }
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
                    var wa = screen.WorkingArea;
                    window.Left = anchor.AnchorRight ? wa.Right - anchor.GapX - winW : wa.Left + anchor.GapX;
                    window.Top = anchor.AnchorBottom ? wa.Bottom - anchor.GapY - winH : wa.Top + anchor.GapY;
                }

                // 边界校正：开启多屏可跨屏停留（夹回虚拟桌面工作区，排除任务栏），否则夹回决策屏工作区
                Rect clampBounds = config.MultiMonitorEnabled ? monitor.GetTotalWorkArea() : screen.WorkingArea;
                ClampToBounds(window, clampBounds);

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

                // 统一夹回边界：
                //  - 多屏开启：夹回整个虚拟桌面工作区（排除任务栏，允许跨屏/跨 seam 停留，seam 不被夹成吸附边界）；
                //  - 其余（关闭多屏 / 单屏）：夹回决策屏幕（关闭多屏即所选锁定屏）工作区。
                Rect clampBounds = multiMonitorEnabled ? monitor.GetTotalWorkArea() : screen.WorkingArea;
                ClampToBounds(window, clampBounds);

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
