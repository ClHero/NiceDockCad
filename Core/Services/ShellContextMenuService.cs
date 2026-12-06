using NiceDockCad.Core.Helpers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using static NiceDockCad.Core.Helpers.NativeMethods;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// Windows Shell 经典右键菜单服务（与资源管理器 / 桌面「显示更多选项」同源）。
    ///
    /// 架构：所有 P/Invoke 与可共享的 COM 接口在 Core/Helpers/NativeMethods.cs；
    /// 本文件只负责「取 IContextMenu → QueryContextMenu → 转发菜单消息 → TrackPopupMenuEx → InvokeCommand」。
    ///
    /// 宿主可以是 Window（WindowInteropHelper），也可以是 IconPage 这种 Popup —— 后者不是 Window，
    /// 由调用方用 GetPopupHwnd() 取得 HwndSource 句柄后走 IntPtr 重载。
    ///
    /// ★ 所有公开方法返回 false 表示「原生菜单未能弹出」，调用方应回退到 WPF 菜单，不要把用户晾着。
    /// </summary>
    public static class ShellContextMenuService
    {
        #region 常量

        private const uint TPM_RETURNCMD = 0x0100;
        private const uint TPM_LEFTALIGN = 0x0000;
        private const uint TPM_TOPALIGN = 0x0000;
        // ★ 只允许左键选择菜单项。TPM_RIGHTBUTTON(0x0002) 的语义是「左右键都可选」，
        //   带上它后右键点选项同样会返回命令 ID → InvokeCommand 执行（打开/删除/属性被误触发）。
        //   TPM_LEFTBUTTON 是默认值 0，显式写出以防有人再把 RIGHTBUTTON 加回来。
        private const uint TPM_LEFTBUTTON = 0x0000;

        private const int SW_SHOWNORMAL = 1;

        // ★ SetNameOf 的 uFlags：告诉 Shell「pszName 是完整解析名（含扩展名）」。
        //   传 0（显示名语义）时 Shell 会按「隐藏已知扩展名」规则改写名字：
        //   带后缀输入可能变成 名.txt.txt，不带后缀会被自动补 .txt。
        private const uint SHGDN_FORPARSING = 0x8000;

        private const uint CMF_NORMAL = 0x00000000;
        private const uint CMF_EXPLORE = 0x00000004;
        private const uint CMF_CANRENAME = 0x00000010;

        // ★ GCS_VERBA 在部分 Shell 版本/扩展上返回 E_NOTIMPL，必须同时探测 Unicode 通道。
        //   GCS_VERBW = GCS_VERBA | GCS_UNICODE(0x4)
        private const uint GCS_VERBA = 0x00000000;
        private const uint GCS_VERBW = 0x00000004;

        // GetMenuItemInfo 标志：读命令 ID + Unicode 文本 + 项类型（用于跳过自绘项）
        private const uint MIIM_ID = 0x00000002;
        private const uint MIIM_STRING = 0x00000040;
        private const uint MIIM_FTYPE = 0x00000100;
        private const uint MFT_OWNERDRAW = 0x00000100;
        private const uint MFT_SEPARATOR = 0x00000800;
        private const int MenuTextBufferChars = 256;
        private const int VerbBufferChars = 260;

        private const uint CMIC_MASK_ASYNCOK = 0x00100000;
        private const uint CMIC_MASK_UNICODE = 0x00004000;

        private const int WM_INITMENUPOPUP = 0x0117;
        private const int WM_DRAWITEM = 0x002B;
        private const int WM_MEASUREITEM = 0x002C;
        private const int WM_MENUCHAR = 0x0120;
        private const int WM_MENUSELECT = 0x011F;

        private const int E_NOINTERFACE = unchecked((int)0x80004002);
        private const int E_NOTIMPL = unchecked((int)0x80004001);

        #endregion

        #region COM 接口定义

        /// <summary>IContextMenu — Shell 右键菜单核心接口。</summary>
        [ComImport]
        [Guid("000214E4-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu
        {
            [PreserveSig]
            int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig]
            int InvokeCommand(ref CMINVOKECOMMANDINFO pici);
            // ★ pszName 用裸指针而非 StringBuilder：需要分别按 GCS_VERBA(ANSI) 与
            //   GCS_VERBW(Unicode) 读取同一个缓冲区，自动编组会固定为单一字符集。
            [PreserveSig]
            int GetCommandString(IntPtr idCmd, uint uType, IntPtr pwReserved, IntPtr pszName, uint cchMax);
        }

        /// <summary>IContextMenu2 — 处理自绘菜单项。</summary>
        [ComImport]
        [Guid("000214F4-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu2
        {
            [PreserveSig]
            int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig]
            int InvokeCommand(ref CMINVOKECOMMANDINFO pici);
            [PreserveSig]
            int GetCommandString(IntPtr idCmd, uint uType, IntPtr pwReserved, StringBuilder pszName, uint cchMax);
            [PreserveSig]
            int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        }

        /// <summary>IContextMenu3 — Win7+，Unicode 感知的 HandleMenuMsg2。</summary>
        [ComImport]
        [Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu3
        {
            [PreserveSig]
            int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig]
            int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
            [PreserveSig]
            int GetCommandString(IntPtr idCmd, uint uType, IntPtr pwReserved, StringBuilder pszName, uint cchMax);
            [PreserveSig]
            int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
            [PreserveSig]
            int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CMINVOKECOMMANDINFO
        {
            public uint cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpParameters;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectory;
            public int nShow;
            public uint dwHotKey;
            public IntPtr hIcon;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CMINVOKECOMMANDINFOEX
        {
            public uint cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpParameters;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectory;
            public int nShow;
            public uint dwHotKey;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpTitle;
            public IntPtr lpVerbW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpParametersW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectoryW;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpTitleW;
            public PointL ptInvoke;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PointL
        {
            public int x;
            public int y;
        }

        #endregion

        // ──────────────────── 公开 API ────────────────────

        /// <summary>
        /// 原有 Window 重载：在指定屏幕坐标弹出单个文件的系统右键菜单。
        /// 保留是为了兼容旧调用点；IconPage 这类 Popup 请用 IntPtr 重载。
        /// </summary>
        public static void ShowContextMenu(Window window, string filePath, int screenX, int screenY,
            Action? onRenameIntercept = null)
        {
            if (window == null) throw new ArgumentNullException(nameof(window));
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentNullException(nameof(filePath));
            if (!File.Exists(filePath) && !Directory.Exists(filePath)) return;

            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            ShowContextMenuInternal(hwnd, new[] { filePath }, screenX, screenY, onRenameIntercept);
        }

        /// <summary>弹出菜单后执行指定回调（供旧调用点做 UI 刷新）。</summary>
        public static void ShowContextMenu(Window window, string filePath, int screenX, int screenY,
            Action? onMenuClosed, Action? onRenameIntercept = null)
        {
            ShowContextMenu(window, filePath, screenX, screenY, onRenameIntercept);
            onMenuClosed?.Invoke();
        }

        /// <summary>
        /// ★ 任意 HWND 重载。IconPage 是 Popup（不是 Window），WindowInteropHelper 拿不到句柄，
        /// 由调用方传入 GetPopupHwnd() 的结果。screenX/screenY 必须是物理像素（PointToScreen 的结果）。
        /// <paramref name="onRenameIntercept"/>：菜单里选了「重命名」时回调宿主进内联编辑框。
        /// Shell 的 rename 动词需要真实 IShellView，第三方宿主里 InvokeCommand 必然失败，必须拦截。
        /// </summary>
        public static bool ShowContextMenu(IntPtr hwnd, string filePath, int screenX, int screenY,
            Action? onRenameIntercept = null)
        {
            if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(filePath)) return false;
            return ShowContextMenuForPaths(hwnd, new[] { filePath }, screenX, screenY, onRenameIntercept);
        }

        /// <summary>
        /// ★ 多选菜单：把同一父文件夹下多个文件的相对 PIDL 一次性交给 GetUIObjectOf，
        /// Shell 才会给出「批量压缩 / 批量删除」等复数动词。
        /// </summary>
        public static bool ShowContextMenuForPaths(IntPtr hwnd, IReadOnlyList<string> paths, int screenX, int screenY,
            Action? onRenameIntercept = null)
        {
            if (hwnd == IntPtr.Zero || paths == null || paths.Count == 0) return false;

            var valid = new List<string>();
            foreach (var path in paths)
                if (!string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path)))
                    valid.Add(path);
            if (valid.Count == 0) return false;

            string? parent = Path.GetDirectoryName(valid[0]);
            if (string.IsNullOrEmpty(parent)) return false;
            foreach (var path in valid)
                if (!string.Equals(Path.GetDirectoryName(path), parent, StringComparison.OrdinalIgnoreCase))
                    return false;

            return ShowContextMenuInternal(hwnd, valid, screenX, screenY, onRenameIntercept);
        }

        /// <summary>
        /// ★ 文件夹背景菜单（查看 / 排序方式 / 刷新 / 新建 / 粘贴 / 属性），与资源管理器空白处一致。
        /// 通过 IShellView::GetItemObject(SVGIO_BACKGROUND) 获取，不创建也不嵌入 Explorer 视图窗口。
        /// </summary>
        public static bool ShowFolderBackgroundMenu(IntPtr hwnd, string folderPath, int screenX, int screenY)
        {
            if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return false;

            NativeMethods.IMalloc? malloc = null;
            IShellFolder? desktop = null, folder = null;
            IShellView? view = null;
            IContextMenu? menu = null;
            IntPtr pidlFolder = IntPtr.Zero, ppvFolder = IntPtr.Zero, ppvView = IntPtr.Zero, ppvMenu = IntPtr.Zero;

            try
            {
                if (NativeMethods.SHGetMalloc(out malloc) != 0 || malloc == null) return false;
                if (SHGetDesktopFolder(out desktop) != 0 || desktop == null) return false;
                if (NativeMethods.SHParseDisplayName(folderPath, IntPtr.Zero, out pidlFolder, 0, out _) != 0)
                    return false;

                Guid iidFolder = typeof(IShellFolder).GUID;
                desktop.BindToObject(pidlFolder, IntPtr.Zero, ref iidFolder, out ppvFolder);
                if (ppvFolder == IntPtr.Zero) return false;
                folder = (IShellFolder)Marshal.GetTypedObjectForIUnknown(ppvFolder, typeof(IShellFolder));
                Marshal.Release(ppvFolder);
                ppvFolder = IntPtr.Zero;

                Guid iidView = NativeMethods.IID_IShellView;
                folder.CreateViewObject(IntPtr.Zero, ref iidView, out ppvView);
                if (ppvView == IntPtr.Zero) return false;
                view = (IShellView)Marshal.GetTypedObjectForIUnknown(ppvView, typeof(IShellView));
                Marshal.Release(ppvView);
                ppvView = IntPtr.Zero;

                Guid iidMenu = typeof(IContextMenu).GUID;
                if (view.GetItemObject(NativeMethods.SVGIO_BACKGROUND, ref iidMenu, out ppvMenu) != 0
                    || ppvMenu == IntPtr.Zero)
                    return false;
                menu = (IContextMenu)Marshal.GetTypedObjectForIUnknown(ppvMenu, typeof(IContextMenu));
                Marshal.Release(ppvMenu);
                ppvMenu = IntPtr.Zero;

                // 背景菜单没有「重命名」动词，也不该把命令吞掉交给图标内联编辑框。
                var (shown, _) = RunMenu(hwnd, menu, screenX, screenY, folderPath, interceptRename: false);
                return shown;
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, "文件夹背景菜单获取失败", ex);
                return false;
            }
            finally
            {
                if (ppvMenu != IntPtr.Zero) Marshal.Release(ppvMenu);
                if (ppvView != IntPtr.Zero) Marshal.Release(ppvView);
                if (ppvFolder != IntPtr.Zero) Marshal.Release(ppvFolder);
                ReleaseCom(ref menu);
                ReleaseCom(ref view);
                ReleaseCom(ref folder);
                ReleaseCom(ref desktop);
                if (malloc != null)
                {
                    if (pidlFolder != IntPtr.Zero) malloc.Free(pidlFolder);
                    ReleaseCom(ref malloc);
                }
            }
        }

        /// <summary>
        /// ★ 直接执行 Shell 规范动词（delete / properties / cut / copy），供 Delete 键等快捷键转交。
        /// 注意：rename 动词在非 Explorer 宿主返回 E_NOTIMPL，不能走这里，页面内联重命名必须保留。
        /// </summary>
        public static bool InvokeVerb(IntPtr hwnd, string filePath, string verb)
        {
            if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(verb))
                return false;
            if (!File.Exists(filePath) && !Directory.Exists(filePath)) return false;

            NativeMethods.IMalloc? malloc = null;
            IShellFolder? desktop = null, parent = null;
            IContextMenu? menu = null;
            IntPtr pidlFolder = IntPtr.Zero, pidlItem = IntPtr.Zero,
                   ppvParent = IntPtr.Zero, ppvMenu = IntPtr.Zero, verbPtr = IntPtr.Zero;

            try
            {
                if (NativeMethods.SHGetMalloc(out malloc) != 0 || malloc == null) return false;
                if (SHGetDesktopFolder(out desktop) != 0 || desktop == null) return false;

                string dir = Path.GetDirectoryName(filePath) ?? string.Empty;
                if (dir.Length == 0
                    || NativeMethods.SHParseDisplayName(dir, IntPtr.Zero, out pidlFolder, 0, out _) != 0)
                    return false;

                Guid iidFolder = typeof(IShellFolder).GUID;
                desktop.BindToObject(pidlFolder, IntPtr.Zero, ref iidFolder, out ppvParent);
                if (ppvParent == IntPtr.Zero) return false;
                parent = (IShellFolder)Marshal.GetTypedObjectForIUnknown(ppvParent, typeof(IShellFolder));
                Marshal.Release(ppvParent);
                ppvParent = IntPtr.Zero;

                uint eaten, attrs = 0;
                parent.ParseDisplayName(IntPtr.Zero, IntPtr.Zero, Path.GetFileName(filePath),
                    out eaten, out pidlItem, ref attrs);
                if (pidlItem == IntPtr.Zero) return false;

                Guid iidMenu = typeof(IContextMenu).GUID;
                parent.GetUIObjectOf(IntPtr.Zero, 1, new[] { pidlItem }, ref iidMenu, 0, out ppvMenu);
                if (ppvMenu == IntPtr.Zero) return false;
                menu = (IContextMenu)Marshal.GetTypedObjectForIUnknown(ppvMenu, typeof(IContextMenu));
                Marshal.Release(ppvMenu);
                ppvMenu = IntPtr.Zero;

                SetSite(menu);

                verbPtr = Marshal.StringToHGlobalAnsi(verb);
                var info = new CMINVOKECOMMANDINFO
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(CMINVOKECOMMANDINFO)),
                    fMask = 0, // 保留 Shell 自带的确认框 / 进度 UI
                    hwnd = hwnd,
                    lpVerb = verbPtr,
                    lpParameters = string.Empty,
                    lpDirectory = dir,
                    nShow = SW_SHOWNORMAL,
                };

                int hr = menu.InvokeCommand(ref info);
                if (hr != 0)
                {
                    AppLog.Warn(LogCategory.Icon, $"Shell 动词 {verb} 执行失败，HRESULT=0x{hr:X8}");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, $"Shell 动词 {verb} 异常", ex);
                return false;
            }
            finally
            {
                if (verbPtr != IntPtr.Zero) Marshal.FreeHGlobal(verbPtr);
                if (ppvMenu != IntPtr.Zero) Marshal.Release(ppvMenu);
                if (ppvParent != IntPtr.Zero) Marshal.Release(ppvParent);
                ReleaseCom(ref menu);
                ReleaseCom(ref parent);
                ReleaseCom(ref desktop);
                if (malloc != null)
                {
                    if (pidlItem != IntPtr.Zero) malloc.Free(pidlItem);
                    if (pidlFolder != IntPtr.Zero) malloc.Free(pidlFolder);
                    ReleaseCom(ref malloc);
                }
            }
        }

        /// <summary>
        /// ★ 通过 IShellFolder.SetNameOf 重命名（Shell 级操作，不是文件系统直改）。
        /// rename 动词在非 Explorer 宿主返回 E_NOTIMPL，所以页面保留内联编辑框；
        /// 但提交时改走这里：由 Shell 发出重命名通知、更新快捷方式目标、执行系统命名规则。
        ///
        /// ★ 返回磁盘上「实际」的完整新路径，失败返回 null。Shell 可能按自身命名规则改写名字
        ///   （隐藏已知扩展名 / 自动补后缀 / 大小写规整），调用方绝不能拿自己拼的 newFileName
        ///   当真相：旧实现用 File.Exists(自拼路径) 判成功，判 false 后在已改名的文件上再执行
        ///   一次 File.Move，于是抛 FileNotFoundException →「找不到原文件」但改名其实已成功。
        /// </summary>
        public static string? RenameViaShell(IntPtr hwnd, string filePath, string newFileName)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(newFileName)) return null;
            if (!File.Exists(filePath) && !Directory.Exists(filePath)) return null;

            NativeMethods.IMalloc? malloc = null;
            IShellFolder? desktop = null, parent = null;
            IntPtr pidlFolder = IntPtr.Zero, pidlItem = IntPtr.Zero,
                   pidlNew = IntPtr.Zero, ppvParent = IntPtr.Zero;

            try
            {
                if (NativeMethods.SHGetMalloc(out malloc) != 0 || malloc == null) return null;
                if (SHGetDesktopFolder(out desktop) != 0 || desktop == null) return null;

                string dir = Path.GetDirectoryName(filePath) ?? string.Empty;
                if (dir.Length == 0
                    || NativeMethods.SHParseDisplayName(dir, IntPtr.Zero, out pidlFolder, 0, out _) != 0)
                    return null;

                Guid iidFolder = typeof(IShellFolder).GUID;
                desktop.BindToObject(pidlFolder, IntPtr.Zero, ref iidFolder, out ppvParent);
                if (ppvParent == IntPtr.Zero) return null;
                parent = (IShellFolder)Marshal.GetTypedObjectForIUnknown(ppvParent, typeof(IShellFolder));
                Marshal.Release(ppvParent);
                ppvParent = IntPtr.Zero;

                uint eaten, attrs = 0;
                parent.ParseDisplayName(IntPtr.Zero, IntPtr.Zero, Path.GetFileName(filePath),
                    out eaten, out pidlItem, ref attrs);
                if (pidlItem == IntPtr.Zero) return null;

                // SHGDN_FORPARSING：pszName 是完整解析名（含扩展名），Shell 不再按「显示名」规则改写。
                // SetNameOf 是 void 签名（无 PreserveSig），失败时抛 COMException 由外层捕获回退。
                parent.SetNameOf(hwnd, pidlItem, newFileName, SHGDN_FORPARSING, out pidlNew);

                // pidlNew 是相对父文件夹的 PIDL，拼回绝对路径才是磁盘真相。
                string? actual = ResolvePidlPath(malloc, pidlFolder, pidlNew)
                    ?? ProbeRenamedPath(dir, newFileName, Path.GetExtension(filePath),
                        p => File.Exists(p) || Directory.Exists(p));

                if (actual == null)
                    AppLog.Warn(LogCategory.Icon, "Shell 重命名已执行但无法解析新路径，交由宿主刷新兜底");
                return actual;
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"Shell 重命名失败，将回退到文件级操作：{ex.Message}");
                return null;
            }
            finally
            {
                if (ppvParent != IntPtr.Zero) Marshal.Release(ppvParent);
                ReleaseCom(ref parent);
                ReleaseCom(ref desktop);
                if (malloc != null)
                {
                    if (pidlNew != IntPtr.Zero) malloc.Free(pidlNew);
                    if (pidlItem != IntPtr.Zero) malloc.Free(pidlItem);
                    if (pidlFolder != IntPtr.Zero) malloc.Free(pidlFolder);
                    ReleaseCom(ref malloc);
                }
            }
        }

        /// <summary>把 SetNameOf 返回的相对 PIDL 还原成完整文件系统路径。</summary>
        private static string? ResolvePidlPath(NativeMethods.IMalloc malloc, IntPtr pidlFolder, IntPtr pidlNew)
        {
            if (pidlFolder == IntPtr.Zero || pidlNew == IntPtr.Zero) return null;
            IntPtr absolute = IntPtr.Zero;
            try
            {
                absolute = ILCombine(pidlFolder, pidlNew);
                if (absolute == IntPtr.Zero) return null;
                var buffer = new StringBuilder(1024);
                string? path = SHGetPathFromIDListW(absolute, buffer) ? buffer.ToString() : null;
                return string.IsNullOrWhiteSpace(path) ? null : path;
            }
            catch (Exception ex)
            {
                AppLog.Warn(LogCategory.Icon, $"解析重命名后的 PIDL 失败：{ex.Message}");
                return null;
            }
            finally
            {
                // ILCombine 的产物由 Shell 分配器持有，与 IMalloc.Free 同源。
                if (absolute != IntPtr.Zero)
                {
                    try { malloc.Free(absolute); } catch { }
                }
            }
        }

        /// <summary>
        /// 兜底探测：ILCombine / SHGetPathFromIDList 拿不到结果时，按 Shell 常见的命名改写规则
        /// 猜出磁盘上的实际路径。exists 由调用方注入，使这段规则保持纯逻辑、可单测。
        /// </summary>
        public static string? ProbeRenamedPath(string directory, string desiredFileName,
            string originalExtension, Func<string, bool> exists)
        {
            if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(desiredFileName)
                || exists == null) return null;

            var candidates = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string? name)
            {
                if (!string.IsNullOrEmpty(name) && seen.Add(name)) candidates.Add(name);
            }

            // 字面名优先；后面两个覆盖「Shell 自动补后缀」以及「带后缀输入又被补一次」
            // 两种常见改写（后者正是「带后缀修改也报找不到原文件」的形态）。
            Add(desiredFileName);
            if (!string.IsNullOrEmpty(originalExtension))
            {
                Add(desiredFileName + originalExtension);
                Add(Path.GetFileNameWithoutExtension(desiredFileName) + originalExtension);
            }

            foreach (string name in candidates)
            {
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    continue;
                string full = Path.Combine(directory, name);
                if (exists(full)) return full;
            }
            return null;
        }

        #region 内部实现

        /// <summary>
        /// 解析路径列表为相对 PIDL，取 IContextMenu，再交给 RunMenu 弹出执行。
        /// 所有 PIDL / COM 引用都在这里的 finally 统一释放。
        /// </summary>
        private static bool ShowContextMenuInternal(IntPtr hwnd, IReadOnlyList<string> paths,
            int screenX, int screenY, Action? onRenameIntercept)
        {
            if (hwnd == IntPtr.Zero || paths.Count == 0) return false;

            NativeMethods.IMalloc? malloc = null;
            IShellFolder? desktopFolder = null, parentFolder = null;
            IContextMenu? contextMenu = null;
            IntPtr pidlFolder = IntPtr.Zero, ppvParent = IntPtr.Zero, ppvCtxMenu = IntPtr.Zero;
            var pidlItems = new List<IntPtr>();
            bool shown = false, renameSelected = false;

            try
            {
                if (NativeMethods.SHGetMalloc(out malloc) != 0 || malloc == null) return false;
                if (SHGetDesktopFolder(out desktopFolder) != 0 || desktopFolder == null) return false;

                string parentDir = Path.GetDirectoryName(paths[0]) ?? string.Empty;
                if (parentDir.Length == 0
                    || NativeMethods.SHParseDisplayName(parentDir, IntPtr.Zero, out pidlFolder, 0, out _) != 0)
                    return false;

                Guid iidShellFolder = typeof(IShellFolder).GUID;
                desktopFolder.BindToObject(pidlFolder, IntPtr.Zero, ref iidShellFolder, out ppvParent);
                if (ppvParent == IntPtr.Zero) return false;
                parentFolder = (IShellFolder)Marshal.GetTypedObjectForIUnknown(ppvParent, typeof(IShellFolder));
                Marshal.Release(ppvParent);
                ppvParent = IntPtr.Zero;

                foreach (var path in paths)
                {
                    uint eaten, attrs = 0;
                    parentFolder.ParseDisplayName(IntPtr.Zero, IntPtr.Zero, Path.GetFileName(path),
                        out eaten, out IntPtr pidlItem, ref attrs);
                    if (pidlItem == IntPtr.Zero) return false;
                    pidlItems.Add(pidlItem);
                }

                Guid iidContextMenu = typeof(IContextMenu).GUID;
                parentFolder.GetUIObjectOf(IntPtr.Zero, (uint)pidlItems.Count, pidlItems.ToArray(),
                    ref iidContextMenu, 0, out ppvCtxMenu);
                if (ppvCtxMenu == IntPtr.Zero) return false;
                contextMenu = (IContextMenu)Marshal.GetTypedObjectForIUnknown(ppvCtxMenu, typeof(IContextMenu));
                Marshal.Release(ppvCtxMenu);
                ppvCtxMenu = IntPtr.Zero;

                (shown, renameSelected) = RunMenu(hwnd, contextMenu, screenX, screenY,
                    paths[0], interceptRename: true);
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, "系统右键菜单获取失败", ex);
                return false;
            }
            finally
            {
                if (ppvCtxMenu != IntPtr.Zero) Marshal.Release(ppvCtxMenu);
                if (ppvParent != IntPtr.Zero) Marshal.Release(ppvParent);

                // COM 引用必须先释放，再执行重命名回调（避免回调里重新进入 Shell 时撞上未释放的接口）
                ReleaseCom(ref contextMenu);
                ReleaseCom(ref parentFolder);
                ReleaseCom(ref desktopFolder);
                if (malloc != null)
                {
                    foreach (var pidl in pidlItems)
                        if (pidl != IntPtr.Zero) malloc.Free(pidl);
                    if (pidlFolder != IntPtr.Zero) malloc.Free(pidlFolder);
                    ReleaseCom(ref malloc);
                }
            }

            if (renameSelected) onRenameIntercept?.Invoke();
            return shown;
        }

        /// <summary>
        /// 公共菜单执行段：QueryContextMenu → 挂载消息转发 → TrackPopupMenuEx → InvokeCommand。
        /// ★ 消息转发改用 HwndSource.AddHook：WPF 自身已子类化 WndProc，再 SetWindowLongPtr
        ///   会形成嵌套链，恢复时可能覆盖 WPF 后来设置的窗口过程。
        /// </summary>
        /// <param name="interceptRename">
        /// 是否把「重命名」命令拦下来交给宿主内联编辑框。图标项菜单为 true；
        /// 文件夹背景菜单为 false（背景菜单没有该动词，也不该吞掉命令）。
        /// </param>
        private static (bool shown, bool renameSelected) RunMenu(IntPtr hwnd, IContextMenu contextMenu,
            int screenX, int screenY, string displayPath, bool interceptRename)
        {
            IContextMenu2? cm2 = null;
            IContextMenu3? cm3 = null;
            IntPtr hMenu = IntPtr.Zero;
            bool renameSelected = false;

            try
            {
                SetSite(contextMenu);
                try { cm2 = contextMenu as IContextMenu2; } catch { }
                try { cm3 = contextMenu as IContextMenu3; } catch { }

                hMenu = CreatePopupMenu();
                if (hMenu == IntPtr.Zero) return (false, false);

                uint firstCmdId = 1, lastCmdId = 0x7FFF;
                int hr = contextMenu.QueryContextMenu(hMenu, 0, firstCmdId, lastCmdId,
                    CMF_NORMAL | CMF_EXPLORE | CMF_CANRENAME);
                if (hr < 0)
                {
                    AppLog.Warn(LogCategory.Icon, $"QueryContextMenu 失败，HRESULT=0x{hr:X8}");
                    return (false, false);
                }

                // ★ 兜底通道：GetCommandString 拿不到动词名时，用菜单项显示文本定位「重命名」的命令 ID。
                //   必须在 TrackPopupMenuEx 之前读取，弹出后菜单句柄即进入模态循环。
                uint? renameCmdId = interceptRename ? FindRenameCommandId(hMenu) : null;

                uint selectedCmd;
                using (var hook = new MenuMessageHook(hwnd, hMenu, cm2, cm3))
                {
                    if (!hook.IsAttached)
                    {
                        AppLog.Warn(LogCategory.Icon, "Popup 的 HwndSource 不可用，系统菜单已跳过");
                        return (false, false);
                    }
                    selectedCmd = TrackPopupMenuEx(hMenu,
                        TPM_RETURNCMD | TPM_LEFTBUTTON | TPM_LEFTALIGN | TPM_TOPALIGN,
                        screenX, screenY, hwnd, IntPtr.Zero);
                }

                if (selectedCmd >= firstCmdId && selectedCmd <= lastCmdId)
                {
                    uint cmdOffset = selectedCmd - firstCmdId;
                    List<string> verbs = GetCommandVerbs(contextMenu, cmdOffset);

                    // 双通道：任一动词名匹配本地化别名，或选中 ID 就是菜单里那一项「重命名」。
                    bool verbMatched = verbs.Exists(ShellMenuVerbResolver.IsRenameText);
                    bool idMatched = renameCmdId.HasValue && selectedCmd == renameCmdId.Value;
                    bool isRename = interceptRename && (verbMatched || idMatched);

                    AppLog.Info(LogCategory.Icon,
                        $"系统菜单命令：id={selectedCmd}，动词=[{(verbs.Count > 0 ? string.Join(" | ", verbs) : "<空>")}]，" +
                        $"重命名项id={(renameCmdId.HasValue ? renameCmdId.Value.ToString() : "<未找到>")}，" +
                        $"判定={(isRename ? "拦截转交内联编辑" : "正常执行")}");

                    // ★ rename 动词依赖 Explorer 的真实 IShellView 来启动就地编辑，
                    //   第三方宿主（只有最小 MenuServiceSite）里 InvokeCommand 会向 Shell
                    //   请求 IShellBrowser 服务并得到 E_NOINTERFACE(0x80004002) / E_NOTIMPL，
                    //   表现为「右键菜单里的重命名点了没反应」。
                    //   一律拦截，交由宿主用内联编辑框接管；即使没传回调也不执行。
                    if (isRename)
                    {
                        renameSelected = true;
                    }
                    else
                    {
                        int invokeHr = ExecuteCommand(contextMenu, cm3, hwnd, cmdOffset,
                            displayPath, screenX, screenY);

                        // ★ 最终保险：动词名与菜单文本都没识别到，但 InvokeCommand 返回
                        //   E_NOINTERFACE / E_NOTIMPL —— 这正是 Shell 向宿主索取 IShellBrowser
                        //   失败的表现，几乎只出现在 rename 这类需要就地编辑的动词上。
                        //   此时不再让用户「点了没反应」，转交页面内联编辑框。
                        if (interceptRename && (invokeHr == E_NOINTERFACE || invokeHr == E_NOTIMPL))
                        {
                            renameSelected = true;
                            AppLog.Warn(LogCategory.Icon,
                                $"系统菜单命令(id={selectedCmd})执行失败 0x{invokeHr:X8}，" +
                                "判定为缺失 IShellView 的重命名动词，转交页面内联编辑框");
                        }
                    }
                }
                return (true, renameSelected);
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, "系统右键菜单执行失败", ex);
                return (false, false);
            }
            finally
            {
                if (hMenu != IntPtr.Zero) DestroyMenu(hMenu);
                cm2 = null;
                cm3 = null;
            }
        }

        /// <summary>
        /// 把最小 IServiceProvider 站点挂给 IContextMenu。
        /// Explorer 会给扩展提供 IShellBrowser；第三方宿主没有真实视图，至少让 QueryService
        /// 正常返回 E_NOINTERFACE，避免扩展因「无 site」直接异常或菜单项点击无响应。
        /// </summary>
        private static void SetSite(IContextMenu menu)
        {
            try
            {
                if (menu is NativeMethods.IObjectWithSite site)
                    site.SetSite(new MenuServiceSite());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellContextMenu] SetSite 失败：{ex.Message}");
            }
        }

        private static void ReleaseCom<T>(ref T? obj) where T : class
        {
            if (obj == null) return;
            try
            {
                if (obj is IDisposable disp) disp.Dispose();
                else Marshal.ReleaseComObject(obj);
            }
            catch { }
            obj = null;
        }

        /// <summary>
        /// 查询命令偏移对应的动词名。ANSI / Unicode 两个通道都试：
        /// 有实现只支持 GCS_VERBW，也有实现返回本地化名称（交给 ShellMenuVerbResolver 判定）。
        /// 返回所有非空候选，任一命中即算「重命名」。
        /// </summary>
        private static List<string> GetCommandVerbs(IContextMenu contextMenu, uint cmdOffset)
        {
            var verbs = new List<string>();
            TryAddVerb(verbs, QueryCommandString(contextMenu, cmdOffset, GCS_VERBA, unicode: false));
            TryAddVerb(verbs, QueryCommandString(contextMenu, cmdOffset, GCS_VERBW, unicode: true));
            return verbs;
        }

        private static void TryAddVerb(List<string> verbs, string? verb)
        {
            if (string.IsNullOrWhiteSpace(verb)) return;
            string clean = verb.TrimEnd('\0').Trim();
            if (clean.Length == 0) return;
            foreach (string existing in verbs)
                if (string.Equals(existing, clean, StringComparison.OrdinalIgnoreCase)) return;
            verbs.Add(clean);
        }

        private static string? QueryCommandString(IContextMenu contextMenu, uint cmdOffset,
            uint flag, bool unicode)
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int bytes = VerbBufferChars * 2; // 按最宽的 Unicode 分配，ANSI 通道也够用
                buffer = Marshal.AllocHGlobal(bytes);
                Marshal.Copy(new byte[bytes], 0, buffer, bytes); // 清零：Shell 可能只写部分内容

                int hr = contextMenu.GetCommandString((IntPtr)cmdOffset, flag, IntPtr.Zero,
                    buffer, (uint)VerbBufferChars);
                if (hr < 0)
                {
                    Debug.WriteLine($"[ShellContextMenu] GetCommandString(0x{flag:X}) 失败，HRESULT=0x{hr:X8}");
                    return null;
                }

                return unicode ? Marshal.PtrToStringUni(buffer) : Marshal.PtrToStringAnsi(buffer);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellContextMenu] GetCommandString(0x{flag:X}) 异常：{ex.Message}");
                return null;
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>
        /// 菜单项文本兜底：QueryContextMenu 之后枚举顶层项，找到显示「重命名」的项并返回其命令 ID。
        /// 不依赖 GetCommandString 是否实现，也不依赖动词名是否本地化。
        /// 自绘项 / 分隔符 / 无 ID 项一律跳过（第三方扩展的 owner-draw 项 dwTypeData 不是字符串）。
        /// </summary>
        private static uint? FindRenameCommandId(IntPtr hMenu)
        {
            int count = NativeMethods.GetMenuItemCount(hMenu);
            if (count <= 0) return null;

            for (uint i = 0; i < (uint)count; i++)
            {
                IntPtr buffer = IntPtr.Zero;
                try
                {
                    int bytes = MenuTextBufferChars * 2;
                    buffer = Marshal.AllocHGlobal(bytes);
                    Marshal.Copy(new byte[bytes], 0, buffer, bytes);

                    var mii = new NativeMethods.MENUITEMINFO
                    {
                        cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.MENUITEMINFO)),
                        fMask = MIIM_ID | MIIM_STRING | MIIM_FTYPE,
                        dwTypeData = buffer,
                        cch = MenuTextBufferChars,
                    };
                    if (!NativeMethods.GetMenuItemInfo(hMenu, i, true, ref mii)) continue;
                    if ((mii.fType & (MFT_OWNERDRAW | MFT_SEPARATOR)) != 0) continue;
                    if (mii.wID == 0 || mii.wID == uint.MaxValue) continue;

                    string text = Marshal.PtrToStringUni(buffer) ?? string.Empty;
                    if (ShellMenuVerbResolver.IsRenameText(text))
                    {
                        Debug.WriteLine($"[ShellContextMenu] 菜单文本兜底命中「{text}」，命令id={mii.wID}");
                        return mii.wID;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[ShellContextMenu] 读取菜单项失败：{ex.Message}");
                }
                finally
                {
                    if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                }
            }
            return null;
        }

        /// <returns>最后一次 InvokeCommand 的 HRESULT；0 表示命令已执行，异常时返回 -1。</returns>
        private static int ExecuteCommand(IContextMenu contextMenu, IContextMenu3? cm3,
            IntPtr hwnd, uint cmdOffset, string filePath, int screenX, int screenY)
        {
            try
            {
                if (cm3 != null)
                {
                    var infoEx = new CMINVOKECOMMANDINFOEX
                    {
                        cbSize = (uint)Marshal.SizeOf(typeof(CMINVOKECOMMANDINFOEX)),
                        fMask = CMIC_MASK_UNICODE | CMIC_MASK_ASYNCOK,
                        hwnd = hwnd,
                        lpVerb = (IntPtr)cmdOffset,
                        lpVerbW = (IntPtr)cmdOffset,
                        lpParameters = string.Empty,
                        lpDirectory = Path.GetDirectoryName(filePath) ?? string.Empty,
                        lpParametersW = string.Empty,
                        lpDirectoryW = Path.GetDirectoryName(filePath) ?? string.Empty,
                        nShow = SW_SHOWNORMAL,
                        ptInvoke = new PointL { x = screenX, y = screenY },
                    };
                    int hr = cm3.InvokeCommand(ref infoEx);
                    if (hr == 0) return 0;
                    Debug.WriteLine($"[ShellContextMenu] InvokeCommand(IContextMenu3) 失败，HRESULT=0x{hr:X8}");
                }
                return ExecuteCommandLegacy(contextMenu, hwnd, cmdOffset, filePath);
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, "执行 Shell 菜单命令异常", ex);
                return -1;
            }
        }

        private static int ExecuteCommandLegacy(IContextMenu contextMenu, IntPtr hwnd,
            uint cmdOffset, string filePath)
        {
            var info = new CMINVOKECOMMANDINFO
            {
                cbSize = (uint)Marshal.SizeOf(typeof(CMINVOKECOMMANDINFO)),
                fMask = CMIC_MASK_ASYNCOK,
                hwnd = hwnd,
                lpVerb = (IntPtr)cmdOffset,
                lpParameters = string.Empty,
                lpDirectory = Path.GetDirectoryName(filePath) ?? string.Empty,
                nShow = SW_SHOWNORMAL,
            };
            int hr = contextMenu.InvokeCommand(ref info);
            if (hr != 0)
                AppLog.Warn(LogCategory.Icon, $"InvokeCommand 失败，HRESULT=0x{hr:X8}");
            return hr;
        }

        /// <summary>
        /// 菜单消息转发钩子。挂在 Popup 的 HwndSource 上（AddHook / RemoveHook），
        /// 把 WM_INITMENUPOPUP / WM_DRAWITEM / WM_MEASUREITEM 转给 IContextMenu2/3，
        /// 否则第三方扩展的子菜单不展开、自绘图标不绘制。
        /// </summary>
        private sealed class MenuMessageHook : IDisposable
        {
            private readonly HwndSource? _source;
            private readonly HwndSourceHook? _hook;
            private readonly IntPtr _hMenu;
            private readonly IContextMenu2? _cm2;
            private readonly IContextMenu3? _cm3;

            public MenuMessageHook(IntPtr hwnd, IntPtr hMenu, IContextMenu2? cm2, IContextMenu3? cm3)
            {
                _hMenu = hMenu;
                _cm2 = cm2;
                _cm3 = cm3;
                _source = HwndSource.FromHwnd(hwnd);
                if (_source == null) return;
                _hook = OnMenuMessage;
                _source.AddHook(_hook);
            }

            public bool IsAttached => _source != null && _hook != null;

            private IntPtr OnMenuMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                switch (msg)
                {
                    case WM_INITMENUPOPUP:
                        if (wParam == _hMenu) Forward((uint)msg, wParam, lParam);
                        break;
                    case WM_DRAWITEM:
                    case WM_MEASUREITEM:
                        Forward((uint)msg, wParam, lParam);
                        break;
                    case WM_MENUCHAR:
                    case WM_MENUSELECT:
                        _cm3?.HandleMenuMsg2((uint)msg, wParam, lParam, out _);
                        break;
                }
                // 不置 handled：让 WPF 继续处理自身窗口消息（与旧子类化实现一致）。
                return IntPtr.Zero;
            }

            private void Forward(uint msg, IntPtr wParam, IntPtr lParam)
            {
                if (_cm3 != null) { _cm3.HandleMenuMsg2(msg, wParam, lParam, out _); return; }
                _cm2?.HandleMenuMsg(msg, wParam, lParam);
            }

            public void Dispose()
            {
                if (_source != null && _hook != null)
                {
                    try { _source.RemoveHook(_hook); }
                    catch (Exception ex) { Debug.WriteLine($"[ShellContextMenu] RemoveHook 失败：{ex.Message}"); }
                }
            }
        }

        #endregion
    }

    /// <summary>
    /// 宿主服务站点：实现 COM 的 IServiceProvider.QueryService。
    /// 第三方宿主没有真实 IShellBrowser，对未知服务按 COM 约定返回 E_NOINTERFACE，
    /// 让扩展走「无此服务」的正常降级分支，而不是因拿不到 site 抛异常。
    /// </summary>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    internal sealed class MenuServiceSite : NativeMethods.IServiceProvider
    {
        public int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }
    }
}
