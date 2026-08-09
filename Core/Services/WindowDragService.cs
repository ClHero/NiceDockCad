using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 窗口原生拖拽服务：通过 WM_NCHITTEST 消息实现系统级拖拽，无残影
    /// 
    /// 核心机制：
    ///   - 在非交互元素（背景/空白区域）左键点击时返回 HTCAPTION，让系统按标题栏处理拖拽
    ///   - 在按钮/文本框等交互元素上返回 HTCLIENT，正常响应点击
    ///   - 右键点击时始终返回 HTCLIENT，确保 WPF ContextMenu 正常弹出
    ///   - 通过命中测试（HitTest）区分交互区域和拖拽区域
    /// 
    /// 禁用功能：
    ///   - 双击标题栏最大化（WM_NCLBUTTONDBLCLK 拦截）
    ///   - 系统菜单最大化（WM_SYSCOMMAND SC_MAXIMIZE 拦截）
    ///   - Aero Snap 自动分屏/最大化（WM_WINDOWPOSCHANGING 拦截尺寸变化 + 位置突变）
    ///   - 标题栏右键系统菜单（WM_CONTEXTMENU 拦截，转为 WPF ContextMenu）
    /// 
    /// 关于 Aero Snap 的两种形态（本窗口 ResizeMode=CanMinimize，两种都要防）：
    ///   1) 可缩放窗口：Snap 会改尺寸 → 由 SWP_FRAMECHANGED + 尺寸变化识别并整体拒绝；
    ///   2) 不可缩放窗口（本窗口）：Snap <b>不改尺寸，只把窗口整体平移</b>到目标区域边缘，
    ///      甚至直接甩到相邻显示器的左/右边缘（表现为“拖到屏幕边缘时窗口突然跳屏”）。
    ///      这种形态没有尺寸变化可依赖，故改用“窗口必须严格跟随光标”来识别：
    ///      拖拽开始时记下光标与窗口左上角的抓取偏移，之后每次位置变更都用
    ///      期望位置(光标-抓取偏移)校验，偏差超过容差即判定为系统 Snap 并覆盖回期望位置。
    /// </summary>
    public class WindowDragService
    {
        #region Win32 常量
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCLBUTTONDBLCLK = 0x00A3;
        private const int WM_NCRBUTTONDOWN = 0x00A4;
        private const int WM_NCRBUTTONUP = 0x00A5;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_CONTEXTMENU = 0x007B;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int WM_ENTERSIZEMOVE = 0x0231;
        private const int WM_EXITSIZEMOVE = 0x0232;
        private const int WM_WINDOWPOSCHANGING = 0x0046;

        private const int HTCAPTION = 2;
        private const int HTCLIENT = 1;
        private const int SC_MAXIMIZE = 0xF030;
        private const int SC_MOUSEMENU = 0xF090;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_FRAMECHANGED = 0x0020;

        // 虚拟键码
        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        #endregion

        #region Win32 API
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
            public int Width => right - left;
            public int Height => bottom - top;
        }
        #endregion

        /// <summary>
        /// 判定“系统 Snap 位移”的容差（物理像素）。
        /// 正常拖拽时系统给出的位置与“光标-抓取偏移”几乎完全一致（0~1px），
        /// 而 Snap 跳屏/贴边至少是几十上百像素，取 16 可避开跨 DPI 屏的正常微调。
        /// </summary>
        private const int SnapJumpTolerance = 16;

        private Window? _window;
        private IntPtr _hwnd;
        private HwndSource? _hwndSource;
        private bool _isDragging = false;

        // 拖拽起点：光标屏幕坐标 - 窗口左上角（物理像素），用于校验窗口是否严格跟随光标
        private POINT _grabOffset;
        private bool _hasGrabOffset;

        /// <summary>是否启用拖拽（false时锁定位置，不可拖动）</summary>
        public bool IsEnabled { get; set; } = true;

        /// <summary>
        /// 拖拽边界提供器（入参为<b>物理像素</b>的拟移动窗口矩形；返回<b>物理像素</b>钳制矩形，返回 null 表示不限制）。
        /// 由上层按策略注入：多屏支持关闭且系统多屏时返回被锁定屏幕的工作区；
        /// 开启多屏时返回“窗口中心当前所在屏幕”的工作区（而非所有屏幕的并集外接矩形），
        /// 使窗口无论在主机还是副屏都被钳在各自工作区（排除任务栏）内，
        /// 拖拽过程中就无法离开该屏/越过任务栏（而不是松手后才被夹回，避免视觉上的“跳屏”）。
        /// 拖拽层不感知 AppConfig / MonitorService，保持分层。
        /// </summary>
        public Func<Rect, Rect?>? DragBoundsProvider { get; set; }

        /// <summary>拖拽开始事件</summary>
        public event EventHandler? DragStarted;
        /// <summary>拖拽结束事件（参数为拖拽后窗口的屏幕坐标矩形）</summary>
        public event EventHandler<Rect>? DragEnded;
        /// <summary>位置变化事件（拖拽过程中持续触发）</summary>
        public event EventHandler<Rect>? LocationChanged;

        /// <summary>当前是否正在拖拽</summary>
        public bool IsDragging => _isDragging;

        /// <summary>
        /// 挂载拖拽服务到指定窗口
        /// </summary>
        public void Attach(Window window)
        {
            if (_window != null)
                throw new InvalidOperationException("WindowDragService 已挂载，请先 Detach");

            _window = window;
            _window.SourceInitialized += Window_SourceInitialized;

            if (_window.IsLoaded)
                InitializeHook();
        }

        /// <summary>
        /// 卸载拖拽服务
        /// </summary>
        public void Detach()
        {
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
            if (_window != null)
            {
                _window.SourceInitialized -= Window_SourceInitialized;
                _window = null;
            }
        }

        private void Window_SourceInitialized(object? sender, EventArgs e)
        {
            InitializeHook();
        }

        private void InitializeHook()
        {
            if (_window == null) return;
            _hwnd = new WindowInteropHelper(_window).Handle;
            if (_hwnd == IntPtr.Zero) return;
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
        }

        /// <summary>
        /// 窗口过程钩子
        /// </summary>
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case WM_NCHITTEST:
                    return HandleNcHitTest(lParam, ref handled);

                case WM_NCLBUTTONDBLCLK:
                    // 禁止双击标题栏区域最大化
                    handled = true;
                    return IntPtr.Zero;

                case WM_NCRBUTTONDOWN:
                case WM_NCRBUTTONUP:
                    // 非客户区右键消息 → 转换为客户区右键消息，让 WPF 处理 ContextMenu
                    return ForwardRightButtonToClient(msg, wParam, lParam, ref handled);

                case WM_CONTEXTMENU:
                    // 右键菜单消息：不拦截，让 WPF 处理（handled=false）
                    // 但阻止系统默认弹出窗口菜单
                    return IntPtr.Zero;

                case WM_SYSCOMMAND:
                    // 禁止系统菜单最大化，禁止右键标题栏弹出系统菜单
                    int command = wParam.ToInt32() & 0xFFF0;
                    if (command == SC_MAXIMIZE || command == SC_MOUSEMENU)
                    {
                        handled = true;
                        return IntPtr.Zero;
                    }
                    break;

                case WM_ENTERSIZEMOVE:
                    // 系统进入移动/调整大小循环（用户真正开始拖动）
                    if (!_isDragging)
                    {
                        _isDragging = true;
                        CaptureGrabOffset();
                        DragStarted?.Invoke(this, EventArgs.Empty);
                    }
                    break;

                case WM_EXITSIZEMOVE:
                    // 系统退出移动/调整大小循环（拖拽结束）
                    if (_isDragging)
                    {
                        _isDragging = false;
                        _hasGrabOffset = false;
                        if (_window != null)
                        {
                            var finalRect = new Rect(_window.Left, _window.Top, _window.ActualWidth, _window.ActualHeight);
                            DragEnded?.Invoke(this, finalRect);
                        }
                    }
                    break;

                case WM_WINDOWPOSCHANGING:
                    return HandleWindowPosChanging(lParam, ref handled);
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// 将非客户区右键消息转换为客户区右键消息，确保 WPF 能收到右键事件并弹出 ContextMenu
        /// </summary>
        private IntPtr ForwardRightButtonToClient(int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_hwnd == IntPtr.Zero) return IntPtr.Zero;

            // 提取屏幕坐标
            int x = (short)lParam;
            int y = (short)((int)lParam >> 16);
            var pt = new POINT { x = x, y = y };

            // 转换为客户区坐标
            ScreenToClient(_hwnd, ref pt);

            // 构造客户区消息的 lParam
            IntPtr clientLParam = (IntPtr)((pt.y << 16) | (pt.x & 0xFFFF));

            // 转发为客户区右键消息
            int clientMsg = msg == WM_NCRBUTTONDOWN ? WM_RBUTTONDOWN : WM_RBUTTONUP;
            SendMessage(_hwnd, clientMsg, wParam, clientLParam);

            handled = true;
            return IntPtr.Zero;
        }

        /// <summary>
        /// 处理 WM_NCHITTEST：命中测试判断点击位置是否为可拖拽区域
        /// - 交互元素（按钮、菜单等）→ HTCLIENT，正常响应点击
        /// - 右键按下时 → HTCLIENT，让 WPF 处理 ContextMenu
        /// - 非交互区域 + 左键/无按键 → HTCAPTION，实现原生拖拽
        /// </summary>
        private IntPtr HandleNcHitTest(IntPtr lParam, ref bool handled)
        {
            if (_window == null) return IntPtr.Zero;

            // 拖拽被锁定时，不返回 HTCAPTION
            if (!IsEnabled) return IntPtr.Zero;

            // 右键按下时，返回 HTCLIENT 让 WPF 处理右键菜单
            // 检测右键和左键+右键组合（避免影响左键拖拽）
            bool rightDown = (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;
            if (rightDown)
            {
                return IntPtr.Zero; // HTCLIENT
            }

            // 从 lParam 提取鼠标屏幕坐标
            int x = (short)lParam;
            int y = (short)((int)lParam >> 16);
            var windowPoint = _window.PointFromScreen(new Point(x, y));

            // WPF 命中测试
            var hitResult = VisualTreeHelper.HitTest(_window, windowPoint);
            if (hitResult == null) return IntPtr.Zero;

            // 沿视觉树向上查找，判断是否命中交互元素
            DependencyObject? current = hitResult.VisualHit;
            while (current != null)
            {
                if (IsInteractiveElement(current))
                {
                    // 交互元素：不拦截，正常处理点击
                    return IntPtr.Zero;
                }

                if (current is UIElement ui && !ui.IsHitTestVisible)
                {
                    current = VisualTreeHelper.GetParent(current);
                    continue;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            // 非交互区域：返回 HTCAPTION，让系统按标题栏处理（实现原生拖拽）
            handled = true;
            return new IntPtr(HTCAPTION);
        }

        /// <summary>
        /// 判断元素是否为交互控件（不应触发拖拽）
        /// </summary>
        private static bool IsInteractiveElement(DependencyObject element)
        {
            return element is Button
                || element is ToggleButton
                || element is RepeatButton
                || element is Thumb
                || element is TextBoxBase
                || element is ComboBox
                || element is Slider
                || element is ScrollBar
                || element is MenuItem
                || element is ContextMenu
                || element is ListBox
                || element is PasswordBox
                || element is Hyperlink
                || element is TextBlock textBlock && textBlock.Name == "RefreshBtnText";
        }

        /// <summary>
        /// 处理 WM_WINDOWPOSCHANGING：
        ///   1) 拦截 Aero Snap 导致的窗口<b>尺寸</b>变化（可缩放窗口形态）；
        ///   2) 拦截 Aero Snap 导致的窗口<b>位置突变</b>（不可缩放窗口形态：只平移、甚至甩到相邻屏）；
        ///   3) 拖拽期间把窗口夹在允许边界内（多屏支持关闭时即被锁定的那块屏）。
        /// 真正的边缘吸附一律交给拖拽结束时的 DecideLayout / SnapToEdgeIfNeeded 处理，
        /// 系统自带的 Snap 在此被完全排除，避免与自研吸附逻辑打架。
        /// </summary>
        private IntPtr HandleWindowPosChanging(IntPtr lParam, ref bool handled)
        {
            if (_window == null) return IntPtr.Zero;

            var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            bool modified = false;

            // ===== 1) Snap 改尺寸：整体拒绝本次变更 =====
            // Aero Snap 会设置 SWP_FRAMECHANGED 并改变窗口尺寸。
            // 注意：WINDOWPOS 全是物理像素，ActualWidth/Left 是 DIP，
            // 必须换算到同一坐标系再比较，否则缩放屏上会把正常的内容重排误判成 Snap。
            bool hasCurrentRect = GetWindowRect(_hwnd, out RECT currentRect);
            bool isSnapResize = false;
            if ((wp.flags & SWP_FRAMECHANGED) != 0 && (wp.flags & SWP_NOSIZE) == 0 && hasCurrentRect)
            {
                isSnapResize = Math.Abs(wp.cx - currentRect.Width) > 2
                            || Math.Abs(wp.cy - currentRect.Height) > 2;
            }

            if (isSnapResize)
            {
                // 恢复原始尺寸，并把位置钉回当前位置，让窗口继续跟随光标；
                // 否则 OS 会把窗口瞬移到相邻屏的吸附位（表现为“跳屏/回弹”）。
                wp.cx = currentRect.Width;
                wp.cy = currentRect.Height;
                wp.x = currentRect.left;
                wp.y = currentRect.top;
                wp.flags |= SWP_NOSIZE | SWP_NOMOVE;
                wp.flags &= ~SWP_FRAMECHANGED;
                modified = true;
            }
            else if (_isDragging && (wp.flags & SWP_NOMOVE) == 0)
            {
                // ===== 2) Snap 只平移（本窗口 CanMinimize 时的实际形态）=====
                // 窗口在拖拽中必须严格跟随光标；偏离期望位置说明是系统 Snap 插手，直接改回来。
                if (_hasGrabOffset && GetCursorPos(out POINT cursor))
                {
                    int expectedX = cursor.x - _grabOffset.x;
                    int expectedY = cursor.y - _grabOffset.y;
                    if (Math.Abs(wp.x - expectedX) > SnapJumpTolerance ||
                        Math.Abs(wp.y - expectedY) > SnapJumpTolerance)
                    {
                        wp.x = expectedX;
                        wp.y = expectedY;
                        modified = true;
                    }
                }

                // ===== 3) 夹回允许边界（多屏支持关闭时锁定在所选屏幕；开启多屏时按中心所在屏分别钳制）=====
                // 拟移动矩形：SWP_NOSIZE 时 cx/cy 不可信，改取实时窗口尺寸，保证中心点选屏准确
                int proposedW = wp.cx, proposedH = wp.cy;
                if ((wp.flags & SWP_NOSIZE) != 0 || proposedW <= 0 || proposedH <= 0)
                {
                    if (hasCurrentRect) { proposedW = currentRect.Width; proposedH = currentRect.Height; }
                }
                var bounds = DragBoundsProvider?.Invoke(new Rect(wp.x, wp.y, proposedW, proposedH));
                if (bounds.HasValue && ClampToPhysicalBounds(ref wp, bounds.Value))
                    modified = true;
            }

            if (modified)
                Marshal.StructureToPtr(wp, lParam, true);

            // 拖拽过程中通知位置变化
            if (_isDragging)
            {
                LocationChanged?.Invoke(this, new Rect(wp.x, wp.y, wp.cx, wp.cy));
            }

            return IntPtr.Zero;
        }

        /// <summary>
        /// 把 WINDOWPOS 夹进给定的物理像素边界；发生修正返回 true。
        /// 边界比窗口还小时以左上角优先（保证左上角可见）。
        /// </summary>
        private bool ClampToPhysicalBounds(ref WINDOWPOS wp, Rect bounds)
        {
            // SWP_NOSIZE 时 cx/cy 无意义，需实时取窗口尺寸
            int w = wp.cx, h = wp.cy;
            if ((wp.flags & SWP_NOSIZE) != 0 || w <= 0 || h <= 0)
            {
                if (!GetWindowRect(_hwnd, out RECT rc)) return false;
                w = rc.Width;
                h = rc.Height;
            }

            int minX = (int)Math.Round(bounds.Left);
            int minY = (int)Math.Round(bounds.Top);
            int maxX = (int)Math.Round(bounds.Right) - w;
            int maxY = (int)Math.Round(bounds.Bottom) - h;

            int newX = wp.x, newY = wp.y;
            if (newX > maxX) newX = maxX;
            if (newX < minX) newX = minX;
            if (newY > maxY) newY = maxY;
            if (newY < minY) newY = minY;

            if (newX == wp.x && newY == wp.y) return false;
            wp.x = newX;
            wp.y = newY;
            return true;
        }

        /// <summary>
        /// 记录拖拽起点的“光标 - 窗口左上角”偏移（物理像素），
        /// 作为后续判断窗口是否被系统 Snap 挪走的基准。
        /// </summary>
        private void CaptureGrabOffset()
        {
            _hasGrabOffset = false;
            if (_hwnd == IntPtr.Zero) return;
            if (!GetCursorPos(out POINT cursor)) return;
            if (!GetWindowRect(_hwnd, out RECT rc)) return;
            _grabOffset = new POINT { x = cursor.x - rc.left, y = cursor.y - rc.top };
            _hasGrabOffset = true;
        }

        #region Win32 结构
        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }
        #endregion
    }
}
