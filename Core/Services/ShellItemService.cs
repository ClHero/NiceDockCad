using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using static NiceDockCad.Core.Helpers.NativeMethods;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// Shell Item 服务 - 封装 IShellItem 相关操作
    /// 负责创建 Shell 项、获取图标（含覆盖层）、获取显示名称、打开文件等
    /// </summary>
    public class ShellItemService
    {
        #region 单例模式
        private static readonly Lazy<ShellItemService> _instance = new(() => new ShellItemService());
        public static ShellItemService Instance => _instance.Value;
        #endregion

        #region IShellItem 创建与释放

        /// <summary>
        /// 从文件路径创建 IShellItem
        /// </summary>
        /// <param name="filePath">文件或文件夹路径</param>
        /// <returns>IShellItem 接口指针，失败返回 IntPtr.Zero</returns>
        public IntPtr CreateShellItem(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                    return IntPtr.Zero;

                Guid iidShellItem = typeof(IShellItem).GUID;
                var shellItem = SHCreateItemFromParsingName(filePath, IntPtr.Zero, iidShellItem);
                if (shellItem == null)
                    return IntPtr.Zero;

                return Marshal.GetComInterfaceForObject(shellItem, typeof(IShellItem));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 创建 ShellItem 失败：{filePath}，{ex.Message}");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// 释放 IShellItem 指针
        /// </summary>
        public void ReleaseShellItem(IntPtr shellItemPtr)
        {
            if (shellItemPtr != IntPtr.Zero)
            {
                try
                {
                    Marshal.Release(shellItemPtr);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[ShellItemService] 释放 ShellItem 失败：{ex.Message}");
                }
            }
        }

        /// <summary>
        /// 从指针获取 IShellItem 接口
        /// </summary>
        private IShellItem? GetShellItem(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return null;
            try
            {
                return (IShellItem)Marshal.GetObjectForIUnknown(ptr);
            }
            catch
            {
                return null;
            }
        }

        #endregion

        #region 名称获取

        /// <summary>
        /// 获取 Shell 项的显示名称（与资源管理器一致）
        /// </summary>
        public string GetDisplayName(IntPtr shellItemPtr)
        {
            var shellItem = GetShellItem(shellItemPtr);
            if (shellItem == null) return string.Empty;

            try
            {
                string name;
                int hr = shellItem.GetDisplayName(SIGDN_NORMALDISPLAY, out name);
                if (hr == 0 && !string.IsNullOrEmpty(name))
                    return name;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 获取显示名称失败：{ex.Message}");
            }

            return string.Empty;
        }

        /// <summary>
        /// 获取 Shell 项的文件系统路径
        /// </summary>
        public string GetFileSystemPath(IntPtr shellItemPtr)
        {
            var shellItem = GetShellItem(shellItemPtr);
            if (shellItem == null) return string.Empty;

            try
            {
                string path;
                int hr = shellItem.GetDisplayName(SIGDN_FILESYSPATH, out path);
                if (hr == 0 && !string.IsNullOrEmpty(path))
                    return path;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 获取文件系统路径失败：{ex.Message}");
            }

            return string.Empty;
        }

        /// <summary>
        /// 获取 Shell 项的解析路径（用于排序）
        /// </summary>
        public string GetSortKey(IntPtr shellItemPtr)
        {
            var shellItem = GetShellItem(shellItemPtr);
            if (shellItem == null) return string.Empty;

            try
            {
                // 使用文件系统路径作为排序键
                string path;
                int hr = shellItem.GetDisplayName(SIGDN_FILESYSPATH, out path);
                if (hr == 0 && !string.IsNullOrEmpty(path))
                    return path.ToLowerInvariant();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 获取排序键失败：{ex.Message}");
            }

            return string.Empty;
        }

        #endregion

        #region 图标获取（含覆盖层）

        /// <summary>
        /// 把「包装 GDI 句柄」的 BitmapSource 深拷贝为独立的、已冻结的像素位图。
        /// <para>
        /// ★ 关键：<c>Imaging.CreateBitmapSourceFromHIcon/HBitmap</c> 返回的对象只是
        /// 包了 HICON/HBITMAP 句柄，不是像素副本。句柄在调用方 finally 里被
        /// DestroyIcon/DeleteObject 销毁后，这个位图被缓存复用（IconBitmap 随内存缓存
        /// 长期驻留），句柄被系统回收／重用时就渲染成纯白图标 —— 表现为「反复打开后
        /// 部分图标变白」。因此必须在句柄仍有效时把像素真正拷出来，脱离原生资源。
        /// </para>
        /// </summary>
        private static BitmapSource? CloneToFrozenBitmap(BitmapSource? source)
        {
            if (source == null) return null;
            try
            {
                // 统一转成 Pbgra32 再 CopyPixels：强制材料化像素，彻底脱离 GDI 句柄。
                var converted = new FormatConvertedBitmap(
                    source, System.Windows.Media.PixelFormats.Pbgra32, null, 0);
                int stride = converted.PixelWidth * 4; // Pbgra32 = 4 字节/像素
                var pixels = new byte[stride * converted.PixelHeight];
                converted.CopyPixels(pixels, stride, 0);

                var frozen = new WriteableBitmap(
                    converted.PixelWidth, converted.PixelHeight,
                    converted.DpiX, converted.DpiY,
                    System.Windows.Media.PixelFormats.Pbgra32, null);
                frozen.WritePixels(
                    new Int32Rect(0, 0, converted.PixelWidth, converted.PixelHeight),
                    pixels, stride, 0);
                if (frozen.CanFreeze) frozen.Freeze();
                return frozen;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 图标像素深拷贝失败：{ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 把 System.Drawing.Icon 光栅化为独立的、已冻结的 WPF 位图。
        /// <para>
        /// ★ 为什么不用 <c>Imaging.CreateBitmapSourceFromHIcon</c>：它返回的是包装 HICON 句柄的
        /// InteropBitmap，像素是【延迟读取】的，且可能绑定到创建线程的 Dispatcher。后台 MTA 线程
        /// （图标预提取）上偶发读不到正确像素 → 缓存住一块全白位图，之后每次显示都是白图标；
        /// 而刷新走 UI 线程同步提取却正常 —— 这正是「刷新恢复、隐藏再显示又变白」的根因。
        /// </para>
        /// <para>
        /// 改用 <c>Icon.ToBitmap()</c>（纯 GDI+ 光栅化，与 STA/MTA 无关）+ LockBits/Marshal.Copy
        /// 读像素 + WriteableBitmap，彻底脱离 HICON 句柄与 Dispatcher，后台/UI 两条路径结果一致。
        /// </para>
        /// </summary>
        private static BitmapSource? RasterizeIcon(Icon icon)
        {
            try
            {
                using var bmp = icon.ToBitmap();
                var rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
                var data = bmp.LockBits(rect,
                    System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    int stride = data.Stride;
                    var pixels = new byte[stride * bmp.Height];
                    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);

                    var frozen = new WriteableBitmap(
                        bmp.Width, bmp.Height, 96, 96,
                        System.Windows.Media.PixelFormats.Bgra32, null);
                    frozen.WritePixels(
                        new Int32Rect(0, 0, bmp.Width, bmp.Height), pixels, stride, 0);
                    frozen.Freeze();
                    return frozen;
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 图标光栅化失败：{ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 后台预提取专用：只走线程友好的 SHGetFileInfo，避开需要 STA 单元的接口，
        /// 并把结果冻结，使其能在后台线程创建、UI 线程直接贴现。
        /// <para>供 <c>IconBitmapPrefetchService</c> 调用（该服务已改用 STA 工作线程）。
        /// UI 渲染遇到 null 时会退回到常规 GetIcon / 占位图，不影响正确性。</para>
        /// <para>★ .url 例外：Internet 快捷方式的图标由 Shell 的 URL 图标处理程序按
        ///   IconFile 解析，该处理程序只在 STA 单元工作。若本方法被 MTA 线程调用，
        ///   .url 会静默退化成「通用网页快捷方式」空白图标并被缓存 → 图标页首次显示全白、
        ///   刷新才恢复。因此这里对 .url 做一次 STA 兜底，调用方即使在线程池线程也安全。</para>
        /// </summary>
        public BitmapSource? GetIconForBackground(string filePath, int size)
        {
            if (string.IsNullOrEmpty(filePath)) return null;

            if (IsInternetShortcut(filePath) && Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                return ExtractOnStaThread(filePath, size);

            var bitmap = GetIconFromSHGetFileInfo(filePath, size);
            if (bitmap != null && bitmap.CanFreeze && !bitmap.IsFrozen)
                bitmap.Freeze();
            return bitmap;
        }

        /// <summary>是否为 .url（Internet 快捷方式）文件。</summary>
        private static bool IsInternetShortcut(string path)
            => path.EndsWith(".url", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 在临时 STA 线程上提取一次图标（.url 专用兜底）。
        /// 提取结果已是冻结位图，可安全带回调用线程。
        /// </summary>
        private BitmapSource? ExtractOnStaThread(string filePath, int size)
        {
            BitmapSource? result = null;
            try
            {
                var thread = new Thread(() => result = GetIconFromSHGetFileInfo(filePath, size))
                {
                    IsBackground = true,
                    Name = "ShellIconSTA"
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                thread.Join();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] STA 线程提取 .url 图标失败：{filePath}，{ex.Message}");
                return null;
            }

            if (result != null && result.CanFreeze && !result.IsFrozen)
                result.Freeze();
            return result;
        }

        /// <summary>
        /// 获取 Shell 项的图标（含覆盖层，如快捷方式箭头）
        /// 优先使用 SHGetFileInfo（稳定可靠），IShellItemImageFactory 作为备选
        /// </summary>
        /// <param name="filePath">文件或文件夹路径</param>
        /// <param name="size">图标大小（像素）</param>
        /// <returns>BitmapSource，失败返回 null</returns>
        public BitmapSource? GetIcon(string filePath, int size)
        {
            if (string.IsNullOrEmpty(filePath)) return null;

            // 方法1：SHGetFileInfo（首选，稳定可靠，支持覆盖层）
            var icon = GetIconFromSHGetFileInfo(filePath, size);
            if (icon != null) return icon;

            // 方法2：IShellItemImageFactory（备选）
            IntPtr shellItem = CreateShellItem(filePath);
            if (shellItem != IntPtr.Zero)
            {
                try
                {
                    icon = GetIconFromImageFactory(shellItem, size);
                    if (icon != null) return icon;
                }
                finally
                {
                    ReleaseShellItem(shellItem);
                }
            }

            return null;
        }

        /// <summary>
        /// 从 ShellItemPtr 获取图标（兼容旧接口）
        /// </summary>
        public BitmapSource? GetIcon(IntPtr shellItemPtr, int size)
        {
            if (shellItemPtr == IntPtr.Zero) return null;

            // 先尝试从路径获取（更稳定）
            string path = GetFileSystemPath(shellItemPtr);
            if (!string.IsNullOrEmpty(path))
            {
                var icon = GetIconFromSHGetFileInfo(path, size);
                if (icon != null) return icon;
            }

            // 再试 ImageFactory
            return GetIconFromImageFactory(shellItemPtr, size);
        }

        /// <summary>
        /// 使用 IShellItemImageFactory 获取图标（含覆盖层）
        /// </summary>
        private BitmapSource? GetIconFromImageFactory(IntPtr shellItemPtr, int size)
        {
            if (shellItemPtr == IntPtr.Zero) return null;

            try
            {
                var shellItem = (IShellItem)Marshal.GetObjectForIUnknown(shellItemPtr);
                if (shellItem == null) return null;

                // 查询 IShellItemImageFactory 接口
                Guid iidImageFactory = typeof(IShellItemImageFactory).GUID;
                IntPtr imageFactoryPtr;
                int hr = shellItem.BindToHandler(
                    IntPtr.Zero,
                    BHID_ImageFactory,
                    iidImageFactory,
                    out imageFactoryPtr);

                if (hr != 0 || imageFactoryPtr == IntPtr.Zero)
                    return null;

                try
                {
                    var imageFactory = (IShellItemImageFactory)Marshal.GetObjectForIUnknown(imageFactoryPtr);
                    if (imageFactory == null) return null;

                    SIZE sz = new SIZE { cx = size, cy = size };
                    IntPtr hbm;

                    // SIIGBF_ICONONLY - 只获取图标（含覆盖层）
                    hr = imageFactory.GetImage(sz, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out hbm);
                    if (hr != 0 || hbm == IntPtr.Zero)
                        return null;

                    try
                    {
                        // HBITMAP → BitmapSource → 像素深拷贝并冻结：
                        // CreateBitmapSourceFromHBitmap 只包装 hbm 句柄，DeleteObject 后
                        // 缓存复用的位图会变白；必须在句柄有效时拷贝出独立像素。
                        var wrapped = Imaging.CreateBitmapSourceFromHBitmap(
                            hbm,
                            IntPtr.Zero,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                        return CloneToFrozenBitmap(wrapped);
                    }
                    finally
                    {
                        DeleteObject(hbm);
                    }
                }
                finally
                {
                    Marshal.Release(imageFactoryPtr);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] IShellItemImageFactory 获取图标失败：{ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 使用 SHGetFileInfo 获取图标（回退方案）
        /// </summary>
        private BitmapSource? GetIconFromSHGetFileInfo(string filePath, int size)
        {
            try
            {
                SHFILEINFO shfi = new SHFILEINFO();
                uint flags = SHGFI_ICON | SHGFI_ADDOVERLAYS;

                if (size >= 32)
                    flags |= SHGFI_LARGEICON;
                else
                    flags |= SHGFI_SMALLICON;

                // 检查文件是否存在
                bool fileExists = File.Exists(filePath);
                bool dirExists = Directory.Exists(filePath);
                if (!fileExists && !dirExists)
                    flags |= SHGFI_USEFILEATTRIBUTES;

                IntPtr result = SHGetFileInfo(filePath, FILE_ATTRIBUTE_NORMAL, ref shfi,
                    (uint)Marshal.SizeOf(shfi), flags);

                if (result == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
                    return null;

                try
                {
                    // Icon → 独立冻结位图。★ 必须在句柄有效时光栅化出像素：
                    // 用 GDI+ ToBitmap 而非 Imaging.CreateBitmapSourceFromHIcon（后者包装 HICON、
                    // 延迟解码绑 Dispatcher，后台线程会偶发全白并缓存）。句柄在 finally 销毁，
                    // 像素已拷入 WriteableBitmap，不再依赖原生资源。
                    using (Icon icon = Icon.FromHandle(shfi.hIcon))
                    {
                        return RasterizeIcon(icon);
                    }
                }
                finally
                {
                    DestroyIcon(shfi.hIcon);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] SHGetFileInfo 获取图标失败：{ex.Message}");
                return null;
            }
        }

        #endregion

        #region 打开 Shell 项

        /// <summary>
        /// 打开 Shell 项（双击打开）
        /// 使用 ShellExecuteEx，确保 UWP 应用、特殊文件夹等能正确打开
        /// </summary>
        public bool OpenItem(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                    return false;

                SHELLEXECUTEINFO sei = new SHELLEXECUTEINFO();
                sei.cbSize = Marshal.SizeOf(sei);
                sei.fMask = SEE_MASK_INVOKEIDLIST | SEE_MASK_NOASYNC;
                sei.hwnd = IntPtr.Zero;
                sei.lpVerb = "open";
                sei.lpFile = filePath;
                sei.nShow = SW_SHOWNORMAL;

                bool result = ShellExecuteEx(ref sei);
                if (!result)
                {
                    int error = Marshal.GetLastWin32Error();
                    Debug.WriteLine($"[ShellItemService] ShellExecuteEx 失败，错误码：{error}");

                    // 回退到 Process.Start
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = filePath,
                            UseShellExecute = true
                        });
                        return true;
                    }
                    catch (Exception ex2)
                    {
                        Debug.WriteLine($"[ShellItemService] Process.Start 也失败：{ex2.Message}");
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 打开文件失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 显示文件/文件夹的属性对话框
        /// </summary>
        public bool ShowProperties(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath))
                    return false;

                SHELLEXECUTEINFO sei = new SHELLEXECUTEINFO();
                sei.cbSize = Marshal.SizeOf(sei);
                sei.fMask = SEE_MASK_INVOKEIDLIST | SEE_MASK_NOASYNC;
                sei.hwnd = IntPtr.Zero;
                sei.lpVerb = "properties";
                sei.lpFile = filePath;
                sei.nShow = SW_SHOWNORMAL;

                bool result = ShellExecuteEx(ref sei);
                if (!result)
                {
                    int error = Marshal.GetLastWin32Error();
                    Debug.WriteLine($"[ShellItemService] 显示属性失败，错误码：{error}");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 显示属性失败：{ex.Message}");
                return false;
            }
        }

        #endregion

        #region 文件操作（SHFileOperation）

        /// <summary>
        /// 移动文件/文件夹（使用 SHFileOperation，与资源管理器行为一致）
        /// </summary>
        /// <param name="fromPath">源路径</param>
        /// <param name="toPath">目标路径</param>
        /// <param name="silent">是否静默（不显示进度对话框）</param>
        /// <returns>是否成功</returns>
        public bool MoveFile(string fromPath, string toPath, bool silent = false)
        {
            try
            {
                if (string.IsNullOrEmpty(fromPath) || string.IsNullOrEmpty(toPath))
                    return false;

                SHFILEOPSTRUCT fos = new SHFILEOPSTRUCT();
                fos.wFunc = FO_MOVE;
                fos.pFrom = fromPath + '\0';  // 必须以双 null 结尾
                fos.pTo = toPath + '\0';
                fos.fFlags = (ushort)(FOF_NOCONFIRMATION | FOF_NOCONFIRMMKDIR);

                if (silent)
                    fos.fFlags |= (ushort)(FOF_SILENT | FOF_NOERRORUI);

                int result = SHFileOperation(ref fos);
                if (result != 0)
                {
                    Debug.WriteLine($"[ShellItemService] SHFileOperation 失败，错误码：{result}");

                    // 回退到 File.Move / Directory.Move
                    try
                    {
                        if (Directory.Exists(fromPath))
                        {
                            Directory.Move(fromPath, toPath);
                        }
                        else if (File.Exists(fromPath))
                        {
                            File.Move(fromPath, toPath);
                        }
                        return true;
                    }
                    catch (Exception ex2)
                    {
                        Debug.WriteLine($"[ShellItemService] 回退移动也失败：{ex2.Message}");
                        return false;
                    }
                }

                return !fos.fAnyOperationsAborted;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 移动文件失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 复制文件/文件夹（使用 SHFileOperation，与资源管理器行为一致）
        /// </summary>
        /// <param name="fromPath">源路径</param>
        /// <param name="toPath">目标路径</param>
        /// <param name="silent">是否静默（不显示进度对话框）</param>
        /// <returns>是否成功</returns>
        public bool CopyFile(string fromPath, string toPath, bool silent = false)
        {
            try
            {
                if (string.IsNullOrEmpty(fromPath) || string.IsNullOrEmpty(toPath))
                    return false;

                SHFILEOPSTRUCT fos = new SHFILEOPSTRUCT();
                fos.wFunc = FO_COPY;
                fos.pFrom = fromPath + '\0';  // 必须以双 null 结尾
                fos.pTo = toPath + '\0';
                fos.fFlags = (ushort)(FOF_NOCONFIRMATION | FOF_NOCONFIRMMKDIR);

                if (silent)
                    fos.fFlags |= (ushort)(FOF_SILENT | FOF_NOERRORUI);

                int result = SHFileOperation(ref fos);
                if (result != 0)
                {
                    Debug.WriteLine($"[ShellItemService] SHFileOperation 复制失败，错误码：{result}");

                    // 回退到 File.Copy / Directory.Copy
                    try
                    {
                        if (Directory.Exists(fromPath))
                        {
                            // 复制文件夹
                            CopyDirectory(fromPath, toPath);
                        }
                        else if (File.Exists(fromPath))
                        {
                            File.Copy(fromPath, toPath, true);
                        }
                        return true;
                    }
                    catch (Exception ex2)
                    {
                        Debug.WriteLine($"[ShellItemService] 回退复制也失败：{ex2.Message}");
                        return false;
                    }
                }

                return !fos.fAnyOperationsAborted;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 复制文件失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 递归复制目录（回退方案）
        /// </summary>
        private static void CopyDirectory(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);

            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(targetDir, Path.GetFileName(file));
                File.Copy(file, destFile, true);
            }

            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                string destDir = Path.Combine(targetDir, Path.GetFileName(dir));
                CopyDirectory(dir, destDir);
            }
        }

        #endregion

        #region CFSTR_SHELLIDLIST 拖拽数据构建

        /// <summary>
        /// 构建 CFSTR_SHELLIDLIST 格式的拖拽数据
        /// 用于 Shell 拖拽，支持系统标准的拖拽视觉效果（文件数量气泡等）
        /// </summary>
        /// <param name="filePaths">文件路径列表</param>
        /// <returns>包含 CIDA 数据的 MemoryStream，失败返回 null</returns>
        public MemoryStream? BuildShellIdListArray(string[] filePaths)
        {
            if (filePaths == null || filePaths.Length == 0)
                return null;

            List<IntPtr> pidls = new List<IntPtr>();
            IntPtr parentPidl = IntPtr.Zero;

            try
            {
                // 1. 获取第一个文件的父文件夹 PIDL
                string? parentPath = Path.GetDirectoryName(filePaths[0]);
                if (string.IsNullOrEmpty(parentPath))
                    return null;

                uint sfgaoOut;
                int hr = SHParseDisplayName(parentPath, IntPtr.Zero, out parentPidl, 0, out sfgaoOut);
                if (hr != 0 || parentPidl == IntPtr.Zero)
                {
                    Debug.WriteLine($"[ShellItemService] 获取父文件夹 PIDL 失败：{parentPath}，HR=0x{hr:X8}");
                    return null;
                }

                // 2. 为每个文件获取相对 PIDL
                foreach (string filePath in filePaths)
                {
                    IntPtr fullPidl;
                    hr = SHParseDisplayName(filePath, IntPtr.Zero, out fullPidl, 0, out sfgaoOut);
                    if (hr != 0 || fullPidl == IntPtr.Zero)
                    {
                        Debug.WriteLine($"[ShellItemService] 获取文件 PIDL 失败：{filePath}，HR=0x{hr:X8}");
                        continue;
                    }

                    // 获取相对 PIDL（去掉父文件夹部分）
                    IntPtr? relativePidl = GetRelativePidl(parentPidl, fullPidl);
                    if (relativePidl.HasValue && relativePidl.Value != IntPtr.Zero)
                    {
                        pidls.Add(relativePidl.Value);
                    }

                    ILFree(fullPidl);
                }

                if (pidls.Count == 0)
                {
                    Debug.WriteLine("[ShellItemService] 没有有效的 PIDL");
                    return null;
                }

                // 3. 计算总大小
                uint cidl = (uint)pidls.Count;
                uint headerSize = 4 + (cidl + 1) * 4; // cidl + aoffset[cidl+1]

                uint parentPidlSize = ILGetSize(parentPidl);
                List<uint> pidlSizes = new List<uint>();
                uint totalPidlSize = parentPidlSize;

                foreach (var pidl in pidls)
                {
                    uint size = ILGetSize(pidl);
                    pidlSizes.Add(size);
                    totalPidlSize += size;
                }

                uint totalSize = headerSize + totalPidlSize;

                // 4. 分配内存并构建 CIDA
                byte[] buffer = new byte[totalSize];
                GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);

                try
                {
                    IntPtr bufferPtr = handle.AddrOfPinnedObject();

                    // 写入 cidl
                    Marshal.WriteInt32(bufferPtr, 0, (int)cidl);

                    // 计算偏移量并写入
                    uint currentOffset = headerSize;

                    // aoffset[0] = 父文件夹 PIDL 偏移
                    Marshal.WriteInt32(bufferPtr, 4, (int)currentOffset);
                    // 复制父文件夹 PIDL 数据
                    CopyMemory(bufferPtr + (int)currentOffset, parentPidl, parentPidlSize);
                    currentOffset += parentPidlSize;

                    // aoffset[1..cidl] = 各个项目 PIDL 偏移
                    for (int i = 0; i < pidls.Count; i++)
                    {
                        Marshal.WriteInt32(bufferPtr, 4 + (i + 1) * 4, (int)currentOffset);
                        CopyMemory(bufferPtr + (int)currentOffset, pidls[i], pidlSizes[i]);
                        currentOffset += pidlSizes[i];
                    }
                }
                finally
                {
                    handle.Free();
                }

                // 5. 创建 MemoryStream
                MemoryStream ms = new MemoryStream(buffer);
                return ms;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellItemService] 构建 CFSTR_SHELLIDLIST 失败：{ex.Message}");
                return null;
            }
            finally
            {
                // 释放所有 PIDL
                if (parentPidl != IntPtr.Zero)
                    ILFree(parentPidl);

                foreach (var pidl in pidls)
                {
                    if (pidl != IntPtr.Zero)
                        ILFree(pidl);
                }
            }
        }

        /// <summary>
        /// 获取相对 PIDL（从完整 PIDL 中去掉父文件夹部分）
        /// </summary>
        private IntPtr? GetRelativePidl(IntPtr parentPidl, IntPtr fullPidl)
        {
            if (parentPidl == IntPtr.Zero || fullPidl == IntPtr.Zero)
                return null;

            uint parentSize = ILGetSize(parentPidl);
            uint fullSize = ILGetSize(fullPidl);

            if (fullSize <= parentSize)
                return null;

            // 检查父 PIDL 是否是完整 PIDL 的前缀
            byte[] parentBytes = new byte[parentSize];
            Marshal.Copy(parentPidl, parentBytes, 0, (int)parentSize);

            byte[] fullBytes = new byte[fullSize];
            Marshal.Copy(fullPidl, fullBytes, 0, (int)fullSize);

            for (int i = 0; i < parentSize - 2; i++) // 最后 2 字节是终止符
            {
                if (parentBytes[i] != fullBytes[i])
                    return null;
            }

            // 分配新的 PIDL（相对部分）
            uint relativeSize = fullSize - parentSize + 2; // +2 是因为需要添加终止符
            IntPtr relativePidl = Marshal.AllocHGlobal((int)relativeSize);
            if (relativePidl == IntPtr.Zero)
                return null;

            // 复制相对部分
            CopyMemory(relativePidl, fullPidl + (int)parentSize, relativeSize - 2);
            // 添加终止符（两个 0 字节）
            Marshal.WriteInt16(relativePidl + (int)(relativeSize - 2), 0);

            return relativePidl;
        }

        /// <summary>
        /// 内存复制
        /// </summary>
        // ★ #10：CopyMemory 已统一取用 NativeMethods（本文件顶部 using static），
        //   业务文件不再重复声明 [DllImport]。

        #endregion

        #region BHID 常量

        private static readonly Guid BHID_ImageFactory = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");

        #endregion
    }
}
