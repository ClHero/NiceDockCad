using NiceDockCad.Config;
using System;
using System.Diagnostics;
using System.Windows;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 窗口定位服务
    /// 负责计算窗口在屏幕上的位置，处理贴边、居中、边界校正等逻辑
    /// </summary>
    public class WindowPositionService
    {
        /// <summary>
        /// 屏幕边界安全边距（像素）
        /// </summary>
        private const double ScreenMargin = 5;

        /// <summary>
        /// 居中吸附阈值：拖拽到距离中心线 50 像素以内时，自动居中对齐
        /// </summary>
        private const double CenterSnapThreshold = 50.0;

        /// <summary>
        /// 加载时定位窗口：优先使用保存位置，无保存位置则默认底部居中
        /// </summary>
        /// <param name="window">目标窗口</param>
        /// <param name="config">应用配置</param>
        /// <param name="layoutDecision">布局决策服务</param>
        public void PositionWindowOnLoad(Window window, AppConfig config, LayoutDecisionService layoutDecision)
        {
            if (config.WindowLeft.HasValue && config.WindowTop.HasValue)
            {
                // 使用保存的位置
                window.Left = config.WindowLeft.Value;
                window.Top = config.WindowTop.Value;

                // 边界校正：确保窗口在屏幕内
                ClampWindowToScreen(window);
                Debug.WriteLine($"[WindowPosition] 加载保存的位置：Left={window.Left:F0}, Top={window.Top:F0}");
            }
            else
            {
                // 默认位置：屏幕底部居中（任务栏上方）
                var (left, top) = layoutDecision.GetDefaultPosition(window.ActualWidth, window.ActualHeight);
                window.Left = left;
                window.Top = top;

                // 更新配置中的默认布局
                config.CurrentLayoutMode = LayoutMode.Bottom;
                config.IconOrientation = Orientation.Horizontal;
                config.IconPagePlacement = PlacementMode.Top;

                Debug.WriteLine($"[WindowPosition] 使用默认位置：Left={window.Left:F0}, Top={window.Top:F0}");
            }
        }

        /// <summary>
        /// 增删按钮后内容大小变化时的位置校正
        /// 仅做边界校正，保持用户拖拽的位置，不再自动居中对齐或贴边
        /// </summary>
        /// <param name="window">目标窗口</param>
        /// <param name="config">应用配置</param>
        public void RecenterWindow(Window window, AppConfig config)
        {
            try
            {
                double winW = window.ActualWidth;
                double winH = window.ActualHeight;

                if (winW <= 0 || winH <= 0)
                {
                    // 尺寸尚未就绪，延迟一帧再执行
                    window.Dispatcher.BeginInvoke(new Action(() => RecenterWindow(window, config)),
                        System.Windows.Threading.DispatcherPriority.Render);
                    return;
                }

                // 仅做边界校正，保持用户拖拽的位置，不自动居中对齐或贴边
                ClampWindowToScreen(window);

                // 保存新位置到配置
                config.WindowLeft = window.Left;
                config.WindowTop = window.Top;

                Debug.WriteLine($"[WindowPosition] Recenter (边界校正仅): Pos=({window.Left:F0},{window.Top:F0}), Size={winW:F0}x{winH:F0}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowPosition] RecenterWindow失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 拖拽结束时的边缘吸附：如果窗口在边缘区域，自动贴边
        /// 贴边后另一方向保持用户拖拽的位置，仅当距离中心线 50px 以内时才居中吸附
        /// 仅在手动拖拽结束时调用，增删按钮等操作不触发
        /// </summary>
        public void SnapToEdgeIfNeeded(Window window, LayoutMode mode)
        {
            try
            {
                double winW = window.ActualWidth;
                double winH = window.ActualHeight;

                if (winW <= 0 || winH <= 0) return;

                var workArea = SystemParameters.WorkArea;
                double currentLeft = window.Left;
                double currentTop = window.Top;

                switch (mode)
                {
                    case LayoutMode.Bottom:
                        // 底部贴边，水平方向保持拖拽位置，接近中心则居中
                        window.Top = workArea.Bottom - winH;
                        double centerX_Bottom = (workArea.Width - winW) / 2;
                        if (Math.Abs(currentLeft - centerX_Bottom) <= CenterSnapThreshold)
                            window.Left = centerX_Bottom;
                        break;

                    case LayoutMode.Top:
                        // 顶部贴边，水平方向保持拖拽位置，接近中心则居中
                        window.Top = workArea.Top;
                        double centerX_Top = (workArea.Width - winW) / 2;
                        if (Math.Abs(currentLeft - centerX_Top) <= CenterSnapThreshold)
                            window.Left = centerX_Top;
                        break;

                    case LayoutMode.Left:
                        // 左侧贴边，垂直方向保持拖拽位置，接近中心则居中
                        window.Left = workArea.Left;
                        double centerY_Left = (workArea.Height - winH) / 2 + workArea.Top;
                        if (Math.Abs(currentTop - centerY_Left) <= CenterSnapThreshold)
                            window.Top = centerY_Left;
                        break;

                    case LayoutMode.Right:
                        // 右侧贴边，垂直方向保持拖拽位置，接近中心则居中
                        window.Left = workArea.Right - winW;
                        double centerY_Right = (workArea.Height - winH) / 2 + workArea.Top;
                        if (Math.Abs(currentTop - centerY_Right) <= CenterSnapThreshold)
                            window.Top = centerY_Right;
                        break;

                    default: // Center
                        // 中间区域不吸附，仅做边界校正
                        ClampWindowToScreen(window);
                        break;
                }

                // 贴边后再做一次边界校正，防止窗口超出屏幕
                ClampWindowToScreen(window);

                Debug.WriteLine($"[WindowPosition] SnapToEdge: Mode={mode}, Pos=({window.Left:F0},{window.Top:F0})");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowPosition] SnapToEdgeIfNeeded失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 将窗口限制在屏幕工作区内
        /// </summary>
        public void ClampWindowToScreen(Window window)
        {
            var workArea = SystemParameters.WorkArea;

            if (window.Left < workArea.Left)
                window.Left = workArea.Left;
            if (window.Top < workArea.Top)
                window.Top = workArea.Top;
            if (window.Left + window.ActualWidth > workArea.Right)
                window.Left = workArea.Right - window.ActualWidth;
            if (window.Top + window.ActualHeight > workArea.Bottom)
                window.Top = workArea.Bottom - window.ActualHeight;
        }
    }
}
