using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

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
