using System.Windows;
using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 布局决策服务：纯计算，无UI副作用
    /// 根据窗口在屏幕中的位置，返回：
    ///   1. 停靠模式（左/右/上/下/中）
    ///   2. 图标排列方向（水平/垂直）
    ///   3. IconPage 弹出方向（相对于按钮的位置）
    ///
    /// 边缘检测使用滞回算法（进入8%，退出15%），防止在临界位置频繁切换
    /// </summary>
    public class LayoutDecisionService
    {
        // 进入边缘区域阈值：距离边缘 8% 屏幕宽度/高度时吸附
        private const double EnterThresholdPercent = 0.08;
        // 退出边缘区域阈值：距离边缘 15% 屏幕宽度/高度时脱离（滞回，防抖动）
        private const double ExitThresholdPercent = 0.15;

        /// <summary>
        /// 根据窗口当前位置计算布局决策
        /// </summary>
        /// <param name="window">主窗口实例</param>
        /// <param name="currentMode">当前停靠模式（用于滞回判断）</param>
        /// <returns>
        /// Mode: 停靠模式（Left/Right/Top/Bottom/Center）
        /// IconOrientation: 主界面图标排列方向（边缘时垂直，底部/中间时水平）
        /// IconPlacement: IconPage 弹出方向（与停靠边相反，确保弹出在屏幕内）
        /// </returns>
        public (LayoutMode Mode, Orientation IconOrientation, PlacementMode IconPlacement) DecideLayout(
            Window window,
            LayoutMode currentMode = LayoutMode.Center)
        {
            var workArea = SystemParameters.WorkArea;
            double winLeft = window.Left;
            double winRight = window.Left + window.ActualWidth;
            double winTop = window.Top;
            double winBottom = window.Top + window.ActualHeight;

            double enterX = workArea.Width * EnterThresholdPercent;
            double exitX = workArea.Width * ExitThresholdPercent;
            double enterY = workArea.Height * EnterThresholdPercent;
            double exitY = workArea.Height * ExitThresholdPercent;

            // 当前模式用于滞回判断：已在边缘模式时用更宽的退出阈值
            bool wasLeft = currentMode == LayoutMode.Left;
            bool wasRight = currentMode == LayoutMode.Right;
            bool wasTop = currentMode == LayoutMode.Top;
            bool wasBottom = currentMode == LayoutMode.Bottom;

            // ===== 左边缘：窗口靠左 → 垂直排列，IconPage向右弹出 =====
            bool enterLeft = winLeft < workArea.Left + enterX;
            bool stayLeft = wasLeft && winLeft < workArea.Left + exitX;
            if (enterLeft || stayLeft)
                return (LayoutMode.Left, Orientation.Vertical, PlacementMode.Right);

            // ===== 右边缘：窗口靠右 → 垂直排列，IconPage向左弹出 =====
            bool enterRight = winRight > workArea.Right - enterX;
            bool stayRight = wasRight && winRight > workArea.Right - exitX;
            if (enterRight || stayRight)
                return (LayoutMode.Right, Orientation.Vertical, PlacementMode.Left);

            // ===== 上边缘：窗口靠上 → 水平排列，IconPage向下弹出 =====
            bool enterTop = winTop < workArea.Top + enterY;
            bool stayTop = wasTop && winTop < workArea.Top + exitY;
            if (enterTop || stayTop)
                return (LayoutMode.Top, Orientation.Horizontal, PlacementMode.Bottom);

            // ===== 下边缘：窗口靠下 → 水平排列，IconPage向上弹出 =====
            bool enterBottom = winBottom > workArea.Bottom - enterY;
            bool stayBottom = wasBottom && winBottom > workArea.Bottom - exitY;
            if (enterBottom || stayBottom)
                return (LayoutMode.Bottom, Orientation.Horizontal, PlacementMode.Top);

            // ===== 中间区域：水平排列，IconPage默认向上弹出 =====
            return (LayoutMode.Center, Orientation.Horizontal, PlacementMode.Top);
        }

        /// <summary>
        /// 获取默认停靠位置（屏幕底部居中，任务栏上方20px）
        /// </summary>
        /// <returns>(Left, Top) 窗口左上角坐标</returns>
        public (double left, double top) GetDefaultPosition(double windowWidth, double windowHeight)
        {
            var workArea = SystemParameters.WorkArea;

            // 水平居中
            double left = workArea.Left + (workArea.Width - windowWidth) / 2;

            // 垂直：任务栏上方20像素
            // WorkArea.Bottom 已经是任务栏顶部位置，减去20px间距和窗口高度
            double top = workArea.Bottom - windowHeight - 20;

            // 边界校正：确保不超出工作区
            if (top < workArea.Top)
                top = workArea.Top;
            if (left < workArea.Left)
                left = workArea.Left;
            if (left + windowWidth > workArea.Right)
                left = workArea.Right - windowWidth;

            return (left, top);
        }
    }
}
