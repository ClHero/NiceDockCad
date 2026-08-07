using System;
using System.Windows;
using System.Windows.Interop;
using NiceDockCad.Core.Helpers;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 全局热键服务：基于 Win32 <see cref="NativeMethods.RegisterHotKey"/> 实现进程级全局快捷键，
    /// 通过主窗口句柄的 WndProc（WM_HOTKEY = 0x0312）派发回调。
    ///
    /// 设计要点：
    /// 1. 全局性 —— 即使主窗口被 Hide() 隐藏（仍在视觉树、句柄有效），仍能在任意前台程序下捕获按键。
    /// 2. 低冲突 —— 典型做法是要求修饰键（Win/Ctrl/Alt/Shift），避免单键全局热键与其他软件撞车。
    /// 3. 可重注册 —— 调用 <see cref="Register"/> 时会先注销旧组合，便于设置里动态改键后立即生效。
    /// </summary>
    public sealed class GlobalHotkeyService : IDisposable
    {
        private const int WmHotkey = 0x0312;
        private const int HotkeyIdMainToggle = 1;

        private IntPtr _hWnd;
        private bool _attached;
        private bool _registered;

        /// <summary>
        /// 热键被按下时触发（在 UI 线程的 WndProc 中调用）。
        /// </summary>
        public Action? HotkeyPressed { get; set; }

        /// <summary>
        /// 将本服务挂接到窗口的消息循环中。若窗口句柄尚未就绪则等待 SourceInitialized。
        /// </summary>
        public void Attach(Window window)
        {
            if (_attached) return;

            var source = HwndSource.FromVisual(window) as HwndSource;
            if (source == null)
            {
                // 句柄尚未创建：延迟到 SourceInitialized 再挂接
                window.SourceInitialized += (_, _) => Attach(window);
                return;
            }

            _hWnd = source.Handle;
            source.AddHook(WndProc);
            _attached = true;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotkey && wParam.ToInt32() == HotkeyIdMainToggle)
            {
                HotkeyPressed?.Invoke();
                handled = true;
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// 注册（或重注册）全局热键。
        /// </summary>
        /// <param name="modifiers">修饰键掩码，使用 <see cref="HotkeyHelper"/> 中的 MOD_* 常量。</param>
        /// <param name="virtualKey">虚拟键码（VK_*），可用 <see cref="System.Windows.Input.KeyInterop.VirtualKeyFromKey"/> 转换。</param>
        /// <returns>注册是否成功；若被其它程序占用则返回 false。</returns>
        public bool Register(int modifiers, int virtualKey)
        {
            if (_hWnd == IntPtr.Zero) return false;

            // 已注册时先注销旧组合，确保改键后无残留
            if (_registered)
            {
                NativeMethods.UnregisterHotKey(_hWnd, HotkeyIdMainToggle);
                _registered = false;
            }

            if (NativeMethods.RegisterHotKey(_hWnd, HotkeyIdMainToggle, modifiers, virtualKey))
            {
                _registered = true;
                return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (_registered && _hWnd != IntPtr.Zero)
            {
                NativeMethods.UnregisterHotKey(_hWnd, HotkeyIdMainToggle);
                _registered = false;
            }
        }
    }
}
