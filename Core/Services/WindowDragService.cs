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
    ///   - Aero Snap 自动分屏/最大化（WM_WINDOWPOSCHANGING 拦截尺寸变化）
    ///   - 标题栏右键系统菜单（WM_CONTEXTMENU 拦截，转为 WPF ContextMenu）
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

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }
        #endregion

        private Window? _window;
        private IntPtr _hwnd;
        private HwndSource? _hwndSource;
        private bool _isDragging = false;

        /// <summary>是否启用拖拽（false时锁定位置，不可拖动）</summary>
        public bool IsEnabled { get; set; } = true;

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
                        DragStarted?.Invoke(this, EventArgs.Empty);
                    }
                    break;

                case WM_EXITSIZEMOVE:
                    // 系统退出移动/调整大小循环（拖拽结束）
                    if (_isDragging)
                    {
                        _isDragging = false;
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
        /// 处理 WM_WINDOWPOSCHANGING：拦截 Aero Snap 导致的窗口尺寸变化
        /// </summary>
        private IntPtr HandleWindowPosChanging(IntPtr lParam, ref bool handled)
        {
            if (_window == null) return IntPtr.Zero;

            var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);

            // Aero Snap 会设置 SWP_FRAMECHANGED 并改变窗口尺寸
            bool isSnapResize = (wp.flags & SWP_FRAMECHANGED) != 0
                                && (wp.cx != (int)_window.ActualWidth || wp.cy != (int)_window.ActualHeight);

            if (isSnapResize)
            {
                // 强制保持原有尺寸，阻止分屏/最大化改变窗口大小
                wp.cx = (int)_window.ActualWidth;
                wp.cy = (int)_window.ActualHeight;
                wp.flags |= SWP_NOSIZE;
                Marshal.StructureToPtr(wp, lParam, true);
            }

            // 拖拽过程中通知位置变化
            if (_isDragging)
            {
                LocationChanged?.Invoke(this, new Rect(wp.x, wp.y, wp.cx, wp.cy));
            }

            return IntPtr.Zero;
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
