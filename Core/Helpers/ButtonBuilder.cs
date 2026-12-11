using NiceDockCad.Config;
using NiceDockCad.Core.ErrorHandling;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using NiceDockCad.Help;
using NiceDockCad.UI;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ConfigPlacementMode = NiceDockCad.Config.PlacementMode;
using WpfPlacementMode = System.Windows.Controls.Primitives.PlacementMode;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 按钮创建助手（集中管理所有按钮构造逻辑，避免MainWindow臃肿）
    /// 设计原则：模块化、可复用、高效率、低占用
    /// </summary>
    public static class ButtonBuilder
    {
        /// <summary>默认页按钮图标路径（灰色，来自内置图标目录，避免硬编码）</summary>
        public static string DefaultIconPath => BuiltInIconCatalog.Default.ImagePath;

        #region 页面元数据附加属性（供主界面差分刷新判断"这一页到底变没变"）
        /// <summary>
        /// 页面按钮上挂的 <see cref="PageMeta"/> 快照。
        /// <para>按钮的 <c>Tag</c> 里只有 pageId（拖拽服务按字符串读），
        /// 不足以判断"标题/图标/文件夹是否被改过"。差分刷新需要拿旧元数据与新元数据比对，
        /// 因此在创建按钮时把当时的元数据挂在附加属性上。</para>
        /// </summary>
        public static readonly DependencyProperty PageMetaProperty =
            DependencyProperty.RegisterAttached(
                "PageMeta", typeof(PageMeta), typeof(ButtonBuilder), new PropertyMetadata(null));

        /// <summary>写入页面按钮的元数据快照。</summary>
        public static void SetPageMeta(DependencyObject element, PageMeta? value)
            => element.SetValue(PageMetaProperty, value);

        /// <summary>读取页面按钮的元数据快照；非页面按钮（Logo /「+」按钮）返回 null。</summary>
        public static PageMeta? GetPageMeta(DependencyObject element)
            => (PageMeta?)element.GetValue(PageMetaProperty);
        #endregion

        // 毛玻璃按钮画刷
        // ★ 刻意【不】改用 Surface.Base 等不透明语义令牌：dock 栏是半透明玻璃质感，直接压在
        //   用户壁纸上，换成不透明底色就会变成一排实心方块，玻璃感全失；且壁纸颜色不可控，
        //   任何单一实色都无法保证可读。白色半透明在任意壁纸、任意主题下都读作"玻璃"，
        //   因此这两支画刷与主题无关是【正确设计】，不要"顺手"改成令牌。
        //   真正需要跟随主题的是交互色（悬停高亮 / 选中环）：PageButtonDropRegistry 已改走
        //   Accent.Default，本文件的「+」按钮悬停与 IconPage 选中态则改走 Glass.* 语义令牌
        //   （由 SkinThemeManager 从 Accent.Default 派生），全应用强调色因此完全统一。
        // ★ 描边收敛：原 #40FFFFFF + 光晕层 #30FFFFFF 形成两道白边，读作"廉价发光塑料"。
        //   外壳已彻底不描边（避免与 DWM 模糊层圆角掺成双轮廓），按钮自身只留一道弱边。
        private static readonly SolidColorBrush GlassButtonBackground =
            new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush GlassButtonBorder =
            new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

        // 缓存按钮样式（性能优化）
        private static readonly Thickness ButtonMargin = new Thickness(0, 0, 20, 0);

        // 「+」按钮字形：Segoe Fluent Icons 的 Add（E710），取代文本 "+" —— 文本字形随
        // 字体/字号漂移，与旁边的位图图标不是一套视觉语言；图标字体笔画粗细统一。
        private const string AddGlyph = "\uE710";
        private const string IconFontFamily = "Segoe Fluent Icons, Segoe MDL2 Assets";

        /// <summary>
        /// 根据尺寸枚举获取按钮像素大小
        /// </summary>
        private static (double size, double iconSize, double fontSize) GetButtonDimensions(ButtonSize size)
        {
            return size switch
            {
                ButtonSize.Small => (48.0, 24.0, 10.0),
                ButtonSize.Large => (72.0, 40.0, 13.0),
                _ => (60.0, 32.0, 12.0) // Medium 默认
            };
        }

        /// <summary>
        /// 创建+号添加按钮
        /// </summary>
        public static Button? CreateAddButton(Func<Task> onRefresh)
        {
            try
            {
                var addButton = new Button
                {
                    Content = AddGlyph,
                    Width = 40,
                    Height = 40,
                    Margin = ButtonMargin,
                    Background = GlassButtonBackground,
                    BorderBrush = GlassButtonBorder,
                    BorderThickness = new Thickness(1),
                    FontFamily = new FontFamily(IconFontFamily),
                    FontSize = 16,
                    Cursor = Cursors.Hand,
                    Tag = "AddButton",
                    Padding = new Thickness(0)
                };
                // 文字颜色引用 Skin.Text（按 dock 底色亮度自动取深/浅），不再硬编码白色。
                // ★ 这里必须用皮肤体系的键而非 Text.Primary：
                //   "+" 按钮压在 dock 栏上，而 dock 底色是【用户任选的皮肤色】，不是主题背景色。
                //   用 Text.Primary 的话，用户选深色皮肤 + 浅色主题时就会得到深底深字。
                addButton.SetResourceReference(Control.ForegroundProperty, "Skin.Text");

                // 圆形毛玻璃模板
                var addTemplate = new ControlTemplate(typeof(Button));
                var addRoot = new FrameworkElementFactory(typeof(Grid));
                var border = new FrameworkElementFactory(typeof(Border), "Border");
                border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
                border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
                border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
                // 20 → 12：与页面按钮圆角家族统一（40px 按钮的 12px 圆角 = 0.3，和 60px 的 0.2 同族）
                border.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
                border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

                var addContent = new FrameworkElementFactory(typeof(ContentPresenter));
                addContent.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                addContent.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                border.AppendChild(addContent);
                addRoot.AppendChild(border);

                // ★ #20：悬停不再写死「纯白 alpha 直接替换 Border.Background」。
                //   改为铺一层独立的 Glass.Hover 叠加层，用 SetResourceReference 做 DynamicResource：
                //   · 不覆盖 Border 的底色（玻璃质感保留，只是叠一层强调色）；
                //   · 皮肤 / 深浅主题切换会整体替换资源字典，动态引用会跟着重算，
                //     而把画刷对象塞进 Setter 会把旧引用缓存住，换肤后悬停色纹丝不动；
                //   · 与页面按钮拖拽高亮、IconPage 图标选中态共用同一支强调色。
                var hoverOverlay = new FrameworkElementFactory(typeof(Border), "HoverOverlay");
                hoverOverlay.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
                hoverOverlay.SetValue(Border.IsHitTestVisibleProperty, false);
                hoverOverlay.SetValue(UIElement.OpacityProperty, 0.0);
                hoverOverlay.SetResourceReference(Border.BackgroundProperty, "Glass.Hover");
                addRoot.AppendChild(hoverOverlay);

                var addHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                addHover.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "HoverOverlay"));

                addTemplate.VisualTree = addRoot;
                addTemplate.Triggers.Add(addHover);
                addButton.Template = addTemplate;

                // async void 事件处理器：必须自带 try-catch，否则 await 之后的异常会冒到 Dispatcher。
                addButton.Click += async (_, __) =>
                {
                    try
                    {
                        var dialog = new AddPageDialog { Owner = Application.Current.MainWindow };
                        dialog.ShowDialog();
                        if (dialog.IsConfirmed)
                            await onRefresh.Invoke();
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error(LogCategory.Page, "添加页面按钮流程失败", ex);
                        ErrorCollector.Collect($"新增页面失败：{ex.Message}");
                    }
                };

                // ★ 工具提示：新建页面
                ToolTipHelper.Set(addButton, HelpContent.PageButton.Add);

                return addButton;
            }
            catch (Exception ex)
            {
                ErrorCollector.Collect($"添加按钮创建失败：{ex.Message}");
                return null;
            }
        }
        // ✅ 参数类型明确为 ConfigPlacementMode
        private static WpfPlacementMode ConvertToWpfPlacement(ConfigPlacementMode placement)
        {
            return placement switch
            {
                ConfigPlacementMode.Left => WpfPlacementMode.Left,
                ConfigPlacementMode.Right => WpfPlacementMode.Right,
                ConfigPlacementMode.Top => WpfPlacementMode.Top,
                ConfigPlacementMode.Bottom => WpfPlacementMode.Bottom,
                _ => WpfPlacementMode.Top,
            };
        }

        /// <summary>
        /// 创建页面按钮
        /// </summary>
        public static Button? CreatePageButton(
            PageMeta pageMeta,
            IConfigService configService,
            AppConfig appConfig,
            ButtonSize buttonSize,
            LayoutCacheService? layoutCache = null,
            Func<PageMeta, Task>? onEdited = null,
            Func<Task>? onDeleted = null,
            Func<Task>? onReordered = null)
        {
            try
            {
                var icon = LoadButtonIcon(pageMeta.ButtonIconPath, buttonSize);
                var btn = CreateBaseButton(pageMeta, icon, buttonSize);

                // ★ 挂上元数据快照：主界面差分刷新靠它判断"这一页变没变"，
                //   只有变了的按钮才重建，没变的按钮（及其已加载的 IconPage）原样保留。
                SetPageMeta(btn, pageMeta);

                // 预创建右键菜单（无延迟，消除卡顿）
                btn.ContextMenu = CreateContextMenu(pageMeta, configService, onEdited, onDeleted);
                btn.ContextMenu.PlacementTarget = btn;
                btn.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                btn.ContextMenu.StaysOpen = true;
                btn.ContextMenu.IsOpen = false;

                // ★ 注册为拖放目标（页面按钮接受来自桌面/IconPage 的拖入）
                RegisterAsDropTarget(btn, pageMeta, configService);

                // 绑定悬停逻辑（自动检测无效缓存）
                BindHoverEvents(btn, pageMeta, configService, appConfig, layoutCache);

                // ★ 页面按钮拖拽排序：长按 3 秒（且页面数 > 3、未锁定）后可拖拽，松手实时保存顺序
                PageButtonDragService.Attach(btn, appConfig, configService, onReordered);

                return btn;
            }
            catch (Exception ex)
            {
                ErrorCollector.Collect($"页面[{pageMeta.Id}]按钮创建失败：{ex.Message}");
                return null;
            }
        }

        #region 私有辅助方法
        /// <summary>
        /// 加载页面按钮图标。★ 按<b>显示尺寸</b>解码（<see cref="IconHelper.GetButtonIconDecodeWidth"/>）：
        /// 用户给的 512/1024 原图没必要按原始分辨率常驻内存 —— 按钮上只有 40 来像素，
        /// 解码阶段缩到 3 倍显示尺寸即可，画质肉眼无差别，内存差出几十倍。
        /// </summary>
        private static BitmapSource LoadButtonIcon(string iconPath, ButtonSize size)
        {
            int decodeWidth = IconHelper.GetButtonIconDecodeWidth(RenderIconSizeOf(size));
            try
            {
                var icon = IconHelper.LoadBitmapSource(iconPath, decodeWidth);
                if (icon != null) return icon;

                Debug.WriteLine($"[ButtonBuilder] 图标加载失败，使用默认：{iconPath}");
                return IconHelper.LoadBitmapSource(DefaultIconPath, decodeWidth) ??
                       IconHelper.CreateTransparentPlaceholder();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ButtonBuilder] 图标加载异常：{ex.Message}");
                return IconHelper.CreateTransparentPlaceholder();
            }
        }

        /// <summary>该尺寸档位下图标在界面上的显示尺寸（DIP）。</summary>
        private static double RenderIconSizeOf(ButtonSize size)
        {
            var (btnSize, _, _) = GetButtonDimensions(size);
            return DockMetrics.RenderIconSize(btnSize);
        }

        /// <summary>
        /// 创建高质量图标 Image（HighQuality 缩放模式，避免模糊）
        /// </summary>
        private static Image CreateHighQualityImage(BitmapSource source, double size)
        {
            var img = new Image
            {
                Source = source,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        private static Button CreateBaseButton(PageMeta pageMeta, BitmapSource icon, ButtonSize size)
        {
            var (btnSize, _, _) = GetButtonDimensions(size);
            // 圆角比例与度量唯一来源：同心圆角（按钮 r < 外壳 16）。
            var r = DockMetrics.TileCornerRadius(btnSize);
            var cornerRadius = new CornerRadius(r);

            // === 内容层：图标不再铺满按钮，按统一比例居中留白 ===
            // 原实现 image 尺寸 = btnSize 且 UniformToFill，图标顶满整块按钮、四角被裁剪，
            // 不同图标的"有效图形占比"差异直接暴露。新实现留 28% 边距、改 Uniform 完整显示，
            // 与 IconPage L1 的留白策略同源（比例单独定义，因为 dock 图标是用户自有资产）。
            var iconSize = DockMetrics.RenderIconSize(btnSize);
            var image = CreateHighQualityImage(icon, iconSize);
            var contentBorder = new Border
            {
                Width = btnSize,
                Height = btnSize,
                CornerRadius = cornerRadius,
                Child = image,
                ClipToBounds = true
            };

            // ★ 位图缓存：内容层尺寸固定、内容不逐帧变化，悬停缩放 / 入场 / 拖拽时
            //   直接复用这张位图，省掉每帧的圆角裁剪与图标降采样。
            NiceDockCad.UI.Helpers.UIRenderHelper.EnableBitmapCache(contentBorder);

            var btn = new Button
            {
                Width = btnSize,
                Height = btnSize,
                Margin = ButtonMargin,
                Background = GlassButtonBackground,
                BorderBrush = GlassButtonBorder,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Tag = pageMeta.Id,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Padding = new Thickness(0),
                Content = contentBorder
            };

            // === 模板：Grid[ 主体Border[ContentPresenter] | 悬停叠加 | 选中环 ] ===
            // ★ 原「光晕层」已删：略大的半透白描边 + 主体白边形成两道边，是廉价感的来源。
            //   质感靠克制的交互叠加 + 圆角秩序，不靠任何可见发光圈/描边。
            var template = new ControlTemplate(typeof(Button));
            var rootGrid = new FrameworkElementFactory(typeof(Grid));

            // 主体层（底层）
            var mainBorder = new FrameworkElementFactory(typeof(Border), "MainBorder");
            mainBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            mainBorder.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            mainBorder.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            mainBorder.SetValue(Border.CornerRadiusProperty, cornerRadius);
            mainBorder.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
            mainBorder.SetValue(Border.ClipToBoundsProperty, true);

            var contentPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
            contentPresenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            contentPresenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            mainBorder.AppendChild(contentPresenter);

            // 悬停叠加层（中层，盖在图标上但不改 Button.Background）。
            // ★ DynamicResource 引用 Glass.Hover：换肤 / 换主题时自动重算，不用代码重写画刷；
            //   IsHitTestVisible=false 保证不抢主窗口拖拽命中；圆角与主体一致。
            var hoverOverlay = new FrameworkElementFactory(typeof(Border), "HoverOverlay");
            hoverOverlay.SetValue(Border.CornerRadiusProperty, cornerRadius);
            hoverOverlay.SetValue(Border.IsHitTestVisibleProperty, false);
            hoverOverlay.SetValue(UIElement.OpacityProperty, 0.0);
            hoverOverlay.SetResourceReference(Border.BackgroundProperty, "Glass.Hover");

            // 选中环层（最顶层，不被 Clip，向外留 4px 画完整蓝色选中环）。
            // 该 Border 不参与命中测试，且作为按钮子元素，天然跟随按钮的 RenderTransform（含悬停放大/拖拽平移）。
            var selectionRing = new FrameworkElementFactory(typeof(Border), "SelectionRing");
            selectionRing.SetValue(Border.MarginProperty, new Thickness(-4));
            selectionRing.SetValue(Border.WidthProperty, btnSize);
            selectionRing.SetValue(Border.HeightProperty, btnSize);
            selectionRing.SetValue(Border.CornerRadiusProperty, new CornerRadius(r + 4));
            selectionRing.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            selectionRing.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            selectionRing.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            selectionRing.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            selectionRing.SetValue(Border.VerticalAlignmentProperty, VerticalAlignment.Center);
            selectionRing.SetValue(Border.IsHitTestVisibleProperty, false);
            selectionRing.SetValue(Border.ClipToBoundsProperty, false);

            rootGrid.AppendChild(mainBorder);
            rootGrid.AppendChild(hoverOverlay);
            rootGrid.AppendChild(selectionRing);
            template.VisualTree = rootGrid;

            // 注：悬停反馈（叠加高亮 + 克制放大）统一由 PageButtonDropRegistry.SetHighlight 处理，
            // 与"拖拽图标进入页面按钮"的表现完全一致，故此处不设模板触发器。

            btn.Template = template;

            // ★ 刻意不设悬停气泡：它挂在主窗口上，IconPage 内抑制不到；
            //   Windows 原生右键菜单弹出时它会抢前台，导致菜单被遮盖 / 取消。
            return btn;
        }

        private static ContextMenu CreateContextMenu(
            PageMeta pageMeta,
            IConfigService configService,
            Func<PageMeta, Task>? onEdited,
            Func<Task>? onDeleted)
        {
            // ★ 使用与主界面右键菜单一致的默认样式（不设置自定义背景/边框，保持系统原生外观）
            var contextMenu = new ContextMenu();

            contextMenu.Items.Add(CreateMenuItem("打开文件夹",
                (s, e) => HandleOpenFolderClick(pageMeta)));

            contextMenu.Items.Add(new Separator());

            // 右键菜单项挂在 RoutedEventHandler 上（async void）：两个 Handle* 方法内没有 try-catch，
            // 一旦读盘/删除失败，异常会冒到 Dispatcher，故在订阅层兜住。
            contextMenu.Items.Add(CreateMenuItem("修改属性",
                async (s, e) =>
                {
                    try { await HandleEditClick(pageMeta, configService, onEdited); }
                    catch (Exception ex) { AppLog.Error(LogCategory.Page, "修改页面属性失败", ex); }
                }));

            contextMenu.Items.Add(new Separator());

            contextMenu.Items.Add(CreateMenuItem("删除",
                async (s, e) =>
                {
                    try { await HandleDeleteClick(pageMeta, configService, onDeleted); }
                    catch (Exception ex) { AppLog.Error(LogCategory.Page, "删除页面失败", ex); }
                }));

            // ★ 工具提示：页面图标右键菜单各项
            if (contextMenu.Items[0] is MenuItem openFolderMi)
                ToolTipHelper.Set(openFolderMi, HelpContent.PageButton.MenuOpenFolder);
            if (contextMenu.Items[2] is MenuItem editMi)
                ToolTipHelper.Set(editMi, HelpContent.PageButton.MenuEdit);
            if (contextMenu.Items[4] is MenuItem deleteMi)
                ToolTipHelper.Set(deleteMi, HelpContent.PageButton.MenuDelete);

            // ★ 跟随皮肤颜色变化：页面按钮的 ContextMenu 在按钮创建时只生成一次，
            //    故订阅 Opened 事件，每次打开时重新应用当前皮肤画刷，确保切换皮肤后立即生效。
            contextMenu.Opened += (_, __) => SkinThemeManager.ApplyToContextMenu(contextMenu);

            return contextMenu;
        }

        /// <summary>
        /// 处理"打开文件夹"菜单点击
        /// </summary>
        private static void HandleOpenFolderClick(PageMeta pageMeta)
        {
            try
            {
                string folderPath = pageMeta.FolderPath ?? string.Empty;

                if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
                {
                    // 有关联的文件夹：在资源管理器中打开
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = folderPath,
                        UseShellExecute = true
                    });
                    Debug.WriteLine($"[ButtonBuilder] 打开文件夹：{folderPath}");
                    AppLog.Action(LogCategory.Page, $"打开页面文件夹｜ID={pageMeta.Id}｜标题={pageMeta.Title}｜{folderPath}");
                }
                else
                {
                    // 没有关联的文件夹：提示用户（使用与删除确认弹窗一致的自定义样式）
                    ConfirmDialog.Show(
                        "打开文件夹",
                        "当前页面尚未关联文件夹。\n\n" +
                        "您可以：\n" +
                        "1. 选择「修改属性」来设置文件夹路径\n" +
                        "2. 直接将文件/文件夹拖入此页面，系统将自动创建并关联文件夹",
                        showCancel: false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ButtonBuilder] 打开文件夹失败：{ex.Message}");
                ConfirmDialog.Show("打开文件夹", $"打开文件夹失败：{ex.Message}", showCancel: false);
            }
        }

        private static MenuItem CreateMenuItem(string header, RoutedEventHandler clickHandler)
        {
            var item = new MenuItem
            {
                Header = header
            };

            item.Click += clickHandler;
            return item;
        }

        private static async Task HandleEditClick(
            PageMeta pageMeta,
            IConfigService configService,
            Func<PageMeta, Task>? onEdited)
        {
            var meta = await configService.LoadPageMetaAsync(pageMeta.Id);
            if (meta == null) return;

            var dialog = new EditPageDialog(meta) { Owner = Application.Current.MainWindow };
            dialog.ShowDialog();

            if (dialog.IsConfirmed && dialog.UpdatedPage != null && onEdited != null)
            {
                await onEdited.Invoke(dialog.UpdatedPage);
                AppLog.Action(LogCategory.Page,
                    $"修改页面属性｜ID={pageMeta.Id}｜旧标题={meta.Title}｜新标题={dialog.UpdatedPage.Title}｜文件夹={dialog.UpdatedPage.FolderPath}");
            }
        }

        private static async Task HandleDeleteClick(
            PageMeta pageMeta,
            IConfigService configService,
            Func<Task>? onDeleted)
        {
            // 统一走 PageManagerService 的带确认删除入口（与管理页面对话框共用，确认框会带上页面标题）
            var manager = new PageManagerService(configService);
            bool success = await manager.DeletePageWithConfirmAsync(pageMeta.Id);

            if (success && onDeleted != null)
            {
                await onDeleted.Invoke();
            }
        }

        /// <summary>
        /// 绑定悬停事件（零延迟：MouseEnter立即显示，统一触发逻辑）
        /// 触发逻辑统一：
        ///   1. 缓存有效 → 立即 IsOpen=true（零延迟）
        ///   2. 缓存无效/不存在 → 立即 new IconPage + IsOpen=true（零延迟，构造函数轻量无IO）
        /// 防抖机制：MouseLeave 后 50ms 才关闭，鼠标在按钮和Popup之间移动时不会闪烁
        /// </summary>
        private static void BindHoverEvents(
            Button btn,
            PageMeta pageMeta,
            IConfigService configService,
            AppConfig appConfig,
            LayoutCacheService? layoutCache)
        {
            IconPage? currentIconPage = null;

            btn.MouseEnter += (s, e) =>
            {
                if (MainWindow.IsRefreshing)
                    return;

                // 正在拖拽页面按钮（含按住候选阶段）时，抑制其它 IconPage 弹出（避免拖过其它按钮时乱开弹窗）
                if (PageButtonDragService.IsDraggingActive || PageButtonDragService.IsArming)
                    return;

                // 悬停反馈：底边锚定的放大+上移动画 + 玻璃叠加高亮（蓝边已按用户要求移除）
                PageButtonDropRegistry.SetHighlight(pageMeta.Id, true);

                // ★ 同时只保留一个 IconPage：鼠标横向划过一排页面按钮时，旧弹窗立即让位，
                //   不再单靠关闭倒计时，杜绝多个弹窗叠在一起（截图里 4~5 层叠影）。
                //   只关 IsOpen，不 Dispose：下次悬停仍走缓存秒开，Closed 会自行卸载钩子/watcher。
                // ★ 单框架滑入：留「一页」旧弹窗用于读取位置快照，新页起滑的同一帧由过渡服务
                //   立即隐藏它（不再淡出，避免两页错开时露出半透明残影）；其余页立即关闭，
                //   任何时刻最多只有一页可见。
                // 页面过渡为基本效果，恒开（方向翻转 / 跨屏 / 超距由过渡服务内部自动降级为淡入淡出）。
                bool animate = true;
                IconPage? transitionOut = null;
                foreach (var other in IconPageRegistry.Shared.Values)
                {
                    if (other == null || other.OwnerButton == btn) continue;
                    if (!other.IsOpen) continue;
                    if (other.IsTransitionFading) continue; // 上一轮淡出中的旧页由过渡服务收尾
                    if (animate && transitionOut == null)
                    {
                        // 先同步打标记：挡住这一帧里其它按钮的 hover 互斥与旧页已启动的关闭倒计时，
                        // 否则动画还没开始旧页就被关掉，淡出无从谈起。
                        transitionOut = other;
                        other.PrepareFadeOut();
                        continue;
                    }
                    other.IsOpen = false;
                }

                // 两条打开路径（缓存命中 / 新建）共用：必须在 IsOpen=true 之后编排动画，
                // 因为终点坐标由 Opened → UpdatePosition 写入。开关关闭时立即关掉旧页。
                void ArrangeTransition()
                {
                    if (transitionOut == null) return;
                    if (animate && currentIconPage != null && currentIconPage != transitionOut)
                        IconPageTransitionService.BeginSwitch(transitionOut, currentIconPage, AnimationGate.ShouldAnimate);
                    else
                        transitionOut.AbortTransition(true);
                }

                // 检查缓存
                if (IconPageRegistry.Shared.TryGetValue(pageMeta.Id, out currentIconPage))
                {
                    if (currentIconPage.OwnerButton == btn && currentIconPage.OwnerButton.IsVisible)
                    {
                        // 缓存命中：同步最新弹出方向，立即显示（零延迟）
                        currentIconPage.IconPlacement = appConfig.IconPagePlacement;
                        currentIconPage.CancelCloseDelay();
                        currentIconPage.IsOpen = true;
                        ArrangeTransition();
                        return;
                    }
                    // 缓存无效（按钮已更换或不可见）：释放旧实例
                    if (IconPageRegistry.Shared.TryRemove(pageMeta.Id, out var oldPage))
                    {
                        oldPage.Dispose();
                        Debug.WriteLine($"[IconPage] 释放无效旧实例。PageId={pageMeta.Id}");
                    }
                }

                // 缓存未命中：立即创建新实例并显示（零延迟，构造函数无IO）
                currentIconPage = new IconPage(pageMeta, btn, btn, configService, appConfig, layoutCache);
                IconPageRegistry.Shared.Set(pageMeta.Id, currentIconPage);
                currentIconPage.IconPlacement = appConfig.IconPagePlacement;
                currentIconPage.CancelCloseDelay();
                currentIconPage.IsOpen = true;
                ArrangeTransition();
            };

            // async void 事件处理器：StartCloseDelay/缓存访问可能抛，必须自带 try-catch。
            btn.MouseLeave += async (s, e) =>
            {
                try
                {
                    if (MainWindow.IsRefreshing)
                        return;

                    // 取消悬停：放大平滑缩回（蓝边已移除）
                    PageButtonDropRegistry.SetHighlight(pageMeta.Id, false);

                    if (currentIconPage != null)
                    {
                        await currentIconPage.StartCloseDelay();
                        currentIconPage = null;
                    }
                    else if (IconPageRegistry.Shared.TryGetValue(pageMeta.Id, out var cachedPage))
                    {
                        await cachedPage.StartCloseDelay();
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Error(LogCategory.Icon, "页面按钮移出时关闭弹窗失败", ex);
                }
            };

            // 右键点击时关闭IconPage，避免遮挡菜单
            btn.MouseRightButtonDown += (s, e) =>
            {
                if (currentIconPage != null)
                {
                    currentIconPage.IsOpen = false;
                }
            };
        }
        #region 拖放目标注册
        /// <summary>
        /// 将页面按钮注册为拖放目标：
        /// - 从桌面/资源管理器拖入文件/文件夹 → 添加到该页面
        /// - 从 IconPage 内拖拽图标悬停 → 高亮提示（命中检测由 PageButtonDropRegistry 完成）
        /// </summary>
        private static void RegisterAsDropTarget(Button btn, PageMeta pageMeta, IConfigService configService)
        {
            // 注册到全局命中检测注册表
            PageButtonDropRegistry.Register(btn, pageMeta.Id, (files) =>
            {
                _ = HandleFilesDroppedOnButton(pageMeta.Id, files, configService);
            });

            // WPF 拖放事件（处理从桌面/资源管理器拖入的文件）
            btn.AllowDrop = true;

            btn.DragOver += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    e.Effects = DragDropEffects.Copy;
                    PageButtonDropRegistry.SetHighlight(pageMeta.Id, true);
                }
                else
                {
                    e.Effects = DragDropEffects.None;
                }
                e.Handled = true;
            };

            btn.DragLeave += (s, e) =>
            {
                PageButtonDropRegistry.SetHighlight(pageMeta.Id, false);
            };

            btn.Drop += (s, e) =>
            {
                PageButtonDropRegistry.SetHighlight(pageMeta.Id, false);
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0)
                    {
                        _ = HandleFilesDroppedOnButton(pageMeta.Id, files, configService);
                    }
                }
                e.Handled = true;
            };

            // 按钮卸载时注销
            btn.Unloaded += (s, e) =>
            {
                PageButtonDropRegistry.Unregister(btn);
            };
        }

        /// <summary>
        /// 处理拖入到页面按钮的文件：解析 .exe/.lnk，提取图标，添加到页面缓存并刷新显示。
        /// 如果页面尚未绑定文件夹，自动在 %LOCALAPPDATA%\NiceDockCad\Pages\{pageId}\ 创建并绑定。
        /// 拖入成功后删除源文件（实现"移入"语��，而非"复制"）。
        /// </summary>
        private static async Task HandleFilesDroppedOnButton(
            string pageId, string[] files, IConfigService configService)
        {
            try
            {
                // ★ 确保页面有绑定的文件夹
                string pageFolder = await EnsurePageFolderAsync(pageId, configService);

                List<CachedIcon> existingList;
                if (!IconDataStore.Shared.TryGetValue(pageId, out var list))
                {
                    list = new List<CachedIcon>();
                    IconDataStore.Shared[pageId] = list;
                }
                existingList = list;

                bool addedAny = false;
                var iconExtractService = new IconExtractService();

                foreach (var filePath in files)
                {
                    try
                    {
                        bool isFile = File.Exists(filePath);
                        bool isDir = Directory.Exists(filePath);
                        if (!isFile && !isDir) continue;

                        string destPath;

                        // 计算目标路径
                        string itemName = Path.GetFileName(filePath.TrimEnd(Path.DirectorySeparatorChar));
                        destPath = Path.Combine(pageFolder, itemName);

                        // ★ 目标已存在（如：同页面内复制粘贴到自身所在文件夹）→ 按 Windows 重名规则生成唯一名称
                        //   文件：name.ext → name (2).ext → name (3).ext ...
                        //   文件夹：name → name (2) → name (3) ...
                        if (File.Exists(destPath) || Directory.Exists(destPath))
                        {
                            destPath = UniqueNameHelper.GetUniquePath(pageFolder, itemName, isDir);
                        }

                        // ★ 先创建 ShellItem（从源路径创建）
                        IntPtr shellItem = ShellItemService.Instance.CreateShellItem(filePath);
                        string displayName = string.Empty;
                        string fsPath = string.Empty;
                        string sortKey = string.Empty;

                        if (shellItem != IntPtr.Zero)
                        {
                            displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                            fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                            sortKey = ShellItemService.Instance.GetSortKey(shellItem);
                        }

                        // ★ 移动文件/文件夹（使用 SHFileOperation，与资源管理器行为一致）
                        bool moveSuccess = ShellItemService.Instance.MoveFile(filePath, destPath, silent: true);
                        if (!moveSuccess)
                        {
                            Debug.WriteLine($"[ButtonBuilder] 文件移动失败：{filePath} → {destPath}");
                            if (shellItem != IntPtr.Zero)
                            {
                                ShellItemService.Instance.ReleaseShellItem(shellItem);
                            }
                            continue;
                        }
                        Debug.WriteLine($"[ButtonBuilder] 文件已移动：{filePath} → {destPath}");

                        // 移动后，重新创建 ShellItem（因为路径变了）
                        if (shellItem != IntPtr.Zero)
                        {
                            ShellItemService.Instance.ReleaseShellItem(shellItem);
                            shellItem = ShellItemService.Instance.CreateShellItem(destPath);
                            if (shellItem != IntPtr.Zero)
                            {
                                displayName = ShellItemService.Instance.GetDisplayName(shellItem);
                                fsPath = ShellItemService.Instance.GetFileSystemPath(shellItem);
                                sortKey = ShellItemService.Instance.GetSortKey(shellItem);
                            }
                        }

                        // 设置名称和路径
                        if (string.IsNullOrEmpty(displayName))
                        {
                            displayName = Path.GetFileName(destPath.TrimEnd(Path.DirectorySeparatorChar));
                        }
                        if (string.IsNullOrEmpty(fsPath))
                        {
                            fsPath = destPath;
                        }

                        existingList.Add(new CachedIcon
                        {
                            Name = displayName,
                            ExePath = fsPath,
                            FilePath = destPath,    // ★ 使用移动后的路径
                            ShellItemPtr = shellItem,
                            SortKey = sortKey
                        });
                        addedAny = true;
                        Debug.WriteLine($"[ButtonBuilder] 拖入到页面 {pageId}：{filePath}");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ButtonBuilder] 拖入文件失败 {filePath}：{ex.Message}");
                    }
                }

                if (addedAny)
                {
                    AppLog.Action(LogCategory.Icon,
                        $"向页面「{pageId}」拖入新增 {files.Length} 个文件/文件夹");
                    // 持久化图标缓存
                    using var cacheMs = new MemoryStream();
                    System.Text.Json.JsonSerializer.Serialize(cacheMs, existingList);
                    await configService.SavePageCacheAsync(pageId, cacheMs.ToArray());

                    // ★ 如果该页面 IconPage 存在（即使正在关闭延迟中），强制打开并刷新
                    if (IconPageRegistry.Shared.TryGetValue(pageId, out var page)
                        && !page.IsDisposed)
                    {
                        await page.Dispatcher.InvokeAsync(() =>
                        {
                            page.CancelCloseDelay();
                            page.IsOpen = true;
                            page.RefreshFromCache();
                        }, System.Windows.Threading.DispatcherPriority.Render);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ButtonBuilder] 拖入处理异常：{ex.Message}");
            }
        }
        #endregion

        /// <summary>
        /// 确保页面有绑定的文件夹。
        /// 如果 FolderPath 无效，自动在 %LOCALAPPDATA%\NiceDockCad\Pages\{pageId}\ 创建并保存 page.json。
        /// </summary>
        /// <returns>页面文件夹的绝对路径</returns>
        private static async Task<string> EnsurePageFolderAsync(string pageId, IConfigService configService)
        {
            // 1. 加载页面元数据
            var meta = await configService.LoadPageMetaAsync(pageId);
            string folderPath = meta?.FolderPath ?? string.Empty;

            // 2. 如果已有有效文件夹，直接返回
            if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
            {
                Debug.WriteLine($"[ButtonBuilder] 页面 {pageId} 已有绑定文件夹：{folderPath}");
                return folderPath;
            }

            // 3. 创建新文件夹
            string pagesRoot = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NiceDockCad", "Pages", pageId);
            System.IO.Directory.CreateDirectory(pagesRoot);
            Debug.WriteLine($"[ButtonBuilder] 为页面 {pageId} 创建文件夹：{pagesRoot}");

            // 4. 更新 page.json
            if (meta != null)
            {
                meta.FolderPath = pagesRoot;
                await configService.SavePageMetaAsync(meta);
                Debug.WriteLine($"[ButtonBuilder] 页面 {pageId} 的 FolderPath 已更新为：{pagesRoot}");

                // ★ 同步更新已打开的 IconPage 实例的 _pageMeta（否则其 Refresh 会读到旧的空 FolderPath）
                if (IconPageRegistry.Shared.TryGetValue(pageId, out var openPage)
                    && openPage is UI.IconPage iconPage)
                {
                    iconPage.UpdatePageFolderPath(pagesRoot);
                }
            }

            return pagesRoot;
        }

        #endregion
    }
}