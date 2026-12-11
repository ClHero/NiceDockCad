using System.Runtime.InteropServices;
using System.Text;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// Windows Shell Native Methods - 所有 Shell COM P/Invoke 签名和接口定义集中于此
    /// </summary>
    internal static partial class NativeMethods
    {
        #region Shell 常量

        // SIGDN 常量 - IShellItem.GetDisplayName 的标志
        public const uint SIGDN_NORMALDISPLAY = 0x00000000;
        public const uint SIGDN_PARENTRELATIVEPARSING = 0x80018001;
        public const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
        public const uint SIGDN_PARENTRELATIVEEDITING = 0x80031001;
        public const uint SIGDN_DESKTOPABSOLUTEEDITING = 0x8004c000;
        public const uint SIGDN_FILESYSPATH = 0x80058000;
        public const uint SIGDN_URL = 0x80068000;
        public const uint SIGDN_PARENTRELATIVEFORADDRESSBAR = 0x8007c001;
        public const uint SIGDN_PARENTRELATIVE = 0x80080001;

        // SHGFI 常量 - SHGetFileInfo 的标志
        public const uint SHGFI_ICON = 0x000000100;
        public const uint SHGFI_DISPLAYNAME = 0x000000200;
        public const uint SHGFI_TYPENAME = 0x000000400;
        public const uint SHGFI_ATTRIBUTES = 0x000000800;
        public const uint SHGFI_ICONLOCATION = 0x000001000;
        public const uint SHGFI_EXETYPE = 0x000002000;
        public const uint SHGFI_SYSICONINDEX = 0x000004000;
        public const uint SHGFI_LINKOVERLAY = 0x000008000;
        public const uint SHGFI_SELECTED = 0x000010000;
        public const uint SHGFI_ATTR_SPECIFIED = 0x000020000;
        public const uint SHGFI_LARGEICON = 0x000000000;
        public const uint SHGFI_SMALLICON = 0x000000001;
        public const uint SHGFI_OPENICON = 0x000000002;
        public const uint SHGFI_SHELLICONSIZE = 0x000000004;
        public const uint SHGFI_PIDL = 0x000000008;
        public const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
        public const uint SHGFI_ADDOVERLAYS = 0x000000020;
        public const uint SHGFI_OVERLAYINDEX = 0x000000040;

        // 文件属性常量
        public const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
        public const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

        // IShellItemImageFactory 标志
        public const uint SIIGBF_RESIZETOFIT = 0x00000000;
        public const uint SIIGBF_BIGGERSIZEOK = 0x00000001;
        public const uint SIIGBF_MEMORYONLY = 0x00000002;
        public const uint SIIGBF_ICONONLY = 0x00000004;
        public const uint SIIGBF_THUMBNAILONLY = 0x00000008;
        public const uint SIIGBF_INCACHEONLY = 0x00000010;

        // SHFileOperation 标志
        public const uint FO_MOVE = 0x0001;
        public const uint FO_COPY = 0x0002;
        public const uint FO_DELETE = 0x0003;
        public const uint FO_RENAME = 0x0004;

        public const uint FOF_MULTIDESTFILES = 0x0001;
        public const uint FOF_CONFIRMMOUSE = 0x0002;
        public const uint FOF_SILENT = 0x0004;
        public const uint FOF_RENAMEONCOLLISION = 0x0008;
        public const uint FOF_NOCONFIRMATION = 0x0010;
        public const uint FOF_WANTMAPPINGHANDLE = 0x0020;
        public const uint FOF_ALLOWUNDO = 0x0040;
        public const uint FOF_FILESONLY = 0x0080;
        public const uint FOF_SIMPLEPROGRESS = 0x0100;
        public const uint FOF_NOCONFIRMMKDIR = 0x0200;
        public const uint FOF_NOERRORUI = 0x0400;
        public const uint FOF_NOCOPYSECURITYATTRIBS = 0x0800;
        public const uint FOF_NORECURSION = 0x1000;
        public const uint FOF_NO_CONNECTED_ELEMENTS = 0x2000;
        public const uint FOF_WANTNUKEWARNING = 0x4000;
        public const uint FOF_NORECURSEREPARSE = 0x8000;

        // ShellExecute 常量
        public const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;
        public const uint SEE_MASK_FLAG_NO_UI = 0x00000400;
        public const uint SEE_MASK_UNICODE = 0x00004000;
        public const uint SEE_MASK_NO_CONSOLE = 0x00008000;
        public const uint SEE_MASK_ASYNCOK = 0x00100000;
        public const uint SEE_MASK_NOASYNC = 0x00000100;
        public const uint SEE_MASK_FLAG_DDEWAIT = 0x00000100;
        public const uint SEE_MASK_DOENVSUBST = 0x00000200;

        public const int SW_SHOWNORMAL = 1;
        public const int SW_SHOWDEFAULT = 10;

        #endregion

        #region Shell COM 接口

        /// <summary>
        /// IShellItem - Shell 项的核心接口
        /// </summary>
        [ComImport]
        [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItem
        {
            [PreserveSig]
            int BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);

            [PreserveSig]
            int GetParent(out IShellItem ppsi);

            [PreserveSig]
            int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);

            [PreserveSig]
            int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);

            [PreserveSig]
            int Compare(IShellItem psi, uint hint, out int piOrder);
        }

        /// <summary>
        /// IShellItemImageFactory - 获取 Shell 项的图标/缩略图（含覆盖层）
        /// </summary>
        [ComImport]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, uint flags, out IntPtr phbm);
        }

        /// <summary>
        /// IMalloc - COM 内存分配器接口
        /// </summary>
        [ComImport]
        [Guid("00000002-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMalloc
        {
            [PreserveSig]
            IntPtr Alloc(IntPtr cb);

            [PreserveSig]
            IntPtr Realloc(IntPtr pv, IntPtr cb);

            [PreserveSig]
            void Free(IntPtr pv);

            [PreserveSig]
            IntPtr GetSize(IntPtr pv);

            [PreserveSig]
            int DidAlloc(IntPtr pv);

            [PreserveSig]
            void HeapMinimize();
        }

        #endregion

        #region Win32 结构体

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpVerb;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpFile;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpParameters;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }

        #endregion

        #region Win32 API

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        [return: MarshalAs(UnmanagedType.Interface)]
        public static extern IShellItem SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SHGetFileInfo(
            string pszPath,
            uint dwFileAttributes,
            ref SHFILEINFO psfi,
            uint cbFileInfo,
            uint uFlags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

        [DllImport("shell32.dll")]
        public static extern int SHGetMalloc(out IMalloc ppMalloc);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int LoadString(IntPtr hInstance, uint uID, System.Text.StringBuilder lpBuffer, int nBufferMax);

        #endregion

        #region 窗口消息（主题 / 设置变更广播）

        /// <summary>系统设置发生变更（切换浅色/深色主题时会带 "ImmersiveColorSet" 参数广播）。</summary>
        public const int WM_SETTINGCHANGE = 0x001A;

        /// <summary>视觉样式主题已更换。</summary>
        public const int WM_THEMECHANGED = 0x031A;

        /// <summary>DWM 配色（强调色）已变更。</summary>
        public const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;

        #endregion

        #region 亚克力 / 云母背景（窗口合成与 DWM）

        /// <summary>Accent 状态：SetWindowCompositionAttribute 的 WCA_ACCENT_POLICY 取值。</summary>
        public enum AccentState
        {
            ACCENT_DISABLED = 0,
            ACCENT_ENABLE_GRADIENT = 1,
            ACCENT_ENABLE_TRANSPARENTGRADIENT = 2,
            ACCENT_ENABLE_BLURBEHIND = 3,
            /// <summary>
            /// 亚克力（磨砂玻璃）：DWM 对窗口背后的桌面内容做实时模糊并叠加 GradientColor 着色。
            /// ★ 这是唯一能用在分层窗口（AllowsTransparency=True）上的实时模糊方案 ——
            ///   Windows 11 的 Mica（DWMWA_SYSTEMBACKDROP_TYPE）在分层窗口上不生效。
            /// </summary>
            ACCENT_ENABLE_ACRYLICBLURBEHIND = 4,
            ACCENT_INVALID_STATE = 5
        }

        public enum WindowCompositionAttribute
        {
            WCA_UNDEFINED = 0,
            WCA_NCRENDERING_ENABLED = 1,
            WCA_NCRENDERING_POLICY = 2,
            WCA_TRANSITIONS_FORCEDISABLED = 3,
            WCA_ALLOW_NCPAINT = 4,
            WCA_CAPTION_BUTTON_BOUNDS = 5,
            WCA_NONCLIENT_RTL_LAYOUT = 6,
            WCA_FORCE_ICONIC_REPRESENTATION = 7,
            WCA_EXTENDED_FRAME_BOUNDS = 8,
            WCA_HAS_ICONIC_BITMAP = 9,
            WCA_THEME_ATTRIBUTES = 10,
            WCA_NCRENDERING_EXILED = 11,
            WCA_NCADORNMENTINFO = 12,
            WCA_EXCLUDED_FROM_LIVEPREVIEW = 13,
            WCA_VIDEO_OVERLAY_ACTIVE = 14,
            WCA_FORCE_ACTIVEWINDOW_APPEARANCE = 15,
            WCA_DISALLOW_PEEK = 16,
            WCA_CLOAK = 17,
            WCA_CLOAKED = 18,
            WCA_ACCENT_POLICY = 19,
            WCA_FREEZE_REPRESENTATION = 20,
            WCA_EVER_UNCLOAKED = 21,
            WCA_VISUAL_OWNER = 22,
            WCA_LAST = 23
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ACCENT_POLICY
        {
            public AccentState AccentState;
            /// <summary>
            /// 位标志。亚克力下传 2：让着色覆盖整个窗口客户区
            /// （传 0 时部分系统版本只在边框附近着色，中间是纯模糊）。
            /// </summary>
            public uint AccentFlags;
            /// <summary>着色颜色，格式为 <c>0xAABBGGRR</c>（注意是 BGRA，与 WPF 的 RGB 顺序相反）。</summary>
            public uint GradientColor;
            public uint AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINCOMPATTRDATA
        {
            public WindowCompositionAttribute Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        /// <summary>
        /// 设置窗口合成属性（未公开 API，但自 Win10 起稳定可用）。
        /// 失败时返回 0（BOOL FALSE），不会抛异常。
        /// </summary>
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref WINCOMPATTRDATA data);

        // ---- DWM：Windows 11 的云母 / 系统亚克力 ----
        // 当前未启用（见 AcrylicService 说明：分层窗口上不生效），保留以便后续给非分层窗口使用。
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        public enum DWM_SYSTEMBACKDROP_TYPE
        {
            DWMSBT_AUTO = 0,
            DWMSBT_NONE = 1,
            DWMSBT_MAINWINDOW = 2,      // Mica
            DWMSBT_TRANSIENTWINDOW = 3, // Acrylic
            DWMSBT_TABBEDWINDOW = 4     // Mica Alt
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        public static extern int DwmSetWindowAttribute(
            IntPtr hwnd, int attribute, ref int value, int valueSize);

        // ---- 窗口圆角区域（WinForms 菜单用；WPF 分层窗口走 CornerRadius）----

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

        /// <summary>
        /// 设置窗口区域。成功后 <b>hRgn 的所有权归系统</b>，不要手动 DeleteObject；
        /// 再次调用时旧区域由系统自动释放。
        /// </summary>
        [DllImport("user32.dll")]
        public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        #endregion

        #region 全局热键 API (user32.dll)

        /// <summary>
        /// 注册进程级全局热键。任何前台程序下按下该组合都会向 hWnd 发送 WM_HOTKEY。
        /// </summary>
        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);

        /// <summary>
        /// 注销先前注册的全局热键。
        /// </summary>
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        #endregion

        #region BHID 常量 (BindToHandler 的 Handler ID)

        public static readonly Guid BHID_SFUIObject = new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5");
        public static readonly Guid BHID_SFViewObject = new Guid("3981e226-f559-11d3-8e3a-00c04f6837d5");
        public static readonly Guid BHID_Storage = new Guid("3981e227-f559-11d3-8e3a-00c04f6837d5");
        public static readonly Guid BHID_Stream = new Guid("3981e228-f559-11d3-8e3a-00c04f6837d5");
        public static readonly Guid BHID_LinkTargetItem = new Guid("3981e229-f559-11d3-8e3a-00c04f6837d5");
        public static readonly Guid BHID_StorageEnum = new Guid("3981e22a-f559-11d3-8e3a-00c04f6837d5");
        public static readonly Guid BHID_Transfer = new Guid("3981e22b-f559-11d3-8e3a-00c04f6837d5");
        public static readonly Guid BHID_PropertyStore = new Guid("0384e1a4-1523-439c-a4c8-ab911052f586");
        public static readonly Guid BHID_ThumbnailHandler = new Guid("7b2e650c-8c20-4f4a-b09e-6597afc2f6b8");
        public static readonly Guid BHID_EnumItems = new Guid("94f60519-53ff-4350-9e52-0b4d3d4ef474");
        public static readonly Guid BHID_DataObject = new Guid("b8c0bd9f-ed24-455c-83e6-d5390c4559d4");
        public static readonly Guid BHID_AssociationArray = new Guid("bea9ef17-82f1-4462-9b80-27587203d844");
        public static readonly Guid BHID_Filter = new Guid("38d08778-f557-4690-9640-2756a3567d63");
        public static readonly Guid BHID_EnumAssocHandlers = new Guid("b8ab0b9c-c2c9-4a7e-918d-315510d2748a");
        public static readonly Guid BHID_ItemIdentity = new Guid("a36964d7-53ff-4350-9e52-0b4d3d4ef474");
        public static readonly Guid BHID_FilePlaceholder = new Guid("8677dcec-2d51-4f17-9324-af31e1c71e32");

        #endregion

        #region SFGAO 常量 (Shell 项属性)

        public const uint SFGAO_CANCOPY = 0x00000001;
        public const uint SFGAO_CANMOVE = 0x00000002;
        public const uint SFGAO_CANLINK = 0x00000004;
        public const uint SFGAO_STORAGE = 0x00000008;
        public const uint SFGAO_CANRENAME = 0x00000010;
        public const uint SFGAO_CANDELETE = 0x00000020;
        public const uint SFGAO_HASPROPSHEET = 0x00000040;
        public const uint SFGAO_DROPTARGET = 0x00000100;
        public const uint SFGAO_CAPABILITYMASK = 0x00000177;
        public const uint SFGAO_ENCRYPTED = 0x00002000;
        public const uint SFGAO_ISSLOW = 0x00004000;
        public const uint SFGAO_GHOSTED = 0x00008000;
        public const uint SFGAO_LINK = 0x00010000;
        public const uint SFGAO_SHARE = 0x00020000;
        public const uint SFGAO_READONLY = 0x00040000;
        public const uint SFGAO_HIDDEN = 0x00080000;
        public const uint SFGAO_DISPLAYATTRMASK = 0x000FC000;
        public const uint SFGAO_FILESYSANCESTOR = 0x10000000;
        public const uint SFGAO_FOLDER = 0x20000000;
        public const uint SFGAO_FILESYSTEM = 0x40000000;
        public const uint SFGAO_HASSUBFOLDER = 0x80000000;
        public const uint SFGAO_CONTENTSMASK = 0x80000000;
        public const uint SFGAO_VALIDATE = 0x01000000;
        public const uint SFGAO_REMOVABLE = 0x02000000;
        public const uint SFGAO_COMPRESSED = 0x04000000;
        public const uint SFGAO_BROWSABLE = 0x08000000;
        public const uint SFGAO_NONENUMERATED = 0x00100000;
        public const uint SFGAO_NEWCONTENT = 0x00200000;
        public const uint SFGAO_CANMONIKER = 0x00400000;
        public const uint SFGAO_HASSTORAGE = 0x00400000;
        public const uint SFGAO_STREAM = 0x00400000;
        public const uint SFGAO_STORAGEANCESTOR = 0x00800000;
        public const uint SFGAO_STORAGECAPMASK = 0x70C50008;
        public const uint SFGAO_PKEYSFGAOMASK = 0x81044000;

        #endregion

        #region PIDL 相关 API 和结构体

        /// <summary>
        /// CIDA 结构体 - CFSTR_SHELLIDLIST 格式的数据结构
        /// 包含多个 PIDL（Item ID List），用于 Shell 拖拽
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct CIDA
        {
            /// <summary>
            /// PIDL 的数量
            /// </summary>
            public uint cidl;

            /// <summary>
            /// 偏移量数组（第一个是父文件夹的 PIDL 偏移，后面是每个项目的 PIDL 偏移）
            /// 注意：这是一个可变长度数组，这里只声明第一个元素
            /// </summary>
            public uint aoffset;
        }

        /// <summary>
        /// 从路径解析显示名称，获取 PIDL
        /// </summary>
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHParseDisplayName(
            string pszName,
            IntPtr pbc,
            out IntPtr ppidl,
            uint sfgaoIn,
            out uint psfgaoOut);

        /// <summary>
        /// 获取 PIDL 的大小（字节）
        /// </summary>
        [DllImport("shell32.dll")]
        public static extern uint ILGetSize(IntPtr pidl);

        /// <summary>
        /// 释放 PIDL
        /// </summary>
        [DllImport("shell32.dll")]
        public static extern void ILFree(IntPtr pidl);

        /// <summary>
        /// 从 IShellItem 获取 PIDL
        /// </summary>
        [DllImport("shell32.dll")]
        public static extern int SHGetIDListFromObject(
            IntPtr punk,
            out IntPtr ppidl);

        #endregion

        #region Win32 文件拖放（P/Invoke 唯一声明地：IconPage.FileDrop 经 using static 调用）
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
        public static extern uint DragQueryFile(IntPtr hDrop, uint iFile, IntPtr lpszFile, uint cch);

        [DllImport("shell32.dll")]
        public static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

        [DllImport("shell32.dll")]
        public static extern void DragFinish(IntPtr hDrop);
        #endregion

        // ============================================================================
        // 以下为 #10「P/Invoke 收拢」第二批：原先散落在 MonitorService / WindowDragService /
        // ShellContextMenuService / IconPage.KeyboardHook / IconExtractService / ShellItemService
        // 里的本地 [DllImport] 及其依赖的 struct / delegate / 常量，全部集中到本文件。
        // 业务文件只用 using static 引用，不再重复声明。
        //
        // ★ 类型命名刻意带模块前缀（MonitorRECT / DragRECT / HookRECT …）：
        //   多个模块各自有字段名大小写不同的 RECT，共用一个名字会串味；
        //   业务文件通过 using 别名保持原有短名，调用点一行都不用改。
        // ============================================================================

        #region 图标提取 / Shell 内存（IconExtractService、ShellItemService）

        /// <summary>IconExtractService 曾用本地 SHGetFileInfo/SHFILEINFO，现复用「Win32 API」region 中已有的同一组声明。</summary>
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory", SetLastError = false)]
        public static extern void CopyMemory(IntPtr dest, IntPtr src, uint count);

        #endregion

        #region 显示器拓扑 / Per-Monitor DPI（MonitorService）

        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(System.Drawing.Point pt, int dwFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromRect(ref MonitorRECT lprc, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("user32.dll")]
        public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        public delegate bool MonitorEnumProc(IntPtr hmonitor, IntPtr hdcMonitor, ref MonitorRECT lprcMonitor, IntPtr dwData);

        /// <summary>Win32 RECT（物理像素，小写字段名，与 MonitorService 原本地定义一致）。</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct MonitorRECT
        {
            public int left, top, right, bottom;
        }

        /// <summary>Win32 MONITORINFOEX（含设备名，用于比较「最近屏是否为自身」）。</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public MonitorRECT rcMonitor;
            public MonitorRECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        #endregion

        #region 窗口拖拽 / 命中测试（WindowDragService）

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern bool ScreenToClient(IntPtr hWnd, ref DragPOINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out DragPOINT lpPoint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out DragRECT lpRect);

        [StructLayout(LayoutKind.Sequential)]
        public struct DragPOINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DragRECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
            public int Width => right - left;
            public int Height => bottom - top;
        }

        #endregion

        #region 低层键盘钩子 / QuickLook 预览窗置顶 / 窗口子类化（IconPage.*、ShellContextMenuService）

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        public delegate IntPtr WindowProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public int vkCode;
            public int scanCode;
            public int flags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        /// <summary>Win32 RECT（大写字段名，与 IconPage.KeyboardHook / QuickLook 原本地定义一致）。</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct HookRECT
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern IntPtr GetFocus();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out HookRECT lpRect);

        // ★ 64 位安全：GetWindowLong 在 x64 下返回 32 位 LONG，取扩展样式 / 窗口过程指针会被截断。
        //   KeyboardHook 与 ShellContextMenuService 原先各存一份完全相同的声明，这里合并为一处。
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, WindowProcDelegate dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr CallWindowProc(
            IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        public const int WH_KEYBOARD_LL = 13;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int GWL_EXSTYLE = -20;
        public const int GWLP_WNDPROC = -4;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        #endregion

        #region Shell 右键菜单（ShellContextMenuService）

        [DllImport("shell32.dll")]
        public static extern int SHGetDesktopFolder(out IShellFolder ppshf);

        /// <summary>
        /// 把「父文件夹的绝对 PIDL」与「SetNameOf 返回的子项相对 PIDL」拼成绝对 PIDL。
        /// 返回值由 Shell 分配器持有，用完必须交给 IMalloc.Free / CoTaskMemFree。
        /// </summary>
        [DllImport("shell32.dll")]
        public static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

        /// <summary>绝对 PIDL → 完整文件系统路径。SHGDN_FORPARSING 与显示名可能不同，必须以此为准。</summary>
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SHGetPathFromIDListW(IntPtr pidl, StringBuilder pszPath);

        [DllImport("user32.dll")]
        public static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll")]
        public static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll")]
        public static extern int GetMenuItemCount(IntPtr hMenu);

        /// <summary>
        /// 读取菜单项的文本 / 命令 ID。GetCommandString(GCS_VERB) 在部分 Shell 版本不可用，
        /// 枚举菜单项文本是识别「重命名」等内置动词的可靠兜底通道。
        /// dwTypeData 由调用方分配 Unicode 缓冲并写入指针，避免自动编组带来的字符集歧义。
        /// </summary>
        [DllImport("user32.dll", EntryPoint = "GetMenuItemInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetMenuItemInfo(
            IntPtr hMenu, uint uItem,
            [MarshalAs(UnmanagedType.Bool)] bool fByPosition,
            ref MENUITEMINFO lpmii);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MENUITEMINFO
        {
            public uint cbSize;
            public uint fMask;
            public uint fType;
            public uint fState;
            public uint wID;
            public IntPtr hSubMenu;
            public IntPtr hbmpChecked;
            public IntPtr hbmpUnchecked;
            public IntPtr dwItemData;
            public IntPtr dwTypeData;
            public uint cch;
            public IntPtr hbmpItem;
        }

        [DllImport("user32.dll")]
        public static extern uint TrackPopupMenuEx(
            IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        /// <summary>STRRET（IShellFolder.GetDisplayNameOf 用，随接口一并从业务文件收拢）。</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STRRET
        {
            public uint uType;
            public IntPtr pOleStr;
            public uint uOffset;
            public IntPtr cStr;
        }

        /// <summary>
        /// IShellFolder COM 接口。SHGetDesktopFolder 的签名需要它，故从 ShellContextMenuService
        /// 一并移入；业务文件通过 using static 继续用短名，调用点不变。
        /// </summary>
        [ComImport]
        [Guid("000214E6-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellFolder
        {
            void ParseDisplayName(IntPtr hwnd, IntPtr pbc,
                [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName,
                out uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);
            void EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);
            void BindToObject(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);
            void BindToStorage(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);
            [PreserveSig]
            int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
            void CreateViewObject(IntPtr hwndOwner, [In] ref Guid riid, out IntPtr ppv);
            void GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
            void GetUIObjectOf(IntPtr hwndOwner, uint cidl,
                [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl,
                [In] ref Guid riid, uint rgfReserved, out IntPtr ppv);
            void GetDisplayNameOf(IntPtr pidl, uint uFlags, out STRRET pName);
            void SetNameOf(IntPtr hwnd, IntPtr pidl,
                [MarshalAs(UnmanagedType.LPWStr)] string pszName, uint uFlags, out IntPtr ppidlOut);
        }

        /// <summary>IShellView::GetItemObject 的「背景」项：文件夹视图空白处右键菜单。</summary>
        public const uint SVGIO_BACKGROUND = 0x00000000;

        public static readonly Guid IID_IShellView = new Guid("000214E3-0000-0000-C000-000000000046");
        public static readonly Guid IID_IContextMenu = new Guid("000214E4-0000-0000-C000-000000000046");
        public static readonly Guid IID_IServiceProvider = new Guid("6D5140C1-7436-11CE-8034-00AA006009FA");

        /// <summary>
        /// IShellView —— 仅需 GetItemObject(SVGIO_BACKGROUND) 取得文件夹背景菜单。
        /// ★ COM vtable 顺序必须完整（含 IOleWindow 两个方法），少一个方法就会调到错位函数而崩溃。
        /// 这里只为拿菜单，不会调用 CreateViewWindow，不需要真正嵌入 Explorer 视图。
        /// </summary>
        [ComImport]
        [Guid("000214E3-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellView
        {
            [PreserveSig] int GetWindow(out IntPtr phwnd);
            [PreserveSig] int ContextSensitiveHelp(bool fEnterMode);
            [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
            [PreserveSig] int EnableModeless(bool fEnable);
            [PreserveSig] int UIActivate(uint uState);
            [PreserveSig] int Refresh();
            [PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWndView);
            [PreserveSig] int DestroyViewWindow();
            [PreserveSig] int GetCurrentInfo(IntPtr pfs);
            [PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
            [PreserveSig] int SaveViewState();
            [PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
            [PreserveSig] int GetItemObject(uint uItem, [In] ref Guid riid, out IntPtr ppv);
        }

        /// <summary>IObjectWithSite：把宿主服务站点挂给 IContextMenu，供第三方扩展查询。</summary>
        [ComImport]
        [Guid("FC4801A3-2BA9-11CF-A229-00AA003D7352")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IObjectWithSite
        {
            [PreserveSig] int SetSite([MarshalAs(UnmanagedType.IUnknown)] object pUnkSite);
            [PreserveSig] int GetSite([In] ref Guid riid, out IntPtr ppvSite);
        }

        /// <summary>IServiceProvider（COM 版 QueryService，Shell 扩展用它索要 IShellBrowser 等宿主服务）。</summary>
        [ComImport]
        [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IServiceProvider
        {
            [PreserveSig] int QueryService([In] ref Guid guidService, [In] ref Guid riid, out IntPtr ppvObject);
        }

        #endregion

        #region CFSTR 常量 - 剪贴板格式名称

        /// <summary>
        /// Shell ID List 格式 - 用于 Shell 拖拽
        /// </summary>
        public const string CFSTR_SHELLIDLIST = "Shell IDList Array";

        /// <summary>
        /// Shell 拖拽效果格式
        /// </summary>
        public const string CFSTR_PREFERREDDROPEFFECT = "Preferred DropEffect";

        /// <summary>
        /// 执行 Shell 命令格式
        /// </summary>
        public const string CFSTR_SHELLDROPHANDLER = "Shell DropHandler";

        #endregion

    }
}
