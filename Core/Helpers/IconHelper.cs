using NiceDockCad.Config;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 图标加载通用助手（全局复用，符合现有路径/异常规范）
    /// </summary>
    public static class IconHelper
    {
        /// <summary>默认图标路径（灰色，来自内置图标目录）</summary>
        private static string DefaultIconPath => BuiltInIconCatalog.Default.ImagePath;

        /// <summary>
        /// 加载图标并返回BitmapSource，失败返回null
        /// 加载顺序：1) 程序集内嵌资源（单文件发布后 Resources 为外部文件，必须从内嵌资源读取，
        /// 保证 exe 复制到任意目录都能显示）；2) 回退文件系统（兼容遗留目录/开发环境）。
        /// </summary>
        /// <param name="relativePath">相对路径（如Resources/PageButtons/btn_gray.png）</param>
        public static BitmapSource? LoadBitmapSource(string relativePath)
            => LoadBitmapSource(relativePath, 0);

        /// <summary>
        /// 同上，但可指定<b>解码宽度</b>：WIC 在解码阶段就缩放到目标像素，内存按目标尺寸分配，
        /// 不必先解出 1024×1024 再让 WPF 缩到 40px。
        /// <para>★ 只在「这张图只用于小尺寸显示」时传值（如 dock 页面按钮）；
        ///   需要原图质量的场景（图标裁剪、导出）必须传 0，否则裁剪出来的图标会变糊。</para>
        /// </summary>
        /// <param name="relativePath">相对路径或绝对路径</param>
        /// <param name="decodePixelWidth">解码目标宽度（像素）；0 或负数 = 原始分辨率</param>
        public static BitmapSource? LoadBitmapSource(string relativePath, int decodePixelWidth)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                return null;

            int targetWidth = decodePixelWidth > 0 ? decodePixelWidth : 0;

            // ★ 绝对路径（如外部图标 C:\...\Icons\external_xxx.png）不是程序集内嵌资源，
            //   直接走文件系统 —— 否则会把路径改造成假资源名（NiceDockCad.C:.Users...）
            //   查一次内嵌资源并打一条误导性的"内嵌资源不存在"警告（纯噪音，功能本来就正常）。
            if (Path.IsPathRooted(relativePath))
                return LoadBitmapFromFile(relativePath, targetWidth);

            // 1) 嵌入程序集资源优先
            try
            {
                var embedded = LoadEmbeddedBitmap(relativePath, targetWidth);
                if (embedded != null)
                    return embedded;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconHelper] 内嵌资源加载失败：{relativePath}，{ex.Message}");
            }

            // 2) 回退文件系统（基于程序基目录，非当前工作目录）
            return LoadBitmapFromFile(relativePath, targetWidth);
        }

        /// <summary>
        /// 计算「dock 页面按钮」图标的解码宽度：显示尺寸 × 3（覆盖最高 300% 缩放的物理像素），
        /// 并夹到 [48, 384] 像素，兼顾清晰度与内存。
        /// <para>为什么不是 1:1：按钮图标还要经过 WPF 的 HighQuality 缩放与 DPI 换算，
        /// 解码尺寸正好等于显示尺寸会在 125% / 150% 缩放下略软；留 3 倍余量肉眼已无差别。</para>
        /// </summary>
        /// <param name="renderIconSize">图标在界面上的显示尺寸（DIP，如 43）</param>
        public static int GetButtonIconDecodeWidth(double renderIconSize)
        {
            if (double.IsNaN(renderIconSize) || renderIconSize <= 0) return 48;
            double raw = Math.Ceiling(renderIconSize * 3.0);
            if (raw < 48) return 48;
            if (raw > 384) return 384;
            return (int)raw;
        }

        /// <summary>
        /// 从程序集内嵌资源加载位图（EmbeddedResource，资源名 = {程序集名}.{相对路径 斜杠转点}）。
        /// 资源不存在/读取失败返回 null。
        /// </summary>
        private static BitmapSource? LoadEmbeddedBitmap(string relativePath, int decodePixelWidth)
        {
            var assembly = System.Reflection.Assembly.GetExecutingAssembly();
            string resourceName = $"{assembly.GetName().Name}.{relativePath.TrimStart('/', '\\').Replace('/', '.').Replace('\\', '.')}";
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                Debug.WriteLine($"[IconHelper] 内嵌资源不存在：{resourceName}");
                return null;
            }

            BitmapImage bitmap = new();
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            if (decodePixelWidth > 0) bitmap.DecodePixelWidth = decodePixelWidth;
            bitmap.CacheOption = BitmapCacheOption.OnLoad; // 立即解码，释放流
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>
        /// 从文件系统加载位图（基于程序基目录，与单文件发布前的行为一致）。
        /// 文件不存在或加载失败返回 null。
        /// </summary>
        private static BitmapSource? LoadBitmapFromFile(string relativePath, int decodePixelWidth)
        {
            try
            {
                string fullPath = PathHelper.GetFullPath(relativePath);
                if (!File.Exists(fullPath))
                {
                    Debug.WriteLine($"[IconHelper] 图标文件不存在：{fullPath}");
                    return null;
                }

                BitmapImage bitmap = new();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(fullPath, UriKind.Absolute);
                if (decodePixelWidth > 0) bitmap.DecodePixelWidth = decodePixelWidth;
                bitmap.CacheOption = BitmapCacheOption.OnLoad; // 加载后释放文件锁
                bitmap.EndInit();
                bitmap.Freeze(); // 冻结以提升性能，支持跨线程访问
                return bitmap;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconHelper] 图标加载失败：{relativePath}，{ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 创建 1x1 透明占位图（所有模块共用，避免重复创建）
        /// 当图片加载完全失败时作为最终兜底。
        /// </summary>
        public static BitmapSource CreateTransparentPlaceholder()
        {
            var bmp = new WriteableBitmap(1, 1, 96, 96, PixelFormats.Bgra32, null);
            bmp.Lock();
            unsafe
            {
                var pixels = (int*)bmp.BackBuffer;
                pixels[0] = 0x00000000; // ARGB 全透明
            }
            bmp.Unlock();
            bmp.Freeze();
            return bmp;
        }

        /// <summary>
        /// 加载默认图标（兜底）：优先内嵌资源，失败生成灰色占位图。
        /// </summary>
        private static BitmapSource LoadDefaultIcon()
        {
            var source = LoadBitmapSource(DefaultIconPath);
            if (source != null) return source;

            // 兜底：生成灰色正方形占位图（32x32）
            const int size = 32;
            WriteableBitmap placeholder = new(size, size, 96, 96, PixelFormats.Bgra32, null);
            byte[] grayPixels = new byte[size * size * 4];
            for (int i = 0; i < grayPixels.Length; i += 4)
            {
                grayPixels[i] = 128;       // 蓝通道
                grayPixels[i + 1] = 128;   // 绿通道
                grayPixels[i + 2] = 128;   // 红通道
                grayPixels[i + 3] = 255;   // 透明度
            }
            placeholder.WritePixels(new Int32Rect(0, 0, size, size), grayPixels, size * 4, 0);
            placeholder.Freeze();
            return placeholder;
        }
    }
}
