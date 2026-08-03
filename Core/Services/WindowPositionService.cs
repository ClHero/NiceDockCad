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
        /// 根据当前停靠模式重新定位窗口（增删按钮后内容大小变化时调用）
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

                var workArea = SystemParameters.WorkArea;

                switch (config.CurrentLayoutMode)
                {
                    case LayoutMode.Bottom:
                        // 水平居中，底部贴边
                        window.Left = (workArea.Width - winW) / 2;
                        window.Top = workArea.Bottom - winH;
                        break;

                    case LayoutMode.Top:
                        // 水平居中，顶部贴边
                        window.Left = (workArea.Width - winW) / 2;
                        window.Top = workArea.Top;
                        break;

                    case LayoutMode.Left:
                        // 垂直居中，左侧贴边
                        window.Left = workArea.Left;
                        window.Top = (workArea.Height - winH) / 2 + workArea.Top;
                        break;

                    case LayoutMode.Right:
                        // 垂直居中，右侧贴边
                        window.Left = workArea.Right - winW;
                        window.Top = (workArea.Height - winH) / 2 + workArea.Top;
                        break;

                    default: // Center
                        // 仅做边界校正，保持用户拖拽的位置
                        ClampWindowToScreen(window);
                        break;
                }

                // 保存新位置到配置
                config.WindowLeft = window.Left;
                config.WindowTop = window.Top;

                Debug.WriteLine($"[WindowPosition] Recenter: Mode={config.CurrentLayoutMode}, " +
                    $"Pos=({window.Left:F0},{window.Top:F0}), Size={winW:F0}x{winH:F0}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowPosition] RecenterWindow失败: {ex.Message}");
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
