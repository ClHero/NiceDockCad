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
        /// 不再限制解码尺寸，以原始分辨率加载，避免缩放导致的模糊
        /// 加载顺序：1) 程序集内嵌资源（单文件发布后 Resources 为外部文件，必须从内嵌资源读取，
        /// 保证 exe 复制到任意目录都能显示）；2) 回退文件系统（兼容遗留目录/开发环境）。
        /// </summary>
        /// <param name="relativePath">相对路径（如Resources/PageButtons/btn_gray.png）</param>
        public static BitmapSource? LoadBitmapSource(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                return null;

            // ★ 绝对路径（如外部图标 C:\...\Icons\external_xxx.png）不是程序集内嵌资源，
            //   直接走文件系统 —— 否则会把路径改造成假资源名（NiceDockCad.C:.Users...）
            //   查一次内嵌资源并打一条误导性的"内嵌资源不存在"警告（纯噪音，功能本来就正常）。
            if (Path.IsPathRooted(relativePath))
                return LoadBitmapFromFile(relativePath);

            // 1) 嵌入程序集资源优先
            try
            {
                var embedded = LoadEmbeddedBitmap(relativePath);
                if (embedded != null)
                    return embedded;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconHelper] 内嵌资源加载失败：{relativePath}，{ex.Message}");
            }

            // 2) 回退文件系统（基于程序基目录，非当前工作目录）
            return LoadBitmapFromFile(relativePath);
        }

        /// <summary>
        /// 从程序集内嵌资源加载位图（EmbeddedResource，资源名 = {程序集名}.{相对路径 斜杠转点}）。
        /// 资源不存在/读取失败返回 null。
        /// </summary>
        private static BitmapSource? LoadEmbeddedBitmap(string relativePath)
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
            bitmap.CacheOption = BitmapCacheOption.OnLoad; // 立即解码，释放流
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>
        /// 从文件系统加载位图（基于程序基目录，与单文件发布前的行为一致）。
        /// 文件不存在或加载失败返回 null。
        /// </summary>
        private static BitmapSource? LoadBitmapFromFile(string relativePath)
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
