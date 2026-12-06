using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System;
using System.Windows;
using System.Windows.Media;
using WinPoint = System.Windows.Point;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：悬停状态。
    /// 「主界面页面按钮 ↔ 弹窗」之间过渡黑区的光标走廊判定 + 关闭复查循环的代数。
    /// ★ 悬停气泡已全部移除：图标操作由 Windows 原生右键菜单提供，气泡只会与菜单窗口争前台。
    /// </summary>
    public partial class IconPage
    {
        /// <summary>走廊判定额外容差（DIP），吸收圆角与边界抖动。</summary>
        private const double TransitMarginDip = 4;
        // ★ 不再设「走廊宽限时间上限」：
        //   早期为防多弹窗叠加加过 1500ms→400ms 上限，但叠加的真正原因是「完整包围盒」
        //   把横向划过整排按钮条也判成走廊；现已收紧为 gap 窄带 + ButtonBuilder 的 hover 互斥，
        //   两个独立机制已解决叠加。保留超时只会把「鼠标停在按钮↔弹窗之间」误判为离开。
        //   只要光标仍在 gap 带内就持续宽限，直到真正离开 / 回到有效区域 / 被其它路径关闭。

        /// <summary>
        /// 关闭延迟复查循环的代数。CancelCloseDelay / 新一轮 StartCloseDelay 都会自增，
        /// 旧循环检测到代数不符立刻自行退出，避免鼠标快速来回时两个循环互相清标志。
        /// 全部在 UI 线程读写，无需锁。
        /// </summary>
        private volatile int _closeDelayGeneration;

        #region 过渡黑区的光标走廊判定

        /// <summary>
        /// 光标是否仍位于「主界面页面按钮 ↔ 弹窗」之间的黑区（gap 带）内。
        /// <para>★ 只认两矩形之间那条窄带，不含弹窗本体、不含按钮本体，也不含整排按钮条：
        /// 否则鼠标从按钮 A 横向划到按钮 B 时仍被判为「正在走向弹窗」，A 不关、B 又开，
        /// 就会叠出多层 IconPage。两个本体分别由 _popupHasMouse / _targetButton.IsMouseOver 覆盖。</para>
        /// <para>坐标族：GetCursorPos 与 PointToScreen 都是物理像素，统一经
        /// IconPageMetrics.PhysicalToDip 换算成 DIP 后再比较，与 Positioning.cs 的多屏铁律一致。</para>
        /// </summary>
        private bool IsPointerInTransitZone()
        {
            if (IsDisposed || !IsOpen) return false;
            try
            {
                if (!NativeMethods.GetCursorPos(out var cursor)) return false;

                var popupDpi = VisualTreeHelper.GetDpi(RootBorder);
                double psx = popupDpi.DpiScaleX > 0 ? popupDpi.DpiScaleX : 1.0;
                double psy = popupDpi.DpiScaleY > 0 ? popupDpi.DpiScaleY : 1.0;

                // RenderIcons / ApplySizeConstraints 会按可用空间收缩 RootBorder，
                // 因此用真实渲染尺寸而非 _popupWidth/_popupHeight 期望值。
                double popupW = RootBorder.ActualWidth > 0 ? RootBorder.ActualWidth : _popupWidth;
                double popupH = RootBorder.ActualHeight > 0 ? RootBorder.ActualHeight : _popupHeight;
                var popupOrigin = RootBorder.PointToScreen(new WinPoint(0, 0));
                var popupRect = new Rect(
                    IconPageMetrics.PhysicalToDip(popupOrigin.X, psx),
                    IconPageMetrics.PhysicalToDip(popupOrigin.Y, psy),
                    popupW, popupH);

                var btnDpi = VisualTreeHelper.GetDpi(_targetButton);
                double bsx = btnDpi.DpiScaleX > 0 ? btnDpi.DpiScaleX : 1.0;
                double bsy = btnDpi.DpiScaleY > 0 ? btnDpi.DpiScaleY : 1.0;
                var btnOrigin = _targetButton.PointToScreen(new WinPoint(0, 0));
                var btnRect = new Rect(
                    IconPageMetrics.PhysicalToDip(btnOrigin.X, bsx),
                    IconPageMetrics.PhysicalToDip(btnOrigin.Y, bsy),
                    _targetButton.ActualWidth, _targetButton.ActualHeight);

                // 几何规则收敛在 IconPageMetrics，便于纯逻辑单测覆盖。
                return IconPageMetrics.IsInTransitZone(
                    popupRect.Left, popupRect.Top, popupRect.Right, popupRect.Bottom,
                    btnRect.Left, btnRect.Top, btnRect.Right, btnRect.Bottom,
                    IconPageMetrics.PhysicalToDip(cursor.x, psx),
                    IconPageMetrics.PhysicalToDip(cursor.y, psy),
                    TransitMarginDip);
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"过渡走廊光标判定失败：{ex.Message}");
                return false;
            }
        }
        #endregion
    }
}
