using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// Windows Shell 系统右键菜单服务（腾讯桌面整理同款）
    /// 封装 Win32/Shell COM 互操作，为指定文件在屏幕坐标处弹出资源管理器同款右键菜单。
    /// 支持第三方 Shell 扩展：7-Zip、WinRAR、杀毒软件、发送到等。
    ///
    /// 使用方式：
    ///   ShellContextMenuService.ShowContextMenu(window, filePath, screenX, screenY);
    ///
    /// 架构：
    ///   所有 P/Invoke 和 COM 互操作收敛于此文件，业务代码零接触。
    ///   COM 生命周期完整管理：IMalloc 释放 PIDL、Marshal.ReleaseComObject 释放接口。
    /// </summary>
    public static class ShellContextMenuService
    {
        #region Win32 常量
        private const uint TPM_RETURNCMD = 0x0100;
        private const uint TPM_LEFTALIGN = 0x0000;
        private const uint TPM_TOPALIGN = 0x0000;
        private const uint TPM_RIGHTBUTTON = 0x0002;
        private const uint TPM_NONOTIFY = 0x0080;

        private const int SW_SHOWNORMAL = 1;
        private const int SW_SHOWDEFAULT = 10;

        private const uint CMF_NORMAL = 0x00000000;
        private const uint CMF_EXPLORE = 0x00000004;
        private const uint CMF_CANRENAME = 0x00000010;

        // GetCommandString uType flags
        private const uint GCS_VERBA = 0x00000000;     // ANSI verb (canonical English name)
        private const uint GCS_VERBW = 0x00000004;     // Unicode verb

        private const uint CMIC_MASK_FLAG_NO_UI = 0x00000400;
        private const uint CMIC_MASK_ASYNCOK = 0x00100000;
        private const uint CMIC_MASK_UNICODE = 0x00004000;

        // 窗口消息
        private const int WM_INITMENUPOPUP = 0x0117;
        private const int WM_DRAWITEM = 0x002B;
        private const int WM_MEASUREITEM = 0x002C;
        private const int WM_MENUCHAR = 0x0120;
        private const int WM_MENUSELECT = 0x011F;
        private const int WM_COMMAND = 0x0111;
        #endregion

        #region Win32 API
        [DllImport("shell32.dll")]
        private static extern int SHGetDesktopFolder(out IShellFolder ppshf);

        [DllImport("shell32.dll")]
        private static extern int SHParseDisplayName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszName,
            IntPtr pbc,
            out IntPtr ppidl,
            uint sfgaoIn,
            out uint psfgaoOut);

        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll")]
        private static extern int GetMenuItemCount(IntPtr hMenu);

        [DllImport("user32.dll")]
        private static extern uint TrackPopupMenuEx(
            IntPtr hmenu,
            uint fuFlags,
            int x,
            int y,
            IntPtr hwnd,
            IntPtr lptpm);

        [DllImport("shell32.dll")]
        private static extern int SHGetMalloc(out IMalloc ppMalloc);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private const int SM_CXDRAG = 1;
        private const int SM_CYDRAG = 2;
        #endregion

        #region COM 接口定义
        /// <summary>
        /// IShellFolder — 代表 Shell 命名空间中的一个文件夹
        /// </summary>
        [ComImport]
        [Guid("000214E6-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellFolder
        {
            void ParseDisplayName(
                IntPtr hwnd,
                IntPtr pbc,
                [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName,
                out uint pchEaten,
                out IntPtr ppidl,
                ref uint pdwAttributes);

            void EnumObjects(
                IntPtr hwnd,
                uint grfFlags,
                out IntPtr ppenumIDList);

            void BindToObject(
                IntPtr pidl,
                IntPtr pbc,
                [In] ref Guid riid,
                out IntPtr ppv);

            void BindToStorage(
                IntPtr pidl,
                IntPtr pbc,
                [In] ref Guid riid,
                out IntPtr ppv);

            [PreserveSig]
            int CompareIDs(
                IntPtr lParam,
                IntPtr pidl1,
                IntPtr pidl2);

            void CreateViewObject(
                IntPtr hwndOwner,
                [In] ref Guid riid,
                out IntPtr ppv);

            void GetAttributesOf(
                uint cidl,
                [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl,
                ref uint rgfInOut);

            void GetUIObjectOf(
                IntPtr hwndOwner,
                uint cidl,
                [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl,
                [In] ref Guid riid,
                uint rgfReserved,
                out IntPtr ppv);

            void GetDisplayNameOf(
                IntPtr pidl,
                uint uFlags,
                out STRRET pName);

            void SetNameOf(
                IntPtr hwnd,
                IntPtr pidl,
                [MarshalAs(UnmanagedType.LPWStr)] string pszName,
                uint uFlags,
                out IntPtr ppidlOut);
        }

        /// <summary>
        /// IContextMenu — Shell 右键菜单核心接口
        /// </summary>
        [ComImport]
        [Guid("000214E4-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu
        {
            [PreserveSig]
            int QueryContextMenu(
                IntPtr hmenu,
                uint indexMenu,
                uint idCmdFirst,
                uint idCmdLast,
                uint uFlags);

            [PreserveSig]
            int InvokeCommand(
                ref CMINVOKECOMMANDINFO pici);

            [PreserveSig]
            int GetCommandString(
                IntPtr idCmd,
                uint uType,
                IntPtr pwReserved,
                StringBuilder pszName,
                uint cchMax);
        }

        /// <summary>
        /// IContextMenu2 — 扩展接口，处理自绘菜单项
        /// </summary>
        [ComImport]
        [Guid("000214F4-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu2
        {
            [PreserveSig]
            int QueryContextMenu(
                IntPtr hmenu,
                uint indexMenu,
                uint idCmdFirst,
                uint idCmdLast,
                uint uFlags);

            [PreserveSig]
            int InvokeCommand(
                ref CMINVOKECOMMANDINFO pici);

            [PreserveSig]
            int GetCommandString(
                IntPtr idCmd,
                uint uType,
                IntPtr pwReserved,
                StringBuilder pszName,
                uint cchMax);

            [PreserveSig]
            int HandleMenuMsg(
                uint uMsg,
                IntPtr wParam,
                IntPtr lParam);
        }

        /// <summary>
        /// IContextMenu3 — 现代 Shell 扩展接口（Win7+），支持 HandleMenuMsg2
        /// </summary>
        [ComImport]
        [Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu3
        {
            [PreserveSig]
            int QueryContextMenu(
                IntPtr hmenu,
                uint indexMenu,
                uint idCmdFirst,
                uint idCmdLast,
                uint uFlags);

            [PreserveSig]
            int InvokeCommand(
                ref CMINVOKECOMMANDINFOEX pici);

            [PreserveSig]
            int GetCommandString(
                IntPtr idCmd,
                uint uType,
                IntPtr pwReserved,
                StringBuilder pszName,
                uint cchMax);

            [PreserveSig]
            int HandleMenuMsg(
                uint uMsg,
                IntPtr wParam,
                IntPtr lParam);

            [PreserveSig]
            int HandleMenuMsg2(
                uint uMsg,
                IntPtr wParam,
                IntPtr lParam,
                out IntPtr plResult);
        }

        /// <summary>
        /// IMalloc — COM 内存分配器，用于释放 Shell 分配的 PIDL
        /// </summary>
        [ComImport]
        [Guid("00000002-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMalloc
        {
            [PreserveSig]
            IntPtr Alloc(uint cb);

            [PreserveSig]
            IntPtr Realloc(IntPtr pv, uint cb);

            [PreserveSig]
            void Free(IntPtr pv);

            [PreserveSig]
            uint GetSize(IntPtr pv);

            [PreserveSig]
            int DidAlloc(IntPtr pv);

            [PreserveSig]
            void HeapMinimize();
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STRRET
        {
            public uint uType;
            public IntPtr pOleStr;
            public uint uOffset;
            public IntPtr cStr;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CMINVOKECOMMANDINFO
        {
            public uint cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpParameters;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpDirectory;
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
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpParameters;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpDirectory;
            public int nShow;
            public uint dwHotKey;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpTitle;
            public IntPtr lpVerbW;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpParametersW;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpDirectoryW;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpTitleW;
            public PointL ptInvoke;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PointL
        {
            public int x;
            public int y;
        }

        // 嵌套类用于存储 WndProc hook 所需的上下文（跨 native/托管边界）
        private class MenuContext
        {
            public IContextMenu2? ContextMenu2;
            public IContextMenu3? ContextMenu3;
            public IntPtr HMenu;
            public IntPtr OldWndProc;
            public IntPtr NewWndProc;
            public WindowProcDelegate? WndProcDelegate;
        }

        private delegate IntPtr WindowProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        #endregion

        #region SetWindowLongPtr（用于窗口子类化）
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr(
            IntPtr hWnd,
            int nIndex,
            IntPtr dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr(
            IntPtr hWnd,
            int nIndex,
            WindowProcDelegate dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr(
            IntPtr hWnd,
            int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CallWindowProc(
            IntPtr lpPrevWndFunc,
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            IntPtr lParam);

        private const int GWLP_WNDPROC = -4;
        #endregion

        // ──────────────────── 公开 API ────────────────────

        /// <summary>
        /// 在指定屏幕坐标处弹出文件的 Windows Shell 系统右键菜单。
        /// 支持所有第三方 Shell 扩展（7-Zip、WinRAR、杀毒软件等）。
        /// 菜单命令执行由 Shell 原生完成（打开、删除、重命名、属性、复制到/移动到等）。
        /// </summary>
        /// <param name="window">宿主 WPF Window（用于获取 HWND）</param>
        /// <param name="filePath">文件的完整路径（必须真实存在）</param>
        /// <param name="screenX">菜单弹出 X 屏幕坐标</param>
        /// <param name="screenY">菜单弹出 Y 屏幕坐标</param>
        /// <param name="onRenameIntercept">当用户选择 Shell"重命名"动词时的拦截回调（替代 InvokeCommand）</param>
        public static void ShowContextMenu(Window window, string filePath, int screenX, int screenY,
            Action? onRenameIntercept = null)
        {
            if (window == null) throw new ArgumentNullException(nameof(window));
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentNullException(nameof(filePath));
            if (!File.Exists(filePath) && !Directory.Exists(filePath))
            {
                Debug.WriteLine($"[ShellContextMenu] 文件不存在，跳过菜单：{filePath}");
                return;
            }

            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                Debug.WriteLine("[ShellContextMenu] 窗口句柄无效，跳过菜单");
                return;
            }

            ShowContextMenuInternal(hwnd, filePath, screenX, screenY, onRenameIntercept);
        }

        /// <summary>
        /// 弹出菜单后执行指定回调（用于 UI 刷新等操作）
        /// </summary>
        /// <param name="window">宿主 WPF Window</param>
        /// <param name="filePath">文件的完整路径</param>
        /// <param name="screenX">菜单弹出 X 屏幕坐标</param>
        /// <param name="screenY">菜单弹出 Y 屏幕坐标</param>
        /// <param name="onMenuClosed">菜单关闭后的回调（在 UI 线程执行）</param>
        /// <param name="onRenameIntercept">当用户选择 Shell"重命名"动词时的拦截回调（替代 InvokeCommand）</param>
        public static void ShowContextMenu(Window window, string filePath, int screenX, int screenY,
            Action? onMenuClosed, Action? onRenameIntercept = null)
        {
            ShowContextMenu(window, filePath, screenX, screenY, onRenameIntercept);
            onMenuClosed?.Invoke();
        }

        #region 内部实现
        private static void ShowContextMenuInternal(IntPtr hwnd, string filePath, int screenX, int screenY,
            Action? onRenameIntercept = null)
        {
            IShellFolder? desktopFolder = null;
            IShellFolder? parentFolder = null;
            IContextMenu? contextMenu = null;
            IContextMenu2? contextMenu2 = null;
            IContextMenu3? contextMenu3 = null;
            IMalloc? malloc = null;
            IntPtr pidlFolder = IntPtr.Zero;
            IntPtr pidlFile = IntPtr.Zero;
            IntPtr hMenu = IntPtr.Zero;
            bool isRenameSelected = false;

            try
            {
                // 1. 获取 IMalloc（COM 内存管理）
                if (SHGetMalloc(out malloc) != 0 || malloc == null)
                {
                    Debug.WriteLine("[ShellContextMenu] 获取 IMalloc 失败");
                    return;
                }

                // 2. 获取桌面 IShellFolder
                if (SHGetDesktopFolder(out desktopFolder) != 0 || desktopFolder == null)
                {
                    Debug.WriteLine("[ShellContextMenu] 获取桌面 IShellFolder 失败");
                    return;
                }

                // 3. 解析父文件夹 PIDL
                string parentDir = Path.GetDirectoryName(filePath)!;
                if (SHParseDisplayName(parentDir, IntPtr.Zero, out pidlFolder, 0, out _) != 0)
                {
                    Debug.WriteLine($"[ShellContextMenu] 解析父目录 PIDL 失败：{parentDir}");
                    return;
                }

                // 4. 绑定父文件夹 IShellFolder
                Guid iidShellFolder = typeof(IShellFolder).GUID;
                desktopFolder.BindToObject(pidlFolder, IntPtr.Zero, ref iidShellFolder, out IntPtr ppvParent);
                if (ppvParent == IntPtr.Zero)
                {
                    Debug.WriteLine("[ShellContextMenu] 绑定父文件夹 IShellFolder 失败");
                    return;
                }
                parentFolder = (IShellFolder)Marshal.GetTypedObjectForIUnknown(ppvParent, typeof(IShellFolder));
                Marshal.Release(ppvParent); // BindToObject AddRef'd，我们手动 Release

                // 5. 解析文件 PIDL（相对于父文件夹）
                string fileName = Path.GetFileName(filePath);
                uint eaten;
                uint attrs = 0;
                parentFolder.ParseDisplayName(IntPtr.Zero, IntPtr.Zero, fileName, out eaten, out pidlFile, ref attrs);

                if (pidlFile == IntPtr.Zero)
                {
                    Debug.WriteLine($"[ShellContextMenu] 解析文件 PIDL 失败：{fileName}");
                    return;
                }

                // 6. 获取 IContextMenu
                Guid iidContextMenu = typeof(IContextMenu).GUID;
                IntPtr[] pidls = new IntPtr[] { pidlFile };
                parentFolder.GetUIObjectOf(IntPtr.Zero, 1, pidls, ref iidContextMenu, 0, out IntPtr ppvCtxMenu);

                if (ppvCtxMenu == IntPtr.Zero)
                {
                    Debug.WriteLine("[ShellContextMenu] 获取 IContextMenu 失败");
                    return;
                }
                contextMenu = (IContextMenu)Marshal.GetTypedObjectForIUnknown(ppvCtxMenu, typeof(IContextMenu));

                // 7. 尝试获取 IContextMenu2 / IContextMenu3（自绘菜单支持）
                try
                {
                    contextMenu2 = contextMenu as IContextMenu2;
                }
                catch { }

                try
                {
                    contextMenu3 = contextMenu as IContextMenu3;
                }
                catch { }

                // 8. 创建弹出菜单
                hMenu = CreatePopupMenu();
                if (hMenu == IntPtr.Zero)
                {
                    Debug.WriteLine("[ShellContextMenu] 创建弹出菜单失败");
                    return;
                }

                // 9. 向 Shell 查询菜单项
                uint firstCmdId = 1;
                uint lastCmdId = 0x7FFF;
                int hr = contextMenu.QueryContextMenu(hMenu, 0, firstCmdId, lastCmdId, CMF_NORMAL | CMF_EXPLORE | CMF_CANRENAME);
                if (hr < 0)
                {
                    Debug.WriteLine($"[ShellContextMenu] QueryContextMenu 失败，HRESULT=0x{hr:X8}");
                    return;
                }

                // 10. 安装 WndProc 子类化（处理 IContextMenu2/IContextMenu3 消息）
                MenuContext? menuCtx = null;
                if (contextMenu2 != null || contextMenu3 != null)
                {
                    menuCtx = InstallWndProcHook(hwnd, hMenu, contextMenu2, contextMenu3);
                }

                // 11. 弹出菜单（TPM_RETURNCMD：返回选中命令 ID，不发送 WM_COMMAND）
                uint selectedCmd = TrackPopupMenuEx(
                    hMenu,
                    TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_LEFTALIGN | TPM_TOPALIGN,
                    screenX,
                    screenY,
                    hwnd,
                    IntPtr.Zero);

                // 12. 卸载 WndProc 子类化
                if (menuCtx != null)
                {
                    UninstallWndProcHook(hwnd, menuCtx);
                }

                // 13. 执行选中命令
                if (selectedCmd != 0 && selectedCmd >= firstCmdId && selectedCmd <= lastCmdId)
                {
                    uint cmdOffset = selectedCmd - firstCmdId;

                    // ★ 拦截 "Rename" 动词：Shell InvokeCommand 对 Rename 返回 E_NOTIMPL，
                    //    因为它需要 Explorer IShellView 上下文。改为调用宿主提供的回调。
                    string? verb = GetCommandVerb(contextMenu, cmdOffset);
                    if (string.Equals(verb, "Rename", StringComparison.OrdinalIgnoreCase)
                        && onRenameIntercept != null)
                    {
                        isRenameSelected = true;
                        Debug.WriteLine("[ShellContextMenu] 拦截 Rename 动词，交给宿主处理");
                    }
                    else
                    {
                        ExecuteCommand(contextMenu, contextMenu3, hwnd, cmdOffset, filePath, screenX, screenY);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellContextMenu] 异常：{ex.Message}\n{ex.StackTrace}");
            }
            finally
            {
                // 14. COM 资源释放（顺序重要）
                if (hMenu != IntPtr.Zero) DestroyMenu(hMenu);

                contextMenu3 = null;
                contextMenu2 = null;
                if (contextMenu is IDisposable dispCtx) dispCtx.Dispose();
                else if (contextMenu != null) Marshal.ReleaseComObject(contextMenu);

                if (parentFolder is IDisposable dispParent) dispParent.Dispose();
                else if (parentFolder != null) Marshal.ReleaseComObject(parentFolder);

                if (desktopFolder is IDisposable dispDesktop) dispDesktop.Dispose();
                else if (desktopFolder != null) Marshal.ReleaseComObject(desktopFolder);

                if (malloc != null)
                {
                    if (pidlFile != IntPtr.Zero) malloc.Free(pidlFile);
                    if (pidlFolder != IntPtr.Zero) malloc.Free(pidlFolder);
                    if (malloc is IDisposable dispMalloc) dispMalloc.Dispose();
                    else Marshal.ReleaseComObject(malloc);
                }
            }

            // ★ 在 COM 资源完全释放后，执行 Rename 拦截回调（在 UI 线程上）
            if (isRenameSelected && onRenameIntercept != null)
            {
                onRenameIntercept.Invoke();
            }
        }

        /// <summary>
        /// 安装临时 WndProc 钩子，处理 IContextMenu2/IContextMenu3 消息。
        /// 使用 GWLP_WNDPROC 子类化而非 HwndSource.AddHook，
        /// 因为 Shell 菜单消息必须在原生 WndProc 层面及时处理。
        /// </summary>
        private static MenuContext InstallWndProcHook(
            IntPtr hwnd,
            IntPtr hMenu,
            IContextMenu2? contextMenu2,
            IContextMenu3? contextMenu3)
        {
            var ctx = new MenuContext
            {
                ContextMenu2 = contextMenu2,
                ContextMenu3 = contextMenu3,
                HMenu = hMenu,
            };

            ctx.OldWndProc = GetWindowLongPtr(hwnd, GWLP_WNDPROC);

            ctx.WndProcDelegate = (hWnd, msg, wParam, lParam) =>
            {
                switch (msg)
                {
                    case WM_INITMENUPOPUP:
                        if (wParam == hMenu)
                        {
                            ctx.ContextMenu2?.HandleMenuMsg(msg, wParam, lParam);
                            ctx.ContextMenu3?.HandleMenuMsg2(msg, wParam, lParam, out _);
                        }
                        break;

                    case WM_DRAWITEM:
                    case WM_MEASUREITEM:
                        ctx.ContextMenu2?.HandleMenuMsg(msg, wParam, lParam);
                        break;

                    case WM_MENUCHAR:
                        ctx.ContextMenu3?.HandleMenuMsg2(msg, wParam, lParam, out _);
                        break;

                    case WM_MENUSELECT:
                        // 转发菜单选中消息以确保子菜单正确展开
                        ctx.ContextMenu3?.HandleMenuMsg2(msg, wParam, lParam, out _);
                        break;
                }

                // 所有消息都继续传递给原 WndProc
                return CallWindowProc(ctx.OldWndProc, hWnd, msg, wParam, lParam);
            };

            ctx.NewWndProc = Marshal.GetFunctionPointerForDelegate(ctx.WndProcDelegate);
            SetWindowLongPtr(hwnd, GWLP_WNDPROC, ctx.NewWndProc);

            return ctx;
        }

        private static void UninstallWndProcHook(IntPtr hwnd, MenuContext ctx)
        {
            SetWindowLongPtr(hwnd, GWLP_WNDPROC, ctx.OldWndProc);

            // 防止 GC 提前回收委托（在 TrackPopupMenuEx 返回前委托必须存活）
            ctx.WndProcDelegate = null;
            ctx.ContextMenu2 = null;
            ctx.ContextMenu3 = null;
        }

        /// <summary>
        /// 查询指定命令偏移对应的 Shell 动词名（如 "open", "Rename", "delete" 等）。
        /// 动词名为规范的英文字符串，不受系统语言影响。
        /// </summary>
        private static string? GetCommandVerb(IContextMenu contextMenu, uint cmdOffset)
        {
            try
            {
                var sb = new StringBuilder(260);
                int hr = contextMenu.GetCommandString(
                    (IntPtr)cmdOffset, GCS_VERBA, IntPtr.Zero, sb, (uint)sb.Capacity);
                if (hr == 0 && sb.Length > 0)
                    return sb.ToString();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellContextMenu] GetCommandString 失败：{ex.Message}");
            }
            return null;
        }

        /// <summary>
        /// 执行用户选中的 Shell 菜单命令。
        /// 优先使用 IContextMenu3（Unicode 感知），回退到 IContextMenu。
        /// </summary>
        private static void ExecuteCommand(
            IContextMenu contextMenu,
            IContextMenu3? contextMenu3,
            IntPtr hwnd,
            uint cmdOffset,
            string filePath,
            int screenX,
            int screenY)
        {
            try
            {
                if (contextMenu3 != null)
                {
                    // 使用 Unicode 感知的扩展结构
                    var infoEx = new CMINVOKECOMMANDINFOEX
                    {
                        cbSize = (uint)Marshal.SizeOf(typeof(CMINVOKECOMMANDINFOEX)),
                        fMask = CMIC_MASK_UNICODE | CMIC_MASK_ASYNCOK,
                        hwnd = hwnd,
                        lpVerb = (IntPtr)cmdOffset,
                        lpVerbW = (IntPtr)cmdOffset,
                        nShow = SW_SHOWNORMAL,
                        ptInvoke = new PointL { x = screenX, y = screenY },
                    };

                    int hr = contextMenu3.InvokeCommand(ref infoEx);
                    if (hr != 0)
                    {
                        Debug.WriteLine($"[ShellContextMenu] InvokeCommand (IContextMenu3) 失败，HRESULT=0x{hr:X8}");
                        // 回退到 IContextMenu
                        ExecuteCommandLegacy(contextMenu, hwnd, cmdOffset);
                    }
                }
                else
                {
                    ExecuteCommandLegacy(contextMenu, hwnd, cmdOffset);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellContextMenu] 执行命令异常：{ex.Message}");
            }
        }

        private static void ExecuteCommandLegacy(IContextMenu contextMenu, IntPtr hwnd, uint cmdOffset)
        {
            var info = new CMINVOKECOMMANDINFO
            {
                cbSize = (uint)Marshal.SizeOf(typeof(CMINVOKECOMMANDINFO)),
                fMask = CMIC_MASK_ASYNCOK,
                hwnd = hwnd,
                lpVerb = (IntPtr)cmdOffset,
                nShow = SW_SHOWNORMAL,
            };

            int hr = contextMenu.InvokeCommand(ref info);
            if (hr != 0)
            {
                Debug.WriteLine($"[ShellContextMenu] InvokeCommand 失败，HRESULT=0x{hr:X8}");
            }
        }
        #endregion
    }
}
