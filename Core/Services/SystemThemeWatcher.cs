using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 系统主题监听：用户在 Windows「设置 → 个性化 → 颜色」里切换浅色 / 深色时，
    /// 若本应用处于「跟随系统」模式，立即重新应用主题与皮肤配色。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么需要它</b>：<see cref="AppTheme.System"/> 原先只在启动时读一次注册表，
    /// 用户白天用浅色、晚上系统自动切深色时，本应用不会跟着变 ——
    /// 这正是"别的 dock 工具有、我没有"的那一项能力。</para>
    ///
    /// <para><b>为什么用窗口消息而不是注册表监视器</b>：
    /// <c>RegNotifyChangeKeyValue</c> 需要常驻线程且容易被系统挂起；
    /// 而 Windows 切换主题时会向所有顶层窗口广播 <c>WM_SETTINGCHANGE</c>
    /// （lParam 指向 "ImmersiveColorSet"），这是系统给的标准信号，零额外开销。</para>
    ///
    /// <para><b>必须做去重</b>：<c>WM_SETTINGCHANGE</c> 极其频繁（改分辨率、改语言、
    /// 装软件都可能广播）。这里每次都重读注册表并与上一次比对，
    /// <b>只有浅/深真正翻转时才触发事件</b>，避免把界面资源反复重建拖垮性能。</para>
    /// </remarks>
    public sealed class SystemThemeWatcher : IDisposable
    {
        private HwndSource? _source;
        private bool? _lastIsLight;
        private bool _disposed;

        /// <summary>系统浅色 / 深色发生翻转时触发（参数：当前系统是否为浅色）。</summary>
        public event EventHandler<bool>? SystemThemeChanged;

        /// <summary>
        /// 挂载到指定窗口的消息循环。窗口句柄尚未创建时会在 SourceInitialized 后自动补挂。
        /// </summary>
        public void Attach(Window window)
        {
            if (_disposed || window == null) return;

            // 先记录基线，避免刚挂载就误触发一次
            _lastIsLight = ThemeManager.IsSystemLightTheme();

            if (TryHook(window)) return;

            // 构造函数期间句柄还没建好，等 SourceInitialized 再挂
            void OnSourceInitialized(object? sender, EventArgs e)
            {
                window.SourceInitialized -= OnSourceInitialized;
                TryHook(window);
            }
            window.SourceInitialized += OnSourceInitialized;
        }

        private bool TryHook(Window window)
        {
            try
            {
                _source = PresentationSource.FromVisual(window) as HwndSource;
                if (_source == null)
                {
                    var handle = new WindowInteropHelper(window).Handle;
                    if (handle == IntPtr.Zero) return false;
                    _source = HwndSource.FromHwnd(handle);
                }
                if (_source == null) return false;

                _source.AddHook(WndProc);
                window.Closed += OnWindowClosed;
                Debug.WriteLine("[SystemThemeWatcher] 已挂载系统主题监听");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemThemeWatcher] 挂载失败：{ex.Message}");
                return false;
            }
        }

        private void OnWindowClosed(object? sender, EventArgs e) => Dispose();

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // 只关心这三条：设置变更 / 主题变更 / DWM 配色变更。
            // 其余消息一律放行（handled 保持 false），绝不吞掉别的服务要处理的消息。
            if (msg != NativeMethods.WM_SETTINGCHANGE &&
                msg != NativeMethods.WM_THEMECHANGED &&
                msg != NativeMethods.WM_DWMCOLORIZATIONCOLORCHANGED)
                return IntPtr.Zero;

            try
            {
                bool isLight = ThemeManager.IsSystemLightTheme();
                if (_lastIsLight == isLight) return IntPtr.Zero;   // 浅深没变 → 静默

                _lastIsLight = isLight;
                AppLog.Info(LogCategory.Skin, $"系统主题已切换为{(isLight ? "浅色" : "深色")}");
                Debug.WriteLine($"[SystemThemeWatcher] 系统主题切换 → {(isLight ? "Light" : "Dark")}");

                // 回到 UI 线程再广播：WndProc 里直接改 Application 资源会与布局重算抢锁
                var app = Application.Current;
                if (app != null)
                    app.Dispatcher.BeginInvoke(new Action(() => SystemThemeChanged?.Invoke(this, isLight)));
                else
                    SystemThemeChanged?.Invoke(this, isLight);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemThemeWatcher] 处理系统主题变更异常：{ex.Message}");
            }

            return IntPtr.Zero;
        }

        /// <summary>卸载监听并释放资源。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (_source != null)
                {
                    _source.RemoveHook(WndProc);
                    _source = null;
                }
                SystemThemeChanged = null;
                Debug.WriteLine("[SystemThemeWatcher] 已卸载系统主题监听");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemThemeWatcher] 卸载异常：{ex.Message}");
            }
        }
    }
}
