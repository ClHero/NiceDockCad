using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ConfigOrientation = NiceDockCad.Config.Orientation;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面UI构建服务
    /// 负责构建主界面的按钮列表，将UI构建逻辑从MainWindow中分离
    /// </summary>
    public class MainUiBuilderService
    {
        private readonly IConfigService _configService;
        private readonly LogoService _logoService;
        private readonly LayoutCacheService _layoutCache;

        /// <summary>
        /// 页面编辑完成回调
        /// </summary>
        public Func<PageMeta, Task>? OnPageEdited { get; set; }

        /// <summary>
        /// 页面删除完成回调
        /// </summary>
        public Func<Task>? OnPageDeleted { get; set; }

        /// <summary>
        /// 添加按钮点击回调
        /// </summary>
        public Func<Task>? OnAddPageClicked { get; set; }

        /// <summary>
        /// 页面按钮拖拽排序完成后的轻量回调（排序已由 PageButtonDragService 在面板内原地完成，
        /// 这里只用来更新按钮偏移缓存等，不做全界面无感重建）。
        /// </summary>
        public Func<Task>? OnPageReordered { get; set; }

        public MainUiBuilderService(
            IConfigService configService,
            LogoService logoService,
            LayoutCacheService layoutCache)
        {
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
            _logoService = logoService ?? throw new ArgumentNullException(nameof(logoService));
            _layoutCache = layoutCache ?? throw new ArgumentNullException(nameof(layoutCache));
        }

        /// <summary>
        /// 主界面子元素间距（横排时右侧留白、竖排时下方留白）。差分刷新与整体构建必须用同一套取值。
        /// </summary>
        public static Thickness GetItemMargin(AppConfig appConfig)
            => appConfig.IconOrientation == ConfigOrientation.Vertical
                ? new Thickness(0, 0, 0, 10)
                : new Thickness(0, 0, 20, 0);

        /// <summary>
        /// 只构建<b>一个</b>页面按钮（差分刷新用）。
        /// <para>页面新增 / 删除 / 改属性时只需替换变化的那几个按钮，
        /// 其余按钮保持原实例 —— 它们挂着的 IconPage 因此不会被销毁、不会重载图标。</para>
        /// </summary>
        public Task<Button?> BuildPageButtonAsync(PageMeta meta, AppConfig appConfig)
        {
            var btn = ButtonBuilder.CreatePageButton(
                meta,
                _configService,
                appConfig,
                appConfig.PageButtonSize,
                _layoutCache,
                OnPageEdited!,
                OnPageDeleted!,
                OnPageReordered);

            if (btn != null)
                btn.Margin = GetItemMargin(appConfig);

            return Task.FromResult(btn);
        }

        /// <summary>
        /// 构建主界面的StackPanel容器，包含Logo、页面按钮、添加按钮
        /// </summary>
        /// <param name="appConfig">应用配置</param>
        /// <returns>构建好的StackPanel</returns>
        public async Task<StackPanel> BuildMainPanelAsync(AppConfig appConfig)
        {
            var children = new List<UIElement>();

            // 1. 添加Logo（受 ShowLogo 设置控制，默认显示；与 ShowAddButton 同为“勾选显示”语义）
            if (appConfig.ShowLogo)
            {
                var logo = _logoService.CreateLogoElement(appConfig.PageButtonSize, appConfig);
                if (logo != null)
                {
                    children.Add(logo);
                }
            }

            // 2. 加载所有页面元数据并创建按钮
            var pageMetas = await LoadAllPageMetasAsync(appConfig.PagesOrder);
            foreach (var meta in pageMetas.Where(m => m != null))
            {
                var btn = ButtonBuilder.CreatePageButton(
                    meta!,
                    _configService,
                    appConfig,
                    appConfig.PageButtonSize,
                    _layoutCache,
                    OnPageEdited!,
                    OnPageDeleted!,
                    OnPageReordered);

                if (btn != null)
                    children.Add(btn);
            }

            // 3. 添加按钮（+号）
            if (appConfig.ShowAddButton && OnAddPageClicked != null)
            {
                var addBtn = ButtonBuilder.CreateAddButton(async () =>
                {
                    try
                    {
                        await OnAddPageClicked();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[MainUiBuilder] 添加按钮回调异常: {ex.Message}");
                    }
                });

                if (addBtn != null)
                    children.Add(addBtn);
            }

            // 4. 创建StackPanel并设置边距
            var stackPanel = new StackPanel
            {
                Orientation = ConvertToWpfOrientation(appConfig.IconOrientation)
            };

            var itemMargin = GetItemMargin(appConfig);

            foreach (var child in children)
            {
                if (child is FrameworkElement fe)
                    fe.Margin = itemMargin;
                stackPanel.Children.Add(child);
            }

            Debug.WriteLine($"[MainUiBuilder] 主界面构建完成，共 {stackPanel.Children.Count} 个子元素");
            return stackPanel;
        }

        /// <summary>
        /// 批量加载所有页面元数据
        /// </summary>
        private async Task<List<PageMeta?>> LoadAllPageMetasAsync(IEnumerable<string> pageIds)
        {
            var result = new List<PageMeta?>();
            foreach (var pageId in pageIds)
            {
                try
                {
                    var meta = await _configService.LoadPageMetaAsync(pageId);
                    result.Add(meta);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[MainUiBuilder] 加载页面元数据失败 {pageId}: {ex.Message}");
                    result.Add(null);
                }
            }
            return result;
        }

        /// <summary>
        /// 转换配置方向枚举为WPF方向枚举
        /// </summary>
        private static WpfOrientation ConvertToWpfOrientation(ConfigOrientation orientation)
        {
            return orientation switch
            {
                ConfigOrientation.Vertical => WpfOrientation.Vertical,
                _ => WpfOrientation.Horizontal,
            };
        }
    }
}
