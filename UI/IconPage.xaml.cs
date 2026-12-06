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
    /// 图标页（继承Popup，实现IDisposable防止内存泄漏）
    /// 固定尺寸6×6视口网格布局，内容超出可滚动（滚动条完全隐藏，仅滚轮操作）
    /// 骨架屏机制：IsOpen=true 后立即显示黑框+加载中，图标异步加载后立即刷新
    /// 图标尺寸锁定：每个Button固定宽高，从顶部开始逐行紧凑排列
    /// </summary>
    public partial class IconPage : Popup, IDisposable
    {
        #region 固定网格常量
        // ★ 网格规格与尺寸公式统一取自 IconPageMetrics，与 LayoutCacheService 的后台预计算共用同一份，
        //   避免两处各写一份常量、任一侧调整时静默分叉。
        private const int GridRows = IconPageMetrics.GridRows;
        private const int GridColumns = IconPageMetrics.GridColumns;
        private const int ItemBaseSize = IconPageMetrics.ItemBaseSize;
        private const int HeaderAreaHeight = IconPageMetrics.HeaderAreaHeight;
        private const int RootPadding = IconPageMetrics.RootPadding;
        private const int DefaultIconSize = 32;
        private const int CloseDelayMs = 50;
        private const int ScreenMargin = 5;
        private const int PopupGap = 20;
        #endregion

        #region 图标交互常量
        /// <summary>图标悬停高亮画刷（轻微半透，模拟桌面图标 hover）</summary>
        private static readonly SolidColorBrush IconHoverBrush =
            new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        /// <summary>图标选中高亮画刷（蓝色半透，模拟桌面图标选中）</summary>
        private static readonly SolidColorBrush IconSelectedBrush =
            new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x78, 0xD7));
        /// <summary>图标选中+悬停高亮画刷</summary>
        private static readonly SolidColorBrush IconSelectedHoverBrush =
            new SolidColorBrush(Color.FromArgb(0x45, 0x00, 0x78, 0xD7));
        /// <summary>图标选中边框画刷</summary>
        private static readonly SolidColorBrush IconSelectedBorderBrush =
            new SolidColorBrush(Color.FromArgb(0x99, 0x00, 0x78, 0xD7));
        #endregion

        #region 公开属性
        public Button OwnerButton { get; }
        /// <summary>
        /// 是否已释放。<b>必须</b>由 <see cref="_disposed"/> 直接驱动：
        /// 旧实现是可写自动属性却从未赋值，全项目所有判断恒为 false。
        /// </summary>
        public bool IsDisposed => _disposed;
        #endregion

        #region 私有字段
        private readonly PageMeta _pageMeta;
        private readonly IConfigService _configService;
        private readonly FrameworkElement _targetButton;
        private readonly AppConfig _appConfig;
        private readonly IconExtractService _iconExtractService;
        /// <summary>页面图标数据的访问入口（取代直接操作静态 IconCacheManager.IconData）</summary>
        private readonly IconDataStore _iconData = new();
        /// <summary>弹窗实例注册表访问入口（取代直接操作静态 IconCacheManager.PageInstances）</summary>
        private readonly IconPageRegistry _pageRegistry = new();
        private DispatcherTimer? _closeDelayTimer;
        /// <summary>释放标志：与「延迟关闭中」<see cref="_isClosing"/> 完全解耦，保证 Dispose 幂等。</summary>
        private bool _disposed;
        /// <summary>仅表示「延迟关闭倒计时进行中」，<b>不得</b>兼作释放 guard。</summary>
        private bool _isClosing;
        private bool _isScanning;
        private bool _iconsLoaded;
        /// <summary>上下文菜单打开期间禁止自动关闭（Shell 菜单会阻塞 Dispatcher，MouseLeave 延迟关闭在 TPM 返回后立即触发导致误关）</summary>
        private volatile bool _suppressAutoClose;
        /// <summary>右键菜单关闭后待执行的重命名目标（解决 ContextMenu 关闭抢焦点问题）</summary>
        private CachedIcon? _pendingRenameIcon;

        /// <summary>当前被「剪切」的图标（用于显示虚化视觉，模仿资源管理器）。</summary>
        private CachedIcon? _cutIcon;

        /// <summary>★ 鼠标在当前 Popup 区域内（用 RootBorder 事件跟踪，比 Popup 级 MouseEnter/Leave 更可靠）</summary>
        private volatile bool _popupHasMouse;

        /// <summary>当前选中的图标（单项选择，模拟桌面图标选中行为）</summary>
        private CachedIcon? _selectedIcon;

        /// <summary>QuickLook 预览是否处于打开态（用本应用自身状态位管理开/关，避免 Toggle+选项无法关掉的坑）。</summary>
        private bool _qlPreviewOpen;

        /// <summary>QuickLook 预览开着期间抑制弹窗「鼠标离开自动隐藏」：允许鼠标移到预览窗上滚动/缩放，
        /// 而 iconpage 不因 MouseLeave 消失（否则弹窗一隐藏，Closed 处理会顺手把预览也关掉）。
        /// 由后台监视器盯 QL 预览窗，真正消失（用户在 QL 侧按 Esc/空格关闭）时解除抑制并恢复自动隐藏。</summary>
        private volatile bool _qlHoldOpen;

        /// <summary>QuickLook 持有监视代数：新一轮监视启动时自增，仍在跑的旧轮询循环检测到代数不符即自行退出（免锁防串台）。</summary>
        private volatile int _qlHoldGeneration;

        /// <summary>关闭延迟定时器的Tick事件处理程序（保存引用以便正确取消订阅）</summary>
        private EventHandler? _closeDelayTickHandler;

        private double _scale;
        private double _itemSize;
        private double _iconGridWidth;
        private double _scrollViewerHeight;
        private double _popupWidth;
        private double _popupHeight;

        public Config.PlacementMode IconPlacement { get; set; } = Config.PlacementMode.Top;
        #endregion

        // ★ 「Win32 文件拖放」已移至 UI/IconPage.FileDrop.cs（partial class 分部）

        // ★ 「全局键盘钩子 + 前台/焦点判定」已移至 UI/IconPage.KeyboardHook.cs（partial class 分部）

        // ★ 「Win32 文件删除到回收站」已移至 UI/IconPage.RecycleBin.cs（partial class 分部）

        #region 构造函数（零延迟：禁止任何IO或耗时操作）
        public IconPage(
            PageMeta pageMeta,
            Button ownerButton,
            FrameworkElement targetButton,
            IConfigService configService,
            AppConfig appConfig,
            LayoutCacheService? layoutCache = null)
        {
            InitializeComponent();

            OwnerButton = ownerButton ?? throw new ArgumentNullException(nameof(ownerButton));
            _pageMeta = pageMeta ?? throw new ArgumentNullException(nameof(pageMeta));
            _targetButton = targetButton ?? throw new ArgumentNullException(nameof(targetButton));
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
            _appConfig = appConfig ?? throw new ArgumentNullException(nameof(appConfig));
            _iconExtractService = new IconExtractService();
            _ = layoutCache;

            // 应用皮肤背景色到弹出页面
            ApplySkinBackground();

            EmptyTip.Text = $"文件夹为空或不存在：{pageMeta.FolderPath}";

            // Popup基础配置
            PlacementTarget = _targetButton;
            Placement = WpfPlacementMode.Absolute;
            StaysOpen = true;
            AllowsTransparency = true;
            PopupAnimation = PopupAnimation.None;

            // 初始偏移到屏幕外，防止在(0,0)闪现；Opened中立即定位到正确位置
            HorizontalOffset = -10000;
            VerticalOffset = -10000;

            // 预计算固定尺寸（含滚动条预留宽度，滚动条Hidden但仍占空间）
            CalculateFixedSize();

            // 关闭延迟定时器
            _closeDelayTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(CloseDelayMs)
            };
            _closeDelayTickHandler = (s, e) =>
            {
                _closeDelayTimer?.Stop();
                IsOpen = false;
            };
            _closeDelayTimer.Tick += _closeDelayTickHandler;

            // 事件绑定（不再使用 Popup 级 MouseEnter/Leave，改用 RootBorder 级以解决 AllowsTransparency 不可靠问题）
            OpenFolderBtn.Click += (s, e) => OpenFolder();
            OrganizeBtn.Click += (s, e) => OrganizeIcons();
            // async void 事件处理器：目录权限变化/文件锁会让刷新抛异常，必须自带 try-catch。
            RefreshBtn.Click += async (s, e) =>
            {
                try
                {
                    EmptyTip.Visibility = Visibility.Collapsed;
                    LoadingTip.Visibility = Visibility.Visible;
                    _iconsLoaded = false;
                    await RefreshIconsAsync();
                }
                catch (Exception ex)
                {
                    AppLog.Error(LogCategory.Icon, $"刷新页面(ID={_pageMeta.Id})失败", ex);
                }
            };
            RootBorder.MouseEnter += (s, e) =>
            {
                _popupHasMouse = true;
                CancelCloseDelay();
            };
            RootBorder.MouseLeave += (s, e) =>
            {
                _popupHasMouse = false;
                _ = StartCloseDelay();
            };

            // ★ Canvas 空白区域点击：取消重命名 + 取消图标选中
            IconContainer.MouseLeftButtonDown += (s, e) =>
            {
                // 仅当点击在 Canvas 自身（非子元素）时取消选中
                if (e.OriginalSource == IconContainer)
                    DeselectAll();
            };

            // ★ 空白处右键：弹出页面级右键菜单（图标按钮自身的右键由 btn.MouseRightButtonDown 处理）
            //    使用隧道事件，在到达图标按钮前拦截；若右键落在图标按钮上则放行给图标菜单。
            RootBorder.PreviewMouseRightButtonDown += (s, e) =>
            {
                if (IsInsideIconButton(e.OriginalSource as DependencyObject ?? RootBorder))
                    return; // 落在图标按钮上 → 交给图标自己的右键菜单
                e.Handled = true;
                ShowPageContextMenu();
            };

            // ★ 键盘快捷键：F2 重命名 / Delete 删除 / Enter 打开 / Escape 取消
            RootBorder.PreviewKeyDown += IconPage_PreviewKeyDown;

            // ★ 隧道事件：重命名编辑中点击 TextBox 外部 → 取消重命名（不保存）
            //    替代 LostFocus 自动提交，避免与 ContextMenu 焦点恢复竞态
            RootBorder.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (_renameBox != null)
                {
                    // 点击目标是 TextBox 自身或其子元素 → 不处理（正常编辑）
                    if (e.OriginalSource == _renameBox || _renameBox.IsAncestorOf((DependencyObject)e.OriginalSource))
                        return;
                    // 点击其他位置 → 取消重命名
                    CancelRename();
                }
            };

            // Opened事件：Popup已打开，立即定位+立即开始加载图标（无任何延迟）
            Opened += (s, e) =>
            {
                // 0. 安装全局键盘钩子 + 将 Popup 窗口置为前台，确保 F2 等快捷键可靠
                InstallKeyboardHook();
                ActivatePopup();

                // 1. 同步定位到正确位置（此时按钮尺寸已确定）
                UpdatePosition();

                // 2. 加载/刷新图标
                if (!_iconsLoaded)
                {
                    // 首次打开：显示加载中骨架屏
                    _ = LoadIconsAsync();
                }
                else
                {
                    // 再次打开：先秒开缓存数据，同时后台静默刷新
                    _ = SilentRefreshAsync();
                }

                // 3. ★ 注册 Win32 文件拖放（解决 AllowsTransparency=True 不支持 OLE 拖放）
                SetupFileDropSupport();

                // 4. ★ 句柄此时已就绪，重新应用表面以启用亚克力（构造期只能先上实色底）
                //    必须放在 SetupFileDropSupport 之后：两者取的是同一个 HwndSource
                ApplySkinBackground();
            };

            // Closed事件：清理 Win32 文件拖放注册 + 取消重命名 + 卸载键盘钩子
            Closed += (s, e) =>
            {
                UninstallKeyboardHook();
                CleanupFileDropSupport();
                // ★ Popup 关闭时取消正在进行的重命名（不保存）
                if (_renameBox != null)
                    CancelRename();
                // ★ 关闭时清除图标选中态并还原「选中加高」按钮的瞬时视觉（固定高度/ZIndex/ScrollViewer 高度）。
                //    原因：IconPage 仅隐藏不销毁，鼠标移出后再次打开时若文件夹无变化，SilentRefreshAsync 不会重建图标网格，
                //    上一颗被 GrowSelectedButton 加高/置顶的按钮会被原样复用，处于不正常布局态导致该图标不可见，需刷新才重现。
                //    在此复位可保证再次打开是干净状态。
                if (_qlPreviewOpen)
                {
                    // 预览仍开着则先关闭，避免弹窗关闭后预览浮层残留在桌面上
                    string? openPath = _selectedIcon?.FilePath;
                    System.Threading.Tasks.Task.Run(() => QuickLookPreview(openPath ?? string.Empty, false));
                    _qlPreviewOpen = false;
                }
                // 同步解除「QL 预览持有」抑制（弹窗已关，无需恢复延迟关闭），并使旧监视循环退出
                _qlHoldOpen = false;
                _qlHoldGeneration++;
                if (_selectedIcon != null)
                    DeselectAll();
            };

            OwnerButton.Unloaded += (s, e) => Dispose();

            // 应用图标缩放
            UpdateIconSize();

            // 【删除】不再有任何Dispatcher.BeginInvoke延迟预定位代码
            // 构造函数到此结束，IsOpen=true后Opened事件立即执行定位和加载
        }
        #endregion

        #region 皮肤背景
        /// <summary>
        /// 将当前皮肤的背景色应用到弹出页面的 RootBorder，
        /// <summary>
        /// 应用皮肤背景到弹出页面
        /// 使用配置中的不透明度设置
        /// </summary>
        /// <remarks>
        /// Popup 的原生句柄要等 <c>Opened</c> 之后才存在：
        /// 构造期调用走实色底（可立即显示、无闪烁），Opened 时再调一次即可启用亚克力模糊。
        /// </remarks>
        private void ApplySkinBackground()
        {
            var skinService = new SkinService();
            skinService.ApplyPopupSurface(RootBorder, RootBorder, _appConfig);
        }

        /// <summary>
        /// 将皮肤画刷应用到右键菜单：面板背景/边框与对话框一致，文字颜色随皮肤深浅自动取深/浅。
        /// 通过 <see cref="SkinThemeManager"/> 读取 Application 资源，皮肤变化后新弹出的菜单自动跟随。
        /// </summary>
        private static void ApplySkinToContextMenu(ContextMenu menu)
        {
            SkinThemeManager.ApplyToContextMenu(menu);
        }
        #endregion

        // ★ 「固定尺寸计算 + 定位逻辑」已移至 UI/IconPage.Positioning.cs（partial class 分部）

        // ★ 「异步图标加载 + 图标渲染」已移至 UI/IconPage.Rendering.cs（partial class 分部）

        #region 辅助方法
        private void UpdateIconSize()
        {
            EmptyTip.FontSize = 12 * _scale;
            LoadingTip.FontSize = 14 * _scale;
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
                // 且不限制行数 → 完整显示文件名（按钮固定高度会在 SelectIcon 中同步放开）。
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
        /// 选中图标框时调用：把按钮设为自适应高度（随文件名行数增高），
        /// 并用 ZIndex 置顶，使其向下延展时临时遮挡下方图标（不改变图标本身的 Y 坐标）。
        /// 同时让承载网格的 ScrollViewer 不裁切、并临时调高以容纳增高的按钮。
        /// </summary>
        private void GrowSelectedButton(Button btn)
        {
            // 记录 ScrollViewer 原高度，供取消选中时还原（不改动整个弹窗边框）
            if (!_svHeightBeforeGrow.HasValue)
                _svHeightBeforeGrow = IconScrollViewer.Height;

            // 按钮改为自适应高度：图标顶部锚定不动，标签/编辑框向下延展
            btn.Height = double.NaN;
            // 置顶，确保增高的按钮覆盖其下方图标
            Panel.SetZIndex(btn, 100);

            this.UpdateLayout();
            FitScrollViewerToSelectedButton(btn);
        }

        /// <summary>
        /// 取消选中时调用：还原按钮固定高度、ZIndex，并还原 ScrollViewer 高度。
        /// </summary>
        private void RestoreSelectedButton(Button btn)
        {
            btn.Height = _itemSize - 10;
            Panel.SetZIndex(btn, 0);
            if (_svHeightBeforeGrow.HasValue)
            {
                IconScrollViewer.Height = _svHeightBeforeGrow.Value;
                _svHeightBeforeGrow = null;
            }
        }

        /// <summary>
        /// 让 ScrollViewer 的视口高度足以容纳「增高后的选中按钮」，避免其被裁切。
        /// 按钮顶部（Canvas.Top）保持不变，仅向下伸展，因此只需按按钮底部坐标扩展视口。
        /// </summary>
        private void FitScrollViewerToSelectedButton(Button btn)
        {
            double top = Canvas.GetTop(btn);
            if (double.IsNaN(top)) top = 0;
            double bottom = top + btn.ActualHeight;
            double needed = bottom + 4; // 4px 余量，避免边框/光标贴底
            if (double.IsNaN(IconScrollViewer.Height) || IconScrollViewer.Height < needed)
                IconScrollViewer.Height = needed;
        }

        /// <summary>
        /// 创建系统原生风格的图标按钮。
        /// - 光标：Arrow（非手型，与桌面图标一致）
        /// - 悬停：半透明白色高亮
        /// - 单击：选中（蓝色高亮 + 边框），再次单击/点击空白取消选中
        /// - 双击：打开程序/文件
        /// - 拖拽：鼠标移动超过阈值后启动
        /// </summary>
        private Button CreateIconItem(CachedIcon icon)
        {
            var btn = new Button
            {
                Width = _itemSize - 10,
                Height = _itemSize - 10,
                Margin = new Thickness(5),
                Padding = new Thickness(0),
                // ★ 选中/未选中恒定 1px 边框，仅切换 BorderBrush；避免选中时边框占位导致图标下沉
                BorderThickness = new Thickness(1),
                Background = WinBrush.Transparent,
                BorderBrush = WinBrush.Transparent,
                Cursor = Cursors.Arrow,          // ★ 桌面图标风格：箭头光标
                // ★ 工具提示：显示「名称 / 路径」识别信息，并追加功能性操作提示（来自 HelpContent 单一信息源）
                ToolTip = icon.IsFileSystemItem
                    ? $"{icon.Name}\n{icon.FilePath}\n\n{HelpContent.IconPage.IconHint}"
                    : $"{icon.Name}\n\n{HelpContent.IconPage.IconHint}",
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

            // ★ 使用 ShellItemService 获取图标（直接传路径，稳定可靠，含覆盖层）
            BitmapSource? imageSource = null;
            if (!string.IsNullOrEmpty(icon.FilePath))
            {
                imageSource = ShellItemService.Instance.GetIcon(icon.FilePath, (int)(DefaultIconSize * _scale));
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

            // ★ 计算图标顶部偏移，使其与「未选中时垂直居中」的原始视觉位置一致，
            //    同时保证任何状态下图标都锚定在该固定位置（标签换行不影响图标 Y）。
            //    因边框恒定 1px，这里额外 -1 补偿，确保选中/未选中图标位置完全一致（不再下沉）。
            double btnH = _itemSize - 10;
            double iconH = DefaultIconSize * _scale;
            double labelH2 = (12 * _scale) * 2 + 6; // 与未选中标签 MaxHeight（两行）一致
            double iconTopMargin = Math.Max(0, (btnH - iconH - 2 - labelH2) / 2 - 1);

            btn.Content = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new WinImage
                    {
                        Source = imageSource,
                        Width = DefaultIconSize * _scale,
                        Height = DefaultIconSize * _scale,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, iconTopMargin, 0, 0)
                    },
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
            btn.MouseRightButtonDown += (s, e) =>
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
        private void SelectIcon(CachedIcon icon)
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
                // 选中态：完整显示文件名（换行、不限制行数）。图标位置由布局固定，不随标签变化跳动。
                UpdateNameLabelMode(btn, true);
                // 按钮自适应加高（图标顶部锚定不动），向下延展时遮挡下方图标，ScrollViewer 不裁切
                GrowSelectedButton(btn);
                // 先置前台窗口，再获取键盘焦点（否则 Popup 失焦时 Keyboard.Focus 静默失败 → F2 失效）
                ActivatePopup();
                btn.Focus();
                Keyboard.Focus(btn);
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

        /// <summary>
        /// 为图标按钮附加拖拽行为：鼠标捕获 + RenderTransform 位移 + 槽位吸附 + 持久化 + 拖出到桌面。
        /// </summary>
        private void AttachDragBehavior(Button btn, CachedIcon icon)
        {
            var allIcons = _iconData.TryGetValue(_pageMeta.Id, out var list)
                ? list
                : new List<CachedIcon>();

            var capturedBtn = btn; // ★ 捕获按钮引用（拖出后需从 Canvas 移除）
            IconDragService.AttachDragBehavior(
                btn,
                icon,
                IconContainer,
                _pageMeta.Id,
                _itemSize,
                _itemSize,
                GridColumns,
                allIcons,
                suppressDrag: src => _renameBox != null && (_renameBox == src || _renameBox.IsAncestorOf(src)),
                onDragCompleteSync: () =>
                {
                    // 判断图标是否已从列表中移除（跨页面移动 / 拖出到桌面 = 已移除；页面内排序 = 未移除）
                    if (!allIcons.Contains(icon))
                    {
                        // ★ 图标已被移除：确保内存缓存同步 + 重新排列剩余图标 + 重新渲染
                        // 直接操作 _iconData，解决 allIcons 与内存缓存引用不一致的问题
                        if (_iconData.TryGetValue(_pageMeta.Id, out var currentIcons))
                        {
                            // ★ 按键移除（FilePath/Name），而非引用移除
                            // 当 SilentRefreshAsync/ScanIconsBackgroundAsync 替换了列表中的对象时，
                            // currentIcons 中的对象与 icon 不是同一个引用，Remove(icon) 会静默失败，
                            // 导致 RenderIcons 渲染了应被移除的图标 → 幽灵图标
                            string iconKey = icon.FilePath ?? icon.Name;
                            bool removed = false;
                            for (int i = currentIcons.Count - 1; i >= 0; i--)
                            {
                                string key = currentIcons[i].FilePath ?? currentIcons[i].Name;
                                if (string.Equals(key, iconKey, StringComparison.OrdinalIgnoreCase))
                                {
                                    currentIcons.RemoveAt(i);
                                    removed = true;
                                    break; // 只移除一个
                                }
                            }

                            if (removed)
                            {
                                // 重新排列剩余图标（填补空位，从左到右、从上到下）
                                for (int i = 0; i < currentIcons.Count; i++)
                                {
                                    currentIcons[i].GridRow = i / GridColumns;
                                    currentIcons[i].GridColumn = i % GridColumns;
                                    currentIcons[i].OrderIndex = i;
                                }
                            }

                            // 重新渲染所有图标（自动保存布局 + 更新画布高度）
                            RenderIcons(currentIcons);

                            Debug.WriteLine($"[IconPage] 图标已移除并重新整理：{icon.Name}，剩余 {currentIcons.Count} 个图标。PageId={_pageMeta.Id}");
                            AppLog.Action(LogCategory.Icon, $"从页面(ID={_pageMeta.Id})移除图标「{icon.Name}」（拖出/跨页）｜剩余 {currentIcons.Count} 个");
                        }
                    }
                    else
                    {
                        // ★ 页面内拖拽排序：仅保存布局 + 更新画布高度
                        SaveLayout();
                        UpdateCanvasHeight(allIcons);
                        AppLog.Action(LogCategory.Icon, $"页面内拖拽排序图标「{icon.Name}」｜页面(ID={_pageMeta.Id})");
                    }
                },
                onDragCompleteAsync: async () =>
                {
                    // ★ 异步部分：持久化图标缓存到磁盘
                    // 从内存缓存获取最新列表后再保存，确保缓存文件正确
                    if (_iconData.TryGetValue(_pageMeta.Id, out var currentIcons))
                    {
                        await SaveIconCacheAsync(currentIcons);
                    }
                },
                onDragOut: () => HandleDragOutToDesktop(icon));
        }

        /// <summary>
        /// 拖出到桌面：发起 Shell DragDrop 操作。
        /// 返回 true 表示用户选择了"移动"操作（需要从列表中移除），false 表示取消或复制。
        /// </summary>
        private bool HandleDragOutToDesktop(CachedIcon icon)
        {
            try
            {
                if (!icon.IsFileSystemItem || string.IsNullOrEmpty(icon.FilePath))
                    return false;

                var dataObject = new System.Windows.DataObject();

                // ★ 格式1：CFSTR_SHELLIDLIST（Shell ID List Array）- 系统标准 Shell 拖拽格式
                // 支持文件数量气泡、剪切/粘贴语义等高级拖拽效果
                var shellIdListStream = ShellItemService.Instance.BuildShellIdListArray(new[] { icon.FilePath });
                if (shellIdListStream != null)
                {
                    dataObject.SetData(NativeMethods.CFSTR_SHELLIDLIST, shellIdListStream);
                    Debug.WriteLine("[IconPage] 拖出：已添加 CFSTR_SHELLIDLIST 格式");
                }

                // ★ 格式2：FileDrop - 标准文件拖拽格式（作为回退，确保兼容性）
                dataObject.SetData(DataFormats.FileDrop, new[] { icon.FilePath });

                // 支持 Copy 和 Move 效果
                DragDropEffects effect = DragDrop.DoDragDrop(IconContainer, dataObject,
                    DragDropEffects.Copy | DragDropEffects.Move);

                // Move → 从格子移除（用户拖出到桌面等）
                // Copy → 保留（用户拖到文件夹复制了一份）
                // None → 取消
                return effect == DragDropEffects.Move;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 拖出到桌面失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 拖拽后更新 Canvas 高度（适应新增行）。
        /// </summary>
        private void UpdateCanvasHeight(IList<CachedIcon> icons)
        {
            // ★ 至少保持 GridRows 行高度，确保空行可以拖入
            int maxRow = Math.Max(icons.Any() ? icons.Max(i => i.GridRow) : 0, GridRows - 1);
            IconContainer.Height = (maxRow + 1) * _itemSize;
        }

        // ★ 「右键菜单（图标项 / 页面空白区 / 命中判定）」已移至 UI/IconPage.ContextMenu.cs（partial class 分部）
        /// <summary>
        /// 为被「剪切」的图标应用/清除虚化视觉（模仿资源管理器）。
        /// </summary>
        private void ApplyCutVisual(CachedIcon? icon, bool cut)
        {
            if (icon == null) return;
            var btn = FindButtonForIcon(icon);
            if (btn != null)
                btn.Opacity = cut ? 0.4 : 1.0;
        }

        /// <summary>
        /// 清除「剪切」虚化视觉并重置跟踪。
        /// </summary>
        private void ClearCutVisual()
        {
            ApplyCutVisual(_cutIcon, false);
            _cutIcon = null;
        }

        /// <summary>
        /// 跨页面移动图标：将 icon 从当前页面移动到 targetPageId 对应页面。
        /// 如果是文件系统对象，会移动文件到目标页面文件夹。
        /// </summary>
        private async Task MoveIconToOtherPage(CachedIcon icon, string targetPageId)
        {
            try
            {
                Debug.WriteLine($"[IconPage] MoveIconToOtherPage 被调用，图标：{icon.Name}，目标页面：{targetPageId}");
                Debug.WriteLine($"[IconPage]   FilePath: {icon.FilePath}");
                Debug.WriteLine($"[IconPage]   IsFileSystemItem: {icon.IsFileSystemItem}");

                // 同页面：忽略（防止图标重复）
                if (targetPageId == _pageMeta.Id)
                {
                    Debug.WriteLine($"[IconPage] 跨页面移动跳过（同页面）：{targetPageId}");
                    return;
                }
                // 获取目标页面元数据
                var targetMeta = await _configService.LoadPageMetaAsync(targetPageId);
                if (targetMeta == null)
                {
                    Debug.WriteLine($"[IconPage] 跨页面移动失败：目标页面 {targetPageId} 不存在");
                    return;
                }

                // ★ 确保目标页面有绑定的文件夹（否则后续持久化到错误位置）
                string targetFolderPath = targetMeta.FolderPath ?? string.Empty;
                if (string.IsNullOrEmpty(targetFolderPath) || !Directory.Exists(targetFolderPath))
                {
                    string pagesRoot = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "NiceDockCad", "Pages", targetPageId);
                    Directory.CreateDirectory(pagesRoot);
                    targetFolderPath = pagesRoot;
                    targetMeta.FolderPath = pagesRoot;
                    await _configService.SavePageMetaAsync(targetMeta);
                }

                // ★ 如果有实际文件/文件夹，将其移动到目标页面文件夹（使用 SHFileOperation）
                string newFilePath = icon.FilePath ?? string.Empty;
                if (icon.IsFileSystemItem && !string.IsNullOrEmpty(icon.FilePath))
                {
                    bool isFile = File.Exists(icon.FilePath);
                    bool isDir = Directory.Exists(icon.FilePath);

                    if (isFile || isDir)
                    {
                        string itemName = Path.GetFileName(icon.FilePath.TrimEnd(Path.DirectorySeparatorChar));
                        string destPath = Path.Combine(targetFolderPath, itemName);

                        // ★ 目标已存在（跨页面移动到同名文件）→ 按 Windows 重名规则生成唯一名称
                        if (File.Exists(destPath) || Directory.Exists(destPath))
                        {
                            destPath = UniqueNameHelper.GetUniquePath(targetFolderPath, itemName, isDir);
                        }

                        // ★ 使用 SHFileOperation 移动文件（与资源管理器行为一致）
                        bool moveSuccess = ShellItemService.Instance.MoveFile(icon.FilePath, destPath, silent: true);
                        if (moveSuccess)
                        {
                            newFilePath = destPath;
                            Debug.WriteLine($"[IconPage] 跨页面移动文件：{icon.FilePath} → {destPath}");
                        }
                        else
                        {
                            Debug.WriteLine($"[IconPage] 跨页面移动文件失败：{icon.FilePath} → {destPath}");
                        }
                    }
                }

                // 准备目标页面的图标列表
                List<CachedIcon> targetIcons;
                if (!_iconData.TryGetValue(targetPageId, out var existing))
                {
                    existing = new List<CachedIcon>();
                    _iconData[targetPageId] = existing;
                }
                targetIcons = existing;

                // 复制图标到目标页面（深拷贝以避免引用问题）
                // ★ 对于普通文件/文件夹，ExePath 和 FilePath 相同，移动后都要更新
                // ★ 对于快捷方式（.lnk），ExePath 是目标路径，移动 .lnk 文件后目标路径不变
                bool isLnk = Path.GetExtension(icon.FilePath ?? string.Empty).Equals(".lnk", StringComparison.OrdinalIgnoreCase);
                string newExePath = isLnk ? icon.ExePath : newFilePath;

                // ★ 为目标页面创建新的 ShellItem（COM 指针不能跨页面直接复用）
                IntPtr newShellItem = IntPtr.Zero;
                string newSortKey = string.Empty;
                if (!string.IsNullOrEmpty(newFilePath))
                {
                    newShellItem = ShellItemService.Instance.CreateShellItem(newFilePath);
                    if (newShellItem != IntPtr.Zero)
                    {
                        newSortKey = ShellItemService.Instance.GetSortKey(newShellItem);
                    }
                }

                var copiedIcon = new CachedIcon
                {
                    Name = icon.Name,
                    ExePath = newExePath,          // ★ 快捷方式保持原目标路径，其他使用新路径
                    FilePath = newFilePath,     // ★ 使用移动后的路径
                    ShellItemPtr = newShellItem,
                    SortKey = newSortKey,
                    GridRow = -1,               // 由目标页面的 RenderIcons 分配槽位
                    GridColumn = -1,
                    OrderIndex = targetIcons.Count,
                };
                targetIcons.Add(copiedIcon);

                // 持久化目标页面图标缓存
                using var cacheMs = new MemoryStream();
                System.Text.Json.JsonSerializer.Serialize(cacheMs, targetIcons);
                await _configService.SavePageCacheAsync(targetPageId, cacheMs.ToArray());

                // 如果目标页面当前打开，刷新其显示
                if (_pageRegistry.TryGetValue(targetPageId, out var targetPage)
                    && targetPage.IsOpen && !targetPage.IsDisposed)
                {
                    await targetPage.Dispatcher.InvokeAsync(() =>
                    {
                        targetPage.RefreshFromCache();
                    }, DispatcherPriority.Render);
                }

                Debug.WriteLine($"[IconPage] 图标 '{icon.Name}' 已移动到页面 '{targetMeta.Title ?? targetPageId}'");
                AppLog.Action(LogCategory.Icon, $"移动图标「{icon.Name}」｜从(ID={_pageMeta.Id})→(ID={targetMeta.Id})");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 跨页面移动异常：{ex.Message}");
            }
        }

        /// <summary>
        /// 从缓存刷新渲染（供跨页面移动后目标页面调用）。
        /// 外部调用时确保已处于 UI 线程。
        /// </summary>
        internal void RefreshFromCache()
        {
            if (_iconData.TryGetValue(_pageMeta.Id, out var icons))
            {
                RenderIcons(icons);
            }
        }

        /// <summary>
        /// ★ 外部更新页面绑定的文件夹路径（当 EnsurePageFolderAsync 创建文件夹后同步）。
        /// 必须 UI 线程调用。
        /// </summary>
        internal void UpdatePageFolderPath(string newPath)
        {
            if (string.IsNullOrEmpty(newPath)) return;
            _pageMeta.FolderPath = newPath;
            Debug.WriteLine($"[IconPage] FolderPath 已同步更新：{newPath}。PageId={_pageMeta.Id}");
        }

        private void ShowEmptyTip(string message)
        {
            EmptyTip.Text = message;
            EmptyTip.Visibility = Visibility.Visible;
            LoadingTip.Visibility = Visibility.Collapsed;
            UpdateIconSize();
        }

        internal void CancelCloseDelay()
        {
            _isClosing = false;
            _closeDelayTimer?.Stop();
        }

        internal async Task StartCloseDelay()
        {
            if (_isClosing || IsDisposed || _suppressAutoClose || _qlHoldOpen) return;
            _isClosing = true;
            try
            {
                await Task.Delay(CloseDelayMs);
                // 释放后不得再操作 Popup；同时避免倒计时期间已被 Dispose 的实例被重新打开。
                if (_isClosing && !IsDisposed && !_suppressAutoClose && !_qlHoldOpen
                    && !_popupHasMouse && !_targetButton.IsMouseOver)
                    IsOpen = false;
            }
            catch (Exception ex)
            {
                // 本方法常被 fire-and-forget 调用（含 UI 事件），异常必须在此兜住。
                AppLog.Error(LogCategory.Icon, $"延迟关闭弹窗失败(ID={_pageMeta?.Id})", ex);
            }
            finally
            {
                // 放 finally：任何异常都不得让 _isClosing 永久卡在 true（否则后续关闭判定全部失效）。
                _isClosing = false;
            }
        }
        #endregion

        #region IDisposable
        /// <summary>
        /// 释放弹窗持有的全部非托管资源。
        /// <para>
        /// ★ 旧实现用 <c>_isClosing</c> 兼作释放 guard：StartCloseDelay 在那 50ms 窗口内会把它置 true，
        /// 此时调用 Dispose 会直接 return，跳过全局键盘钩子、Win32 拖放注册、COM 指针、定时器的清理；
        /// 且 IsDisposed 从未被赋值，导致全项目的释放态判断恒为 false。另有一个调用 Dispose(false)
        /// 的终结器，其清理分支什么也不做，却已 SuppressFinalize —— 纯属无效，已移除。
        /// 现改用独立 <c>_disposed</c> 标志，并把每个 Win32/COM 步骤单独保护：
        /// 任一步失败只记日志，不阻断其余清理。
        /// </para>
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 终止 QuickLook 持有监视循环（代数自增使后台轮询自行退出）
            _qlHoldOpen = false;
            _qlHoldGeneration++;

            Debug.WriteLine($"[IconPage] 开始释放，PageId={_pageMeta?.Id}");

            // ★ 释放所有 ShellItem COM 指针
            SafeCleanup("释放 ShellItem COM 指针", ReleaseShellItems);

            // ★ 取消正在进行的重命名编辑（编辑框位于按钮内，无需关闭独立 Popup）
            _renameBox = null;

            // ★ 清理 Win32 文件拖放注册 / 卸载全局键盘钩子 / 关闭弹窗
            SafeCleanup("清理 Win32 文件拖放注册", CleanupFileDropSupport);
            SafeCleanup("卸载全局键盘钩子", UninstallKeyboardHook);
            SafeCleanup("关闭弹窗", () => { IsOpen = false; });

            // 注销跨页面移动处理器
            if (_pageMeta != null)
                IconDragService.MoveToOtherPageHandlers.TryRemove(_pageMeta.Id, out _);

            if (_closeDelayTimer != null)
            {
                _closeDelayTimer.Stop();
                if (_closeDelayTickHandler != null)
                    _closeDelayTimer.Tick -= _closeDelayTickHandler;
                _closeDelayTimer = null;
                _closeDelayTickHandler = null;
            }

            SafeCleanup("清空图标容器", () => { IconContainer?.Children.Clear(); });

            if (_pageMeta != null && _pageRegistry.TryGetValue(_pageMeta.Id, out var cachedPage))
            {
                if (cachedPage == this)
                    _pageRegistry.TryRemove(_pageMeta.Id, out _);
            }

            Debug.WriteLine($"[IconPage] 释放完成，PageId={_pageMeta?.Id}");
        }

        /// <summary>释放当前页面列表中所有图标持有的 IShellItem COM 指针。</summary>
        private void ReleaseShellItems()
        {
            if (_pageMeta == null || !_iconData.TryGetValue(_pageMeta.Id, out var icons)) return;
            foreach (var icon in icons)
            {
                if (icon.ShellItemPtr == IntPtr.Zero) continue;
                ShellItemService.Instance.ReleaseShellItem(icon.ShellItemPtr);
                icon.ShellItemPtr = IntPtr.Zero;
            }
        }

        /// <summary>单步清理的异常隔离：Win32/COM 调用失败只记日志，不中断后续释放。</summary>
        private void SafeCleanup(string step, Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, $"释放图标页(ID={_pageMeta?.Id})：{step}失败", ex);
            }
        }
        #endregion
    }
}
