using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 外部图标校验助手。
    /// 实际的导入（复制到 Icons/ + external_ 前缀 + MD5 去重 + 哈希表持久化）
    /// 由 PageManagerService.CreatePageAsync 统一处理。
    /// </summary>
    public static class ImageImportHelper
    {
        /// <summary>外部图标目录中支持的图片扩展名（小写，含点号）。全局唯一来源。</summary>
        public static readonly string[] SupportedImageExtensions =
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tiff", ".tif"
        };

        /// <summary>
        /// 验证图片���件是否有效（格式支持、可解码、非零尺寸）
        /// </summary>
        public static bool IsValidImage(string filePath, out string error)
        {
            error = string.Empty;

            if (string.IsNullOrEmpty(filePath))
            {
                error = "未选择文件。";
                return false;
            }

            if (!File.Exists(filePath))
            {
                error = "文件不存在，请重新选择。";
                return false;
            }

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (!SupportedImageExtensions.Contains(ext))
            {
                error = "仅支持 PNG/JPG/BMP/GIF/TIFF 格式的图片文件。";
                return false;
            }

            try
            {
                using FileStream stream = File.OpenRead(filePath);
                BitmapFrame frame = BitmapFrame.Create(stream);
                if (frame == null)
                {
                    error = "图片文件已损坏，无法读取。";
                    return false;
                }
                if (frame.PixelWidth == 0 || frame.PixelHeight == 0)
                {
                    error = "图片文件已损坏（尺寸异常）。";
                    return false;
                }
                return true;
            }
            catch (NotSupportedException)
            {
                error = "不支持的图片格式，请选择有效的 PNG/JPG/BMP/GIF/TIFF 图片。";
                return false;
            }
            catch (FileFormatException)
            {
                error = "图片文件已损坏，无法解码。";
                return false;
            }
            catch
            {
                error = "图片文件已损坏，无法读取。";
                return false;
            }
        }
    }
}
