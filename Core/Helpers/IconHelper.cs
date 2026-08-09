using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NiceDockCad.Config;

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
        /// </summary>
        /// <param name="relativePath">相对路径（如Resources/PageButtons/btn_gray.png）</param>
        public static BitmapSource? LoadBitmapSource(string relativePath)
        {
            try
            {
                string fullPath = PathHelper.GetFullPath(relativePath);
                if (!File.Exists(fullPath))
                {
                    Debug.WriteLine($"[IconHelper] 图标文件不存在：{fullPath}");
                    return LoadDefaultIcon();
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
                return LoadDefaultIcon();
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
        /// 加载默认图标（兜底）
        /// </summary>
        private static BitmapSource LoadDefaultIcon()
        {
            string defaultIconPath = PathHelper.GetFullPath(DefaultIconPath);
            if (File.Exists(defaultIconPath))
            {
                BitmapImage bitmap = new();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(defaultIconPath, UriKind.Absolute);
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }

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
