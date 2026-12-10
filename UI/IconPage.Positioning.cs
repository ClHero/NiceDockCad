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

        #region 按钮缩放读取（定位锚点矫正）
        /// <summary>
        /// 读取目标按钮当前的缩放与锚点，供 <see cref="IconPageMetrics.LayoutOriginFromTransformedTopLeft"/>
        /// 反解未变形的布局左上角。
        /// <para>三种情况：hover 动画挂的是 ScaleTransform；拖拽期间是 TransformGroup（平移+缩放）；
        /// 无变换时 null。后两者取不到缩放时回退 1.0 / 默认锚点，等价于不矫正。</para>
        /// </summary>
        private void ReadButtonScale(out double scaleX, out double scaleY,
            out double originX, out double originY)
        {
            scaleX = scaleY = 1.0;
            originX = 0.5;
            originY = 0.5;
            try
            {
                var origin = _targetButton.RenderTransformOrigin;
                originX = origin.X;
                originY = origin.Y;

                switch (_targetButton.RenderTransform)
                {
                    case ScaleTransform st:
                        scaleX = st.ScaleX;
                        scaleY = st.ScaleY;
                        break;
                    case TransformGroup group:
                        // 拖拽服务会挂 TransformGroup，其中可能含 ScaleTransform；取第一个有效的。
                        foreach (var child in group.Children)
                        {
                            if (child is ScaleTransform gst)
                            {
                                scaleX = gst.ScaleX;
                                scaleY = gst.ScaleY;
                                break;
                            }
                        }
                        break;
                }
            }
            catch
            {
                // 视觉树变动期间读变换失败 → 按无缩放处理，定位仍可用。
            }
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

            // ★ 单位统一：PointToScreen 返回物理像素，而 btnW/H、popupW/H、workArea、
            //   Popup.HorizontalOffset 全部是 DIP。旧代码把两者直接相加，末尾再整体除以 scale，
            //   在 125% / 150% / 混合 DPI 下必然偏移、错误缩小或越界。
            //   这里一次性把按钮左上角换算为 DIP，之后全链路只使用 DIP。
            var dpi = VisualTreeHelper.GetDpi(_targetButton);
            double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            WinPoint btnScreen;
            try
            {
                btnScreen = _targetButton.PointToScreen(new WinPoint(0, 0));
            }
            catch
            {
                return;
            }

            double btnLeft = IconPageMetrics.PhysicalToDip(btnScreen.X, sx);
            double btnTop = IconPageMetrics.PhysicalToDip(btnScreen.Y, sy);

            // ★ 按钮 hover 放大（底边锚定的 ScaleTransform）会让 PointToScreen(0,0) 随 scale 漂移：
            //   弹窗 Opened 首定位时 scale≈1.0，切换动画 200ms 收尾再定位时 scale 已到 1.15，
            //   同一个按钮读出两个锚点 → 弹窗在显示后又向上跳一截（视觉焦点变动）。
            //   这里反解出「未变形的布局左上角」，让动画前后读到同一坐标；放大只改变按钮视觉，
            //   不改变弹窗落点。Hover.cs 的走廊判定仍用视觉矩形（语义是命中区），两者不冲突。
            ReadButtonScale(out double scaleX, out double scaleY, out double originX, out double originY);
            (btnLeft, btnTop) = IconPageMetrics.LayoutOriginFromTransformedTopLeft(
                btnLeft, btnTop, btnW, btnH, scaleX, scaleY, originX, originY);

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

            // ===== 按可用空间约束弹窗尺寸（坐标与尺寸统一为 DIP）=====
            ApplySizeConstraints(ref popupW, ref popupH, placement,
                btnLeft, btnTop, btnRight, btnBottom, workArea);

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

            // 边界校正（全部 DIP）：ScreenMargin / PopupGap 也是 DIP，不再乘缩放
            double waLeft = workArea.Left + ScreenMargin;
            double waTop = workArea.Top + ScreenMargin;
            double waRight = workArea.Right - ScreenMargin;
            double waBottom = workArea.Bottom - ScreenMargin;

            if (popupLeft < waLeft)
                popupLeft = waLeft;
            else if (popupLeft + popupW > waRight)
                popupLeft = waRight - popupW;

            if (popupTop < waTop)
                popupTop = waTop;
            else if (popupTop + popupH > waBottom)
                popupTop = waBottom - popupH;

            // 弹窗比工作区还大时，右/下对齐会把左上角推成负数，二次兜底
            if (popupLeft < waLeft) popupLeft = waLeft;
            if (popupTop < waTop) popupTop = waTop;

            // Absolute 模式下 HorizontalOffset/VerticalOffset 是 DIP，直接赋值，不再除以 scale
            HorizontalOffset = popupLeft;
            VerticalOffset = popupTop;

            // ★ 记录「边界钳制之后」的最终位置快照：页面切换动画以它为终点。
            //   若用钳制前的 raw 坐标，弹窗被推到屏幕边缘时动画会飞过头再跳回来。
            RecordPositionSnapshot(popupLeft, popupTop, popupW, popupH, placement, workArea);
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
        /// <param name="btnLeft/btnTop/btnRight/btnBottom">按钮屏幕坐标（<b>DIP</b>，已在 UpdatePosition 统一换算）</param>
        /// <param name="workArea">弹窗所在屏幕工作区（DIP）</param>
        private void ApplySizeConstraints(ref double popupW, ref double popupH,
            Config.PlacementMode placement,
            double btnLeft, double btnTop, double btnRight, double btnBottom,
            Rect workArea)
        {
            // 全链路 DIP：按钮坐标 / 工作区 / 弹窗尺寸同处一个坐标系，
            // 不再出现「物理像素 - DIP」相减或末尾 /scale 的混合运算。
            double availW, availH;
            switch (placement)
            {
                case Config.PlacementMode.Top:    // 向上弹出：垂直受「按钮上边 ↔ 工作区顶」限制
                    availH = btnTop - workArea.Top - (PopupGap + ScreenMargin);
                    availW = workArea.Width - 2 * ScreenMargin;
                    break;
                case Config.PlacementMode.Bottom: // 向下弹出：垂直受「按钮下边 ↔ 工作区底」限制
                    availH = workArea.Bottom - btnBottom - (PopupGap + ScreenMargin);
                    availW = workArea.Width - 2 * ScreenMargin;
                    break;
                case Config.PlacementMode.Left:   // 向左弹出：水平受「按钮左边 ↔ 工作区左」限制
                    availW = btnLeft - workArea.Left - (PopupGap + ScreenMargin);
                    availH = workArea.Height - 2 * ScreenMargin;
                    break;
                case Config.PlacementMode.Right:  // 向右弹出：水平受「按钮右边 ↔ 工作区右」限制
                default:
                    availW = workArea.Right - btnRight - (PopupGap + ScreenMargin);
                    availH = workArea.Height - 2 * ScreenMargin;
                    break;
            }

            // 可用空间（DIP）→ 换算成「图标尺寸整数倍」的行/列数（至少 1 行 1 列）
            double scrollBarWidth = SystemParameters.VerticalScrollBarWidth; // DIP（Hidden 模式仍占位）
            availW = Math.Max(0, availW);
            availH = Math.Max(0, availH);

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
