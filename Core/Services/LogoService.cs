using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// Logo服务：负责Logo元素的创建
    /// 主题切换、右键菜单等统一由MainWindow管理，此处只做纯UI创建
    /// </summary>
    public class LogoService
    {
        private readonly IConfigService _configService;

        // 毛玻璃画刷（与 ButtonBuilder 一致）
        private static readonly SolidColorBrush GlassBackground =
            new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush GlassBorder =
            new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));

        /// <summary>
        /// 根据 ButtonSize 获取 Logo 外框尺寸（与页面按钮保持一致）
        /// </summary>
        private static double GetLogoSize(ButtonSize size)
        {
            return size switch
            {
                ButtonSize.Small => 48.0,
                ButtonSize.Large => 72.0,
                _ => 60.0 // Medium 默认
            };
        }

        public LogoService(IConfigService configService)
        {
            _configService = configService;
        }

        /// <summary>
        /// 异步初始化（保留以兼容现有调用，实际配置由调用方传入）
        /// </summary>
        public Task InitializeAsync()
        {
            Debug.WriteLine("[LogoService] 初始化完成");
            return Task.CompletedTask;
        }

        /// <summary>
        /// 创建Logo元素（每次调用都创建新实例）
        /// Logo 尺寸跟随 PageButtonSize，样式与页面按钮一致（毛玻璃圆角边框）
        /// </summary>
        public Border CreateLogoElement(ButtonSize buttonSize, AppConfig config)
        {
            var logoSize = GetLogoSize(buttonSize);
            var cornerRadius = new CornerRadius(logoSize * 0.15);

            var logoContainer = new Border
            {
                Width = logoSize,
                Height = logoSize,
                Margin = new Thickness(0, 0, 20, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = GlassBackground,
                BorderBrush = GlassBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = cornerRadius,
                ToolTip = "NiceDockCad",
                Cursor = Cursors.Hand,
                Clip = new RectangleGeometry(
                    new Rect(0, 0, logoSize, logoSize),
                    cornerRadius.TopLeft,
                    cornerRadius.TopLeft)
            };

            var logoImage = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(logoImage, BitmapScalingMode.HighQuality);
            logoContainer.Child = logoImage;

            LoadLogoImage(logoContainer, config);
            return logoContainer;
        }

        /// <summary>
        /// 根据当前皮肤加载对应 Logo 图片。
        /// 经 IconHelper 统一加载：优先程序集内嵌资源（单文件发布后复制 exe 到任意目录均可显示），
        /// 失败回退默认皮肤 Logo，再失败则保持无图（不抛异常）。
        /// </summary>
        private void LoadLogoImage(Border logoContainer, AppConfig config)
        {
            if (logoContainer.Child is not Image logo)
                return;

            try
            {
                string skinId = config?.ActiveSkinId ?? "default";
                var skin = SkinCatalog.FindById(skinId);
                var source = IconHelper.LoadBitmapSource(skin.LogoRelativePath);

                if (source == null)
                {
                    Debug.WriteLine($"[LogoService] 皮肤Logo加载失败（内嵌+文件均无）: {skin.LogoRelativePath}，尝试默认");
                    source = IconHelper.LoadBitmapSource(SkinCatalog.BuiltInSkins[0].LogoRelativePath);
                }

                if (source != null)
                {
                    logo.Source = source;
                    Debug.WriteLine($"[LogoService] 加载Logo成功（皮肤={skin.Name}）");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LogoService] 加载Logo失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 获取当前皮肤的 Logo 相对路径（供外部预览用）
        /// </summary>
        public static string GetCurrentLogoPath(AppConfig? config)
        {
            string skinId = config?.ActiveSkinId ?? "default";
            return SkinCatalog.FindById(skinId).LogoRelativePath;
        }

        /// <summary>
        /// 刷新配置（保留以兼容现有调用，实际配置由调用方传入）
        /// </summary>
        public Task RefreshAsync()
        {
            return Task.CompletedTask;
        }
    }
}