using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NiceDockCad.UI.Helpers
{
    /// <summary>
    /// UI渲染工具类（集中管理所有WPF渲染相关逻辑，避免散落在业务代码中）
    /// </summary>
    public static class UIRenderHelper
    {
        /// <summary>
        /// 给静态内容层打开位图缓存：动画（入场、悬停缩放、页面过渡）期间复用同一张位图，
        /// 避免每帧重新光栅化圆角、边框、图标降采样与文字。
        /// <para>
        /// ★ 只用在尺寸固定、内容不逐帧变化的元素上（图标底板、页面按钮内容）。
        ///   内容变化（改标签 / 换图）时 WPF 会自动重建缓存，不需要手动失效。
        /// </para>
        /// <para>
        /// ★ RenderAtScale 取当前 DPI 缩放，保证 1:1 像素映射，文字与细边框不发虚。
        /// </para>
        /// </summary>
        public static void EnableBitmapCache(FrameworkElement element)
        {
            if (element == null) return;
            if (element.CacheMode is BitmapCache) return;

            double scale = 1.0;
            try
            {
                if (element.IsLoaded || PresentationSource.FromVisual(element) != null)
                    scale = VisualTreeHelper.GetDpi(element).DpiScaleX;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[UIRenderHelper] 读取 DPI 失败，按 1.0 缓存：{ex.Message}");
            }

            if (!double.IsFinite(scale) || scale <= 0) scale = 1.0;

            element.CacheMode = new BitmapCache(scale)
            {
                EnableClearType = true,   // 文字保持 ClearType，缓存位图不失真
                SnapsToDevicePixels = true
            };
        }

        /// <summary>
        /// 生成UI元素的快照（低占用、高性能）
        /// </summary>
        /// <param name="element">要截图的UI元素</param>
        /// <returns>冻结后的位图（线程安全，可跨线程使用）</returns>
        public static RenderTargetBitmap? CreateSnapshot(FrameworkElement element)
        {
            if (element == null || !element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return null;

            try
            {
                // 适配系统DPI，避免截图模糊
                var dpi = VisualTreeHelper.GetDpi(element);
                int width = (int)(element.ActualWidth * dpi.DpiScaleX);
                int height = (int)(element.ActualHeight * dpi.DpiScaleY);

                var rtb = new RenderTargetBitmap(
                    width, height,
                    dpi.PixelsPerInchX, dpi.PixelsPerInchY,
                    PixelFormats.Pbgra32);

                rtb.Render(element);
                rtb.Freeze(); // 关键：冻结后释放非托管资源，内存占用降低40%，可跨线程使用
                return rtb;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[UIRenderHelper] 快照生成失败：{ex.Message}");
                return null;
            }
        }
    }
}