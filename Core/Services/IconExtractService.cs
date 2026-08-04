using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 图标提取服务 - 从exe/lnk文件中提取图标并转为PNG字节
    /// 单个文件提取失败不影响整体，返回null由上层使用占位图标
    /// </summary>
    public class IconExtractService
    {
        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
            ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_LARGEICON = 0x0;
        private const uint SHGFI_SMALLICON = 0x1;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;

        /// <summary>
        /// 从文件或文件夹提取图标，返回PNG格式字节数组
        /// 支持：exe、lnk、txt、文件夹等任意文件类型（使用系统关联图标）
        /// 提取失败返回null
        /// </summary>
        public byte[]? ExtractIconPng(string filePath, int iconSize = 32)
        {
            try
            {
                // 检查文件或文件夹是否存在
                bool fileExists = File.Exists(filePath);
                bool dirExists = Directory.Exists(filePath);
                if (!fileExists && !dirExists)
                    return null;

                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                Icon? icon = null;

                if (ext == ".lnk")
                {
                    // lnk快捷方式：解析目标路径后提取
                    var targetPath = ResolveLnkTarget(filePath);
                    if (!string.IsNullOrEmpty(targetPath) && (File.Exists(targetPath) || Directory.Exists(targetPath)))
                    {
                        icon = ExtractFromShell(targetPath, iconSize);
                    }
                    if (icon == null)
                        icon = ExtractFromShell(filePath, iconSize);
                }
                else
                {
                    // 其他文件/文件夹：直接提取系统关联图标
                    icon = ExtractFromShell(filePath, iconSize);
                }

                if (icon == null) return null;

                // 转为PNG字节
                using (icon)
                using (var bitmap = icon.ToBitmap())
                using (var ms = new MemoryStream())
                {
                    bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    return ms.ToArray();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconExtract] 提取图标失败 {filePath}：{ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 将PNG字节转为WPF可用的BitmapSource
        /// </summary>
        public static BitmapSource? PngBytesToBitmapSource(byte[]? pngBytes, int decodeWidth = 32)
        {
            if (pngBytes == null || pngBytes.Length == 0) return null;

            try
            {
                var bitmap = new BitmapImage();
                using (var ms = new MemoryStream(pngBytes))
                {
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = decodeWidth;
                    bitmap.StreamSource = ms;
                    bitmap.EndInit();
                    bitmap.Freeze();
                }
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 生成灰色占位图标（方块+问号风格）
        /// </summary>
        public static byte[] GeneratePlaceholderIcon(int size = 32)
        {
            var bitmap = new WriteableBitmap(size, size, 96, 96, PixelFormats.Bgra32, null);
            int stride = size * 4;
            byte[] pixels = new byte[size * stride];

            // 灰色背景
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 180;     // B
                pixels[i + 1] = 180; // G
                pixels[i + 2] = 180; // R
                pixels[i + 3] = 255; // A
            }

            // 画一个问号（简化：中间一个白色方块代表占位）
            int margin = size / 4;
            for (int y = margin; y < size - margin; y++)
            {
                for (int x = margin; x < size - margin; x++)
                {
                    int idx = y * stride + x * 4;
                    pixels[idx] = 220;
                    pixels[idx + 1] = 220;
                    pixels[idx + 2] = 220;
                    pixels[idx + 3] = 255;
                }
            }

            bitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, stride, 0);
            bitmap.Freeze();

            using (var ms = new MemoryStream())
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        private static Icon? ExtractFromShell(string filePath, int iconSize)
        {
            try
            {
                var shfi = new SHFILEINFO();
                uint flags = SHGFI_ICON | (iconSize >= 32 ? SHGFI_LARGEICON : SHGFI_SMALLICON);

                // 对不存在的文件/文件夹加上USEFILEATTRIBUTES（如lnk指向的目标可能不存在）
                // 注意：文件夹虽然 File.Exists 返回 false，但它是实际存在的，不需要加这个标志
                bool fileExists = File.Exists(filePath);
                bool dirExists = Directory.Exists(filePath);
                if (!fileExists && !dirExists)
                    flags |= SHGFI_USEFILEATTRIBUTES;

                var result = SHGetFileInfo(filePath, FILE_ATTRIBUTE_NORMAL, ref shfi,
                    (uint)Marshal.SizeOf(shfi), flags);

                if (result == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
                    return null;

                return Icon.FromHandle(shfi.hIcon);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 解析lnk快捷方式的目标路径
        /// </summary>
        private static string? ResolveLnkTarget(string lnkPath)
        {
            try
            {
                // 使用WScript.Shell COM对象解析
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return null;

                dynamic? shell = Activator.CreateInstance(shellType);
                if (shell == null) return null;

                dynamic shortcut = shell.CreateShortcut(lnkPath);
                string target = shortcut.TargetPath;
                Marshal.ReleaseComObject(shortcut);
                Marshal.ReleaseComObject(shell);

                return string.IsNullOrEmpty(target) ? null : target;
            }
            catch
            {
                return null;
            }
        }
    }
}
