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
    /// 图标页（继承Popup，实现IDisposable防止内存泄漏）
    /// 固定尺寸6×6视口网格布局，内容超出可滚动（滚动条完全隐藏，仅滚轮操作）
    /// 骨架屏机制：IsOpen=true 后立即显示黑框+加载中，图标异步加载后立即刷新
    /// 图标尺寸锁定：每个Button固定宽高，从顶部开始逐行紧凑排列
    /// </summary>
    public partial class IconPage : Popup, IDisposable
    {
        #region 固定网格常量
        private const int GridRows = 6;
        private const int GridColumns = 6;
        private const int ItemBaseSize = 80;
        private const int HeaderAreaHeight = 34;
        private const int RootPadding = 20;
        private const int DefaultIconSize = 32;
        private const int CloseDelayMs = 50;
        private const int ScreenMargin = 5;
        private const int PopupGap = 20;
        #endregion

        #region 图标交互常量
        /// <summary>图标悬停高亮画刷（轻微半透，模拟桌面图标 hover）</summary>
        private static readonly SolidColorBrush IconHoverBrush =
            new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        /// <summary>图标选中高亮画刷（蓝色半透，模拟桌面图标选中）</summary>
        private static readonly SolidColorBrush IconSelectedBrush =
            new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x78, 0xD7));
        /// <summary>图标选中+悬停高亮画刷</summary>
        private static readonly SolidColorBrush IconSelectedHoverBrush =
            new SolidColorBrush(Color.FromArgb(0x45, 0x00, 0x78, 0xD7));
        /// <summary>图标选中边框画刷</summary>
        private static readonly SolidColorBrush IconSelectedBorderBrush =
            new SolidColorBrush(Color.FromArgb(0x99, 0x00, 0x78, 0xD7));
        #endregion

        #region 公开属性
        public Button OwnerButton { get; }
        public bool IsDisposed { get; private set; }
        #endregion

        #region 私有字段
        private readonly PageMeta _pageMeta;
        private readonly IConfigService _configService;
        private readonly FrameworkElement _targetButton;
        private readonly AppConfig _appConfig;
        private readonly IconExtractService _iconExtractService;
        private DispatcherTimer? _closeDelayTimer;
        private bool _isClosing;
        private bool _isScanning;
        private bool _iconsLoaded;
        /// <summary>上下文菜单打开期间禁止自动关闭（Shell 菜单会阻塞 Dispatcher，MouseLeave 延迟关闭在 TPM 返回后立即触发导致误关）</summary>
        private volatile bool _suppressAutoClose;
        /// <summary>右键菜单关闭后待执行的重命名目标（解决 ContextMenu 关闭抢焦点问题）</summary>
        private CachedIcon? _pendingRenameIcon;

        /// <summary>当前被「剪切」的图标（用于显示虚化视觉，模仿资源管理器）。</summary>
        private CachedIcon? _cutIcon;

        /// <summary>★ 鼠标在当前 Popup 区域内（用 RootBorder 事件跟踪，比 Popup 级 MouseEnter/Leave 更可靠）</summary>
        private volatile bool _popupHasMouse;

        /// <summary>当前选中的图标（单项选择，模拟桌面图标选中行为）</summary>
        private CachedIcon? _selectedIcon;

        /// <summary>QuickLook 预览是否处于打开态（用本应用自身状态位管理开/关，避免 Toggle+选项无法关掉的坑）。</summary>
        private bool _qlPreviewOpen;

        /// <summary>QuickLook 预览开着期间抑制弹窗「鼠标离开自动隐藏」：允许鼠标移到预览窗上滚动/缩放，
        /// 而 iconpage 不因 MouseLeave 消失（否则弹窗一隐藏，Closed 处理会顺手把预览也关掉）。
        /// 由后台监视器盯 QL 预览窗，真正消失（用户在 QL 侧按 Esc/空格关闭）时解除抑制并恢复自动隐藏。</summary>
        private volatile bool _qlHoldOpen;

        /// <summary>QuickLook 持有监视代数：新一轮监视启动时自增，仍在跑的旧轮询循环检测到代数不符即自行退出（免锁防串台）。</summary>
        private volatile int _qlHoldGeneration;

        /// <summary>关闭延迟定时器的Tick事件处理程序（保存引用以便正确取消订阅）</summary>
        private EventHandler? _closeDelayTickHandler;

        private double _scale;
        private double _itemSize;
        private double _iconGridWidth;
        private double _scrollViewerHeight;
        private double _popupWidth;
        private double _popupHeight;

        public Config.PlacementMode IconPlacement { get; set; } = Config.PlacementMode.Top;
        #endregion

        #region Win32 文件拖放（解决 AllowsTransparency=True 的 Popup 不支持 OLE 拖放）
        // AllowsTransparency=True 的 Popup 使用分层窗口（WS_EX_LAYERED），
        // WPF 的 AllowDrop（OLE 拖放）在分层窗口上不生效，导致从桌面/资源管理器拖入文件失败。
        // 解决方案：通过 DragAcceptFiles + WM_DROPFILES 实现 Win32 级别的文件拖放。

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
        private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, IntPtr lpszFile, uint cch);

        [DllImport("shell32.dll")]
        private static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

        [DllImport("shell32.dll")]
        private static extern void DragFinish(IntPtr hDrop);

        private const int WM_DROPFILES = 0x0233;

        private HwndSource? _fileDropHwndSource;

        /// <summary>
        /// 在 Popup 的 HwndSource 上注册 DragAcceptFiles，并挂钩 WM_DROPFILES 消息。
        /// </summary>
        private void SetupFileDropSupport()
        {
            try
            {
                _fileDropHwndSource = PresentationSource.FromVisual(RootBorder) as HwndSource;
                if (_fileDropHwndSource == null)
                {
                    // HwndSource 尚未就绪，延迟重试
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    {
                        var src = PresentationSource.FromVisual(RootBorder) as HwndSource;
                        if (src != null)
                        {
                            _fileDropHwndSource = src;
                            DragAcceptFiles(src.Handle, true);
                            src.AddHook(FileDropWndProc);
                        }
                    }));
                    return;
                }

                DragAcceptFiles(_fileDropHwndSource.Handle, true);
                _fileDropHwndSource.AddHook(FileDropWndProc);
                Debug.WriteLine("[IconPage] Win32 文件拖放已注册");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 注册文件拖放失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 清理 Win32 文件拖放注册。
        /// </summary>
        private void CleanupFileDropSupport()
        {
            try
            {
                if (_fileDropHwndSource != null)
                {
                    DragAcceptFiles(_fileDropHwndSource.Handle, false);
                    _fileDropHwndSource.RemoveHook(FileDropWndProc);
                    _fileDropHwndSource = null;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 清理文件拖放失败：{ex.Message}");
            }
        }

        /// <summary>
        /// WM_DROPFILES 消息处理：从 hDrop 提取文件路径列表，转发给 HandleFilesDropped。
        /// </summary>
        private IntPtr FileDropWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DROPFILES)
            {
                IntPtr hDrop = wParam;
                try
                {
                    var fileList = new List<string>();

                    // 查询文件数量
                    uint count = DragQueryFile(hDrop, 0xFFFFFFFF, IntPtr.Zero, 0);

                    for (uint i = 0; i < count; i++)
                    {
                        // 查询文件路径长度
                        uint len = DragQueryFile(hDrop, i, IntPtr.Zero, 0);
                        // 分配缓冲区（Unicode: 2 bytes/char + null terminator）
                        IntPtr buffer = Marshal.AllocHGlobal((int)(len + 1) * 2);
                        try
                        {
                            DragQueryFile(hDrop, i, buffer, len + 1);
                            string? path = Marshal.PtrToStringUni(buffer, (int)len);
                            if (!string.IsNullOrEmpty(path))
                                fileList.Add(path);
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(buffer);
                        }
                    }

                    if (fileList.Count > 0)
                    {
                        Debug.WriteLine($"[IconPage] WM_DROPFILES 收到 {fileList.Count} 个文件");
                        HandleFilesDropped(fileList.ToArray());
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] WM_DROPFILES 处理失败：{ex.Message}");
                }
                finally
                {
                    DragFinish(hDrop);
                }
                handled = true;
            }
            return IntPtr.Zero;
        }
        #endregion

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

        #region QuickLook 空格预览桥接（命名管道）
        /// <summary>已解析的 QuickLook 管道名缓存；连接失败置 null 以便下次重新探测。</summary>
        private static string? _quickLookPipeNameCache;

        /// <summary>
        /// 解析 QuickLook 的命名管道名。
        /// 优先枚举真实管道（\\.\pipe\ 下以 "QuickLook.App.Pipe." 开头的项），
        /// 以兼容 QuickLook 以 Store/提权方式运行导致 SID 与当前进程不同的情形；
        /// 枚举失败/无匹配再回退到按当前用户 SID 推导（与 QuickLook 源码同公式）。
        /// 注意：探测管道名用「枚举目录」而非 File.Exists（后者会挂死 QuickLook 管道）。
        /// </summary>
        private static string ResolveQuickLookPipeName()
        {
            if (_quickLookPipeNameCache != null) return _quickLookPipeNameCache;
            try
            {
                foreach (var p in Directory.EnumerateFiles(@"\\.\pipe\", "QuickLook.App.Pipe.*"))
                {
                    string? name = Path.GetFileName(p);
                    if (!string.IsNullOrEmpty(name) && name.StartsWith("QuickLook.App.Pipe.", StringComparison.Ordinal))
                    {
                        _quickLookPipeNameCache = name;
                        return name;
                    }
                }
            }
            catch { /* 枚举失败则回退 SID 推导 */ }

            // 回退：按当前进程用户 SID 推导
            string? sid = WindowsIdentity.GetCurrent().User?.Value;
            _quickLookPipeNameCache = "QuickLook.App.Pipe." + (sid ?? string.Empty);
            return _quickLookPipeNameCache;
        }

        /// <summary>
        /// 通过 QuickLook 的命名管道发送预览指令（桥接 QuickLook 自带预览浮层）。
        /// 协议（QuickLook PipeServerManager.cs）：单行 UTF-8，格式 "命令|路径|选项"，\r\n 结尾（WriteLine 自带）。
        /// 关键点：QuickLook 的 Invoke 命令会**丢弃**第三个参数（options），即 Invoke|路径|top 的 top 不生效、
        /// 预览窗不会置顶，会被本应用 Topmost 弹窗盖住（看似「发了却没预览」）。
        /// 只有 Toggle 命令会把 options 传给 InvokePreviewWithOption，并在 cli.Has("top") 时设置
        /// _viewerWindow.Topmost = true。因此「打开」必须用 Toggle|路径|top（而非 Invoke），预览窗才能浮到弹窗之上。
        /// ⚠️ 但该 top 选项仅新版（GitHub master/较新 release）支持：**Microsoft Store 等旧版 QuickLook 不解析它**，
        /// 预览窗仍以普通 z 序打开、被 Topmost 弹窗整窗盖住。故发送成功后还有 TryForceQuickLookTopmost()
        /// 兜底：自行定位 QL 预览窗并 SetWindowPos 强制置顶（版本无关）。
        ///   - open=true  ：发 Toggle|路径|top —— 唤起预览并强制置顶。
        ///   - open=false ：发 Close —— 关闭预览（Close 命令忽略路径与 options，仅关当前预览窗）。
        /// 命令字须为完整命名空间串（"QuickLook.App.PipeMessages.Toggle" / "...Close"）。
        /// 若 QuickLook 未运行（找不到管道/连接超时），静默忽略——不打开文件、保持选中。
        /// </summary>
        private static void QuickLookPreview(string path, bool open)
        {
            string? pipeName = ResolveQuickLookPipeName();
            if (string.IsNullOrEmpty(pipeName)) return;

            // 打开必须用 Toggle（带 top 选项才置顶）；Invoke 会丢弃 options 导致不置顶被遮挡。
            string command = open ? "QuickLook.App.PipeMessages.Toggle" : "QuickLook.App.PipeMessages.Close";
            string options = open ? "top" : string.Empty; // 新版 QL 解析 top 直接置顶；旧版忽略（走下方兜底）
            bool sent = false;
            try
            {
                using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
                {
                    client.Connect(500); // 已运行则立即连上；未运行抛 TimeoutException，快速失败
                    using (var writer = new StreamWriter(client) { AutoFlush = true })
                    {
                        writer.WriteLine($"{command}|{path}|{options}");
                    }
                }
                sent = true;
                QlDiag($"管道发送成功：pipe={pipeName}；msg={command}|{path}|{options}");
            }
            catch (Exception ex)
            {
                _quickLookPipeNameCache = null; // 连接失败，下次按键重新探测（兼容 QuickLook 后启动）
                QlDiag($"管道发送失败：pipe={pipeName}；msg={command}|{path}|{options}；{ex.GetType().Name}: {ex.Message}");
                // QuickLook 未运行或连接失败：静默放弃，空格无任何副作用。
                return;
            }

            // ★ 版本无关兜底：旧版 QuickLook（如 Microsoft Store 版）不解析 top 选项，预览窗不置顶，
            //   会被本应用 Topmost 弹窗整窗盖住（消息送达、预览已弹却完全看不见）。
            //   自行定位 QuickLook 预览窗并 SetWindowPos 强制置顶；SWP_NOACTIVATE 不抢键盘焦点，
            //   本应用的空格开关（低层钩子 + _qlPreviewOpen 状态机）继续生效。新版 QL 已靠 top 置顶，此步幂等无害。
            if (open && sent)
                TryForceQuickLookTopmost();
        }

        /// <summary>
        /// 版本无关兜底：发送 Toggle 后轮询定位 QuickLook 进程的可见预览窗（WPF 顶层窗口，类名前缀 HwndWrapper[），
        /// 用 SetWindowPos(HWND_TOPMOST) 强制置顶——旧版 QuickLook（如 Microsoft Store 版）不解析管道的 top 选项，
        /// 预览窗不置顶会被本应用 Topmost 弹窗整窗盖住（管道消息送达、预览已弹出却完全看不见）。
        /// SWP_NOACTIVATE 保证不抢键盘焦点 → 本应用的空格开关（低层钩子 + _qlPreviewOpen）继续生效。
        /// 找到即置顶并返回；约 3 秒仍无可见窗口则记诊断日志（说明 QL 根本没开窗：路径被过滤/版本问题/插件失败）。
        /// </summary>
        private static void TryForceQuickLookTopmost()
        {
            System.Collections.Generic.List<int> pids = GetQuickLookPids();
            if (pids.Count == 0)
            {
                QlDiag("强制置顶：未找到 QuickLook 进程（管道刚发送成功却无进程？）");
                return;
            }

            // 阶段1：QL 在其 UI 线程异步开窗（管道消息 → BeginInvoke → 插件加载 → Show），
            //        轮询等待其出现；首次加载插件可能较慢，最多约 3 秒（30×100ms）。
            IntPtr hwnd = IntPtr.Zero;
            for (int attempt = 0; attempt < 30 && hwnd == IntPtr.Zero; attempt++)
            {
                System.Threading.Thread.Sleep(100);
                hwnd = FindQuickLookViewWindow(pids);
            }
            if (hwnd == IntPtr.Zero)
            {
                QlDiag("强制置顶：约 3 秒内未发现 QuickLook 可见预览窗（预览可能未被 QL 打开：路径被过滤/版本不支持/插件失败）");
                return;
            }

            GetWindowRect(hwnd, out RECT rc);
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            bool wasTopmost = (exStyle & WS_EX_TOPMOST) != 0;
            ForceQlWindowTopmost(hwnd);
            QlDiag($"强制置顶 QuickLook 预览窗：hwnd=0x{hwnd.ToString("X")}；rect=({rc.Left},{rc.Top})-({rc.Right},{rc.Bottom})；原本已置顶={wasTopmost}");

            // 阶段2：开窗后约 2 秒内每 200ms 重申置顶。只置顶一次会"时灵时不灵"：
            //        QL 显示预览后仍有异步布局/尺寸调整（文本按内容二次排版、图片即开即定型），
            //        其内部 SetWindowPos 或本应用弹窗的激活重排都可能把 QL 窗重新压回弹窗之下——
            //        这正是「txt 预览偶尔被遮挡、图片一直正常」的根因。持续重申保证我们落在最后。
            for (int i = 0; i < 10; i++)
            {
                System.Threading.Thread.Sleep(200);
                IntPtr cur = FindQuickLookViewWindow(pids);
                if (cur == IntPtr.Zero) return; // 预览已关闭
                ForceQlWindowTopmost(cur);
            }
        }

        /// <summary>把 QuickLook 预览窗强制置顶（不激活、不抢焦点、不改位置尺寸）。幂等，可反复调用。</summary>
        private static void ForceQlWindowTopmost(IntPtr hwnd)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        /// <summary>枚举顶层窗口，找属于 QuickLook 进程且可见的 WPF 窗口（类名前缀 HwndWrapper[）。找到返回句柄，否则 IntPtr.Zero。</summary>
        private static IntPtr FindQuickLookViewWindow(System.Collections.Generic.List<int> quickLookPids)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate (IntPtr hWnd, IntPtr lParam)
            {
                GetWindowThreadProcessId(hWnd, out uint pid);
                if (quickLookPids.Contains((int)pid) && IsWindowVisible(hWnd))
                {
                    var sb = new System.Text.StringBuilder(256);
                    GetClassName(hWnd, sb, 256);
                    if (sb.ToString().StartsWith("HwndWrapper[", System.StringComparison.Ordinal))
                    {
                        found = hWnd;
                        return false; // 找到即停止枚举
                    }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>取所有 QuickLook 进程的 Id（进程不存在返回空列表）。</summary>
        private static System.Collections.Generic.List<int> GetQuickLookPids()
        {
            var pids = new System.Collections.Generic.List<int>();
            try
            {
                foreach (var p in WinProcess.GetProcessesByName("QuickLook"))
                {
                    try { pids.Add(p.Id); } catch { }
                }
            }
            catch { }
            return pids;
        }

        /// <summary>
        /// QuickLook 预览打开：抑制弹窗「鼠标离开自动隐藏」（鼠标可自由移到预览窗上滚动/缩放，iconpage 不消失），
        /// 并启动后台监视——当 QL 预览窗真正消失（用户在 QL 侧按 Esc/空格关闭，本应用收不到通知）时，
        /// 自动解除抑制并恢复正常的延迟自动隐藏。阶段1（100ms×30≈3s）等 QL 异步开窗出现；
        /// 阶段2（400ms 轮询）连续 2 次无可见 QL 窗口（≈800ms）才判定关闭——防 QL「关旧窗→开新窗」间隙误判。
        /// </summary>
        private void BeginQlHold()
        {
            _qlHoldOpen = true;
            CancelCloseDelay(); // 若正在延迟关闭倒计时，立即取消（与 MouseEnter 同语义）
            int gen = ++_qlHoldGeneration;

            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    System.Collections.Generic.List<int> pids = GetQuickLookPids();
                    if (pids.Count == 0)
                    {
                        QlDiag("QL持有监视：无 QuickLook 进程 → 解除抑制");
                        ReleaseQlHold(gen);
                        return;
                    }

                    // 阶段1：等待预览窗出现（QL 异步开窗，最多约 3 秒）
                    bool appeared = false;
                    for (int i = 0; i < 30 && gen == _qlHoldGeneration && _qlHoldOpen && !IsDisposed; i++)
                    {
                        if (FindQuickLookViewWindow(pids) != IntPtr.Zero) { appeared = true; break; }
                        await System.Threading.Tasks.Task.Delay(100).ConfigureAwait(false);
                    }
                    if (!appeared)
                    {
                        QlDiag("QL持有监视：约 3 秒未见预览窗（QL 未开窗）→ 解除抑制");
                        ReleaseQlHold(gen);
                        return;
                    }

                    // 阶段2：监视预览窗消失（用户在 QL 侧关闭时本应用无感知，只能轮询）；
                    //        窗口存活期间顺带每轮重申一次置顶——预览开着期间弹窗若被点击/重排
                    //        （topmost 带内后激活者在上），QL 窗会被压回弹窗之下，这里 ≤400ms 内纠正。
                    int goneCount = 0;
                    while (gen == _qlHoldGeneration && _qlHoldOpen && !IsDisposed)
                    {
                        await System.Threading.Tasks.Task.Delay(400).ConfigureAwait(false);
                        if (gen != _qlHoldGeneration || !_qlHoldOpen || IsDisposed) return;
                        IntPtr live = FindQuickLookViewWindow(pids);
                        if (live != IntPtr.Zero)
                        {
                            goneCount = 0;
                            ForceQlWindowTopmost(live); // 持续保证预览浮于弹窗之上
                            continue;
                        }
                        if (++goneCount >= 2)
                        {
                            QlDiag("QL持有监视：预览窗已关闭 → 解除抑制并恢复自动隐藏");
                            ReleaseQlHold(gen);
                            return;
                        }
                    }
                }
                catch { /* 监视异常不影响主流程 */ }
            });
        }

        /// <summary>解除 QL 持有：切回 UI 线程执行 EndQlHold（代数不符说明已有新一轮监视，直接放弃）。</summary>
        private void ReleaseQlHold(int gen)
        {
            if (gen != _qlHoldGeneration) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (gen != _qlHoldGeneration) return;
                EndQlHold();
            });
        }

        /// <summary>结束持有（UI 线程）：解除自动隐藏抑制并使旧监视循环退出；若鼠标已不在弹窗/停靠按钮上，恢复延迟自动隐藏。</summary>
        private void EndQlHold()
        {
            if (!_qlHoldOpen) return;
            _qlHoldOpen = false;
            _qlHoldGeneration++; // 令仍在跑的旧监视循环退出
            if (!_popupHasMouse && !_targetButton.IsMouseOver)
                _ = StartCloseDelay();
        }
        #endregion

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

        #region Win32 文件删除到回收站（SHFileOperation + FOF_ALLOWUNDO）
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        private const uint FO_DELETE = 0x0003;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_SILENT = 0x0004;

        /// <summary>
        /// 将文件/文件夹发送到回收站（与资源管理器 Delete 行为一致）。
        /// </summary>
        private static bool SendToRecycleBin(string path)
        {
            try
            {
                // SHFileOperation 要求路径以双 null 结尾
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = FO_DELETE,
                    pFrom = path + '\0' + '\0',
                    fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT,
                };
                int hr = SHFileOperation(ref op);
                if (hr != 0)
                {
                    Debug.WriteLine($"[IconPage] SHFileOperation 失败，HRESULT=0x{hr:X8}，路径：{path}");
                    return false;
                }
                return !File.Exists(path) && !Directory.Exists(path);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] SendToRecycleBin 异常：{ex.Message}");
                return false;
            }
        }
        #endregion

        #region 构造函数（零延迟：禁止任何IO或耗时操作）
        public IconPage(
            PageMeta pageMeta,
            Button ownerButton,
            FrameworkElement targetButton,
            IConfigService configService,
            AppConfig appConfig,
            LayoutCacheService? layoutCache = null)
        {
            InitializeComponent();

            OwnerButton = ownerButton ?? throw new ArgumentNullException(nameof(ownerButton));
            _pageMeta = pageMeta ?? throw new ArgumentNullException(nameof(pageMeta));
            _targetButton = targetButton ?? throw new ArgumentNullException(nameof(targetButton));
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
            _appConfig = appConfig ?? throw new ArgumentNullException(nameof(appConfig));
            _iconExtractService = new IconExtractService();
            _ = layoutCache;

            // 应用皮肤背景色到弹出页面
            ApplySkinBackground();

            EmptyTip.Text = $"文件夹为空或不存在：{pageMeta.FolderPath}";

            // Popup基础配置
            PlacementTarget = _targetButton;
            Placement = WpfPlacementMode.Absolute;
            StaysOpen = true;
            AllowsTransparency = true;
            PopupAnimation = PopupAnimation.None;

            // 初始偏移到屏幕外，防止在(0,0)闪现；Opened中立即定位到正确位置
            HorizontalOffset = -10000;
            VerticalOffset = -10000;

            // 预计算固定尺寸（含滚动条预留宽度，滚动条Hidden但仍占空间）
            CalculateFixedSize();

            // 关闭延迟定时器
            _closeDelayTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(CloseDelayMs)
            };
            _closeDelayTickHandler = (s, e) =>
            {
                _closeDelayTimer?.Stop();
                IsOpen = false;
            };
            _closeDelayTimer.Tick += _closeDelayTickHandler;

            // 事件绑定（不再使用 Popup 级 MouseEnter/Leave，改用 RootBorder 级以解决 AllowsTransparency 不可靠问题）
            OpenFolderBtn.Click += (s, e) => OpenFolder();
            OrganizeBtn.Click += (s, e) => OrganizeIcons();
            RefreshBtn.Click += async (s, e) =>
            {
                EmptyTip.Visibility = Visibility.Collapsed;
                LoadingTip.Visibility = Visibility.Visible;
                _iconsLoaded = false;
                await RefreshIconsAsync();
            };
            RootBorder.MouseEnter += (s, e) =>
            {
                _popupHasMouse = true;
                CancelCloseDelay();
            };
            RootBorder.MouseLeave += (s, e) =>
            {
                _popupHasMouse = false;
                _ = StartCloseDelay();
            };

            // ★ Canvas 空白区域点击：取消重命名 + 取消图标选中
            IconContainer.MouseLeftButtonDown += (s, e) =>
            {
                // 仅当点击在 Canvas 自身（非子元素）时取消选中
                if (e.OriginalSource == IconContainer)
                    DeselectAll();
            };

            // ★ 空白处右键：弹出页面级右键菜单（图标按钮自身的右键由 btn.MouseRightButtonDown 处理）
            //    使用隧道事件，在到达图标按钮前拦截；若右键落在图标按钮上则放行给图标菜单。
            RootBorder.PreviewMouseRightButtonDown += (s, e) =>
            {
                if (IsInsideIconButton(e.OriginalSource as DependencyObject ?? RootBorder))
                    return; // 落在图标按钮上 → 交给图标自己的右键菜单
                e.Handled = true;
                ShowPageContextMenu();
            };

            // ★ 键盘快捷键：F2 重命名 / Delete 删除 / Enter 打开 / Escape 取消
            RootBorder.PreviewKeyDown += IconPage_PreviewKeyDown;

            // ★ 隧道事件：重命名编辑中点击 TextBox 外部 → 取消重命名（不保存）
            //    替代 LostFocus 自动提交，避免与 ContextMenu 焦点恢复竞态
            RootBorder.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (_renameBox != null)
                {
                    // 点击目标是 TextBox 自身或其子元素 → 不处理（正常编辑）
                    if (e.OriginalSource == _renameBox || _renameBox.IsAncestorOf((DependencyObject)e.OriginalSource))
                        return;
                    // 点击其他位置 → 取消重命名
                    CancelRename();
                }
            };

            // Opened事件：Popup已打开，立即定位+立即开始加载图标（无任何延迟）
            Opened += (s, e) =>
            {
                // 0. 安装全局键盘钩子 + 将 Popup 窗口置为前台，确保 F2 等快捷键可靠
                InstallKeyboardHook();
                ActivatePopup();

                // 1. 同步定位到正确位置（此时按钮尺寸已确定）
                UpdatePosition();

                // 2. 加载/刷新图标
                if (!_iconsLoaded)
                {
                    // 首次打开：显示加载中骨架屏
                    _ = LoadIconsAsync();
                }
                else
                {
                    // 再次打开：先秒开缓存数据，同时后台静默刷新
                    _ = SilentRefreshAsync();
                }

                // 3. ★ 注册 Win32 文件拖放（解决 AllowsTransparency=True 不支持 OLE 拖放）
                SetupFileDropSupport();
            };

            // Closed事件：清理 Win32 文件拖放注册 + 取消重命名 + 卸载键盘钩子
            Closed += (s, e) =>
            {
                UninstallKeyboardHook();
                CleanupFileDropSupport();
                // ★ Popup 关闭时取消正在进行的重命名（不保存）
                if (_renameBox != null)
                    CancelRename();
                // ★ 关闭时清除图标选中态并还原「选中加高」按钮的瞬时视觉（固定高度/ZIndex/ScrollViewer 高度）。
                //    原因：IconPage 仅隐藏不销毁，鼠标移出后再次打开时若文件夹无变化，SilentRefreshAsync 不会重建图标网格，
                //    上一颗被 GrowSelectedButton 加高/置顶的按钮会被原样复用，处于不正常布局态导致该图标不可见，需刷新才重现。
                //    在此复位可保证再次打开是干净状态。
                if (_qlPreviewOpen)
                {
                    // 预览仍开着则先关闭，避免弹窗关闭后预览浮层残留在桌面上
                    string? openPath = _selectedIcon?.FilePath;
                    System.Threading.Tasks.Task.Run(() => QuickLookPreview(openPath ?? string.Empty, false));
                    _qlPreviewOpen = false;
                }
                // 同步解除「QL 预览持有」抑制（弹窗已关，无需恢复延迟关闭），并使旧监视循环退出
                _qlHoldOpen = false;
                _qlHoldGeneration++;
                if (_selectedIcon != null)
                    DeselectAll();
            };

            OwnerButton.Unloaded += (s, e) => Dispose();

            // 应用图标缩放
            UpdateIconSize();

            // 【删除】不再有任何Dispatcher.BeginInvoke延迟预定位代码
            // 构造函数到此结束，IsOpen=true后Opened事件立即执行定位和加载
        }
        #endregion

        #region 皮肤背景
        /// <summary>
        /// 将当前皮肤的背景色应用到弹出页面的 RootBorder，
        /// <summary>
        /// 应用皮肤背景到弹出页面
        /// 使用配置中的不透明度设置
        /// </summary>
        private void ApplySkinBackground()
        {
            var skinService = new SkinService();
            skinService.ApplyPopupBackground(RootBorder, _appConfig);
        }

        /// <summary>
        /// 将皮肤画刷应用到右键菜单：面板背景/边框与对话框一致，文字颜色随皮肤深浅自动取深/浅。
        /// 通过 <see cref="SkinThemeManager"/> 读取 Application 资源，皮肤变化后新弹出的菜单自动跟随。
        /// </summary>
        private static void ApplySkinToContextMenu(ContextMenu menu)
        {
            SkinThemeManager.ApplyToContextMenu(menu);
        }
        #endregion

        #region 固定尺寸计算
        private void CalculateFixedSize()
        {
            _scale = _appConfig.IconScale <= 0 || double.IsNaN(_appConfig.IconScale) || double.IsInfinity(_appConfig.IconScale)
                ? 1.0 : _appConfig.IconScale;
            _itemSize = ItemBaseSize * _scale;

            _iconGridWidth = GridColumns * _itemSize;
            _scrollViewerHeight = GridRows * _itemSize;

            // 始终预留系统垂直滚动条宽度（Hidden模式下滚动条不可见但仍占布局空间）
            double scrollBarWidth = SystemParameters.VerticalScrollBarWidth;

            _popupWidth = RootPadding * 2 + _iconGridWidth + scrollBarWidth;
            _popupHeight = RootPadding * 2 + HeaderAreaHeight + _scrollViewerHeight;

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

        #region 异步图标加载（Opened后立即触发，无延迟）
        private async Task LoadIconsAsync()
        {
            try
            {
                List<CachedIcon> icons;

                if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var cachedIcons))
                {
                    icons = cachedIcons;
                }
                else
                {
                    byte[]? cacheBytes = await _configService.LoadPageCacheAsync(_pageMeta.Id);
                    if (cacheBytes?.Length > 0)
                    {
                        try
                        {
                            using var ms = new MemoryStream(cacheBytes);
                            var deserialized = System.Text.Json.JsonSerializer.Deserialize<List<CachedIcon>>(ms);
                            if (deserialized?.Count > 0)
                            {
                                IconCacheManager.IconData[_pageMeta.Id] = deserialized;
                                icons = deserialized;
                            }
                            else
                            {
                                icons = await ScanIconsBackgroundAsync();
                            }
                        }
                        catch
                        {
                            icons = await ScanIconsBackgroundAsync();
                        }
                    }
                    else
                    {
                        icons = await ScanIconsBackgroundAsync();
                    }
                }

                // 使用Render优先级：图标数据就绪后立即渲染到UI，无延迟
                await Dispatcher.InvokeAsync(() =>
                {
                    RenderIcons(icons);
                    _iconsLoaded = true;
                }, DispatcherPriority.Render);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 加载图标失败: {ex.Message}");
                await Dispatcher.InvokeAsync(() =>
                {
                    LoadingTip.Visibility = Visibility.Collapsed;
                    ShowEmptyTip("加载失败，请点击刷新");
                });
            }
        }

        /// <summary>
        /// 后台静默刷新：不显示加载中，在后台扫描最新数据，有变化才更新UI。
        /// 用于页面再次打开时自动获取最新状态，无需手动点刷新。
        /// </summary>
        private async Task SilentRefreshAsync()
        {
            // 如果没有绑定文件夹，不需要扫描（内置图标不会变）
            if (string.IsNullOrEmpty(_pageMeta.FolderPath) || !Directory.Exists(_pageMeta.FolderPath))
                return;

            if (_isScanning)
                return;

            try
            {
                // ★ 在扫描前捕获旧列表引用（ScanIconsBackgroundAsync 可能替换 IconCacheManager 中的列表，
                // 如果在扫描后读取，currentIcons 和 newIcons 会指向同一列表，hasChanged 永远为 false）
                List<CachedIcon>? oldIcons = null;
                if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var oldCached))
                    oldIcons = oldCached;

                // 后台扫描文件夹
                var newIcons = await ScanIconsBackgroundAsync();

                bool hasChanged = HasIconListChanged(oldIcons, newIcons);

                if (hasChanged)
                {
                    // 恢复布局位置（合并已有布局信息）
                    var savedLayout = IconLayoutStore.Load(_pageMeta.Id);
                    foreach (var icon in newIcons)
                    {
                        string key = icon.FilePath ?? icon.Name;
                        if (savedLayout.TryGetValue(key, out var pos))
                        {
                            icon.GridRow = pos.Row;
                            icon.GridColumn = pos.Col;
                            icon.OrderIndex = pos.Order;
                        }
                        else
                        {
                            icon.GridRow = -1;
                            icon.GridColumn = -1;
                        }
                    }

                    // 更新缓存
                    IconCacheManager.IconData[_pageMeta.Id] = newIcons;

                    // ★ 只保存图标缓存，不在此处 SaveLayout
                    //    因为此时部分图标 GridRow=-1（无布局信息），SaveLayout 会把 -1 写入布局文件
                    //    RenderIcons 内部会完成布局分配并调用 SaveLayout
                    await SaveIconCacheAsync(newIcons);

                    // 在UI线程重新渲染（RenderIcons 内部会分配布局并 SaveLayout）
                    await Dispatcher.InvokeAsync(() =>
                    {
                        RenderIcons(newIcons);
                        Debug.WriteLine($"[IconPage] 静默刷新：数据已更新，共 {newIcons.Count} 个图标。PageId={_pageMeta.Id}");
                    }, DispatcherPriority.Background);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 静默刷新失败（已忽略，不影响使用）：{ex.Message}");
            }
        }

        /// <summary>
        /// 比较两个图标列表是否有变化（数量、文件路径、名称）。
        /// </summary>
        private static bool HasIconListChanged(List<CachedIcon>? oldList, List<CachedIcon> newList)
        {
            if (oldList == null)
                return newList.Count > 0;

            if (oldList.Count != newList.Count)
                return true;

            // 按文件路径排序后比较
            var oldKeys = oldList.Select(i => i.FilePath ?? i.Name).OrderBy(k => k).ToList();
            var newKeys = newList.Select(i => i.FilePath ?? i.Name).OrderBy(k => k).ToList();

            return !oldKeys.SequenceEqual(newKeys, StringComparer.OrdinalIgnoreCase);
        }

        private async Task<List<CachedIcon>> ScanIconsBackgroundAsync()
        {
            if (string.IsNullOrEmpty(_pageMeta.FolderPath) || !Directory.Exists(_pageMeta.FolderPath))
                return new List<CachedIcon>();

            if (_isScanning)
                return new List<CachedIcon>();

            _isScanning = true;
            try
            {
                var icons = await Task.Run(() =>
                {
                    var result = new List<CachedIcon>();

                    // 1. 先扫描子文件夹（只扫描一级，不递归）
                    try
                    {
                        var directories = Directory.GetDirectories(_pageMeta.FolderPath);
                        foreach (var dir in directories)
                        {
                            try
                            {
                                var dirInfo = new DirectoryInfo(dir);
                                // 跳过隐藏文件夹和系统文件夹
                                if (dirInfo.Attributes.HasFlag(FileAttributes.Hidden) ||
                                    dirInfo.Attributes.HasFlag(FileAttributes.System))
                                    continue;

                                // ★ 使用 ShellItemService 创建 IShellItem
                                IntPtr shellItem = ShellItemService.Instance.CreateShellItem(dir);
                                if (shellItem == IntPtr.Zero) continue;

                                string displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                                string fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                                string sortKey = ShellItemService.Instance.GetSortKey(shellItem);

                                if (string.IsNullOrEmpty(displayName))
                                    displayName = dirInfo.Name;

                                result.Add(new CachedIcon
                                {
                                    Name = displayName,
                                    ExePath = string.IsNullOrEmpty(fsPath) ? dir : fsPath,
                                    FilePath = string.IsNullOrEmpty(fsPath) ? dir : fsPath,
                                    ShellItemPtr = shellItem,
                                    SortKey = sortKey
                                });
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"[IconPage] 扫描文件夹失败：{dir}，{ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 扫描文件夹失败：{ex.Message}");
                    }

                    // 2. 再扫描所有类型的文件
                    try
                    {
                        var files = Directory.GetFiles(_pageMeta.FolderPath, "*.*");

                        foreach (var file in files)
                        {
                            try
                            {
                                var fileInfo = new FileInfo(file);
                                // 跳过隐藏文件和系统文件
                                if (fileInfo.Attributes.HasFlag(FileAttributes.Hidden) ||
                                    fileInfo.Attributes.HasFlag(FileAttributes.System))
                                    continue;

                                // ★ 使用 ShellItemService 创建 IShellItem
                                IntPtr shellItem = ShellItemService.Instance.CreateShellItem(file);
                                if (shellItem == IntPtr.Zero) continue;

                                string displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                                string fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                                string sortKey = ShellItemService.Instance.GetSortKey(shellItem);

                                if (string.IsNullOrEmpty(displayName))
                                    displayName = fileInfo.Name;

                                result.Add(new CachedIcon
                                {
                                    Name = displayName,
                                    ExePath = string.IsNullOrEmpty(fsPath) ? file : fsPath,
                                    FilePath = string.IsNullOrEmpty(fsPath) ? file : fsPath,
                                    ShellItemPtr = shellItem,
                                    SortKey = sortKey
                                });
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"[IconPage] 扫描文件失败：{file}，{ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 扫描文件失败：{ex.Message}");
                    }

                    // ★ 按 SortKey 排序（与资源管理器一致）
                    result.Sort((a, b) => string.Compare(a.SortKey, b.SortKey, StringComparison.OrdinalIgnoreCase));

                    return result;
                });

                if (icons.Count > 0)
                {
                    // ★ 释放旧的 ShellItemPtr（如果有的话）
                    if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var oldList))
                    {
                        foreach (var oldIcon in oldList)
                        {
                            if (oldIcon.ShellItemPtr != IntPtr.Zero)
                            {
                                ShellItemService.Instance.ReleaseShellItem(oldIcon.ShellItemPtr);
                            }
                        }
                    }

                    // 更新缓存
                    IconCacheManager.IconData[_pageMeta.Id] = icons;
                }

                return icons;
            }
            finally
            {
                _isScanning = false;
            }
        }

        #region 图标渲染（Canvas 绝对定位 + 布局恢复 + 拖拽集成 + 拖入/拖出）
        /// <summary>
        /// 渲染图标到 Canvas 面板。
        /// </summary>
        private void RenderIcons(List<CachedIcon> icons)
        {
            // ★ 防御：_itemSize 必须为正数，否则所有图标位置都为 0 导致重叠
            if (_itemSize <= 0 || double.IsNaN(_itemSize))
            {
                Debug.WriteLine($"[IconPage] _itemSize 异常({_itemSize})，重新计算");
                CalculateFixedSize();
                if (_itemSize <= 0 || double.IsNaN(_itemSize))
                {
                    Debug.WriteLine("[IconPage] _itemSize 仍异常，使用默认值 80");
                    _itemSize = ItemBaseSize;
                    _scale = 1.0;
                }
            }

            IconContainer.Children.Clear();
            _selectedIcon = null; // 清除选中状态

            if (icons.Count == 0)
            {
                LoadingTip.Visibility = Visibility.Collapsed;
                EmptyTip.Visibility = Visibility.Visible;
                // ★ 保持最小高度，确保空页面也能接收拖放
                IconContainer.Height = GridRows * _itemSize;
                // ★ 确保拖放目标已注册
                AttachDropTargetIfNeeded();
                return;
            }

            // ★ 注册跨页面移动处理器（每个 IconPage 实例注册自己的）
            // handler 仅负责目标端：移动文件 + 更新目标缓存 + 刷��目标页面
            // 源端清理（从列表移除、移除按钮、保存缓存）由 IconDragService 的 BeginInvoke 直接影响
            IconDragService.MoveToOtherPageHandlers[_pageMeta.Id] = async (icon, targetPageId) =>
            {
                await MoveIconToOtherPage(icon, targetPageId);
            };

            var savedLayout = IconLayoutStore.Load(_pageMeta.Id);

            int maxOccupiedIndex = -1;
            var occupiedSlots = new HashSet<(int Row, int Col)>();

            foreach (var icon in icons)
            {
                string key = icon.FilePath ?? icon.Name;
                if (savedLayout.TryGetValue(key, out var pos))
                {
                    // ★ 冲突检测：如果该位置已被其他图标占用，视为无布局，重新分配
                    //    防止布局文件中多个图标在同一位置（数据损坏/竞态导致）
                    if (pos.Row >= 0 && pos.Col >= 0 && pos.Col < GridColumns && occupiedSlots.Add((pos.Row, pos.Col)))
                    {
                        icon.GridRow = pos.Row;
                        icon.GridColumn = pos.Col;
                        icon.OrderIndex = pos.Order;
                        if (pos.Order > maxOccupiedIndex)
                            maxOccupiedIndex = pos.Order;
                    }
                    else
                    {
                        // 位置无效或已被占用 → 重新分配
                        icon.GridRow = -1;
                        icon.GridColumn = -1;
                    }
                }
                else
                {
                    icon.GridRow = -1;
                    icon.GridColumn = -1;
                }
            }

            int nextOrder = maxOccupiedIndex + 1;
            foreach (var icon in icons.Where(i => i.GridRow < 0))
            {
                var (row, col) = FindNextFreeSlot(occupiedSlots);
                icon.GridRow = row;
                icon.GridColumn = col;
                icon.OrderIndex = nextOrder++;
                occupiedSlots.Add((row, col));
            }

            foreach (var icon in icons.OrderBy(i => i.OrderIndex))
            {
                var btn = CreateIconItem(icon);
                double left = icon.GridColumn * _itemSize;
                double top = icon.GridRow * _itemSize;
                Canvas.SetLeft(btn, left);
                Canvas.SetTop(btn, top);
                IconContainer.Children.Add(btn);
            }

            // ★ Canvas 高度至少覆盖 GridRows 行，确保空行也能拖入（否则拖出检测会误判）
            int maxRow = Math.Max(icons.Max(i => i.GridRow), GridRows - 1);
            IconContainer.Height = (maxRow + 1) * _itemSize;

            SaveLayout();

            // ★ 为 Canvas 附加拖入目标行为（允许从桌面/资源管理器拖入文件）
            AttachDropTargetIfNeeded();

            LoadingTip.Visibility = Visibility.Collapsed;
            EmptyTip.Visibility = Visibility.Collapsed;

            // ★ 重新渲染后恢复「剪切」虚化视觉（按钮已重建，需重新应用）
            if (_cutIcon != null)
                ApplyCutVisual(_cutIcon, true);
        }

        /// <summary>
        /// 为 Canvas 附加拖入目标（仅附加一次）。
        /// </summary>
        private bool _dropTargetAttached;
        private void AttachDropTargetIfNeeded()
        {
            if (_dropTargetAttached) return;
            _dropTargetAttached = true;
            IconDragService.AttachDropTarget(IconContainer, HandleFilesDropped);
        }

        /// <summary>
        /// 处理从桌面/资源管理器拖入的文件。
        /// 如果页面尚未绑定文件夹，自动创建并绑定。
        /// 拖入成功后删除源文件（"移入"语义）。
        /// </summary>
        /// <summary>
        /// 处理从桌面/资源管理器拖入的文件。
        /// 如果页面尚未绑定文件夹，自动创建并绑定。
        /// 默认是移动操作。
        /// </summary>
        private void HandleFilesDropped(string[] files)
        {
            HandleFilesDropped(files, isMove: true);
        }

        /// <summary>
        /// 处理从桌面/资源管理器拖入的文件。
        /// 如果页面尚未绑定文件夹，自动创建并绑定。
        /// </summary>
        /// <param name="files">文件路径列表</param>
        /// <param name="isMove">true=移动，false=复制</param>
        private void HandleFilesDropped(string[] files, bool isMove)
        {
            try
            {
                Debug.WriteLine($"[IconPage] HandleFilesDropped 被调用，拖入 {files.Length} 个文件/文件夹");
                foreach (var f in files)
                {
                    Debug.WriteLine($"[IconPage]   - {f}");
                }

                // ★ 确保页面有绑定的文件夹
                string pageFolder = EnsurePageFolder();

                var existingList = IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var list)
                    ? list
                    : new List<CachedIcon>();

                bool addedAny = false;
                foreach (var filePath in files)
                {
                    try
                    {
                        bool isFile = File.Exists(filePath);
                        bool isDir = Directory.Exists(filePath);
                        if (!isFile && !isDir) continue;

                        string destPath;

                        // 先计算目标路径
                        string itemName = Path.GetFileName(filePath.TrimEnd(Path.DirectorySeparatorChar));
                        destPath = Path.Combine(pageFolder, itemName);

                        // ★ 目标已存在（如：同页面内复制粘贴到自身所在文件夹）→ 按 Windows 重名规则生成唯一名称
                        //   文件：name.ext → name (2).ext → name (3).ext ...
                        //   文件夹：name → name (2) → name (3) ...
                        if (File.Exists(destPath) || Directory.Exists(destPath))
                        {
                            destPath = UniqueNameHelper.GetUniquePath(pageFolder, itemName, isDir);
                        }

                        // ★ 先创建 ShellItem（从源路径创建）
                        IntPtr shellItem = ShellItemService.Instance.CreateShellItem(filePath);
                        string displayName = string.Empty;
                        string fsPath = string.Empty;
                        string sortKey = string.Empty;

                        if (shellItem != IntPtr.Zero)
                        {
                            displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                            fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                            sortKey = ShellItemService.Instance.GetSortKey(shellItem);
                        }

                        // ★ 移动或复制文件/文件夹（使用 SHFileOperation，与资源管理器行为一致）
                        bool opSuccess;
                        if (isMove)
                        {
                            opSuccess = ShellItemService.Instance.MoveFile(filePath, destPath, silent: true);
                            Debug.WriteLine($"[IconPage] 文件{(opSuccess ? "已移动" : "移动失败")}：{filePath} → {destPath}");
                        }
                        else
                        {
                            opSuccess = ShellItemService.Instance.CopyFile(filePath, destPath, silent: true);
                            Debug.WriteLine($"[IconPage] 文件{(opSuccess ? "已复制" : "复制失败")}：{filePath} → {destPath}");
                        }

                        if (!opSuccess)
                        {
                            // 操作失败，释放 ShellItem 并跳过
                            if (shellItem != IntPtr.Zero)
                            {
                                ShellItemService.Instance.ReleaseShellItem(shellItem);
                            }
                            continue;
                        }

                        // 移动后，重新创建 ShellItem（因为路径变了）
                        if (shellItem != IntPtr.Zero)
                        {
                            ShellItemService.Instance.ReleaseShellItem(shellItem);
                            shellItem = ShellItemService.Instance.CreateShellItem(destPath);
                            if (shellItem != IntPtr.Zero)
                            {
                                displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                                fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                                sortKey = ShellItemService.Instance.GetSortKey(shellItem);
                            }
                        }

                        // 设置名称和路径
                        if (string.IsNullOrEmpty(displayName))
                        {
                            displayName = Path.GetFileName(destPath.TrimEnd(Path.DirectorySeparatorChar));
                        }
                        if (string.IsNullOrEmpty(fsPath))
                        {
                            fsPath = destPath;
                        }

                        existingList.Add(new CachedIcon
                        {
                            Name = displayName,
                            ExePath = fsPath,
                            FilePath = destPath,    // ★ 使用移动后的路径
                            ShellItemPtr = shellItem,
                            SortKey = sortKey
                        });
                        addedAny = true;
                        Debug.WriteLine($"[IconPage] 拖入成功：{filePath}");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 拖入失败：{filePath}，{ex.Message}");
                    }
                }

                if (addedAny)
                {
                    AppLog.Action(LogCategory.Icon,
                        $"向页面(ID={_pageMeta.Id})拖入新增 {files.Length} 个文件/文件夹");
                    IconCacheManager.IconData[_pageMeta.Id] = existingList;
                    // 重新渲染（会重新分配槽位并保存布局）
                    _ = Dispatcher.InvokeAsync(() => RenderIcons(existingList), DispatcherPriority.Render);
                    // 持久化图标数据
                    _ = SaveIconCacheAsync(existingList);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 拖入处理异常：{ex.Message}");
            }
        }

        /// <summary>
        /// 确保页面有绑定的文件夹。如果 FolderPath 无效，自动创建并更新 page.json。
        /// </summary>
        private string EnsurePageFolder()
        {
            string folderPath = _pageMeta.FolderPath ?? string.Empty;

            // 已有有效文件夹
            if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
                return folderPath;

            // 创建新文件夹
            string pagesRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NiceDockCad", "Pages", _pageMeta.Id);
            Directory.CreateDirectory(pagesRoot);
            Debug.WriteLine($"[IconPage] 为页面 {_pageMeta.Id} 创建文件夹：{pagesRoot}");

            // 更新内存中的 meta
            _pageMeta.FolderPath = pagesRoot;

            // 异步持久化到 page.json
            _ = Task.Run(async () =>
            {
                try
                {
                    await _configService.SavePageMetaAsync(_pageMeta);
                    Debug.WriteLine($"[IconPage] 页面 {_pageMeta.Id} FolderPath 已更新为：{pagesRoot}");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] 保存 FolderPath 失败：{ex.Message}");
                }
            });

            return pagesRoot;
        }

        /// <summary>
        /// 持久化图标缓存到磁盘。
        /// </summary>
        private async Task SaveIconCacheAsync(List<CachedIcon> icons)
        {
            try
            {
                using var cacheMs = new MemoryStream();
                System.Text.Json.JsonSerializer.Serialize(cacheMs, icons);
                await _configService.SavePageCacheAsync(_pageMeta.Id, cacheMs.ToArray());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 保存图标缓存失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 在当前已占用的槽位集合中，找到第一个空闲的栅格位置。
        /// 从左到右、从上到下扫描。
        /// </summary>
        private (int Row, int Col) FindNextFreeSlot(HashSet<(int Row, int Col)> occupied)
        {
            // 扫描到足够大的范围（最多 100 行）
            for (int row = 0; row < 100; row++)
            {
                for (int col = 0; col < GridColumns; col++)
                {
                    if (!occupied.Contains((row, col)))
                        return (row, col);
                }
            }
            return (0, 0);
        }

        /// <summary>
        /// 保存当前图标布局到本地文件（拖拽结束后调用）。
        /// ★ 跳过无效位置（GridRow < 0 或 GridColumn < 0），防止 -1 被写入布局文件导致下次加载时图标重叠。
        /// </summary>
        private void SaveLayout()
        {
            if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var icons))
            {
                // ★ 过滤掉无效位置的图标，只保存有效布局
                var validIcons = icons.Where(i => i.GridRow >= 0 && i.GridColumn >= 0).ToList();
                IconLayoutStore.Save(_pageMeta.Id, validIcons);
            }
        }
        #endregion

        private async Task RefreshIconsAsync()
        {
            RefreshBtn.IsEnabled = false;
            RefreshBtn.Content = "刷新中...";

            try
            {
                // ★ 清除内存缓存，强制重新加载
                IconCacheManager.IconData.TryRemove(_pageMeta.Id, out _);

                // ★ 刷新=重新扫描文件夹（反映实际文件系统状态）
                if (!string.IsNullOrEmpty(_pageMeta.FolderPath) && Directory.Exists(_pageMeta.FolderPath))
                {
                    var icons = await ScanIconsBackgroundAsync();
                    if (icons.Count > 0)
                    {
                        await Dispatcher.InvokeAsync(() => RenderIcons(icons), DispatcherPriority.Render);
                        AppLog.Info(LogCategory.Icon, $"刷新页面(ID={_pageMeta.Id})：扫描到 {icons.Count} 个图标");
                        return;
                    }
                    // 文件夹为空：也清空页面显示
                    IconCacheManager.IconData[_pageMeta.Id] = new List<CachedIcon>();
                    await Dispatcher.InvokeAsync(() => RenderIcons(new List<CachedIcon>()), DispatcherPriority.Render);
                    AppLog.Info(LogCategory.Icon, $"刷新页面(ID={_pageMeta.Id})：文件夹为空");
                    return;
                }

                // ★ 文件夹不可用时，回退到缓存文件恢复
                byte[]? cacheBytes = await _configService.LoadPageCacheAsync(_pageMeta.Id);
                if (cacheBytes?.Length > 0)
                {
                    try
                    {
                        using var ms = new MemoryStream(cacheBytes);
                        var deserialized = System.Text.Json.JsonSerializer.Deserialize<List<CachedIcon>>(ms);
                        if (deserialized?.Count > 0)
                        {
                            IconCacheManager.IconData[_pageMeta.Id] = deserialized;
                            await Dispatcher.InvokeAsync(() => RenderIcons(deserialized), DispatcherPriority.Render);
                            AppLog.Info(LogCategory.Icon, $"刷新页面(ID={_pageMeta.Id})：从缓存恢复 {deserialized.Count} 个图标");
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 缓存文件反序列化失败：{ex.Message}");
                    }
                }

                // ★ 都失败了：渲染空列表
                await Dispatcher.InvokeAsync(() => RenderIcons(new List<CachedIcon>()), DispatcherPriority.Render);
            }
            finally
            {
                RefreshBtn.IsEnabled = true;
                RefreshBtn.Content = "刷新";
            }
        }

        /// <summary>
        /// 打开关联的文件夹。
        /// 如果没有关联的文件夹，提示用户添加文件夹或移入图标将自动创建文件夹。
        /// </summary>
        private void OpenFolder()
        {
            try
            {
                string folderPath = _pageMeta.FolderPath ?? string.Empty;

                if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
                {
                    // 有关联的文件夹：在资源管理器中打开
                    WinProcess.Start(new ProcessStartInfo
                    {
                        FileName = folderPath,
                        UseShellExecute = true
                    });
                    Debug.WriteLine($"[IconPage] 打开文件夹：{folderPath}");
                    AppLog.Action(LogCategory.Icon, $"打开页面文件夹(ID={_pageMeta.Id})｜{folderPath}");
                }
                else
                {
                    // 没有关联的文件夹：提示用户
                    ConfirmDialog.Show(
                        "打开文件夹",
                        "当前页面尚未关联文件夹。\n\n" +
                        "您可以：\n" +
                        "1. 选择「修改属性」来设置文件夹路径\n" +
                        "2. 直接将文件/文件夹拖入此页面，系统将自动创建并关联文件夹",
                        showCancel: false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 打开文件夹失败：{ex.Message}");
                ConfirmDialog.Show("打开文件夹", $"打开文件夹失败：{ex.Message}", showCancel: false);

            }
        }

        /// <summary>
        /// 整理图标：去重（按 FilePath/Name 定键）+ 紧凑排列（消除空格）+ 重新保存布局。
        /// </summary>
        private void OrganizeIcons()
        {
            try
            {
                if (!IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var icons) || icons.Count == 0)
                    return;

                // 1. 去重：同 FilePath（或同 Name）只保留一个
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var deduped = new List<CachedIcon>();
                foreach (var icon in icons)
                {
                    string key = icon.FilePath ?? icon.Name;
                    if (seen.Add(key))
                        deduped.Add(icon);
                }
                int removedCount = icons.Count - deduped.Count;

                // 2. 紧凑排列：从左到右、从上到下，逐格填充
                for (int i = 0; i < deduped.Count; i++)
                {
                    deduped[i].GridRow = i / GridColumns;
                    deduped[i].GridColumn = i % GridColumns;
                    deduped[i].OrderIndex = i;
                }

                // 3. 更新内存缓存
                IconCacheManager.IconData[_pageMeta.Id] = deduped;

                // 4. 保存布局和图标缓存
                SaveLayout();
                _ = SaveIconCacheAsync(deduped);

                // 5. 重新渲染
                RenderIcons(deduped);

                AppLog.Action(LogCategory.Icon, $"整理页面(ID={_pageMeta.Id})：去除 {removedCount} 个重复，保留 {deduped.Count} 个图标");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 整理失败：{ex.Message}");
            }
        }
        #endregion

        #region 辅助方法
        private void UpdateIconSize()
        {
            EmptyTip.FontSize = 12 * _scale;
            LoadingTip.FontSize = 14 * _scale;
        }

        /// <summary>
        /// 创建图标名称标签：Foreground 动态引用皮肤前景色（SkinDialogForeground），
        /// 随背景深浅自动取深/浅色文字，不再硬编码白色（避免浅色皮肤下看不清）。
        /// selected=true 时完整显示文件名（不换行不截断）；否则模拟 Windows 桌面图标
        /// 按图标格尺寸换行（约两行），显示长度随图标大小变化。
        /// </summary>
        private TextBlock CreateIconNameLabel(string text, bool selected)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 12 * _scale,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0),
            };
            ConfigureNameLabel(label, selected);
            // 资源引用（DynamicResource 语义）：皮肤/全局颜色变化时文字颜色自动跟随
            label.SetResourceReference(TextBlock.ForegroundProperty, "SkinDialogForeground");
            return label;
        }

        /// <summary>
        /// 配置名称标签的换行 / 截断 / 最大宽度：
        /// 未选中（默认）→ TextWrapping.Wrap，MaxWidth = 图标格尺寸 - 20（随图标大小变化，约两行），
        ///            模拟 Windows 桌面图标「默认显示两行」的行为。
        /// 选中 → 不换行不截断，MaxWidth 放宽到弹窗内部可用宽度，完整显示文件名。
        /// </summary>
        private void ConfigureNameLabel(TextBlock tb, bool selected)
        {
            if (selected)
            {
                // 选中态：与未选中同样按图标格宽度换行（不再压成一行），
                // 且不限制行数 → 完整显示文件名（按钮固定高度会在 SelectIcon 中同步放开）。
                tb.TextWrapping = TextWrapping.Wrap;
                tb.TextTrimming = TextTrimming.None;
                tb.MaxWidth = _itemSize - 20;
                tb.MaxHeight = double.PositiveInfinity;
            }
            else
            {
                // 未选中：模拟 Windows 桌面图标，按图标格宽度换行（约两行），长度随图标尺寸变化
                tb.TextWrapping = TextWrapping.Wrap;
                tb.TextTrimming = TextTrimming.None;
                tb.MaxWidth = _itemSize - 20;
                // 限制最多约两行，避免超长名称撑乱网格（与桌面两行后重叠行为一致）
                tb.MaxHeight = (12 * _scale) * 2 + 6;
            }
        }

        /// <summary>
        /// 根据选中状态切换图标名称标签的显示模式（未选中两行换行 / 选中完整显示）。
        /// 标签为 TextBox（重命名中）时跳过。
        /// </summary>
        private void UpdateNameLabelMode(Button btn, bool selected)
        {
            if (btn?.Content is not StackPanel panel) return;
            if (panel.Children.Count < 2) return;
            if (panel.Children[1] is TextBlock tb)
                ConfigureNameLabel(tb, selected);
        }

        /// <summary>
        /// 选中图标框时调用：把按钮设为自适应高度（随文件名行数增高），
        /// 并用 ZIndex 置顶，使其向下延展时临时遮挡下方图标（不改变图标本身的 Y 坐标）。
        /// 同时让承载网格的 ScrollViewer 不裁切、并临时调高以容纳增高的按钮。
        /// </summary>
        private void GrowSelectedButton(Button btn)
        {
            // 记录 ScrollViewer 原高度，供取消选中时还原（不改动整个弹窗边框）
            if (!_svHeightBeforeGrow.HasValue)
                _svHeightBeforeGrow = IconScrollViewer.Height;

            // 按钮改为自适应高度：图标顶部锚定不动，标签/编辑框向下延展
            btn.Height = double.NaN;
            // 置顶，确保增高的按钮覆盖其下方图标
            Panel.SetZIndex(btn, 100);

            this.UpdateLayout();
            FitScrollViewerToSelectedButton(btn);
        }

        /// <summary>
        /// 取消选中时调用：还原按钮固定高度、ZIndex，并还原 ScrollViewer 高度。
        /// </summary>
        private void RestoreSelectedButton(Button btn)
        {
            btn.Height = _itemSize - 10;
            Panel.SetZIndex(btn, 0);
            if (_svHeightBeforeGrow.HasValue)
            {
                IconScrollViewer.Height = _svHeightBeforeGrow.Value;
                _svHeightBeforeGrow = null;
            }
        }

        /// <summary>
        /// 让 ScrollViewer 的视口高度足以容纳「增高后的选中按钮」，避免其被裁切。
        /// 按钮顶部（Canvas.Top）保持不变，仅向下伸展，因此只需按按钮底部坐标扩展视口。
        /// </summary>
        private void FitScrollViewerToSelectedButton(Button btn)
        {
            double top = Canvas.GetTop(btn);
            if (double.IsNaN(top)) top = 0;
            double bottom = top + btn.ActualHeight;
            double needed = bottom + 4; // 4px 余量，避免边框/光标贴底
            if (double.IsNaN(IconScrollViewer.Height) || IconScrollViewer.Height < needed)
                IconScrollViewer.Height = needed;
        }

        /// <summary>
        /// 创建系统原生风格的图标按钮。
        /// - 光标：Arrow（非手型，与桌面图标一致）
        /// - 悬停：半透明白色高亮
        /// - 单击：选中（蓝色高亮 + 边框），再次单击/点击空白取消选中
        /// - 双击：打开程序/文件
        /// - 拖拽：鼠标移动超过阈值后启动
        /// </summary>
        private Button CreateIconItem(CachedIcon icon)
        {
            var btn = new Button
            {
                Width = _itemSize - 10,
                Height = _itemSize - 10,
                Margin = new Thickness(5),
                Padding = new Thickness(0),
                // ★ 选中/未选中恒定 1px 边框，仅切换 BorderBrush；避免选中时边框占位导致图标下沉
                BorderThickness = new Thickness(1),
                Background = WinBrush.Transparent,
                BorderBrush = WinBrush.Transparent,
                Cursor = Cursors.Arrow,          // ★ 桌面图标风格：箭头光标
                // ★ 工具提示：显示「名称 / 路径」识别信息，并追加功能性操作提示（来自 HelpContent 单一信息源）
                ToolTip = icon.IsFileSystemItem
                    ? $"{icon.Name}\n{icon.FilePath}\n\n{HelpContent.IconPage.IconHint}"
                    : $"{icon.Name}\n\n{HelpContent.IconPage.IconHint}",
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                // ★ 内容贴顶对齐：图标始终固定在按钮顶部同一位置，标签换行/编辑框增高只向下延展，
                //    选中/未选中/编辑三种状态下图标位置完全一致（不跳动）。
                VerticalContentAlignment = VerticalAlignment.Top,
                ClipToBounds = false,             // 允许标签/编辑框向下溢出，不被按钮固定高度裁切
                Focusable = true,                 // ★ 可获取焦点以支持选中视觉
                FocusVisualStyle = null,          // 去除默认焦点虚线框
                Tag = icon,
            };

            // ★ 自定义 ControlTemplate：覆盖 WPF 默认 Button 的 hover/pressed 视觉，
            //    让边框完全由代码控制，避免未选中 hover 时出现系统默认边框。
            var borderFactory = new FrameworkElementFactory(typeof(Border), "IconButtonBorder");
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
            var contentPresenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            contentPresenterFactory.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(Button.ContentProperty));
            contentPresenterFactory.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(Button.ContentTemplateProperty));
            contentPresenterFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Button.HorizontalContentAlignmentProperty));
            contentPresenterFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, new TemplateBindingExtension(Button.VerticalContentAlignmentProperty));
            borderFactory.AppendChild(contentPresenterFactory);
            btn.Template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };

            // ★ 使用 ShellItemService 获取图标（直接传路径，稳定可靠，含覆盖层）
            BitmapSource? imageSource = null;
            if (!string.IsNullOrEmpty(icon.FilePath))
            {
                imageSource = ShellItemService.Instance.GetIcon(icon.FilePath, (int)(DefaultIconSize * _scale));
            }

            // 如果获取失败，使用占位图标
            if (imageSource == null)
            {
                var placeholderBytes = IconExtractService.GeneratePlaceholderIcon((int)(DefaultIconSize * _scale));
                using (var ms = new MemoryStream(placeholderBytes))
                {
                    var placeholderImage = new BitmapImage();
                    placeholderImage.BeginInit();
                    placeholderImage.CacheOption = BitmapCacheOption.OnLoad;
                    placeholderImage.StreamSource = ms;
                    placeholderImage.EndInit();
                    placeholderImage.Freeze();
                    imageSource = placeholderImage;
                }
            }

            // ★ 计算图标顶部偏移，使其与「未选中时垂直居中」的原始视觉位置一致，
            //    同时保证任何状态下图标都锚定在该固定位置（标签换行不影响图标 Y）。
            //    因边框恒定 1px，这里额外 -1 补偿，确保选中/未选中图标位置完全一致（不再下沉）。
            double btnH = _itemSize - 10;
            double iconH = DefaultIconSize * _scale;
            double labelH2 = (12 * _scale) * 2 + 6; // 与未选中标签 MaxHeight（两行）一致
            double iconTopMargin = Math.Max(0, (btnH - iconH - 2 - labelH2) / 2 - 1);

            btn.Content = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new WinImage
                    {
                        Source = imageSource,
                        Width = DefaultIconSize * _scale,
                        Height = DefaultIconSize * _scale,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, iconTopMargin, 0, 0)
                    },
                    CreateIconNameLabel(icon.Name, _selectedIcon == icon)
                }
            };

            // ── 悬停高亮（不干扰选中状态） ──
            btn.MouseEnter += (s, e) =>
            {
                if (icon.IsDragging) return;
                if (_selectedIcon == icon)
                {
                    btn.Background = IconSelectedHoverBrush;
                    btn.BorderBrush = IconSelectedBorderBrush;
                    btn.BorderThickness = new Thickness(1);
                }
                else
                {
                    btn.Background = IconHoverBrush;
                }
            };
            btn.MouseLeave += (s, e) =>
            {
                if (icon.IsDragging) return;
                if (_selectedIcon == icon)
                    ApplySelectedVisual(btn);
                else
                    ApplyNormalVisual(btn);
            };

            // ── 单击：选中 ──
            btn.Click += (s, e) =>
            {
                if (icon.IsDragging) return;
                // ★ 编辑框内点击不应切换选中/取消选中，避免中断重命名
                if (_renameBox != null && _renameBox.IsAncestorOf((DependencyObject)e.OriginalSource))
                    return;
                SelectIcon(icon);
            };

            // ── 双击：打开 ──
            btn.MouseDoubleClick += (s, e) =>
            {
                if (icon.IsDragging) return;
                // ★ 编辑框内双击用于选中文本，不应打开应用
                if (_renameBox != null) return;
                e.Handled = true;
                try
                {
                    // ★ 使用 ShellItemService.OpenItem（ShellExecuteEx），确保 UWP 应用、特殊文件夹等能正确打开
                    string path = icon.FilePath ?? icon.ExePath;
                    if (!string.IsNullOrEmpty(path))
                    {
                        AppLog.Action(LogCategory.Icon, $"打开图标「{icon.Name}」｜页面(ID={_pageMeta.Id})");
                        ShellItemService.Instance.OpenItem(path);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] 双击打开失败：{ex.Message}");
                }
                IsOpen = false;
            };

            // ── 右键：Shell 系统菜单 / WPF 回退菜单 ──
            btn.MouseRightButtonDown += (s, e) =>
            {
                if (icon.IsDragging) return;
                e.Handled = true;
                // ★ 选中在 ShowItemContextMenu 内部统一处理（避免重复 SelectIcon 触发 toggle 清空 _selectedIcon）
                ShowItemContextMenu(btn, icon);
            };

            // ── 附加拖拽行为 ──
            AttachDragBehavior(btn, icon);

            return btn;
        }

        /// <summary>
        /// 选中图标（单项选择模式）。
        /// </summary>
        private void SelectIcon(CachedIcon icon)
        {
            // ★ 编辑中点击其他图标：先取消重命名（不保存），再继续处理选中。
            //    编辑框现在位于独立 Popup，点击编辑框内部不会走到这里。
            if (_renameBox != null)
                CancelRename();

            // 如果点击已选中的图标，取消选中（toggle 行为）
            if (_selectedIcon == icon)
            {
                DeselectAll();
                return;
            }

            // 切换选中到另一个图标时：若 QuickLook 预览正开着，先关闭它（避免停留在旧文件预览上）
            if (_qlPreviewOpen)
            {
                string? prevPath = _selectedIcon?.FilePath;
                System.Threading.Tasks.Task.Run(() => QuickLookPreview(prevPath ?? string.Empty, false));
                _qlPreviewOpen = false;
            }

            // 取消上一个选中
            if (_selectedIcon != null)
            {
                var prevBtn = FindButtonForIcon(_selectedIcon);
                if (prevBtn != null)
                {
                    ApplyNormalVisual(prevBtn);
                    // 还原为未选中显示模式（两行换行）
                    UpdateNameLabelMode(prevBtn, false);
                    // 还原按钮固定高度与 ZIndex（不再遮挡下方图标）
                    RestoreSelectedButton(prevBtn);
                }
            }

            // 选中新图标
            _selectedIcon = icon;
            var btn = FindButtonForIcon(icon);
            if (btn != null)
            {
                ApplySelectedVisual(btn);
                // 选中态：完整显示文件名（换行、不限制行数）。图标位置由布局固定，不随标签变化跳动。
                UpdateNameLabelMode(btn, true);
                // 按钮自适应加高（图标顶部锚定不动），向下延展时遮挡下方图标，ScrollViewer 不裁切
                GrowSelectedButton(btn);
                // 先置前台窗口，再获取键盘焦点（否则 Popup 失焦时 Keyboard.Focus 静默失败 → F2 失效）
                ActivatePopup();
                btn.Focus();
                Keyboard.Focus(btn);
            }
        }

        /// <summary>
        /// 取消所有选中。
        /// </summary>
        private void DeselectAll()
        {
            // ★ 如果正在重命名，先取消重命名（不保存）
            if (_renameBox != null)
            {
                CancelRename();
            }

            if (_selectedIcon != null)
            {
                var btn = FindButtonForIcon(_selectedIcon);
                if (btn != null)
                {
                    ApplyNormalVisual(btn);
                    // 还原为未选中显示模式（两行换行）
                    UpdateNameLabelMode(btn, false);
                    // 还原按钮固定高度与 ZIndex（不再遮挡下方图标）
                    RestoreSelectedButton(btn);
                }
                _selectedIcon = null;
            }
            // 选中态清除时，同步复位 QuickLook 预览态（Escape / 点击空白 / 取消选中均经此）。
            // 注意：此处只复位状态位，不主动发 Close——若预览仍开着，由 Close 钩子或再次按空格关闭。
            _qlPreviewOpen = false;
        }

        #region 键盘快捷键 + 内联重命名
        /// <summary>当前正在编辑的 TextBox（重命名时非 null）</summary>
        private TextBox? _renameBox;

        /// <summary>
        /// 选中/编辑时，承载图标网格的 ScrollViewer 原高度。
        /// 选中图标框需要加高以完整显示多行文件名时临时调高 ScrollViewer，
        /// 取消选中后还原——整个过程不改动整个 IconPage 弹窗边框。
        /// </summary>
        private double? _svHeightBeforeGrow;

        /// <summary>
        /// 键盘快捷键路由：F2 重命名 / Delete 删除 / Escape 取消。
        /// </summary>
        /// <summary>
        /// 打开当前选中图标（与资源管理器 Enter / 双击行为一致）。
        /// 供 RootBorder.PreviewKeyDown 与全局键盘钩子共用。
        /// </summary>
        private void OpenSelectedIcon()
        {
            if (_selectedIcon == null) return;
            try
            {
                string path = _selectedIcon.FilePath ?? _selectedIcon.ExePath;
                if (!string.IsNullOrEmpty(path))
                {
                    AppLog.Action(LogCategory.Icon, $"打开图标「{_selectedIcon.Name}」｜页面(ID={_pageMeta.Id})");
                    ShellItemService.Instance.OpenItem(path);
                }
                IsOpen = false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] Enter 打开失败：{ex.Message}");
            }
        }

        private void IconPage_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 重命名编辑中：只响应 Enter / Escape（兜底，主路径为全局键盘钩子）
            if (_renameBox != null)
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    CommitRename();
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    CancelRename();
                }
                return;
            }

            if (e.Key == Key.F2 && _selectedIcon != null)
            {
                e.Handled = true;
                BeginRenameIcon(_selectedIcon);
            }
            else if (e.Key == Key.Delete && _selectedIcon != null)
            {
                e.Handled = true;
                DeleteSelectedIcon();
            }
            else if (e.Key == Key.Enter && _selectedIcon != null)
            {
                e.Handled = true;
                OpenSelectedIcon();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DeselectAll();
            }
            // 空格（兜底）：低层钩子已对「文件系统项」接管并拦截（管道发送 Toggle + 阻止按钮打开），
            // 此处仅作防御——若钩子因故未命中（如焦点判定边界），同样阻止聚焦按钮被 Space 误激活。
            else if (e.Key == Key.Space && _selectedIcon != null)
            {
                e.Handled = true;
            }
            // Ctrl + C：复制
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _selectedIcon != null)
            {
                e.Handled = true;
                CopySelectedIcon();
            }
            // Ctrl + X：剪切
            else if (e.Key == Key.X && Keyboard.Modifiers == ModifierKeys.Control && _selectedIcon != null)
            {
                e.Handled = true;
                CutSelectedIcon();
            }
            // Ctrl + V：粘贴
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                PasteFromClipboard();
            }
            // Ctrl + A：全选（当前为单选模式，选中第一个图标）
            else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var icons) && icons.Count > 0)
                {
                    SelectIcon(icons[0]);
                }
            }
        }


        /// <summary>
        /// 对选中图标启动内联重命名（F2）。
        /// 将图标标签的 TextBlock 替换为 TextBox，选中文件名（不含扩展名），与资源管理器一致。
        /// </summary>
        private void BeginRenameIcon(CachedIcon icon)
        {
            if (!icon.IsFileSystemItem || string.IsNullOrEmpty(icon.FilePath))
            {
                Debug.WriteLine("[IconPage] 重命名跳过：非文件系统对象");
                return;
            }
            if (!File.Exists(icon.FilePath) && !Directory.Exists(icon.FilePath))
            {
                Debug.WriteLine($"[IconPage] 重命名跳过：文件不存在 {icon.FilePath}");
                return;
            }

            // 若已有编辑态，先取消（不保存），避免残留
            if (_renameBox != null)
                CancelRename();

            // ★ 确保 _selectedIcon 与当前重命名的图标一致
            //    右键菜单路径中 SelectIcon 的 toggle 逻辑可能把 _selectedIcon 设为 null
            if (_selectedIcon != icon)
            {
                if (_selectedIcon != null)
                {
                    var prevBtn = FindButtonForIcon(_selectedIcon);
                    if (prevBtn != null) ApplyNormalVisual(prevBtn);
                }
                _selectedIcon = icon;
                var selBtn = FindButtonForIcon(icon);
                if (selBtn != null) ApplySelectedVisual(selBtn);
            }

            var btn = FindButtonForIcon(icon);
            if (btn?.Content is not StackPanel panel) return;

            // 找到文本标签（StackPanel 的第二个子元素）
            if (panel.Children.Count < 2 || panel.Children[1] is not TextBlock label) return;

            bool isDirectory = Directory.Exists(icon.FilePath);
            bool isLnk = string.Equals(Path.GetExtension(icon.FilePath), ".lnk", StringComparison.OrdinalIgnoreCase);
            bool isExe = string.Equals(Path.GetExtension(icon.FilePath), ".exe", StringComparison.OrdinalIgnoreCase);

            // ★ .lnk / .exe：隐藏后缀，编辑框只显示主名；提交时自动补回原后缀（不改变文件类型）
            //    其他类型：编辑框显示完整文件名（含原后缀），由用户输入决定是否保留 / 修改后缀
            bool hideExtension = isLnk || isExe;
            string initialText = hideExtension
                ? Path.GetFileNameWithoutExtension(icon.FilePath ?? icon.Name)
                : Path.GetFileName(icon.FilePath ?? icon.Name);

            // 选中范围：.lnk/.exe 与文件夹全选主名/全名；其他文件只选「点之前」的主名（保护后缀）
            int selectLen = initialText.Length;
            if (!hideExtension && !isDirectory)
            {
                int dotIndex = initialText.LastIndexOf('.');
                if (dotIndex > 0)
                    selectLen = dotIndex;
            }

            // 创建编辑 TextBox：与标签同宽换行、不设固定高度 → 随换行行数自由增高
            _renameBox = new TextBox
            {
                Text = initialText,
                FontSize = 12 * _scale,
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
                Foreground = WinBrush.Black,
                BorderBrush = IconSelectedBorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                MaxWidth = _itemSize - 16,
                Margin = new Thickness(0, 2, 0, 0),
                Padding = new Thickness(2, 0, 2, 0),
                Focusable = true,
            };

            // ★ 编辑框直接替换按钮内的 TextBlock 标签（置于按钮 StackPanel 第二子元素）。
            //    按钮在选中时已设为自适应高度（GrowSelectedButton），编辑框换行增高时
            //    按钮随之增高、图标顶部锚定不动，向下延展临时遮挡下方图标——
            //    不再使用独立 Popup（会抢焦点导致 IconPage 失焦消失），也不改动整个弹窗边框。
            int labelIndex = panel.Children.IndexOf(label);
            panel.Children.RemoveAt(labelIndex);
            panel.Children.Insert(labelIndex, _renameBox);

            // 文本变化时重新适配 ScrollViewer 高度，确保输入过程中新增行也完整显示
            _renameBox.TextChanged += (s, e) =>
            {
                this.UpdateLayout();
                FitScrollViewerToSelectedButton(btn);
            };

            // 确保按钮已处于「自适应加高」状态（首次进入编辑时同步一次，幂等：不重复记录基准高度）
            GrowSelectedButton(btn);

            // ★ 直接在 TextBox 上订阅 PreviewKeyDown，确保 Enter/Escape 可靠响应
            _renameBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    CommitRename();
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    CancelRename();
                }
            };

            // ★ 延迟聚焦到下一帧，确保 TextBox 已完全加入视觉树
            //    关键：先 ActivatePopup() 把 Popup 窗口置为前台，否则 Keyboard.Focus 静默失败、无法输入。
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_renameBox == null) return;
                // TextBox 已加入视觉树，重新测量并适配多行高度
                this.UpdateLayout();
                FitScrollViewerToSelectedButton(btn);
                ActivatePopup();
                _renameBox.Focus();
                Keyboard.Focus(_renameBox);
                _renameBox.Select(0, selectLen);

                // ★ 二次确认焦点（Input 优先级重试）
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (_renameBox == null || _renameBox.IsKeyboardFocused) return;
                    ActivatePopup();
                    _renameBox.Focus();
                    Keyboard.Focus(_renameBox);
                    _renameBox.Select(0, selectLen);

                    // ★ 三次确认（Background 优先级最终重试，确保 ContextMenu 清理完毕后仍能获焦）
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        if (_renameBox == null || _renameBox.IsKeyboardFocused) return;
                        ActivatePopup();
                        _renameBox.Focus();
                        Keyboard.Focus(_renameBox);
                        _renameBox.Select(0, selectLen);
                    }));
                }));
            }));

            // ★ 不使用 LostFocus 自动提交！
            //    右键菜单关闭时 WPF 会异步恢复焦点，与 Keyboard.Focus 竞争导致
            //    TextBox 刚获焦就失焦 → LostFocus 触发 → CommitRename 提前执行 →
            //    _renameBox 被置 null 但 TextBox 残留 → F2 失效、无法退出编辑。
            //    改用 RootBorder.PreviewMouseLeftButtonDown 隧道事件统一处理点击外部退出。
        }

        /// <summary>
        /// 提交重命名：在磁盘上重命名文件，更新缓存并重新渲染。
        /// </summary>
        private void CommitRename()
        {
            if (_renameBox == null || _selectedIcon == null) return;

            var box = _renameBox;
            var icon = _selectedIcon;
            _renameBox = null; // 先清空引用，防止 LostFocus 二次触发

            string rawInput = box.Text.Trim();

            // 空名 → 还原为原显示名并直接返回
            if (string.IsNullOrEmpty(rawInput))
            {
                RestoreTextLabel(icon, box, icon.Name);
                return;
            }

            try
            {
                string oldPath = icon.FilePath!;
                string originalExt = Path.GetExtension(oldPath) ?? string.Empty;
            bool isLnk = string.Equals(originalExt, ".lnk", StringComparison.OrdinalIgnoreCase);
            bool isExe = string.Equals(originalExt, ".exe", StringComparison.OrdinalIgnoreCase);
            // ★ .lnk/.exe：编辑框只改主名，提交时补回原后缀 → 文件类型不变；
            //    其他类型：用户输入即所得（带后缀就用后缀，不带就不带后缀）
            bool hideExtension = isLnk || isExe;

            // 防止用户在主名后手动重复输入原后缀（如 "name.lnk" → 仅取 "name"）
            if (hideExtension && rawInput.EndsWith(originalExt, StringComparison.OrdinalIgnoreCase))
                rawInput = rawInput.Substring(0, rawInput.Length - originalExt.Length);

            string newFileName = hideExtension ? rawInput + originalExt : rawInput;
            // 标签显示名：隐藏后缀的类型只显示主名（与编辑框一致）；其他类型按用户输入显示
            string displayName = hideExtension ? rawInput : newFileName;

            // 还原 TextBlock（无论成功失败都要恢复 UI）
            RestoreTextLabel(icon, box, displayName);

            string dir = Path.GetDirectoryName(oldPath)!;
            string newPath = Path.Combine(dir, newFileName);

            // ★ 新旧路径相同（含仅大小写 / 未改动）→ 无需操作
            if (string.Equals(newPath, oldPath, StringComparison.OrdinalIgnoreCase))
                return;

            // 防止覆盖已有文件
            if (File.Exists(newPath) || Directory.Exists(newPath))
            {
                ConfirmDialog.Show("重命名", $"目标名称已存在：\n{newFileName}", showCancel: false);
                return;
            }

            bool isFile = File.Exists(oldPath);
            bool isDir = Directory.Exists(oldPath);

            if (isFile)
                File.Move(oldPath, newPath);
            else if (isDir)
                Directory.Move(oldPath, newPath);
            else
                return;

            // 更新缓存对象
            icon.Name = displayName;
            icon.FilePath = newPath;

            // 快捷方式：ExePath 保持目标不变；普通文件/目录：ExePath 跟随 FilePath
            if (!isLnk)
                icon.ExePath = newPath;

                // 更新 ToolTip
                var btn = FindButtonForIcon(icon);
                if (btn != null)
                    btn.ToolTip = icon.IsFileSystemItem
                        ? $"{icon.Name}\n{icon.FilePath}\n\n{HelpContent.IconPage.IconHint}"
                        : $"{icon.Name}\n\n{HelpContent.IconPage.IconHint}";

                // 持久化
                SaveLayout();
                if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var currentIcons))
                    _ = SaveIconCacheAsync(currentIcons);

                Debug.WriteLine($"[IconPage] 重命名成功：{Path.GetFileName(oldPath)} → {newFileName}");
                AppLog.Action(LogCategory.Icon, $"重命名图标「{Path.GetFileName(oldPath)}」→「{newFileName}」｜页面(ID={_pageMeta.Id})");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 重命名失败：{ex.Message}");
                ConfirmDialog.Show("重命名", $"重命名失败：\n{ex.Message}", showCancel: false);
            }
        }

        /// <summary>
        /// 取消重命名：还原 TextBlock，不修改文件。
        /// </summary>
        private void CancelRename()
        {
            if (_renameBox == null || _selectedIcon == null) return;

            var box = _renameBox;
            var icon = _selectedIcon;
            _renameBox = null;

            RestoreTextLabel(icon, box, icon.Name);
        }

        /// <summary>
        /// 将 TextBox 还原为 TextBlock 标签（编辑框始终位于按钮内，无需关闭独立 Popup）。
        /// </summary>
        private void RestoreTextLabel(CachedIcon icon, TextBox box, string displayText)
        {
            _renameBox = null;

            try
            {
                var btn = FindButtonForIcon(icon);
                // ★ 重命名取消/提交后，按钮内第二子元素可能是 TextBox（编辑态）或旧 TextBlock。
                //    只要结构正确就替换为新的 TextBlock 标签，避免编辑框白底残留。
                if (btn?.Content is StackPanel panel && panel.Children.Count >= 2)
                {
                    int idx = 1;
                    var newLabel = CreateIconNameLabel(displayText, _selectedIcon == icon);
                    panel.Children.RemoveAt(idx);
                    panel.Children.Insert(idx, newLabel);
                }

                // 还原按钮高度/ZIndex：仍选中则保持自适应加高并重新适配；否则还原为固定高度
                if (btn != null)
                {
                    if (_selectedIcon == icon)
                    {
                        btn.Height = double.NaN;
                        Panel.SetZIndex(btn, 100);
                        this.UpdateLayout();
                        FitScrollViewerToSelectedButton(btn);
                    }
                    else
                    {
                        RestoreSelectedButton(btn);
                    }
                }

                // 重新聚焦按钮以保持键盘焦点
                var btn2 = FindButtonForIcon(icon);
                btn2?.Focus();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 还原标签失败：{ex.Message}");
            }
        }

        #region 剪切/复制/粘贴

        /// <summary>
        /// 剪切选中的图标（放到剪贴板，效果为移动）
        /// </summary>
        private void CutSelectedIcon()
        {
            if (_selectedIcon == null || string.IsNullOrEmpty(_selectedIcon.FilePath)) return;

            // ★ 先清除上一次「剪切」的虚化（避免多个图标同时虚化）
            ClearCutVisual();

            try
            {
                var dataObject = new DataObject();
                dataObject.SetData(DataFormats.FileDrop, new[] { _selectedIcon.FilePath });

                // 设置 Preferred DropEffect 为 Move（剪切）
                byte[] moveEffect = new byte[] { (byte)DragDropEffects.Move, 0, 0, 0 };
                MemoryStream ms = new MemoryStream(moveEffect);
                dataObject.SetData("Preferred DropEffect", ms);

                Clipboard.SetDataObject(dataObject, true);
                Debug.WriteLine($"[IconPage] 剪切：{_selectedIcon.Name}");
                AppLog.Action(LogCategory.Icon, $"剪切图标「{_selectedIcon.Name}」｜页面(ID={_pageMeta.Id})");

                // ★ 模仿资源管理器：剪切后图标虚化显示
                _cutIcon = _selectedIcon;
                ApplyCutVisual(_cutIcon, true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 剪切失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 复制选中的图标（放到剪贴板，效果为复制）
        /// </summary>
        private void CopySelectedIcon()
        {
            if (_selectedIcon == null || string.IsNullOrEmpty(_selectedIcon.FilePath)) return;

            try
            {
                var dataObject = new DataObject();
                dataObject.SetData(DataFormats.FileDrop, new[] { _selectedIcon.FilePath });

                // 设置 Preferred DropEffect 为 Copy
                byte[] copyEffect = new byte[] { (byte)DragDropEffects.Copy, 0, 0, 0 };
                MemoryStream ms = new MemoryStream(copyEffect);
                dataObject.SetData("Preferred DropEffect", ms);

                Clipboard.SetDataObject(dataObject, true);
                Debug.WriteLine($"[IconPage] 复制：{_selectedIcon.Name}");
                AppLog.Action(LogCategory.Icon, $"复制图标「{_selectedIcon.Name}」｜页面(ID={_pageMeta.Id})");

                // ★ 复制会取消之前的「剪切」虚化（复制不虚化图标）
                ClearCutVisual();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 复制失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 从剪贴板粘贴到当前页面文件夹
        /// </summary>
        private void PasteFromClipboard()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList())
                {
                    Debug.WriteLine("[IconPage] 剪贴板中没有文件");
                    return;
                }

                var files = Clipboard.GetFileDropList();
                if (files == null || files.Count == 0) return;

                string pageFolder = _pageMeta.FolderPath ?? string.Empty;
                if (string.IsNullOrEmpty(pageFolder) || !Directory.Exists(pageFolder))
                {
                    EnsurePageFolder();
                    pageFolder = _pageMeta.FolderPath ?? string.Empty;
                    if (string.IsNullOrEmpty(pageFolder)) return;
                }

                // 检查是剪切还是复制
                DragDropEffects effect = DragDropEffects.Copy; // 默认复制
                try
                {
                    var data = Clipboard.GetData("Preferred DropEffect");
                    if (data is MemoryStream ms)
                    {
                        byte[] buffer = new byte[4];
                        ms.Read(buffer, 0, 4);
                        effect = (DragDropEffects)buffer[0];
                    }
                }
                catch { }

                bool isMove = effect == DragDropEffects.Move;
                Debug.WriteLine($"[IconPage] 粘贴：{files.Count} 个文件，模式：{(isMove ? "移动" : "复制")}");
                AppLog.Action(LogCategory.Icon, $"粘贴{(isMove ? "移动" : "复制")} {files.Count} 个文件到页面(ID={_pageMeta.Id})");

                // 调用 HandleFilesDropped 处理（复用现有逻辑）
                var fileList = new List<string>();
                foreach (string file in files)
                {
                    fileList.Add(file);
                }

                HandleFilesDropped(fileList.ToArray(), isMove);

                // ★ 剪切（移动）粘贴完成后，清除源图标的虚化视觉
                if (isMove)
                    ClearCutVisual();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 粘贴失败：{ex.Message}");
            }
        }

        #endregion

        /// <summary>
        /// 删除当前选中的图标（快捷键 Delete 调用）。内部委托给 DeleteIcon。
        /// </summary>
        private void DeleteSelectedIcon()
        {
            if (_selectedIcon != null)
                DeleteIcon(_selectedIcon);
        }

        /// <summary>
        /// 删除指定图标文件/文件夹（发送到回收站），并更新缓存。
        /// 右键菜单直接传入被右键的图标（闭包捕获），不依赖 _selectedIcon 状态，
        /// 避免 SelectIcon 的 toggle 行为在菜单打开期间清空选中导致删除无效。
        /// </summary>
        private void DeleteIcon(CachedIcon icon)
        {
            if (icon == null) return;

            if (!icon.IsFileSystemItem || string.IsNullOrEmpty(icon.FilePath))
            {
                Debug.WriteLine("[IconPage] 删除跳过：非文件系统对象");
                return;
            }

            // 确认对话框
            bool confirmed = ConfirmDialog.Show(
                "删除确认",
                $"确定要将以下项目发送到回收站吗？\n\n{icon.Name}",
                showCancel: true);

            if (!confirmed) return;

            try
            {
                bool ok = SendToRecycleBin(icon.FilePath);
                if (!ok)
                {
                    // 回收站失败，尝试直接删除
                    if (File.Exists(icon.FilePath))
                        File.Delete(icon.FilePath);
                    else if (Directory.Exists(icon.FilePath))
                        Directory.Delete(icon.FilePath, true);
                }

                // 从缓存中移除
                if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var currentIcons))
                {
                    string iconKey = icon.FilePath ?? icon.Name;
                    for (int i = currentIcons.Count - 1; i >= 0; i--)
                    {
                        string key = currentIcons[i].FilePath ?? currentIcons[i].Name;
                        if (string.Equals(key, iconKey, StringComparison.OrdinalIgnoreCase))
                        {
                            currentIcons.RemoveAt(i);
                            break;
                        }
                    }

                    // 重新排列
                    for (int i = 0; i < currentIcons.Count; i++)
                    {
                        currentIcons[i].GridRow = i / GridColumns;
                        currentIcons[i].GridColumn = i % GridColumns;
                        currentIcons[i].OrderIndex = i;
                    }

                    if (_selectedIcon == icon)
                        _selectedIcon = null;
                    RenderIcons(currentIcons);
                    SaveLayout();
                    _ = SaveIconCacheAsync(currentIcons);

                    Debug.WriteLine($"[IconPage] 删除成功：{icon.Name}，剩余 {currentIcons.Count} 个图标");
                    AppLog.Action(LogCategory.Icon, $"删除图标到回收站「{icon.Name}」｜页面(ID={_pageMeta.Id})｜剩余 {currentIcons.Count} 个");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 删除失败：{ex.Message}");
                ConfirmDialog.Show("删除", $"删除失败：\n{ex.Message}", showCancel: false);
            }
        }
        #endregion

        /// <summary>
        /// 应用选中视觉（蓝色半透背景 + 细边框）。
        /// </summary>
        private static void ApplySelectedVisual(Button btn)
        {
            btn.Background = IconSelectedBrush;
            btn.BorderBrush = IconSelectedBorderBrush;
            btn.BorderThickness = new Thickness(1);
        }

        /// <summary>
        /// 应用普通视觉（透明背景 + 无边框）。
        /// </summary>
        private static void ApplyNormalVisual(Button btn)
        {
            btn.Background = WinBrush.Transparent;
            btn.BorderBrush = WinBrush.Transparent;
            // 边框厚度恒定 1px（创建时设定），此处只切换画刷，避免图标下沉
        }

        /// <summary>
        /// 在 Canvas 子元素中查找指定图标对应的按钮。
        /// </summary>
        private Button? FindButtonForIcon(CachedIcon icon)
        {
            foreach (UIElement child in IconContainer.Children)
            {
                if (child is Button btn && btn.Tag == icon)
                    return btn;
            }
            return null;
        }

        /// <summary>
        /// 为图标按钮附加拖拽行为：鼠标捕获 + RenderTransform 位移 + 槽位吸附 + 持久化 + 拖出到桌面。
        /// </summary>
        private void AttachDragBehavior(Button btn, CachedIcon icon)
        {
            var allIcons = IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var list)
                ? list
                : new List<CachedIcon>();

            var capturedBtn = btn; // ★ 捕获按钮引用（拖出后需从 Canvas 移除）
            IconDragService.AttachDragBehavior(
                btn,
                icon,
                IconContainer,
                _pageMeta.Id,
                _itemSize,
                _itemSize,
                GridColumns,
                allIcons,
                suppressDrag: src => _renameBox != null && (_renameBox == src || _renameBox.IsAncestorOf(src)),
                onDragCompleteSync: () =>
                {
                    // 判断图标是否已从列表中移除（跨页面移动 / 拖出到桌面 = 已移除；页面内排序 = 未移除）
                    if (!allIcons.Contains(icon))
                    {
                        // ★ 图标已被移除：确保内存缓存同步 + 重新排列剩余图标 + 重新渲染
                        // 直接操作 IconCacheManager.IconData，解决 allIcons 与内存缓存引用不一致的问题
                        if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var currentIcons))
                        {
                            // ★ 按键移除（FilePath/Name），而非引用移除
                            // 当 SilentRefreshAsync/ScanIconsBackgroundAsync 替换了列表中的对象时，
                            // currentIcons 中的对象与 icon 不是同一个引用，Remove(icon) 会静默失败，
                            // 导致 RenderIcons 渲染了应被移除的图标 → 幽灵图标
                            string iconKey = icon.FilePath ?? icon.Name;
                            bool removed = false;
                            for (int i = currentIcons.Count - 1; i >= 0; i--)
                            {
                                string key = currentIcons[i].FilePath ?? currentIcons[i].Name;
                                if (string.Equals(key, iconKey, StringComparison.OrdinalIgnoreCase))
                                {
                                    currentIcons.RemoveAt(i);
                                    removed = true;
                                    break; // 只移除一个
                                }
                            }

                            if (removed)
                            {
                                // 重新排列剩余图标（填补空位，从左到右、从上到下）
                                for (int i = 0; i < currentIcons.Count; i++)
                                {
                                    currentIcons[i].GridRow = i / GridColumns;
                                    currentIcons[i].GridColumn = i % GridColumns;
                                    currentIcons[i].OrderIndex = i;
                                }
                            }

                            // 重新渲染所有图标（自动保存布局 + 更新画布高度）
                            RenderIcons(currentIcons);

                            Debug.WriteLine($"[IconPage] 图标已移除并重新整理：{icon.Name}，剩余 {currentIcons.Count} 个图标。PageId={_pageMeta.Id}");
                            AppLog.Action(LogCategory.Icon, $"从页面(ID={_pageMeta.Id})移除图标「{icon.Name}」（拖出/跨页）｜剩余 {currentIcons.Count} 个");
                        }
                    }
                    else
                    {
                        // ★ 页面内拖拽排序：仅保存布局 + 更新画布高度
                        SaveLayout();
                        UpdateCanvasHeight(allIcons);
                        AppLog.Action(LogCategory.Icon, $"页面内拖拽排序图标「{icon.Name}」｜页面(ID={_pageMeta.Id})");
                    }
                },
                onDragCompleteAsync: async () =>
                {
                    // ★ 异步部分：持久化图标缓存到磁盘
                    // 从内存缓存获取最新列表后再保存，确保缓存文件正确
                    if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var currentIcons))
                    {
                        await SaveIconCacheAsync(currentIcons);
                    }
                },
                onDragOut: () => HandleDragOutToDesktop(icon));
        }

        /// <summary>
        /// 拖出到桌面：发起 Shell DragDrop 操作。
        /// 返回 true 表示用户选择了"移动"操作（需要从列表中移除），false 表示取消或复制。
        /// </summary>
        private bool HandleDragOutToDesktop(CachedIcon icon)
        {
            try
            {
                if (!icon.IsFileSystemItem || string.IsNullOrEmpty(icon.FilePath))
                    return false;

                var dataObject = new System.Windows.DataObject();

                // ★ 格式1：CFSTR_SHELLIDLIST（Shell ID List Array）- 系统标准 Shell 拖拽格式
                // 支持文件数量气泡、剪切/粘贴语义等高级拖拽效果
                var shellIdListStream = ShellItemService.Instance.BuildShellIdListArray(new[] { icon.FilePath });
                if (shellIdListStream != null)
                {
                    dataObject.SetData(NativeMethods.CFSTR_SHELLIDLIST, shellIdListStream);
                    Debug.WriteLine("[IconPage] 拖出：已添加 CFSTR_SHELLIDLIST 格式");
                }

                // ★ 格式2：FileDrop - 标准文件拖拽格式（作为回退，确保兼容性）
                dataObject.SetData(DataFormats.FileDrop, new[] { icon.FilePath });

                // 支持 Copy 和 Move 效果
                DragDropEffects effect = DragDrop.DoDragDrop(IconContainer, dataObject,
                    DragDropEffects.Copy | DragDropEffects.Move);

                // Move → 从格子移除（用户拖出到桌面等）
                // Copy → 保留（用户拖到文件夹复制了一份）
                // None → 取消
                return effect == DragDropEffects.Move;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 拖出到桌面失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 拖拽后更新 Canvas 高度（适应新增行）。
        /// </summary>
        private void UpdateCanvasHeight(IList<CachedIcon> icons)
        {
            // ★ 至少保持 GridRows 行高度，确保空行可以拖入
            int maxRow = Math.Max(icons.Any() ? icons.Max(i => i.GridRow) : 0, GridRows - 1);
            IconContainer.Height = (maxRow + 1) * _itemSize;
        }

        /// <summary>
        /// 为格子项弹出上下文菜单。
        /// - 有真实文件路径 → ShellContextMenuService 弹出系统右键菜单（含第三方扩展）
        /// - 无文件路径（内置图标） → WPF ContextMenu 回退
        /// 菜单命令执行后自动刷新页面图标以反映文件系统变化。
        /// </summary>
        private void ShowItemContextMenu(Button btn, CachedIcon icon)
        {
            _suppressAutoClose = true;
            CancelCloseDelay();

            // ★ 右键时自动选中该图标
            SelectIcon(icon);

            // 使用自定义右键菜单
            ShowCustomContextMenu(btn, icon);
        }

        /// <summary>
        /// 自定义右键菜单（核心功能菜单）。
        /// 包含：打开、打开所在文件夹、剪切、复制、粘贴、重命名、删除、属性等常用功能。
        /// ★ 使用 AbsolutePoint 定位 + 主窗口作为 PlacementTarget，确保菜单层级高于 IconPage Popup。
        /// </summary>
        private void ShowCustomContextMenu(Button btn, CachedIcon icon)
        {
            var menu = new ContextMenu();
            bool isFileSystemItem = icon.IsFileSystemItem && !string.IsNullOrEmpty(icon.FilePath) &&
                                    (File.Exists(icon.FilePath) || Directory.Exists(icon.FilePath));

            // 1. 打开
            var openItem = new MenuItem { Header = "打开" };
            ToolTipHelper.Set(openItem, HelpContent.IconPage.IconMenu.Open);
            openItem.Click += (s, e) =>
            {
                try
                {
                    string path = icon.FilePath ?? icon.ExePath;
                    if (!string.IsNullOrEmpty(path))
                    {
                        AppLog.Action(LogCategory.Icon, $"打开图标「{icon.Name}」｜页面(ID={_pageMeta.Id})");
                        ShellItemService.Instance.OpenItem(path);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] 打开文件失败：{ex.Message}");
                }
                IsOpen = false;
            };
            menu.Items.Add(openItem);

            if (isFileSystemItem)
            {
                // 2. 打开所在文件夹
                var openFolderItem = new MenuItem { Header = "打开所在文件夹" };
                ToolTipHelper.Set(openFolderItem, HelpContent.IconPage.IconMenu.OpenFolder);
                openFolderItem.Click += (s, e) =>
                {
                    try
                    {
                        string path = icon.FilePath ?? string.Empty;
                        if (!string.IsNullOrEmpty(path))
                        {
                            // 用 /select, 参数打开所在文件夹并选中文件
                            WinProcess.Start(new ProcessStartInfo
                            {
                                FileName = "explorer.exe",
                                Arguments = $"/select,\"{path}\"",
                                UseShellExecute = true
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 打开所在文件夹失败：{ex.Message}");
                    }
                };
                menu.Items.Add(openFolderItem);

                menu.Items.Add(new Separator());

                // 3. 剪切
                var cutItem = new MenuItem { Header = "剪切" };
                ToolTipHelper.Set(cutItem, HelpContent.IconPage.IconMenu.Cut);
                cutItem.Click += (s, e) => CutSelectedIcon();
                menu.Items.Add(cutItem);

                // 4. 复制
                var copyItem = new MenuItem { Header = "复制" };
                ToolTipHelper.Set(copyItem, HelpContent.IconPage.IconMenu.Copy);
                copyItem.Click += (s, e) => CopySelectedIcon();
                menu.Items.Add(copyItem);

                // 5. 粘贴
                var pasteItem = new MenuItem { Header = "粘贴" };
                ToolTipHelper.Set(pasteItem, HelpContent.IconPage.IconMenu.Paste);
                pasteItem.Click += (s, e) => PasteFromClipboard();
                pasteItem.IsEnabled = Clipboard.ContainsFileDropList();
                menu.Items.Add(pasteItem);

                menu.Items.Add(new Separator());

                // 6. 重命名
                var renameItem = new MenuItem { Header = "重命名(F2)" };
                ToolTipHelper.Set(renameItem, HelpContent.IconPage.IconMenu.Rename);
                renameItem.Click += (s, e) =>
                {
                    // ★ 不直接调用 BeginRenameIcon，因为 ContextMenu 还未关闭，
                    //    关闭时会抢走焦点导致 TextBox 立刻 LostFocus。
                    //    改为设置标记，在 menu.Closed 中延迟执行。
                    _pendingRenameIcon = icon;
                };
                menu.Items.Add(renameItem);

                // 7. 删除
                var deleteItem = new MenuItem { Header = "删除" };
                ToolTipHelper.Set(deleteItem, HelpContent.IconPage.IconMenu.Delete);
                deleteItem.Click += (s, e) => DeleteIcon(icon);
                menu.Items.Add(deleteItem);

                menu.Items.Add(new Separator());

                // 8. 属性
                var propertiesItem = new MenuItem { Header = "属性" };
                ToolTipHelper.Set(propertiesItem, HelpContent.IconPage.IconMenu.Properties);
                propertiesItem.Click += (s, e) =>
                {
                    try
                    {
                        string path = icon.FilePath ?? string.Empty;
                        if (!string.IsNullOrEmpty(path))
                        {
                            // 调用 Shell 显示属性对话框
                            ShellItemService.Instance.ShowProperties(path);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 打开属性失败：{ex.Message}");
                    }
                };
                menu.Items.Add(propertiesItem);
            }

            // 菜单关闭后恢复自动关闭逻辑
            menu.Closed += (s, e) =>
            {
                _suppressAutoClose = false;

                // ★ 如果有待执行的重命名，延迟到菜单完全关闭后执行
                if (_pendingRenameIcon != null)
                {
                    var iconToRename = _pendingRenameIcon;
                    _pendingRenameIcon = null;
                    // ★ 用 Background 优先级确保 ContextMenu 的焦点恢复完全完成后才执行
                    //    Input 优先级可能与 ContextMenu 内部焦点恢复竞争导致 TextBox 无法获焦
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        BeginRenameIcon(iconToRename);
                    }));
                }
                else
                {
                    // ★ 将 Popup 窗口重新置为前台并聚焦，确保 F2 / Delete 等快捷键可用
                    //    （ContextMenu 关闭后焦点常回到桌面，单纯 Focus() 会静默失败）
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    {
                        ActivatePopup();
                        if (_selectedIcon != null)
                        {
                            var selBtn = FindButtonForIcon(_selectedIcon);
                            if (selBtn != null)
                                Keyboard.Focus(selBtn);
                            else
                                Keyboard.Focus(RootBorder);
                        }
                        else
                        {
                            Keyboard.Focus(RootBorder);
                        }
                    }));
                }

                // 如果鼠标不在页面区域，启动延迟关闭
                if (!IsMouseOver && !_targetButton.IsMouseOver)
                {
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
                    {
                        await StartCloseDelay();
                    }));
                }
            };

            // ★ 层级修复：使用 AbsolutePoint 定位 + 主窗口作为 PlacementTarget
            // 避免 AllowsTransparency=True Popup 内 ContextMenu 被遮挡
            try
            {
                var screenPoint = btn.PointToScreen(new WinPoint(0, btn.ActualHeight));
                var mainWindow = System.Windows.Application.Current.MainWindow;
                if (mainWindow != null)
                {
                    menu.PlacementTarget = mainWindow;
                    menu.Placement = WpfPlacementMode.AbsolutePoint;
                    menu.HorizontalOffset = screenPoint.X;
                    menu.VerticalOffset = screenPoint.Y;
                }
            }
            catch
            {
                // 定位失败时回退到默认（鼠标位置）
            }

            ApplySkinToContextMenu(menu);
            menu.IsOpen = true;
        }

        /// <summary>
        /// 页面级右键菜单（在 IconPage 空白处右键弹出）。
        /// 包含：打开文件夹、刷新、整理、粘贴、属性。
        /// 「打开文件夹 / 刷新 / 整理」直接复用顶部按钮的现有事件，不新建事件；
        /// 「属性」打开 EditPageDialog 编辑当前页面。
        /// ★ 同样使用 AbsolutePoint 定位 + 主窗口作为 PlacementTarget，确保层级高于 IconPage Popup。
        /// </summary>
        private void ShowPageContextMenu()
        {
            _suppressAutoClose = true;
            CancelCloseDelay();

            var menu = new ContextMenu();

            // 1. 打开文件夹（触发右上角「打开文件夹」按钮事件）
            var openFolderItem = new MenuItem { Header = "打开文件夹" };
            ToolTipHelper.Set(openFolderItem, HelpContent.IconPage.PageMenu.OpenFolder);
            openFolderItem.Click += (s, e) => OpenFolderBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, OpenFolderBtn));
            menu.Items.Add(openFolderItem);

            // 2. 刷新（触发「刷新」按钮事件）
            var refreshItem = new MenuItem { Header = "刷新" };
            ToolTipHelper.Set(refreshItem, HelpContent.IconPage.PageMenu.Refresh);
            refreshItem.Click += (s, e) => RefreshBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, RefreshBtn));
            menu.Items.Add(refreshItem);

            // 3. 整理
            var organizeItem = new MenuItem { Header = "整理" };
            ToolTipHelper.Set(organizeItem, HelpContent.IconPage.PageMenu.Organize);
            organizeItem.Click += (s, e) => OrganizeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, OrganizeBtn));
            menu.Items.Add(organizeItem);

            // 4. 粘贴
            var pasteItem = new MenuItem { Header = "粘贴" };
            ToolTipHelper.Set(pasteItem, HelpContent.IconPage.PageMenu.Paste);
            pasteItem.Click += (s, e) => PasteFromClipboard();
            pasteItem.IsEnabled = Clipboard.ContainsFileDropList();
            menu.Items.Add(pasteItem);

            menu.Items.Add(new Separator());

            // 5. 属性（打开 EditPageDialog 编辑当前页面）
            var propertiesItem = new MenuItem { Header = "属性" };
            ToolTipHelper.Set(propertiesItem, HelpContent.IconPage.PageMenu.Properties);
            propertiesItem.Click += (s, e) =>
            {
                try
                {
                    var dialog = new EditPageDialog(_pageMeta) { Owner = System.Windows.Application.Current.MainWindow };
                    bool? result = dialog.ShowDialog();
                    if (result == true && dialog.IsConfirmed && dialog.UpdatedPage != null)
                    {
                        // 同步页面元数据（标题/文件夹/图标），并刷新图标反映文件夹变化
                        _pageMeta.Title = dialog.UpdatedPage.Title;
                        _pageMeta.FolderPath = dialog.UpdatedPage.FolderPath;
                        _pageMeta.ButtonIconPath = dialog.UpdatedPage.ButtonIconPath;
                        UpdatePageFolderPath(_pageMeta.FolderPath);
                        _ = RefreshIconsAsync();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] 打开页面属性失败：{ex.Message}");
                }
            };
            menu.Items.Add(propertiesItem);

            // 菜单关闭后恢复自动关闭逻辑并重新置前台
            menu.Closed += (s, e) =>
            {
                _suppressAutoClose = false;
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    ActivatePopup();
                    Keyboard.Focus(RootBorder);
                }));
                if (!IsMouseOver && !_targetButton.IsMouseOver)
                {
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
                    {
                        await StartCloseDelay();
                    }));
                }
            };

            // ★ 层级修复：使用 AbsolutePoint 定位 + 主窗口作为 PlacementTarget
            try
            {
                var pos = Mouse.GetPosition(RootBorder);
                var screenPoint = RootBorder.PointToScreen(new WinPoint(pos.X, pos.Y));
                var mainWindow = System.Windows.Application.Current.MainWindow;
                if (mainWindow != null)
                {
                    menu.PlacementTarget = mainWindow;
                    menu.Placement = WpfPlacementMode.AbsolutePoint;
                    menu.HorizontalOffset = screenPoint.X;
                    menu.VerticalOffset = screenPoint.Y;
                }
            }
            catch
            {
                // 定位失败时回退到默认（鼠标位置）
            }

            ApplySkinToContextMenu(menu);
            menu.IsOpen = true;
        }

        /// <summary>
        /// 判断右键源是否落在某个图标按钮内部（其 Tag 为 CachedIcon）。
        /// 用于区分「点中图标」和「空白区域」，决定弹出图标菜单还是页面菜单。
        /// </summary>
        private static bool IsInsideIconButton(DependencyObject source)
        {
            var d = source;
            while (d != null)
            {
                if (d is Button btn && btn.Tag is CachedIcon)
                    return true;
                d = VisualTreeHelper.GetParent(d);
            }
            return false;
        }

        /// <summary>
        /// 为被「剪切」的图标应用/清除虚化视觉（模仿资源管理器）。
        /// </summary>
        private void ApplyCutVisual(CachedIcon? icon, bool cut)
        {
            if (icon == null) return;
            var btn = FindButtonForIcon(icon);
            if (btn != null)
                btn.Opacity = cut ? 0.4 : 1.0;
        }

        /// <summary>
        /// 清除「剪切」虚化视觉并重置跟踪。
        /// </summary>
        private void ClearCutVisual()
        {
            ApplyCutVisual(_cutIcon, false);
            _cutIcon = null;
        }

        /// <summary>
        /// 跨页面移动图标：将 icon 从当前页面移动到 targetPageId 对应页面。
        /// 如果是文件系统对象，会移动文件到目标页面文件夹。
        /// </summary>
        private async Task MoveIconToOtherPage(CachedIcon icon, string targetPageId)
        {
            try
            {
                Debug.WriteLine($"[IconPage] MoveIconToOtherPage 被调用，图标：{icon.Name}，目标页面：{targetPageId}");
                Debug.WriteLine($"[IconPage]   FilePath: {icon.FilePath}");
                Debug.WriteLine($"[IconPage]   IsFileSystemItem: {icon.IsFileSystemItem}");

                // 同页面：忽略（防止图标重复）
                if (targetPageId == _pageMeta.Id)
                {
                    Debug.WriteLine($"[IconPage] 跨页面移动跳过（同页面）：{targetPageId}");
                    return;
                }
                // 获取目标页面元数据
                var targetMeta = await _configService.LoadPageMetaAsync(targetPageId);
                if (targetMeta == null)
                {
                    Debug.WriteLine($"[IconPage] 跨页面移动失败：目标页面 {targetPageId} 不存在");
                    return;
                }

                // ★ 确保目标页面有绑定的文件夹（否则后续持久化到错误位置）
                string targetFolderPath = targetMeta.FolderPath ?? string.Empty;
                if (string.IsNullOrEmpty(targetFolderPath) || !Directory.Exists(targetFolderPath))
                {
                    string pagesRoot = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "NiceDockCad", "Pages", targetPageId);
                    Directory.CreateDirectory(pagesRoot);
                    targetFolderPath = pagesRoot;
                    targetMeta.FolderPath = pagesRoot;
                    await _configService.SavePageMetaAsync(targetMeta);
                }

                // ★ 如果有实际文件/文件夹，将其移动到目标页面文件夹（使用 SHFileOperation）
                string newFilePath = icon.FilePath ?? string.Empty;
                if (icon.IsFileSystemItem && !string.IsNullOrEmpty(icon.FilePath))
                {
                    bool isFile = File.Exists(icon.FilePath);
                    bool isDir = Directory.Exists(icon.FilePath);

                    if (isFile || isDir)
                    {
                        string itemName = Path.GetFileName(icon.FilePath.TrimEnd(Path.DirectorySeparatorChar));
                        string destPath = Path.Combine(targetFolderPath, itemName);

                        // ★ 目标已存在（跨页面移动到同名文件）→ 按 Windows 重名规则生成唯一名称
                        if (File.Exists(destPath) || Directory.Exists(destPath))
                        {
                            destPath = UniqueNameHelper.GetUniquePath(targetFolderPath, itemName, isDir);
                        }

                        // ★ 使用 SHFileOperation 移动文件（与资源管理器行为一致）
                        bool moveSuccess = ShellItemService.Instance.MoveFile(icon.FilePath, destPath, silent: true);
                        if (moveSuccess)
                        {
                            newFilePath = destPath;
                            Debug.WriteLine($"[IconPage] 跨页面移动文件：{icon.FilePath} → {destPath}");
                        }
                        else
                        {
                            Debug.WriteLine($"[IconPage] 跨页面移动文件失败：{icon.FilePath} → {destPath}");
                        }
                    }
                }

                // 准备目标页面的图标列表
                List<CachedIcon> targetIcons;
                if (!IconCacheManager.IconData.TryGetValue(targetPageId, out var existing))
                {
                    existing = new List<CachedIcon>();
                    IconCacheManager.IconData[targetPageId] = existing;
                }
                targetIcons = existing;

                // 复制图标到目标页面（深拷贝以避免引用问题）
                // ★ 对于普通文件/文件夹，ExePath 和 FilePath 相同，移动后都要更新
                // ★ 对于快捷方式（.lnk），ExePath 是目标路径，移动 .lnk 文件后目标路径不变
                bool isLnk = Path.GetExtension(icon.FilePath ?? string.Empty).Equals(".lnk", StringComparison.OrdinalIgnoreCase);
                string newExePath = isLnk ? icon.ExePath : newFilePath;

                // ★ 为目标页面创建新的 ShellItem（COM 指针不能跨页面直接复用）
                IntPtr newShellItem = IntPtr.Zero;
                string newSortKey = string.Empty;
                if (!string.IsNullOrEmpty(newFilePath))
                {
                    newShellItem = ShellItemService.Instance.CreateShellItem(newFilePath);
                    if (newShellItem != IntPtr.Zero)
                    {
                        newSortKey = ShellItemService.Instance.GetSortKey(newShellItem);
                    }
                }

                var copiedIcon = new CachedIcon
                {
                    Name = icon.Name,
                    ExePath = newExePath,          // ★ 快捷方式保持原目标路径，其他使用新路径
                    FilePath = newFilePath,     // ★ 使用移动后的路径
                    ShellItemPtr = newShellItem,
                    SortKey = newSortKey,
                    GridRow = -1,               // 由目标页面的 RenderIcons 分配槽位
                    GridColumn = -1,
                    OrderIndex = targetIcons.Count,
                };
                targetIcons.Add(copiedIcon);

                // 持久化目标页面图标缓存
                using var cacheMs = new MemoryStream();
                System.Text.Json.JsonSerializer.Serialize(cacheMs, targetIcons);
                await _configService.SavePageCacheAsync(targetPageId, cacheMs.ToArray());

                // 如果目标页面当前打开，刷新其显示
                if (IconCacheManager.PageInstances.TryGetValue(targetPageId, out var targetPage)
                    && targetPage.IsOpen && !targetPage.IsDisposed)
                {
                    await targetPage.Dispatcher.InvokeAsync(() =>
                    {
                        targetPage.RefreshFromCache();
                    }, DispatcherPriority.Render);
                }

                Debug.WriteLine($"[IconPage] 图标 '{icon.Name}' 已移动到页面 '{targetMeta.Title ?? targetPageId}'");
                AppLog.Action(LogCategory.Icon, $"移动图标「{icon.Name}」｜从(ID={_pageMeta.Id})→(ID={targetMeta.Id})");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 跨页面移动异常：{ex.Message}");
            }
        }

        /// <summary>
        /// 从缓存刷新渲染（供跨页面移动后目标页面调用）。
        /// 外部调用时确保已处于 UI 线程。
        /// </summary>
        internal void RefreshFromCache()
        {
            if (IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var icons))
            {
                RenderIcons(icons);
            }
        }

        /// <summary>
        /// ★ 外部更新页面绑定的文件夹路径（当 EnsurePageFolderAsync 创建文件夹后同步）。
        /// 必须 UI 线程调用。
        /// </summary>
        internal void UpdatePageFolderPath(string newPath)
        {
            if (string.IsNullOrEmpty(newPath)) return;
            _pageMeta.FolderPath = newPath;
            Debug.WriteLine($"[IconPage] FolderPath 已同步更新：{newPath}。PageId={_pageMeta.Id}");
        }

        private void ShowEmptyTip(string message)
        {
            EmptyTip.Text = message;
            EmptyTip.Visibility = Visibility.Visible;
            LoadingTip.Visibility = Visibility.Collapsed;
            UpdateIconSize();
        }

        internal void CancelCloseDelay()
        {
            _isClosing = false;
        }

        internal async Task StartCloseDelay()
        {
            // QuickLook 预览开着期间不启动延迟关闭（鼠标正移到预览窗上交互）
            if (_isClosing || IsDisposed || _suppressAutoClose || _qlHoldOpen) return;
            _isClosing = true;
            await Task.Delay(CloseDelayMs);
            if (_isClosing && !_suppressAutoClose && !_qlHoldOpen && !_popupHasMouse && !_targetButton.IsMouseOver)
                IsOpen = false;
            _isClosing = false;
        }
        #endregion

        #region IDisposable
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_isClosing) return;
            _isClosing = true;

            // 终止 QuickLook 持有监视循环（代数自增使后台轮询自行退出）
            _qlHoldOpen = false;
            _qlHoldGeneration++;

            if (disposing)
            {
                Debug.WriteLine($"[IconPage] 开始释放，PageId={_pageMeta?.Id}");

                // ★ 释放所有 ShellItem COM 指针
                if (_pageMeta != null && IconCacheManager.IconData.TryGetValue(_pageMeta.Id, out var icons))
                {
                    foreach (var icon in icons)
                    {
                        if (icon.ShellItemPtr != IntPtr.Zero)
                        {
                            ShellItemService.Instance.ReleaseShellItem(icon.ShellItemPtr);
                            icon.ShellItemPtr = IntPtr.Zero;
                        }
                    }
                }

                // ★ 取消正在进行的重命名编辑（编辑框位于按钮内，无需关闭独立 Popup）
                _renameBox = null;

                // ★ 清理 Win32 文件拖放注册
                CleanupFileDropSupport();

                // ★ 卸载全局键盘钩子
                UninstallKeyboardHook();

                IsOpen = false;

                // 注销跨页面移动处理器
                if (_pageMeta != null)
                    IconDragService.MoveToOtherPageHandlers.TryRemove(_pageMeta.Id, out _);

                if (_closeDelayTimer != null)
                {
                    _closeDelayTimer.Stop();
                    if (_closeDelayTickHandler != null)
                        _closeDelayTimer.Tick -= _closeDelayTickHandler;
                    _closeDelayTimer = null;
                    _closeDelayTickHandler = null;
                }

                IconContainer?.Children.Clear();

                if (_pageMeta != null && IconCacheManager.PageInstances.TryGetValue(_pageMeta.Id, out var cachedPage))
                {
                    if (cachedPage == this)
                        IconCacheManager.PageInstances.TryRemove(_pageMeta.Id, out _);
                }

                Debug.WriteLine($"[IconPage] 释放完成，PageId={_pageMeta?.Id}");
            }
        }

        ~IconPage() => Dispose(false);
        #endregion
    }
}
