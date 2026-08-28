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
    /// IconPage 分部：低层全局键盘钩子（WH_KEYBOARD_LL）与前台/焦点判定。
    /// <para>
    /// IconPage 是 AllowsTransparency=True 的 Popup（独立分层窗口，不抢前台），
    /// 常规 WPF 键盘事件在失焦时收不到，故用全局钩子保证 F2 等快捷键始终可靠响应。
    /// </para>
    /// </summary>
    public partial class IconPage
    {
        #region 全局键盘钩子（低层 WH_KEYBOARD_LL，确保 Popup 失焦时 F2 等快捷键仍可靠响应）
        // ★ 根本原因：IconPage 是 AllowsTransparency=True 的 Popup（独立分层窗口）。
        //    Keyboard.Focus / RootBorder.PreviewKeyDown 仅在「Popup 窗口持有键盘焦点」时才生效。
        //    右键菜单关闭、点击桌面等场景会让 Popup 失去键盘焦点，导致 F2 / Enter / Escape 全部失效。
        //    低层键盘钩子在任何窗口持有焦点时都能收到按键，彻底绕开 WPF 焦点路由问题。
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        private LowLevelKeyboardProc? _keyboardProc;
        private IntPtr _keyboardHookId = IntPtr.Zero;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public int vkCode;
            public int scanCode;
            public int flags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetFocus();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        // ── QuickLook 预览窗强制置顶（版本无关兜底）所需 Win32 ──
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        /// <summary>当前进程 Id（用于判断前台/焦点窗口是否属于本应用）。</summary>
        private static readonly int _currentProcessId = System.Diagnostics.Process.GetCurrentProcess().Id;

        private static uint GetWindowProcessId(IntPtr hWnd)
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            return pid;
        }

        /// <summary>安装低层键盘钩子（Popup 打开时调用）。</summary>
        private void InstallKeyboardHook()
        {
            if (_keyboardHookId != IntPtr.Zero) return;
            _keyboardProc = KeyboardHookCallback;
            using var curProcess = System.Diagnostics.Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            if (curModule == null) return;
            _keyboardHookId = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, GetModuleHandle(curModule.ModuleName), 0);
        }

        /// <summary>卸载键盘钩子。</summary>
        private void UninstallKeyboardHook()
        {
            if (_keyboardHookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_keyboardHookId);
                _keyboardHookId = IntPtr.Zero;
            }
            _keyboardProc = null;
        }

        /// <summary>低层键盘钩子回调（在 UI 线程执行）。</summary>
        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
            {
                int vk = Marshal.ReadInt32(lParam);
                Key key = KeyInterop.KeyFromVirtualKey(vk);
                // 仅当本 Popup 打开且本进程为前台时响应，避免误吞其它应用按键
                if (this.IsOpen && IsOurWindowForeground())
                {
                    bool handled = HandleGlobalKey(key);
                    if (handled)
                        return (IntPtr)1; // 拦截该按键，不再向下传递
                }
                else if (this.IsOpen)
                {
                    // 诊断：Popup 打开但本应用上下文判定失败 → 钩子未接管（空格预览不触发的主因）
                    bool kb = false; try { kb = RootBorder.IsKeyboardFocusWithin; } catch { }
                    QlDiag($"钩子回调：IsOpen=true 但 IsOurWindowForeground=false；键={key}；IsKeyboardFocusWithin={kb}");
                }
            }
            return CallNextHookEx(_keyboardHookId, nCode, wParam, lParam);
        }

        /// <summary>临时诊断：把一行带时间戳的消息追加到 %LOCALAPPDATA%\NiceDockCad\Logs\qlook_diag.log。</summary>
        private static readonly object _qlDiagLock = new object();
        private static void QlDiag(string msg)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NiceDockCad", "Logs");
                Directory.CreateDirectory(dir);
                lock (_qlDiagLock)
                    File.AppendAllText(Path.Combine(dir, "qlook_diag.log"), $"[{DateTime.Now:HH:mm:ss.fff}] {msg}\n");
            }
            catch { /* 诊断失败不应影响正常逻辑 */ }
        }

        /// <summary>
        /// 判断当前是否处于「本应用可响应快捷键」的上下文（Popup 打开且用户正与之交互）。
        /// 关键：WPF Popup 为 WS_EX_NOACTIVATE，点击它不会成为 Win32 前台/物理焦点窗口，
        /// 若用 GetForegroundWindow/GetFocus 判定会恒为 false，导致低层钩子从不命中（空格预览失效）。
        /// 因此首选 WPF 自身的逻辑键盘焦点 <see cref="UIElement.IsKeyboardFocusWithin"/>，
        /// 它对 NOACTIVATE 浮层同样有效；原 Win32 判定仅作为后备。
        /// </summary>
        private bool IsOurWindowForeground()
        {
            // 首选：WPF 逻辑键盘焦点是否落在 iconpage 内（对 NOACTIVATE Popup 有效）
            bool kbWithin = false;
            try { kbWithin = RootBorder.IsKeyboardFocusWithin; } catch { }
            if (kbWithin) return true;

            // 后备：传统 Win32 前台/焦点判定（兼容非浮层场景）
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero && GetWindowProcessId(fg) == _currentProcessId)
                return true;
            IntPtr focused = GetFocus();
            if (focused != IntPtr.Zero && GetWindowProcessId(focused) == _currentProcessId)
                return true;
            IntPtr popupHwnd = GetPopupHwnd();
            if (popupHwnd != IntPtr.Zero && fg == popupHwnd) return true;
            var main = System.Windows.Application.Current?.MainWindow;
            if (main != null)
            {
                IntPtr mainHwnd = new WindowInteropHelper(main).Handle;
                if (fg == mainHwnd) return true;
            }
            return false;
        }

        /// <summary>获取 Popup 窗口句柄（用于 SetForegroundWindow / 焦点判断）。</summary>
        private IntPtr GetPopupHwnd()
        {
            var src = PresentationSource.FromVisual(RootBorder) as HwndSource;
            return src?.Handle ?? IntPtr.Zero;
        }

        /// <summary>
        /// 全局按键处理（由低层钩子调用）。返回 true 表示已处理并拦截该按键。
        /// 重命名编辑中：Enter=提交 / Escape=取消；其余按键放行给 TextBox 正常输入。
        /// 非编辑中：F2=重命名 / Delete=删除 / Enter=打开 / Escape=取消选中。
        /// </summary>
        private bool HandleGlobalKey(Key key)
        {
            if (_renameBox != null)
            {
                if (key == Key.Enter) { CommitRename(); return true; }
                if (key == Key.Escape) { CancelRename(); return true; }
                // 其它键（含字符、退格、Delete）放行，由 TextBox 正常处理
                return false;
            }

            switch (key)
            {
                case Key.F2:
                    if (_selectedIcon != null) { BeginRenameIcon(_selectedIcon); return true; }
                    return false;
                case Key.Delete:
                    if (_selectedIcon != null) { DeleteSelectedIcon(); return true; }
                    return false;
                case Key.Enter:
                    if (_selectedIcon != null) { OpenSelectedIcon(); return true; }
                    return false;
                case Key.Escape:
                    if (_selectedIcon != null) { DeselectAll(); return true; }
                    return false;
                case Key.Space:
                    // 空格：静默预览（桥接 QuickLook 命名管道）。
                    // 仅当选中「文件系统项」时接管：
                    //   - 始终拦截该按键（return true），阻止聚焦的图标按钮被 Space 误激活（不打开文件），
                    //     同时阻断 QuickLook 自身的全局空格热键，避免「管道指令 + 热键」双触发相互抵消；
                    //   - 用本应用自身状态位 _qlPreviewOpen 管理开/关：
                    //       打开 → 发 Toggle|路径|top（必须用 Toggle：Invoke 会丢弃 options，top 不生效、预览窗不置顶会被弹窗盖住；Toggle 才会真正置顶）；
                    //       关闭 → 发 Close。
                    //   - 若 QuickLook 未运行，管道连接超时失败被静默吞掉 → 无任何副作用、选中保持
                    //     （即「按操作系统默认、不进行任何操作」的回退）。
                    // 钩子能命中本分支的前提是 IsOurWindowForeground() 已能识别「键盘焦点落在本进程」
                    // （WPF Popup 为 WS_EX_NOACTIVATE，不会成为前台窗口，故需改查焦点而非前台句柄）。
                    // 重命名编辑中不会进入此分支（_renameBox 守卫已放行 Space 给 TextBox 正常输入）。
                    if (_selectedIcon != null && _selectedIcon.IsFileSystemItem && !string.IsNullOrEmpty(_selectedIcon.FilePath))
                    {
                        string path = _selectedIcon.FilePath;
                        QlDiag($"钩子命中空格：选中={_selectedIcon.Name}；FilePath={path}；预览态={_qlPreviewOpen}");
                        // 管道连接在后台线程执行，避免未装 QuickLook 时阻塞 UI 线程（Connect 超时约 300ms）。
                        if (_qlPreviewOpen)
                        {
                            System.Threading.Tasks.Task.Run(() => QuickLookPreview(path, false));
                            _qlPreviewOpen = false;
                            EndQlHold(); // 关预览 → 解除「保持弹窗打开」抑制，恢复鼠标离开自动隐藏
                        }
                        else
                        {
                            System.Threading.Tasks.Task.Run(() => QuickLookPreview(path, true));
                            _qlPreviewOpen = true;
                            BeginQlHold(); // 开预览 → 抑制自动隐藏 + 启动 QL 预览窗监视（消失时自动解除）
                        }
                        return true;
                    }
                    QlDiag($"钩子命中空格：但条件不满足（selected={( _selectedIcon == null ? "null" : _selectedIcon.Name )}；fs={_selectedIcon?.IsFileSystemItem}；pathEmpty={string.IsNullOrEmpty(_selectedIcon?.FilePath)}）→ 不发送");
                    return false;
                default:
                    return false;
            }
        }

        // ★ 「QuickLook 空格预览桥接」已移至 UI/IconPage.QuickLook.cs（partial class 分部）

        /// <summary>将 Popup 窗口置为前台，确保 WPF Keyboard.Focus 能成功（输入/焦点相关操作前调用）。</summary>
        private void ActivatePopup()
        {
            try
            {
                IntPtr hwnd = GetPopupHwnd();
                if (hwnd != IntPtr.Zero)
                    SetForegroundWindow(hwnd);
            }
            catch { /* 置顶失败不应影响其它逻辑 */ }
        }
        #endregion
    }
}
