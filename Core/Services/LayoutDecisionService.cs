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
    /// 边缘检测使用滞回算法（进入50px，退出80px），防止在临界位置频繁切换
    /// 仅在手动拖拽结束时触发吸附判断
    /// </summary>
    public class LayoutDecisionService
    {
        // 进入边缘区域阈值：距离边缘 50 像素时吸附
        private const double EnterThresholdPixels = 50.0;
        // 退出边缘区域阈值：距离边缘 80 像素时脱离（滞回，防抖动）
        private const double ExitThresholdPixels = 80.0;

        /// <summary>
        /// 根据窗口当前位置计算布局决策（多屏感知）
        /// </summary>
        /// <param name="window">主窗口实例</param>
        /// <param name="currentMode">当前停靠模式（用于滞回判断）</param>
        /// <param name="screen">窗口当前所在的屏幕（由 MonitorService 判定；关闭多屏时建议传入被锁定的所选屏幕）</param>
        /// <param name="monitor">屏幕拓扑服务，用于判断哪条边是几何上的外侧边（不与其他屏共享）</param>
        /// <param name="multiMonitorEnabled">多显示器支持是否开启。开启时按几何判定忽略 seam（主副屏相接边）吸附，让窗口可自由跨屏；
        /// 关闭时窗口已被限制在所选单屏，该屏四条边（含与邻屏相接的 seam）都是硬边界，均应可吸附。</param>
        /// <returns>
        /// Mode: 停靠模式（Left/Right/Top/Bottom/Center）
        /// IconOrientation: 主界面图标排列方向（左/右边缘时垂直，上/下边缘时水平；中间区域保持当前排列方向，不强制切换）
        /// IconPlacement: IconPage 弹出方向（与停靠边相反，确保弹出在屏幕内）
        /// </returns>
        public (LayoutMode Mode, Orientation IconOrientation, PlacementMode IconPlacement) DecideLayout(
            Window window,
            LayoutMode currentMode,
            ScreenInfo screen,
            MonitorService monitor,
            bool multiMonitorEnabled)
        {
            var workArea = screen.WorkingArea;
            double winLeft = window.Left;
            double winRight = window.Left + window.ActualWidth;
            double winTop = window.Top;
            double winBottom = window.Top + window.ActualHeight;

            double enterX = EnterThresholdPixels;
            double exitX = ExitThresholdPixels;
            double enterY = EnterThresholdPixels;
            double exitY = ExitThresholdPixels;

            // 当前模式用于滞回判断：已在边缘模式时用更宽的退出阈值
            bool wasLeft = currentMode == LayoutMode.Left;
            bool wasRight = currentMode == LayoutMode.Right;
            bool wasTop = currentMode == LayoutMode.Top;
            bool wasBottom = currentMode == LayoutMode.Bottom;

            // 是否忽略 seam（主副屏相接边）的吸附：
            //  - 开启多屏：按几何判定，seam 边不作为吸附边界，让窗口可自由跨屏；
            //  - 关闭多屏：窗口已被限制在所选单屏，该屏四条边（含与邻屏相接的 seam）都是硬边界，均应可吸附。
            bool seamIgnored = multiMonitorEnabled;
            bool outerLeft = !seamIgnored || monitor.IsOuterEdge(screen, ScreenEdge.Left);
            bool outerRight = !seamIgnored || monitor.IsOuterEdge(screen, ScreenEdge.Right);
            bool outerTop = !seamIgnored || monitor.IsOuterEdge(screen, ScreenEdge.Top);
            bool outerBottom = !seamIgnored || monitor.IsOuterEdge(screen, ScreenEdge.Bottom);

            // ===== 左边缘：窗口靠左 → 垂直排列，IconPage向右弹出 =====
            if (outerLeft)
            {
                bool enterLeft = winLeft < workArea.Left + enterX;
                bool stayLeft = wasLeft && winLeft < workArea.Left + exitX;
                if (enterLeft || stayLeft)
                    return (LayoutMode.Left, Orientation.Vertical, PlacementMode.Right);
            }

            // ===== 右边缘：窗口靠右 → 垂直排列，IconPage向左弹出 =====
            if (outerRight)
            {
                bool enterRight = winRight > workArea.Right - enterX;
                bool stayRight = wasRight && winRight > workArea.Right - exitX;
                if (enterRight || stayRight)
                    return (LayoutMode.Right, Orientation.Vertical, PlacementMode.Left);
            }

            // ===== 上边缘：窗口靠上 → 水平排列，IconPage向下弹出 =====
            if (outerTop)
            {
                bool enterTop = winTop < workArea.Top + enterY;
                bool stayTop = wasTop && winTop < workArea.Top + exitY;
                if (enterTop || stayTop)
                    return (LayoutMode.Top, Orientation.Horizontal, PlacementMode.Bottom);
            }

            // ===== 下边缘：窗口靠下 → 水平排列，IconPage向上弹出 =====
            if (outerBottom)
            {
                bool enterBottom = winBottom > workArea.Bottom - enterY;
                bool stayBottom = wasBottom && winBottom > workArea.Bottom - exitY;
                if (enterBottom || stayBottom)
                    return (LayoutMode.Bottom, Orientation.Horizontal, PlacementMode.Top);
            }

            // ===== 中间区域：不吸附。排列方向/弹出方向按当前停靠模式推断（左/右→竖排，上/下/中→横排），
            // 仅“真正命中其它边缘吸附”才允许方向切换——避免竖排停靠在屏幕右侧但未达吸附阈值
            // （或该边为 seam 被多屏模式忽略）时，被这里无条件切回横排而“跳”到另一布局方向。
            Orientation stayOrientation =
                (currentMode == LayoutMode.Left || currentMode == LayoutMode.Right)
                    ? Orientation.Vertical : Orientation.Horizontal;
            PlacementMode stayPlacement = currentMode switch
            {
                LayoutMode.Left   => PlacementMode.Right,
                LayoutMode.Right  => PlacementMode.Left,
                LayoutMode.Top    => PlacementMode.Bottom,
                LayoutMode.Bottom => PlacementMode.Top,
                _                 => PlacementMode.Top,
            };
            return (LayoutMode.Center, stayOrientation, stayPlacement);
        }

        /// <summary>
        /// 获取默认停靠位置（指定屏幕工作区底部居中，任务栏上方20px）
        /// </summary>
        /// <param name="windowWidth">窗口宽度</param>
        /// <param name="windowHeight">窗口高度</param>
        /// <param name="workArea">目标屏幕工作区（DIP）</param>
        /// <returns>(Left, Top) 窗口左上角坐标</returns>
        public (double left, double top) GetDefaultPosition(double windowWidth, double windowHeight, Rect workArea)
        {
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
