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
    /// 加载提示：IsOpen=true 后立即显示黑框+加载卡（计数+进度），图标异步加载完后淡出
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
        private const int DefaultIconSize = IconPageMetrics.IconSourceSize;
        private const int CloseDelayMs = 50;
        private const int ScreenMargin = 5;
        private const int PopupGap = 20;
        #endregion

        #region 图标交互画刷（#20：跟随语义令牌，不再硬编码 #0078D7）
        // 四支降级画刷：资源字典尚未加载（如单元测试 / 启动极早期）时使用，
        // 保证视觉逻辑不因 TryFindResource 返回 null 而失效。
        private static readonly Brush FallbackHoverBrush =
            new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        private static readonly Brush FallbackSelectedBrush =
            new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x78, 0xD7));
        private static readonly Brush FallbackSelectedHoverBrush =
            new SolidColorBrush(Color.FromArgb(0x45, 0x00, 0x78, 0xD7));
        private static readonly Brush FallbackSelectedBorderBrush =
            new SolidColorBrush(Color.FromArgb(0x99, 0x00, 0x78, 0xD7));

        /// <summary>
        /// 图标悬停 / 选中高亮统一读 <c>Glass.*</c> 语义令牌。
        /// <para>这些令牌由 Theme.Light/Dark 提供默认值、由 SkinThemeManager.ApplyShellPalette
        /// 从当前强调色派生覆盖；因此换皮肤、切深浅主题后即时生效，
        /// 且与对话框 / 页面按钮拖拽高亮的强调色完全一致。</para>
        /// <para>刻意做成<b>属性</b>而非 static readonly 字段：皮肤切换会整体替换
        /// Application.Resources 里的画刷对象，缓存旧引用会导致已打开的弹窗不换色。</para>
        /// </summary>
        private static Brush IconHoverBrush
            => SkinThemeManager.GetBrush("Glass.Hover") ?? FallbackHoverBrush;
        private static Brush IconSelectedBrush
            => SkinThemeManager.GetBrush("Glass.Selected") ?? FallbackSelectedBrush;
        private static Brush IconSelectedHoverBrush
            => SkinThemeManager.GetBrush("Glass.SelectedHover") ?? FallbackSelectedHoverBrush;
        private static Brush IconSelectedBorderBrush
            => SkinThemeManager.GetBrush("Glass.SelectedBorder") ?? FallbackSelectedBorderBrush;

        // L2 统一底板：刻意做成属性（同 Icon*Brush），换皮肤后即时取新画刷。
        private static Brush IconTileBackgroundBrush
            => SkinThemeManager.GetBrush("Icon.Tile.Background") ?? FallbackHoverBrush;
        private static Brush IconTileBorderBrush
            => SkinThemeManager.GetBrush("Icon.Tile.Border") ?? FallbackSelectedBorderBrush;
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
        /// <summary>释放标志：与「延迟关闭中」<see cref="_isClosing"/> 完全解耦，保证 Dispose 幂等。</summary>
        private bool _disposed;
        /// <summary>仅表示「延迟关闭倒计时进行中」，<b>不得</b>兼作释放 guard。</summary>
        private bool _isClosing;
        private bool _isScanning;
        /// <summary>扫描任务复用：并发请求返回同一个进行中的 Task，绝不返回空列表。</summary>
        private readonly object _scanGate = new();
        private Task<List<CachedIcon>>? _inFlightScan;
        /// <summary>
        /// 扫描取消源（#9）：弹窗 Dispose 时置取消，后台 Task.Run 的每个文件/文件夹循环
        /// 都会检查并提前退出，同时释放本轮已创建的 IShellItem COM 指针。
        /// 只读取 Token.IsCancellationRequested，不 Register 回调，故 CTS 可长期持有。
        /// </summary>
        private readonly CancellationTokenSource _scanCts = new();
        private bool _iconsLoaded;
        /// <summary>上下文菜单打开期间禁止自动关闭（Shell 菜单会阻塞 Dispatcher，MouseLeave 延迟关闭在 TPM 返回后立即触发导致误关）</summary>
        private volatile bool _suppressAutoClose;
        /// <summary>
        /// 原生 Shell 菜单打开期间为 true。TrackPopupMenuEx 是同步模态循环，
        /// 期间低层键盘钩子仍会收到按键，Popup 的自动关闭倒计时也必须暂停。
        /// </summary>
        private volatile bool _menuActive;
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

            // ★ 关闭延迟由 StartCloseDelay 的 Task.Delay 复查循环承担；
            //   原 _closeDelayTimer 从未 Start()，属死代码，已移除，避免两套定时器并存。

            // 事件绑定（不再使用 Popup 级 MouseEnter/Leave，改用 RootBorder 级以解决 AllowsTransparency 不可靠问题）
            OpenFolderBtn.Click += (s, e) => OpenFolder();
            // ★ 「整理」已并入「刷新」：RefreshIconsAsync 会对扫描结果做去重 + 紧凑排列，
            //   头部与页面菜单都不再保留独立的「整理」入口。
            // async void 事件处理器：目录权限变化/文件锁会让刷新抛异常，必须自带 try-catch。
            RefreshBtn.Click += async (s, e) =>
            {
                try
                {
                    EmptyTip.Visibility = Visibility.Collapsed;
                    ShowLoadingIndeterminate();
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

            // ★ 禁止 ScrollViewer 因图标按钮获得键盘焦点而自动滚动。
            //   SelectIcon 的 btn.Focus() / Keyboard.Focus(btn)（以及鼠标按下时的焦点转移）
            //   会引发 FrameworkElement.RequestBringIntoView。该事件是【冒泡】事件，
            //   ScrollViewer 通过 class handler 先于任何祖先（RootBorder）的实例 handler 处理，
            //   因此必须挂在 ScrollViewer 的直接子级 IconContainer 上，在冒泡到 ScrollViewer
            //   之前标记 Handled，才能真正阻止焦点改变 VerticalOffset。
            IconContainer.RequestBringIntoView += (s, e) => e.Handled = true;

            // ★ Canvas 空白区域点击：取消重命名 + 取消图标选中
            IconContainer.MouseLeftButtonDown += (s, e) =>
            {
                // 仅当点击在 Canvas 自身（非子元素）时取消选中
                if (e.OriginalSource == IconContainer)
                    DeselectAll();
            };

            // ★ 空白处右键：弹出页面级右键菜单（图标按钮自身的右键由 btn.MouseRightButtonUp 处理）
            //    使用隧道事件，在到达图标按钮前拦截；若右键落在图标按钮上则放行给图标菜单。
            // ★ 与图标菜单一致改到「松开」触发：菜单弹出时右键已释放，
            //   TrackPopupMenuEx 的模态循环不会收到残留的 WM_RBUTTONUP 而取消菜单。
            RootBorder.PreviewMouseRightButtonUp += (s, e) =>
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
                // 0'. 复用缓存实例：上一次作为旧页淡出完毕后，本地 Opacity 被锁成 0，
                //     且可能残留动画。打开时先恢复不透明，位置随后由 UpdatePosition 写入。
                _fadeOutHidden = false;
                RootBorder.Opacity = 1.0;
                RootBorder.BeginAnimation(UIElement.OpacityProperty, null);

                // 0''. 本次打开需要一次图标错峰入场：首次加载在 RenderIcons 后消费，
                //      缓存命中（图标已就绪）时由 SilentRefresh 路径立即消费。
                RequestIconEntrance();
                // 缓存命中（网格不重建）时，现有按钮同样要在 Popup 首帧前压到隐藏起点。
                // 冷加载路径由 RenderIcons 在创建按钮时预置，这里不重复。
                if (_iconsLoaded)
                    PrepareExistingIconsHiddenForEntrance();

                // 0. 安装全局键盘钩子 + 将 Popup 窗口置为前台，确保 F2 等快捷键可靠
                InstallKeyboardHook();
                ActivatePopup();

                // 1. 同步定位到正确位置（此时按钮尺寸已确定）
                UpdatePosition();

                // 2. 加载/刷新图标
                if (!_iconsLoaded)
                {
                    // 首次打开：立刻显示加载卡（总数未知 → 不确定进度），
                    // 拿到列表后由 LoadIconsAsync 切成确定进度。
                    ShowLoadingIndeterminate();
                    _ = LoadIconsAsync();
                }
                else
                {
                    // 再次打开：先秒开缓存数据，同时后台静默刷新
                    // ★ 缓存命中不会重建网格，入场闸门在这里直接消费；
                    //   若 SilentRefresh 随后重建，闸门已清零，不会二次播放。
                    PlayIconEntranceIfNeeded();
                    _ = SilentRefreshAsync();
                }

                // 3. ★ 注册 Win32 文件拖放（解决 AllowsTransparency=True 不支持 OLE 拖放）
                SetupFileDropSupport();

                // 3.5 ★ 启动文件夹监听：图标页是文件夹视图的镜像，
                //      外部 Explorer 的增删改名要实时反映回来，而不是等用户手动点刷新
                EnsureFolderWatcher();
                _folderWatcher?.Start();

                // 4. ★ 句柄此时已就绪，重新应用表面以启用亚克力（构造期只能先上实色底）
                //    必须放在 SetupFileDropSupport 之后：两者取的是同一个 HwndSource
                ApplySkinBackground();
            };

            // Closed事件：清理 Win32 文件拖放注册 + 取消重命名 + 卸载键盘钩子
            Closed += (s, e) =>
            {
                // Popup 的 Closed 可能异步到达；若期间该缓存实例已被重新打开，
                // 这里绝不能卸掉刚装好的钩子 / 覆盖新页的过渡视觉。
                if (IsOpen) return;

                // ★ 过渡动画的兜底：Popup 被其它路径关掉时不会有 Completed 收尾，
                //   清残留以免下次复用这个缓存实例时半透明 / 位置停在旧页处。
                // ★ 淡出收尾时窗口是带着 Opacity=0 隐藏的，必须保持透明，
                //   否则已淡完的旧页会「回闪」一下才真正消失。
                bool fadeOutHidden = _fadeOutHidden;
                _transitionHold = false;
                _transitionFading = false;
                ClearTransitionVisuals(keepTransparent: fadeOutHidden);

                UninstallKeyboardHook();
                CleanupFileDropSupport();
                _folderWatcher?.Stop(); // Popup 隐藏期间不监听，避免后台空转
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
        /// <summary>应用皮肤背景到弹出页面（使用配置中的不透明度设置）。</summary>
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
        /// 设置变更后重应用本弹窗的外观，供 MainWindow 对所有存活实例调用。
        /// <para>
        /// #17：不透明度滑块需要<b>实时预览</b> —— 旧实现只在构造 / Opened 时上底色，
        /// 拖动滑块对已打开的弹窗毫无反应，必须关掉再悬停才看得到。
        /// #20：皮肤 / 主题切换时，已选中图标的画刷是「赋值时的旧画刷引用」，
        /// 单靠 DynamicResource 不会自动更新，这里重新赋一次。
        /// </para>
        /// </summary>
        public void ReapplyAppearance()
        {
            if (_disposed) return;
            try
            {
                ApplySkinBackground();
                if (_selectedIcon != null)
                {
                    var btn = FindButtonForIcon(_selectedIcon);
                    if (btn != null) ApplySelectedVisual(btn);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, $"重应用图标页(ID={_pageMeta?.Id})外观失败", ex);
            }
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
        // ★ 「图标瓦片构造 / 名称标签 / 选中态视觉 / 按钮查找」已移至 UI/IconPage.Visuals.cs
        //   （#15 主文件拆分，纯代码移动，调用点未改）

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
            // ★ 入场动画已把按钮预置为隐藏起点：此时不能写 1.0/0.4，否则会先亮一帧；
            //   目标透明度由 EntranceTargetOpacity 在动画里按剪切状态正确还原。
            if (btn != null && !_entrancePreparedHidden)
                btn.Opacity = IconPageMetrics.EntranceTargetOpacity(cut);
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
            RestartFolderWatcher(); // 旧目录的事件已无意义，按新路径重建监听
            Debug.WriteLine($"[IconPage] FolderPath 已同步更新：{newPath}。PageId={_pageMeta.Id}");
        }

        private void ShowEmptyTip(string message)
        {
            EmptyTip.Text = message;
            EmptyTip.Visibility = Visibility.Visible;
            ClearLoadingVisuals();
            UpdateIconSize();
        }

        internal void CancelCloseDelay()
        {
            // 自增代数让仍在 await 的旧复查循环自行退出；置 false 允许新循环启动。
            _closeDelayGeneration++;
            _isClosing = false;
        }

        /// <summary>
        /// 鼠标离开后的延迟关闭。
        /// <para>★ 原实现只等 50ms 就关：鼠标从主界面按钮走向弹窗时要穿过 PopupGap 的过渡黑区，
        /// 那段既不属于 _targetButton 也不属于 RootBorder，于是「正在走过去」被误判成「已经离开」。
        /// 现改为短间隔复查：光标仍在「按钮↔弹窗」走廊内就持续宽限（不设时间上限），
        /// 真正离开走廊、或回到 Popup / 按钮才收尾；不做「把等待时间一次性拉长」的猜阈值方案。</para>
        /// <para>刻意不 ConfigureAwait(false)：延续在 UI 线程才能读 IsMouseOver /
        /// PointToScreen 并写 IsOpen。</para>
        /// </summary>
        internal async Task StartCloseDelay()
        {
            // 重命名编辑框是 Popup 内的子控件，但 Win32 菜单 / 输入焦点切换可能让
            // RootBorder 误报 MouseLeave；编辑期间一律不许自动关闭，结束后由 RestoreTextLabel 重启判定。
            // 页面切换动画期间窗口正在位移，MouseEnter/Leave 会连串误报，同样整体抑制。
            if (_isClosing || IsDisposed || _suppressAutoClose || _menuActive || _qlHoldOpen
                || _renameBox != null || _transitionHold) return;
            int generation = ++_closeDelayGeneration;
            _isClosing = true;
            try
            {
                while (true)
                {
                    await Task.Delay(CloseDelayMs);

                    // 代数不符说明已被取消或已有新循环接管，旧循环不得再动状态。
                    if (generation != _closeDelayGeneration) return;

                    // 已被取消 / 期间打开菜单或预览 / 弹窗已被其它路径关掉 / 鼠标回到有效区域 → 不再关闭。
                    if (!_isClosing || IsDisposed || !IsOpen || _suppressAutoClose || _menuActive || _qlHoldOpen
                        || _renameBox != null || _transitionHold || _popupHasMouse || _targetButton.IsMouseOver)
                        return;

                    // 光标仍在过渡走廊 → 继续宽限，不设时间上限。
                    // 「多层弹窗叠加」已由 gap 窄带几何 + 页面按钮 hover 互斥独立解决；
                    // 这里再用超时兜底只会把正常停留在黑区的鼠标判成离开（截图反馈的 bug）。
                    if (IsPointerInTransitZone()) continue;

                    AppLog.Info(LogCategory.Icon, $"关闭弹窗(ID={_pageMeta?.Id})：光标已离开按钮↔弹窗过渡走廊");
                    IsOpen = false;
                    return;
                }
            }
            catch (Exception ex)
            {
                // 本方法常被 fire-and-forget 调用（含 UI 事件），异常必须在此兜住。
                AppLog.Error(LogCategory.Icon, $"延迟关闭弹窗失败(ID={_pageMeta?.Id})", ex);
            }
            finally
            {
                // 只清自己这一代的状态，别把新循环的 _isClosing 误清掉。
                if (generation == _closeDelayGeneration)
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

            // ★ 必须在置 _disposed 之前中止切换动画：动画的 Completed 回调会在释放之后
            //   访问 RootBorder / UpdatePosition，届时 AbortTransition 会被 IsDisposed 直接挡掉。
            AbortTransition(false);

            _disposed = true;
            _menuActive = false;

            // 终止 QuickLook 持有监视循环（代数自增使后台轮询自行退出）
            _qlHoldOpen = false;
            _qlHoldGeneration++;

            // ★ 停掉加载动画：页面销毁后跑马灯/进度条动画若还在跑，会一直占渲染线程。
            SafeCleanup("清理加载中视觉", ClearLoadingVisuals);

            // #9：让仍在后台 ThreadPool 上跑的目录扫描尽快停下，不再回写缓存 / 触碰已释放的 UI。
            // 不 Dispose CTS —— 后台任务可能稍后才读 Token.IsCancellationRequested。
            try { _scanCts.Cancel(); } catch { }

            Debug.WriteLine($"[IconPage] 开始释放，PageId={_pageMeta?.Id}");

            // ★ 释放所有 ShellItem COM 指针
            SafeCleanup("释放 ShellItem COM 指针", ReleaseShellItems);

            // ★ 取消正在进行的重命名编辑（编辑框位于按钮内，无需关闭独立 Popup）
            _renameBox = null;

            // ★ 清理 Win32 文件拖放注册 / 卸载全局键盘钩子 / 关闭弹窗
            SafeCleanup("清理 Win32 文件拖放注册", CleanupFileDropSupport);
            SafeCleanup("卸载全局键盘钩子", UninstallKeyboardHook);
            SafeCleanup("释放文件夹变更监听", DisposeFolderWatcher);
            SafeCleanup("关闭弹窗", () => { IsOpen = false; });

            // 注销跨页面移动处理器
            if (_pageMeta != null)
                IconDragService.MoveToOtherPageHandlers.TryRemove(_pageMeta.Id, out _);

            SafeCleanup("清空图标容器", () => { IconContainer?.Children.Clear(); });

            if (_pageMeta != null && _pageRegistry.TryGetValue(_pageMeta.Id, out var cachedPage))
            {
                if (cachedPage == this)
                    _pageRegistry.TryRemove(_pageMeta.Id, out _);
            }

            Debug.WriteLine($"[IconPage] 释放完成，PageId={_pageMeta?.Id}");
        }

        /// <summary>
        /// 释放一批图标持有的 IShellItem COM 指针。
        /// ★ 任何「替换 / 丢弃图标列表」的路径都必须先调用，否则常驻应用反复刷新会持续泄漏 COM 引用。
        /// </summary>
        private static void ReleaseIcons(IEnumerable<CachedIcon>? icons)
        {
            if (icons == null) return;
            foreach (var icon in icons)
            {
                if (icon.ShellItemPtr == IntPtr.Zero) continue;
                try { ShellItemService.Instance.ReleaseShellItem(icon.ShellItemPtr); }
                catch { /* 单个 COM 释放失败不阻断其余清理 */ }
                icon.ShellItemPtr = IntPtr.Zero;
            }
        }

        /// <summary>释放当前页面列表中所有图标持有的 IShellItem COM 指针。</summary>
        private void ReleaseShellItems()
        {
            if (_pageMeta == null || !_iconData.TryGetValue(_pageMeta.Id, out var icons)) return;
            ReleaseIcons(icons);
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

