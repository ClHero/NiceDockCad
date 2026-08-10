using NiceDockCad.Core.Services;
using System.Windows;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 坐标计算工具 - 弹窗边界自适应
    /// 渲染前计算坐标，超出屏幕自动偏移。
    /// <para>
    /// 多显示器：边界一律以「锚点所在那块屏幕」的工作区为准（经 MonitorService 查询），
    /// 而非固定的主屏工作区，确保主界面被拖到副屏后弹窗仍在同一块屏幕内。
    /// </para>
    /// </summary>
    public static class CoordinateHelper
    {
        /// <summary>
        /// 计算弹窗最终显示坐标，确保不超出屏幕工作区
        /// </summary>
        /// <param name="anchorPoint">锚点（按钮中心点的屏幕坐标）</param>
        /// <param name="popupSize">弹窗尺寸</param>
        /// <param name="preferredPlacement">期望弹出方向</param>
        /// <returns>弹窗左上角坐标 + 实际弹出方向</returns>
        public static (Point TopLeft, Config.PlacementMode ActualPlacement) CalcPopupPosition(
            Point anchorPoint,
            Size popupSize,
            Config.PlacementMode preferredPlacement)
        {
            // 以锚点所在屏幕的工作区为边界（单屏时等价于 SystemParameters.WorkArea）
            var workArea = MonitorService.Default.GetWorkAreaAt(anchorPoint);
            double left = 0, top = 0;
            var actual = preferredPlacement;

            switch (preferredPlacement)
            {
                case Config.PlacementMode.Top:
                    // 弹窗底边中心点对齐锚点
                    left = anchorPoint.X - popupSize.Width / 2;
                    top = anchorPoint.Y - popupSize.Height;
                    // 顶部超出则改为底部弹出
                    if (top < workArea.Top)
                    {
                        top = anchorPoint.Y;
                        actual = Config.PlacementMode.Bottom;
                    }
                    break;

                case Config.PlacementMode.Bottom:
                    left = anchorPoint.X - popupSize.Width / 2;
                    top = anchorPoint.Y;
                    if (top + popupSize.Height > workArea.Bottom)
                    {
                        top = anchorPoint.Y - popupSize.Height;
                        actual = Config.PlacementMode.Top;
                    }
                    break;

                case Config.PlacementMode.Left:
                    left = anchorPoint.X - popupSize.Width;
                    top = anchorPoint.Y - popupSize.Height / 2;
                    if (left < workArea.Left)
                    {
                        left = anchorPoint.X;
                        actual = Config.PlacementMode.Right;
                    }
                    break;

                case Config.PlacementMode.Right:
                    left = anchorPoint.X;
                    top = anchorPoint.Y - popupSize.Height / 2;
                    if (left + popupSize.Width > workArea.Right)
                    {
                        left = anchorPoint.X - popupSize.Width;
                        actual = Config.PlacementMode.Left;
                    }
                    break;
            }

            // 水平边界钳制（左右都不能超出）
            left = Math.Clamp(left, workArea.Left, workArea.Right - popupSize.Width);
            // 垂直边界钳制
            top = Math.Clamp(top, workArea.Top, workArea.Bottom - popupSize.Height);

            return (new Point(left, top), actual);
        }

        /// <summary>
        /// 获取控件在屏幕上的中心点坐标
        /// </summary>
        public static Point GetScreenCenter(FrameworkElement element)
        {
            var point = element.PointToScreen(new Point(0, 0));
            return new Point(point.X + element.ActualWidth / 2, point.Y + element.ActualHeight / 2);
        }
    }
}
