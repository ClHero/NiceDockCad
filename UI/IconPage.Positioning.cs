using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using NiceDockCad.Help;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinBrush = System.Windows.Media.Brushes;
using WinImage = System.Windows.Controls.Image;
using WinPoint = System.Windows.Point;
using WinProcess = System.Diagnostics.Process;
using WpfPlacementMode = System.Windows.Controls.Primitives.PlacementMode;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：弹窗尺寸计算与屏幕定位。
    /// 含固定尺寸计算（含 IconPageMetrics 公式）、相对按钮的四方向定位、智能翻转与边界钳制。
    /// </summary>
    public partial class IconPage
    {
        #region 固定尺寸计算
        private void CalculateFixedSize()
        {
            _scale = IconPageMetrics.ResolveScale(_appConfig);
            _itemSize = ItemBaseSize * _scale;

            _iconGridWidth = GridColumns * _itemSize;
            _scrollViewerHeight = GridRows * _itemSize;

            // 始终预留系统垂直滚动条宽度（Hidden模式下滚动条不可见但仍占布局空间）
            double scrollBarWidth = SystemParameters.VerticalScrollBarWidth;

            // 弹窗尺寸统一走 IconPageMetrics，与 LayoutCacheService 的预计算完全一致
            (_popupWidth, _popupHeight) = IconPageMetrics.Calculate(_appConfig, scrollBarWidth);

            RootBorder.Width = _popupWidth;
            RootBorder.Height = _popupHeight;

            IconScrollViewer.Height = _scrollViewerHeight;
            // ★ 关闭 ScrollViewer 裁剪：选中/编辑时按钮加高向下延展，多行文件名不被裁切；
            //    整个弹窗边框（RootBorder）尺寸不变，仅内部滚动区域按需向下容纳选中按钮。
            IconScrollViewer.ClipToBounds = false;

            // Canvas 固定宽度，高度根据图标数量动态计算
            IconContainer.Width = _iconGridWidth;
            IconContainer.Height = double.NaN; // 自适应高度
            IconContainer.HorizontalAlignment = HorizontalAlignment.Center;
            IconContainer.VerticalAlignment = VerticalAlignment.Top;
            // ★ 关闭 Canvas 裁剪：编辑框向下溢出（多行文件名）不被裁切；图标始终在格内，无副作用
            IconContainer.ClipToBounds = false;

            Debug.WriteLine($"[IconPage] 尺寸: Popup={_popupWidth:F0}×{_popupHeight:F0}, 网格={_iconGridWidth:F0}, scale={_scale:F2}, cellSize={_itemSize:F0}");
        }
        #endregion

        #region 定位逻辑
        /// <summary>
        /// 计算 Popup 屏幕坐标，严格按照"中点对中点 + 20px间距"规则定位
        /// 
        /// 四方向定位规则：
        ///   Top（窗口在底部，向上弹出）：按钮上边框中点 ↔ Popup下边框中点，间距20px
        ///   Bottom（窗口在顶部，向下弹出）：按钮下边框中点 ↔ Popup上边框中点，间距20px
        ///   Left（窗口在右侧，向左弹出）：按钮左边框中点 ↔ Popup右边框中点，间距20px
        ///   Right（窗口在左侧，向右弹出）：按钮右边框中点 ↔ Popup左边框中点，间距20px
        /// 
        /// 智能翻转：当主界面中心点到弹出方向一侧边缘的距离小于弹窗大小时，
        /// 自动切换到另一侧弹出，避免弹窗遮盖主界面或被边界挤压
        /// 
        /// 定位后进行边界校正，确保 Popup 不超出屏幕工作区
        /// </summary>
        private void UpdatePosition()
        {
            if (IsDisposed) return;

            double popupW = _popupWidth;
            double popupH = _popupHeight;

            double btnW = _targetButton.ActualWidth;
            double btnH = _targetButton.ActualHeight;

            if (btnW <= 0 || btnH <= 0)
            {
                btnW = 60;
                btnH = 60;
            }

            // 多显示器：边界一律以「主界面当前所在屏幕」的工作区为准，
            // 不能再用 SystemParameters.WorkArea（恒为主屏），否则主界面移到副屏后弹窗会被拽回主屏。
            var workArea = MonitorService.Default.GetWorkAreaForWindow(
                System.Windows.Application.Current?.MainWindow);

            WinPoint btnScreen;
            try
            {
                btnScreen = _targetButton.PointToScreen(new WinPoint(0, 0));
            }
            catch
            {
                return;
            }

            double btnLeft = btnScreen.X;
            double btnTop = btnScreen.Y;
            double btnRight = btnLeft + btnW;
            double btnBottom = btnTop + btnH;

            // ===== 智能翻转：判断是否需要切换到另一侧弹出 =====
            var placement = IconPlacement;
            var mainWindow = System.Windows.Application.Current?.MainWindow;
            if (mainWindow != null)
            {
                double winCenterX = mainWindow.Left + mainWindow.ActualWidth / 2;
                double winCenterY = mainWindow.Top + mainWindow.ActualHeight / 2;

                switch (placement)
                {
                    case Config.PlacementMode.Top:
                        // 横排主界面向上弹出：主界面中心在屏幕（工作区）中心线以上 → 改向下弹出；
                        // 中心线以下（含）→ 保持向上弹出（上方空间不足时由 ApplySizeConstraints 缩小高度兜底）
                        if (winCenterY < (workArea.Top + workArea.Bottom) / 2)
                            placement = Config.PlacementMode.Bottom;
                        break;
                    case Config.PlacementMode.Bottom:
                        // 横排主界面向下弹出：主界面中心在屏幕（工作区）中心线以下 → 改向上弹出；
                        // 中心线以上（含）→ 保持向下弹出
                        if (winCenterY > (workArea.Top + workArea.Bottom) / 2)
                            placement = Config.PlacementMode.Top;
                        break;
                    case Config.PlacementMode.Left:
                        // 向左弹出：如果主界面中心到左边缘的距离 < 弹窗宽度，改向右弹出
                        if (winCenterX - workArea.Left < popupW)
                            placement = Config.PlacementMode.Right;
                        break;
                    case Config.PlacementMode.Right:
                        // 向右弹出：如果主界面中心到右边缘的距离 < 弹窗宽度，改向左弹出
                        if (workArea.Right - winCenterX < popupW)
                            placement = Config.PlacementMode.Left;
                        break;
                }

                if (placement != IconPlacement)
                {
                    Debug.WriteLine($"[IconPage] 弹窗方向翻转：{IconPlacement} → {placement} " +
                        $"(主中心Y={winCenterY:F0}, 弹窗高={popupH:F0}, 工作区高={workArea.Height:F0})");
                }
            }

            // ===== 按可用空间约束弹窗尺寸（防覆盖按钮/主界面、防超屏）=====
            // 用「按钮到屏幕边缘的实际可用空间」重算视口行/列数：高度取「图标高度的整数倍」，
            // 装不下的图标走滚动查看（滚动条隐藏，与 >36 图标时一致）；宽度同理，防低分辨率下弹窗超屏。
            var dpi = VisualTreeHelper.GetDpi(_targetButton);
            ApplySizeConstraints(ref popupW, ref popupH, placement,
                btnLeft, btnTop, btnRight, btnBottom, workArea, dpi);

            double popupLeft, popupTop;

            switch (placement)
            {
                case Config.PlacementMode.Top:
                    popupLeft = btnLeft + btnW / 2 - popupW / 2;
                    popupTop = btnTop - PopupGap - popupH;
                    break;
                case Config.PlacementMode.Bottom:
                    popupLeft = btnLeft + btnW / 2 - popupW / 2;
                    popupTop = btnBottom + PopupGap;
                    break;
                case Config.PlacementMode.Left:
                    popupLeft = btnLeft - PopupGap - popupW;
                    popupTop = btnTop + btnH / 2 - popupH / 2;
                    break;
                case Config.PlacementMode.Right:
                default:
                    popupLeft = btnRight + PopupGap;
                    popupTop = btnTop + btnH / 2 - popupH / 2;
                    break;
            }

            // 边界校正：popupLeft/popupTop 源自 PointToScreen，是「物理像素」；
            // 而 workArea 是 DIP。这里先把工作区换算到物理像素再比较，避免高 DPI 下钳制错位。
            // （dpi 已在「按可用空间约束弹窗尺寸」阶段取得）
            double waLeftPx = workArea.Left * dpi.DpiScaleX;
            double waTopPx = workArea.Top * dpi.DpiScaleY;
            double waRightPx = workArea.Right * dpi.DpiScaleX;
            double waBottomPx = workArea.Bottom * dpi.DpiScaleY;

            if (popupLeft < waLeftPx + ScreenMargin)
                popupLeft = waLeftPx + ScreenMargin;
            else if (popupLeft + popupW > waRightPx - ScreenMargin)
                popupLeft = waRightPx - ScreenMargin - popupW;

            if (popupTop < waTopPx + ScreenMargin)
                popupTop = waTopPx + ScreenMargin;
            else if (popupTop + popupH > waBottomPx - ScreenMargin)
                popupTop = waBottomPx - ScreenMargin - popupH;

            HorizontalOffset = popupLeft / dpi.DpiScaleX;
            VerticalOffset = popupTop / dpi.DpiScaleY;
        }

        /// <summary>
        /// 按「按钮到屏幕边缘的实际可用空间」约束弹窗视口尺寸（宽高均取图标尺寸的整数倍），
        /// 解决两类溢出：
        ///  1. 主界面贴近屏幕边缘时，向上/向下弹出的弹窗高度超过可用空间 → 覆盖按钮/主界面；
        ///     此时把视口高度缩到「可用空间内能放下的最大整数行 × 图标高度」，装不下的图标靠纵向滚动查看。
        ///  2. 低分辨率 / 窄工作区下弹窗宽度超过屏幕 → 图标显示不全；
        ///     此时把视口宽度缩到「整数列 × 图标宽度」，装不下的列靠横向滚动查看。
        /// 滚动条均为 Hidden（隐藏但可滚动），与「多于 36 个图标时滚动」的效果一致。
        /// 调用时机：智能翻转确定最终弹出方向之后、定位计算之前；每次弹窗打开都按当前空间重算，
        /// 因此主界面移动/换屏后会自动恢复完整 6×6 视口，无需手动恢复。
        /// </summary>
        /// <param name="popupW">弹窗期望宽度（DIP），约束后回写实际宽度</param>
        /// <param name="popupH">弹窗期望高度（DIP），约束后回写实际高度</param>
        /// <param name="placement">最终弹出方向（已含智能翻转）</param>
        /// <param name="btnLeft/btnTop/btnRight/btnBottom">按钮屏幕坐标（物理像素，PointToScreen）</param>
        /// <param name="workArea">弹窗所在屏幕工作区（DIP）</param>
        /// <param name="dpi">按钮所在 DPI 缩放（DIP↔物理换算）</param>
        private void ApplySizeConstraints(ref double popupW, ref double popupH,
            Config.PlacementMode placement,
            double btnLeft, double btnTop, double btnRight, double btnBottom,
            Rect workArea, DpiScale dpi)
        {
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
            double waLeftPx = workArea.Left * sx;
            double waTopPx = workArea.Top * sy;
            double waRightPx = workArea.Right * sx;
            double waBottomPx = workArea.Bottom * sy;

            // 各方向的实际可用空间（物理像素）：弹窗不能越过「按钮 ↔ 屏幕边缘」之外的区域
            double availWpx, availHpx;
            switch (placement)
            {
                case Config.PlacementMode.Top:    // 向上弹出：垂直受「按钮上边 ↔ 工作区顶」限制
                    availHpx = btnTop - waTopPx - (PopupGap + ScreenMargin) * sy;
                    availWpx = waRightPx - waLeftPx - 2 * ScreenMargin * sx;
                    break;
                case Config.PlacementMode.Bottom: // 向下弹出：垂直受「按钮下边 ↔ 工作区底」限制
                    availHpx = waBottomPx - btnBottom - (PopupGap + ScreenMargin) * sy;
                    availWpx = waRightPx - waLeftPx - 2 * ScreenMargin * sx;
                    break;
                case Config.PlacementMode.Left:   // 向左弹出：水平受「按钮左边 ↔ 工作区左」限制
                    availWpx = btnLeft - waLeftPx - (PopupGap + ScreenMargin) * sx;
                    availHpx = waBottomPx - waTopPx - 2 * ScreenMargin * sy;
                    break;
                case Config.PlacementMode.Right:  // 向右弹出：水平受「按钮右边 ↔ 工作区右」限制
                default:
                    availWpx = waRightPx - btnRight - (PopupGap + ScreenMargin) * sx;
                    availHpx = waBottomPx - waTopPx - 2 * ScreenMargin * sy;
                    break;
            }

            // 可用空间（物理）→ DIP，再换算成「图标尺寸整数倍」的行/列数（至少 1 行 1 列）
            double scrollBarWidth = SystemParameters.VerticalScrollBarWidth; // DIP（Hidden 模式仍占位）
            double availW = Math.Max(0, availWpx) / sx;
            double availH = Math.Max(0, availHpx) / sy;

            int rows = Math.Clamp(
                (int)Math.Floor((availH - RootPadding * 2 - HeaderAreaHeight) / _itemSize), 1, GridRows);
            int cols = Math.Clamp(
                (int)Math.Floor((availW - RootPadding * 2 - scrollBarWidth) / _itemSize), 1, GridColumns);

            double viewportH = rows * _itemSize;
            double viewportW = cols * _itemSize;

            // 无条件应用（空间足够时 rows/cols 回到满格，自动恢复完整 6×6 视口）
            popupH = RootPadding * 2 + HeaderAreaHeight + viewportH;
            popupW = RootPadding * 2 + viewportW + scrollBarWidth;
            IconScrollViewer.Height = viewportH;
            RootBorder.Height = popupH;
            RootBorder.Width = popupW;

            Debug.WriteLine($"[IconPage] 尺寸约束: 视口={cols}列×{rows}行 ({viewportW:F0}×{viewportH:F0}), " +
                            $"弹窗={popupW:F0}×{popupH:F0}, 方向={placement}, 可用={availW:F0}×{availH:F0}");
        }
        #endregion
    }
}
