using NiceDockCad.Config;
using System.Windows;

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
        // 角落滞回权重：当前停靠模式对应那条边的距离乘该系数，更「近」一些，
        // 使角落里优先保持用户刚离开的边，避免方向突然翻转触发整界面重建。
        private const double HysteresisWeight = 0.8;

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
            // 是否忽略 seam（主副屏相接边）的吸附：
            //  - 开启多屏：按几何判定，seam 边不作为吸附边界，让窗口可自由跨屏；
            //  - 关闭多屏：窗口已被限制在所选单屏，该屏四条边（含与邻屏相接的 seam）都是硬边界。
            bool seamIgnored = multiMonitorEnabled;
            return DecideLayoutCore(
                window.Left, window.Top, window.ActualWidth, window.ActualHeight,
                screen.WorkingArea, currentMode,
                !seamIgnored || monitor.IsOuterEdge(screen, ScreenEdge.Left),
                !seamIgnored || monitor.IsOuterEdge(screen, ScreenEdge.Right),
                !seamIgnored || monitor.IsOuterEdge(screen, ScreenEdge.Top),
                !seamIgnored || monitor.IsOuterEdge(screen, ScreenEdge.Bottom));
        }

        /// <summary>
        /// 纯计算核心（不依赖 Window / Win32，供单元测试直接调用）。
        /// <para>
        /// ★ 旧实现按 左→右→上→下 的顺序「首个命中即返回」，没有比较哪条边更近：
        /// 拖到角落（如左下）时无条件判为 Left(竖排)，从底边横排拖过去就会突然翻转方向，
        /// 触发整界面重建与锚点还原，产生视觉跳变，也可能重新落进吸附阈值形成横跳。
        /// 现改为先算出四条候选边的距离取最小者，并对「当前停靠模式对应边」施加滞回权重，
        /// 保证距离接近时保持用户刚离开的那条边。
        /// </para>
        /// </summary>
        /// <param name="outerLeft/Right/Top/Bottom">对应边是否为几何外侧边（由调用方按多屏开关与 seam 判定）</param>
        public static (LayoutMode Mode, Orientation IconOrientation, PlacementMode IconPlacement) DecideLayoutCore(
            double winLeft, double winTop, double winWidth, double winHeight,
            Rect workArea, LayoutMode currentMode,
            bool outerLeft, bool outerRight, bool outerTop, bool outerBottom)
        {
            double winRight = winLeft + winWidth;
            double winBottom = winTop + winHeight;

            var candidates = new List<(double weightedDistance, LayoutMode mode, Orientation orientation, PlacementMode placement)>();

            void Consider(bool outer, bool isCurrent, double distance,
                LayoutMode mode, Orientation orientation, PlacementMode placement)
            {
                if (!outer) return;
                double threshold = isCurrent ? ExitThresholdPixels : EnterThresholdPixels;
                if (distance > threshold) return;
                candidates.Add((distance * (isCurrent ? HysteresisWeight : 1.0),
                    mode, orientation, placement));
            }

            Consider(outerLeft, currentMode == LayoutMode.Left,
                winLeft - workArea.Left,
                LayoutMode.Left, Orientation.Vertical, PlacementMode.Right);
            Consider(outerRight, currentMode == LayoutMode.Right,
                workArea.Right - winRight,
                LayoutMode.Right, Orientation.Vertical, PlacementMode.Left);
            Consider(outerTop, currentMode == LayoutMode.Top,
                winTop - workArea.Top,
                LayoutMode.Top, Orientation.Horizontal, PlacementMode.Bottom);
            Consider(outerBottom, currentMode == LayoutMode.Bottom,
                workArea.Bottom - winBottom,
                LayoutMode.Bottom, Orientation.Horizontal, PlacementMode.Top);

            if (candidates.Count > 0)
            {
                // OrderBy 是稳定排序：距离相同时保持「左→右→上→下」的旧优先级，便于回归对比
                var best = candidates.OrderBy(c => c.weightedDistance).First();
                return (best.mode, best.orientation, best.placement);
            }

            // ===== 中间区域：不吸附。排列方向/弹出方向按当前停靠模式推断（左/右→竖排，上/下/中→横排），
            // 仅「真正命中其它边缘吸附」才允许方向切换——避免竖排停靠在屏幕右侧但未达吸附阈值时被切回横排。
            Orientation stayOrientation =
                (currentMode == LayoutMode.Left || currentMode == LayoutMode.Right)
                    ? Orientation.Vertical : Orientation.Horizontal;
            PlacementMode stayPlacement = currentMode switch
            {
                LayoutMode.Left => PlacementMode.Right,
                LayoutMode.Right => PlacementMode.Left,
                LayoutMode.Top => PlacementMode.Bottom,
                LayoutMode.Bottom => PlacementMode.Top,
                _ => PlacementMode.Top,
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
