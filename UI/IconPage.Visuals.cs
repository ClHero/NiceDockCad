using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using NiceDockCad.Help;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinBrush = System.Windows.Media.Brushes;
using WinImage = System.Windows.Controls.Image;
using WinPoint = System.Windows.Point;
using WinProcess = System.Diagnostics.Process;
using WpfPlacementMode = System.Windows.Controls.Primitives.PlacementMode;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：图标瓦片构造、名称标签、选中态视觉与按钮查找（#15 主文件拆分）。
    /// <para>纯代码移动：partial class 各分部的字段与方法互相可见，所有调用点一行未改。</para>
    /// </summary>
    public partial class IconPage
    {
        private void UpdateIconSize()
        {
            EmptyTip.FontSize = 12 * _scale;
            // 加载卡里的提示文字（LoadingTip 本身已是卡片容器，FontSize 要落在文字上）
            LoadingTipText.FontSize = 14 * _scale;
        }

        /// <summary>
        /// 创建图标名称标签：Foreground 动态引用皮肤前景色（Skin.Text），
        /// 随背景深浅自动取深/浅色文字，不再硬编码白色（避免浅色皮肤下看不清）。
        /// selected=true 时完整显示文件名（不换行不截断）；否则模拟 Windows 桌面图标
        /// 按图标格尺寸换行（约两行），显示长度随图标大小变化。
        /// </summary>
        private TextBlock CreateIconNameLabel(string text, bool selected)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = 12 * _scale,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0),
            };
            ConfigureNameLabel(label, selected);
            // 资源引用（DynamicResource 语义）：皮肤/全局颜色变化时文字颜色自动跟随。
            // 用 Skin.Text 而非 Text.Primary：图标名称压在 IconPage 弹窗上，
            // 而弹窗底色是「皮肤色 + PopupOpacity」，不是主题背景色，
            // 因此文字必须按皮肤色亮度取值才保证可读。
            label.SetResourceReference(TextBlock.ForegroundProperty, "Skin.Text");
            return label;
        }

        /// <summary>
        /// 配置名称标签的换行 / 截断 / 最大宽度：
        /// 未选中（默认）→ TextWrapping.Wrap，MaxWidth = 图标格尺寸 - 20（随图标大小变化，约两行），
        ///            模拟 Windows 桌面图标「默认显示两行」的行为。
        /// 选中 → 不换行不截断，MaxWidth 放宽到弹窗内部可用宽度，完整显示文件名。
        /// </summary>
        private void ConfigureNameLabel(TextBlock tb, bool selected)
        {
            if (selected)
            {
                // 选中态：与未选中同样按图标格宽度换行（不再压成一行），
                // 且不限制行数 → 完整显示文件名（按钮高度在 SelectIcon 中以悬停高度为地板放开）。
                tb.TextWrapping = TextWrapping.Wrap;
                tb.TextTrimming = TextTrimming.None;
                tb.MaxWidth = _itemSize - 20;
                tb.MaxHeight = double.PositiveInfinity;
            }
            else
            {
                // 未选中：模拟 Windows 桌面图标，按图标格宽度换行（约两行），长度随图标尺寸变化
                tb.TextWrapping = TextWrapping.Wrap;
                tb.TextTrimming = TextTrimming.None;
                tb.MaxWidth = _itemSize - 20;
                // 限制最多约两行，避免超长名称撑乱网格（与桌面两行后重叠行为一致）
                tb.MaxHeight = (12 * _scale) * 2 + 6;
            }
        }

        /// <summary>
        /// 根据选中状态切换图标名称标签的显示模式（未选中两行换行 / 选中完整显示）。
        /// 标签为 TextBox（重命名中）时跳过。
        /// </summary>
        private void UpdateNameLabelMode(Button btn, bool selected)
        {
            if (btn?.Content is not StackPanel panel) return;
            if (panel.Children.Count < 2) return;
            if (panel.Children[1] is TextBlock tb)
                ConfigureNameLabel(tb, selected);
        }

        /// <summary>
        /// 选中图标框时调用：把按钮设为「有地板的自适应高度」——
        /// 名称≤两行时保持与悬停态相同的固定高度，仅当名称实际渲染高度超过两行才增高；
        /// 并用 ZIndex 置顶，使其向下延展时临时遮挡下方图标（不改变图标本身的 Y 坐标）。
        /// 同时让承载网格的 ScrollViewer 不裁切、并临时调高以容纳增高的按钮。
        /// </summary>
        private void GrowSelectedButton(Button btn)
        {
            // 记录 ScrollViewer 原高度，供取消选中时还原（不改动整个弹窗边框）
            if (!_svHeightBeforeGrow.HasValue)
                _svHeightBeforeGrow = IconScrollViewer.Height;

            // 按钮改为「有地板的自适应高度」：图标顶部锚定不动，标签/编辑框向下延展。
            // ★ 地板 = 悬停时的固定高度：名称≤两行时外框保持与悬停/焦点态一致，
            //   只有名称实际渲染高度超过两行才自动增高（用户要求：长=高度，不是字符数）。
            btn.MinHeight = IconPageMetrics.IconButtonFloorHeight(_itemSize);
            btn.Height = double.NaN;
            // 置顶，确保增高的按钮覆盖其下方图标
            Panel.SetZIndex(btn, 100);

            this.UpdateLayout();
            FitScrollViewerToSelectedButton(btn);
        }

        /// <summary>
        /// 取消选中时调用：还原按钮固定高度、ZIndex，并还原 ScrollViewer 高度。
        /// <para>★ 绝不再「恢复」旧的 VerticalOffset：选中期间的撑高由
        /// <see cref="IconPageMetrics.SafeViewportHeightForSelectedButton"/> 保证不夹取滚动位置，
        /// 还原高度（视口变小 → 可滚动范围变大）同样不会夹取；而用户可能在选中之后主动滚动过，
        /// 记住并写回旧 offset 反而会把视图强行拉回旧行 —— 这正是 7 行页面滚动后点击首行/末行
        /// 出现「整页跳动一行、被点行被隐藏」的根因。</para>
        /// </summary>
        private void RestoreSelectedButton(Button btn)
        {
            btn.Height = IconPageMetrics.IconButtonFloorHeight(_itemSize);
            // 清掉自适应地板，恢复为固定高度，避免下次悬停/选中时残留旧下限
            btn.MinHeight = 0;
            Panel.SetZIndex(btn, 0);
            if (_svHeightBeforeGrow.HasValue)
            {
                IconScrollViewer.Height = _svHeightBeforeGrow.Value;
                _svHeightBeforeGrow = null;
            }
            this.UpdateLayout();
        }

        /// <summary>
        /// 让 ScrollViewer 的视口高度足以容纳「增高后的选中按钮」，避免其被裁切。
        /// 按钮顶部（Canvas.Top）保持不变，仅向下伸展，因此只需按按钮底部坐标扩展视口。
        /// <para>★ 关键坐标换算：Canvas.GetTop / ActualHeight 是「内容绝对坐标」，而视口从
        ///   VerticalOffset 开始。旧实现直接用 top+height 当视口高度，选中第 7 行以后的图标时
        ///   会把 480 的视口撑到 550+，WPF 随即把 VerticalOffset 夹到 0 —— 表现就是
        ///   「图标超过 36 个后，一点/右击靠后的图标，IconPage 滚回最上面」。
        ///   这里换算成视口坐标，并通过 <see cref="IconPageMetrics.SafeViewportHeightForSelectedButton"/>
        ///   把高度上限锁在「不夹取当前 VerticalOffset」，选中只做高亮/加高、绝不挪动行位置。</para>
        /// </summary>
        private void FitScrollViewerToSelectedButton(Button btn)
        {
            double top = Canvas.GetTop(btn);
            if (double.IsNaN(top)) top = 0;
            double offset = IconScrollViewer.VerticalOffset;

            double baseHeight = _svHeightBeforeGrow ?? _scrollViewerHeight;
            if (double.IsNaN(baseHeight) || baseHeight <= 0)
                baseHeight = IconScrollViewer.ActualHeight;

            // 内容真实高度：优先当前 ExtentHeight（GrowSelectedButton 中已 UpdateLayout），
            // 尚未就绪时退回 Canvas 的显式高度。
            double extentHeight = IconScrollViewer.ExtentHeight;
            if (double.IsNaN(extentHeight) || extentHeight <= 0)
                extentHeight = IconContainer.ActualHeight > 0 ? IconContainer.ActualHeight : IconContainer.Height;
            if (double.IsNaN(extentHeight) || extentHeight <= 0)
                extentHeight = baseHeight;

            // ★ 视口扩展必须以「不夹取当前滚动位置」为硬上限，否则选中会把视图弹回顶部
            //   （>36 图标、已滚动时点显示首行 / 倒数第二行尤甚）。
            double target = IconPageMetrics.SafeViewportHeightForSelectedButton(
                top, btn.ActualHeight, offset, baseHeight, extentHeight, 4);

            // 无需扩展时不动 Height：避免多余布局与 ScrollViewer 重夹 offset。
            if (!double.IsNaN(IconScrollViewer.Height) && IconScrollViewer.Height >= target)
                return;

            IconScrollViewer.Height = target;
            // 改 Height 会触发一次 layout，WPF 会按新的 ScrollableHeight 夹取 offset；
            // 布局完成后立刻还原，保证行位置纹丝不动。
            this.UpdateLayout();
            IconScrollViewer.ScrollToVerticalOffset(offset);
        }

        /// <summary>
        /// 创建系统原生风格的图标按钮。
        /// - 光标：Arrow（非手型，与桌面图标一致）
        /// - 悬停：半透明白色高亮
        /// - 单击：选中（蓝色高亮 + 边框），再次单击/点击空白取消选中
        /// - 双击：打开程序/文件
        /// - 拖拽：鼠标移动超过阈值后启动
        /// - 不设悬停气泡：图标操作全部由 Windows 原生右键菜单提供
        /// </summary>
        private Button CreateIconItem(CachedIcon icon)
        {
            var btn = new Button
            {
                Width = _itemSize - 10,
                Height = IconPageMetrics.IconButtonFloorHeight(_itemSize),
                MinHeight = 0,   // 固定高度态无地板；地板只在 GrowSelectedButton 中临时启用
                Margin = new Thickness(5),
                Padding = new Thickness(0),
                // ★ 选中/未选中恒定 1px 边框，仅切换 BorderBrush；避免选中时边框占位导致图标下沉
                BorderThickness = new Thickness(1),
                Background = WinBrush.Transparent,
                BorderBrush = WinBrush.Transparent,
                Cursor = Cursors.Arrow,          // ★ 桌面图标风格：箭头光标
                // ★ 刻意不设置 ToolTip：图标的全部操作已交给 Windows 原生右键菜单，
                //   悬停气泡既多余，又会与菜单窗口争前台（遮挡 / 取消菜单）。
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                // ★ 内容贴顶对齐：图标始终固定在按钮顶部同一位置，标签换行/编辑框增高只向下延展，
                //    选中/未选中/编辑三种状态下图标位置完全一致（不跳动）。
                VerticalContentAlignment = VerticalAlignment.Top,
                ClipToBounds = false,             // 允许标签/编辑框向下溢出，不被按钮固定高度裁切
                Focusable = true,                 // ★ 可获取焦点以支持选中视觉
                FocusVisualStyle = null,          // 去除默认焦点虚线框
                Tag = icon,
            };

            // ★ 自定义 ControlTemplate：覆盖 WPF 默认 Button 的 hover/pressed 视觉，
            //    让边框完全由代码控制，避免未选中 hover 时出现系统默认边框。
            var borderFactory = new FrameworkElementFactory(typeof(Border), "IconButtonBorder");
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
            var contentPresenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            contentPresenterFactory.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(Button.ContentProperty));
            contentPresenterFactory.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(Button.ContentTemplateProperty));
            contentPresenterFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Button.HorizontalContentAlignmentProperty));
            contentPresenterFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, new TemplateBindingExtension(Button.VerticalContentAlignmentProperty));
            borderFactory.AppendChild(contentPresenterFactory);
            btn.Template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };

            // ★ 优先贴现成位图：冷加载时已由 IconBitmapPrefetchService 在后台并行提取并冻结，
            //   UI 渲染此处零 Shell 调用，不再占满消息泵。
            //   回退路径：预提取被取消 / 磁盘缓存反序列化的旧对象 / 内置图标，
            //   仍在 UI 线程取一次（数量少，且二次打开后会被后台预提取补齐）。
            BitmapSource? imageSource = icon.IconBitmap;
            if (imageSource == null && !string.IsNullOrEmpty(icon.FilePath))
            {
                imageSource = ShellItemService.Instance.GetIcon(icon.FilePath, (int)(DefaultIconSize * _scale));
                // ★ 双保险：UI 线程把提取到的好位图写回缓存。两条提取路径（GDI+ 光栅化的
                //   SHGetFileInfo / 已深拷贝的 ImageFactory）返回的都是冻结位图，可安全跨线程复用。
                //   写回后后续显示直接贴现成位图，不再依赖后台预提取的时机，避免任何竞态窗口。
                if (imageSource != null && imageSource.IsFrozen)
                    icon.IconBitmap = imageSource;
            }

            // 如果获取失败，使用占位图标
            if (imageSource == null)
            {
                var placeholderBytes = IconExtractService.GeneratePlaceholderIcon((int)(DefaultIconSize * _scale));
                using (var ms = new MemoryStream(placeholderBytes))
                {
                    var placeholderImage = new BitmapImage();
                    placeholderImage.BeginInit();
                    placeholderImage.CacheOption = BitmapCacheOption.OnLoad;
                    placeholderImage.StreamSource = ms;
                    placeholderImage.EndInit();
                    placeholderImage.Freeze();
                    imageSource = placeholderImage;
                }
            }

            // L1：图标按统一比例在底板内绘制，不再顶满 —— Shell 图标自带留白习惯各异，
            // 统一外框后才能获得一致的视觉尺寸。提取仍用 DefaultIconSize 保证源分辨率，
            // 仅显示尺寸缩小，缩放由 WPF 高质量降采样完成。
            double renderSize = IconPageMetrics.IconRenderSize(_scale);
            double tilePad = IconPageMetrics.IconTilePadding * _scale;
            double tileH = IconPageMetrics.IconTileHeight(_scale);

            // L2：底板尺寸参与垂直居中原计算 —— 以底板高度（而非裸图标高度）为基准，
            // 保持"图标+标签"整体在按钮内垂直居中的原有视觉位置。
            double labelH2 = (12 * _scale) * 2 + 6; // 与未选中标签 MaxHeight（两行）一致
            double iconTopMargin = IconPageMetrics.IconTopMargin(_itemSize, _scale, labelH2);

            var tile = new Border
            {
                Width = tileH,
                Height = tileH,
                Padding = new Thickness(tilePad),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(IconPageMetrics.IconTileRadius * _scale),
                Background = IconTileBackgroundBrush,
                BorderBrush = IconTileBorderBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, iconTopMargin, 0, 0),
                Child = new WinImage
                {
                    Source = imageSource,
                    Width = renderSize,
                    Height = renderSize,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };

            btn.Content = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    tile,
                    CreateIconNameLabel(icon.Name, _selectedIcon == icon)
                }
            };

            // ── 悬停高亮（不干扰选中状态） ──
            btn.MouseEnter += (s, e) =>
            {
                if (icon.IsDragging) return;
                if (_selectedIcon == icon)
                {
                    btn.Background = IconSelectedHoverBrush;
                    btn.BorderBrush = IconSelectedBorderBrush;
                    btn.BorderThickness = new Thickness(1);
                }
                else
                {
                    btn.Background = IconHoverBrush;
                }
            };
            btn.MouseLeave += (s, e) =>
            {
                if (icon.IsDragging) return;
                if (_selectedIcon == icon)
                    ApplySelectedVisual(btn);
                else
                    ApplyNormalVisual(btn);
            };

            // ── 单击：选中 ──
            btn.Click += (s, e) =>
            {
                if (icon.IsDragging) return;
                // ★ 编辑框内点击不应切换选中/取消选中，避免中断重命名
                if (_renameBox != null && _renameBox.IsAncestorOf((DependencyObject)e.OriginalSource))
                    return;
                SelectIcon(icon);
            };

            // ── 双击：打开 ──
            btn.MouseDoubleClick += (s, e) =>
            {
                if (icon.IsDragging) return;
                // ★ 编辑框内双击用于选中文本，不应打开应用
                if (_renameBox != null) return;
                e.Handled = true;
                try
                {
                    // ★ 使用 ShellItemService.OpenItem（ShellExecuteEx），确保 UWP 应用、特殊文件夹等能正确打开
                    string path = icon.FilePath ?? icon.ExePath;
                    if (!string.IsNullOrEmpty(path))
                    {
                        AppLog.Action(LogCategory.Icon, $"打开图标「{icon.Name}」｜页面(ID={_pageMeta.Id})");
                        ShellItemService.Instance.OpenItem(path);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] 双击打开失败：{ex.Message}");
                }
                IsOpen = false;
            };

            // ── 右键：Shell 系统菜单 / WPF 回退菜单 ──
            // ★ 在「松开」时弹出（Explorer 标准）：菜单由 TrackPopupMenuEx 的同步模态循环驱动，
            //   若在 Down 时弹出，那次尚未释放的 WM_RBUTTONUP 会落进菜单循环；
            //   去掉 TPM_RIGHTBUTTON 后它会被当作「取消菜单」，一松右键菜单就消失。
            btn.MouseRightButtonUp += (s, e) =>
            {
                if (icon.IsDragging) return;
                e.Handled = true;
                // ★ 选中在 ShowItemContextMenu 内部统一处理（避免重复 SelectIcon 触发 toggle 清空 _selectedIcon）
                ShowItemContextMenu(btn, icon);
            };

            // ── 附加拖拽行为 ──
            AttachDragBehavior(btn, icon);

            return btn;
        }

        /// <summary>
        /// 选中图标（单项选择模式）。
        /// </summary>
        /// <param name="growAndFocus">
        /// true（左键 / 键盘选中）：完整显示文件名、按钮自适应加高并交还键盘焦点。
        /// false（右键菜单选中）：只做高亮，保持 Explorer 语义 —— 右键不会让图标变高，
        /// 菜单自己管理焦点。避免 GrowSelectedButton 触碰 ScrollViewer 高度，
        /// 也避免把焦点交给滚动内容里的按钮而触发 BringIntoView 改动滚动位置。
        /// </param>
        private void SelectIcon(CachedIcon icon, bool growAndFocus = true)
        {
            // ★ 编辑中点击其他图标：先取消重命名（不保存），再继续处理选中。
            //    编辑框现在位于独立 Popup，点击编辑框内部不会走到这里。
            if (_renameBox != null)
                CancelRename();

            // 如果点击已选中的图标，取消选中（toggle 行为）
            if (_selectedIcon == icon)
            {
                DeselectAll();
                return;
            }

            // 切换选中到另一个图标时：若 QuickLook 预览正开着，先关闭它（避免停留在旧文件预览上）
            if (_qlPreviewOpen)
            {
                string? prevPath = _selectedIcon?.FilePath;
                System.Threading.Tasks.Task.Run(() => QuickLookPreview(prevPath ?? string.Empty, false));
                _qlPreviewOpen = false;
            }

            // 取消上一个选中
            if (_selectedIcon != null)
            {
                var prevBtn = FindButtonForIcon(_selectedIcon);
                if (prevBtn != null)
                {
                    ApplyNormalVisual(prevBtn);
                    // 还原为未选中显示模式（两行换行）
                    UpdateNameLabelMode(prevBtn, false);
                    // 还原按钮固定高度与 ZIndex（不再遮挡下方图标）
                    RestoreSelectedButton(prevBtn);
                }
            }

            // 选中新图标
            _selectedIcon = icon;
            var btn = FindButtonForIcon(icon);
            if (btn != null)
            {
                ApplySelectedVisual(btn);
                if (growAndFocus)
                {
                    // 选中态：完整显示文件名（换行、不限制行数）。图标位置由布局固定，不随标签变化跳动。
                    UpdateNameLabelMode(btn, true);
                    // 按钮自适应加高（图标顶部锚定不动），向下延展时遮挡下方图标，ScrollViewer 不裁切
                    GrowSelectedButton(btn);
                    // 先置前台窗口，再获取键盘焦点（否则 Popup 失焦时 Keyboard.Focus 静默失败 → F2 失效）
                    ActivatePopup();
                    btn.Focus();
                    Keyboard.Focus(btn);
                }
                // 轻量选中（右键）：名称仍按两行显示、按钮保持固定高度，
                // 不改 ScrollViewer 高度、不抢焦点，交由菜单的焦点流程收尾。
            }
        }

        /// <summary>
        /// 取消所有选中。
        /// </summary>
        private void DeselectAll()
        {
            // ★ 如果正在重命名，先取消重命名（不保存）
            if (_renameBox != null)
            {
                CancelRename();
            }

            if (_selectedIcon != null)
            {
                var btn = FindButtonForIcon(_selectedIcon);
                if (btn != null)
                {
                    ApplyNormalVisual(btn);
                    // 还原为未选中显示模式（两行换行）
                    UpdateNameLabelMode(btn, false);
                    // 还原按钮固定高度与 ZIndex（不再遮挡下方图标）
                    RestoreSelectedButton(btn);
                }
                _selectedIcon = null;
            }
            // 选中态清除时，同步复位 QuickLook 预览态（Escape / 点击空白 / 取消选中均经此）。
            // 注意：此处只复位状态位，不主动发 Close——若预览仍开着，由 Close 钩子或再次按空格关闭。
            _qlPreviewOpen = false;
        }

        // ★ 「键盘快捷键 + 内联重命名」已移至 UI/IconPage.Rename.cs（partial class 分部）

        /// <summary>
        /// 应用选中视觉（蓝色半透背景 + 细边框）。
        /// </summary>
        private static void ApplySelectedVisual(Button btn)
        {
            btn.Background = IconSelectedBrush;
            btn.BorderBrush = IconSelectedBorderBrush;
            btn.BorderThickness = new Thickness(1);
        }

        /// <summary>
        /// 应用普通视觉（透明背景 + 无边框）。
        /// </summary>
        private static void ApplyNormalVisual(Button btn)
        {
            btn.Background = WinBrush.Transparent;
            btn.BorderBrush = WinBrush.Transparent;
            // 边框厚度恒定 1px（创建时设定），此处只切换画刷，避免图标下沉
        }

        /// <summary>
        /// 在 Canvas 子元素中查找指定图标对应的按钮。
        /// </summary>
        private Button? FindButtonForIcon(CachedIcon icon)
        {
            foreach (UIElement child in IconContainer.Children)
            {
                if (child is Button btn && btn.Tag == icon)
                    return btn;
            }
            return null;
        }
    }
}
