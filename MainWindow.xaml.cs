using NiceDockCad.Config;
using NiceDockCad.Core.ErrorHandling;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace NiceDockCad
{
    /// <summary>
    /// 主窗口 - 双缓冲无感刷新架构 + 原生拖拽
    /// 职责：仅作为UI壳层，业务逻辑委托给各服务类
    /// </summary>
    public partial class MainWindow : Window
    {
        #region 服务依赖
        // 核心服务
        private readonly IConfigService _configService;
        private readonly LogoService _logoService;
        private readonly IconCacheService _iconCacheService;
        private readonly LoggerService _loggerService;
        private readonly TrayIconService _trayService;
        private readonly LayoutCacheService _layoutCache;
        private readonly WindowDragService _dragService;
        private readonly LayoutDecisionService _layoutDecision;

        // 新增的拆分服务
        private readonly SkinService _skinService;
        private readonly WindowPositionService _positionService;
        private readonly MonitorService _monitorService = new();
        private readonly DockContextMenuService _menuService;
        private readonly MainUiBuilderService _uiBuilder;
        private readonly GlobalHotkeyService _hotkeyService = new();
        /// <summary>主界面原生扫描光线：只动 RenderTransform，不触碰按钮与皮肤表面。</summary>
        private readonly DockSweepAnimationService _sweepService = new();
        /// <summary>其余四种背景动画（互斥单选）：呼吸光晕 / 极光流带 / 渐变流动 / 星尘。</summary>
        private readonly DockAmbientAnimationService _ambientService = new();
        /// <summary>启动入场：面板淡入 + 按钮错峰浮现，只播一次（基本效果，恒开）。</summary>
        private readonly DockEntranceAnimationService _entranceService = new();
        /// <summary>显隐滑入滑出：只动 GlassBorder 变换，不改窗口持久化坐标（基本效果，恒开）。</summary>
        private readonly DockVisibilityAnimationService _visibilityService = new();
        /// <summary>可选的伪 3D 桌面背景与图标投影层。</summary>
        private DockDesktopSceneService? _desktopScene;

        /// <summary>
        /// 光标探针：每 400ms 用屏幕坐标判断指针是否还在 dock / 图标页范围内。
        /// 不用 MouseEnter/MouseLeave —— dock 空白处不可命中，事件不会来。
        /// </summary>
        private DispatcherTimer? _pointerProbeTimer;

        /// <summary>指针开始"在 dock 之外"的时间；回到范围内即清空。</summary>
        private DateTime? _pointerOutsideSince;

        /// <summary>背景动画开关便捷读取点：仅控制主界面背景动画，其它动画恒开。</summary>
        private bool AnimationsEnabled => _appConfig.EnableAnimations;

        /// <summary>监听 Windows 浅色 / 深色切换，「跟随系统」模式下实时重应用外观。</summary>
        private readonly SystemThemeWatcher _themeWatcher = new();
        #endregion

        #region 状态字段
        private AppConfig _appConfig = new();
        private bool _isRefreshing;
        /// <summary>刷新进行中又收到的请求标记：当前刷新结束后自动补跑一次，避免最后一次刷新被静默丢弃。</summary>
        private bool _refreshPending;
        private bool _isLayoutUpdating; // 防止布局切换递归

        /// <summary>
        /// 全局刷新状态（供其他UI元素判断是否正在刷新）
        /// </summary>
        public static bool IsRefreshing => ((MainWindow)Application.Current.MainWindow!)._isRefreshing;
        #endregion

        #region 构造函数
        public MainWindow()
        {
            InitializeComponent();

            _desktopScene = new DockDesktopSceneService(
                GlassBorder,
                MainContainer,
                DesktopSceneHost,
                DesktopBackdrop,
                DesktopFront,
                DesktopSurface,
                DesktopFarEdge,
                DesktopNearHighlight);
            _desktopScene.Attach();

            // 初始化基础服务
            _configService = new JsonConfigService();
            _logoService = new LogoService(_configService);
            _iconCacheService = new IconCacheService(_configService);
            _loggerService = App.BootstrapLogger;
            // ★ 绑定全局日志门面，使无法注入 LoggerService 的服务类（PageManagerService/IconPage/ButtonBuilder…）也能记录操作
            AppLog.Initialize(_loggerService);
            _layoutCache = new LayoutCacheService(_configService);
            _dragService = new WindowDragService();
            _layoutDecision = new LayoutDecisionService();
            _trayService = new TrayIconService();

            // 初始化新增的拆分服务
            _skinService = new SkinService();
            _positionService = new WindowPositionService();
            _menuService = InitializeMenuService();
            _uiBuilder = InitializeUiBuilder();

            // 挂载事件
            Loaded += MainWindow_Loaded;
            _dragService.Attach(this);
            _dragService.DragStarted += DragService_DragStarted;
            _dragService.DragEnded += DragService_DragEnded;
            // 拖拽期间的硬边界：多屏支持关闭且系统多屏时，把主界面锁死在所选屏幕内，
            // 使其在拖拽过程中就无法越过屏幕交界（而不是松手后才夹回，避免视觉上的“跳屏”）
            _dragService.DragBoundsProvider = GetDragBoundsPhysical;

            // 窗口关闭时释放资源
            Closed += MainWindow_Closed;

            // 初始化托盘
            InitializeTrayIcon();

            // 屏幕拓扑 / DPI 变化时让 MonitorService 的拓扑缓存失效（拖拽期间每帧都要查屏）
            SourceInitialized += (_, __) =>
            {
                var source = (System.Windows.Interop.HwndSource?)System.Windows.PresentationSource.FromVisual(this);
                source?.AddHook(OnDisplayChanged);
            };
        }

        /// <summary>WM_DISPLAYCHANGE / WM_SETTINGCHANGE / WM_DPICHANGED → 刷新屏幕拓扑缓存。</summary>
        private IntPtr OnDisplayChanged(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WmDisplayChange = 0x007E;
            const int WmSettingChange = 0x001A;
            const int WmDpiChanged = 0x02E0;
            if (msg == WmDisplayChange || msg == WmSettingChange || msg == WmDpiChanged)
                _monitorService.RefreshScreens();
            return IntPtr.Zero;
        }

        /// <summary>
        /// 初始化右键菜单服务并绑定回调
        /// </summary>
        private DockContextMenuService InitializeMenuService()
        {
            return new DockContextMenuService
            {
                OnToggleLock = ToggleLockState,
                // 右键菜单「隐藏界面」：与托盘、全局热键共用同一个带滑出动画的隐藏入口
                OnHide = HideDock,
                OnAddPage = () => MenuAddPage_Click(this, new RoutedEventArgs()),
                OnManagePages = () => MenuManagePages_Click(this, new RoutedEventArgs()),
                OnSettings = () => MenuSettings_Click(this, new RoutedEventArgs()),
                OnExit = () => MenuExit_Click(this, new RoutedEventArgs())
            };
        }

        /// <summary>
        /// 初始化主界面构建服务并绑定回调
        /// </summary>
        private MainUiBuilderService InitializeUiBuilder()
        {
            var builder = new MainUiBuilderService(_configService, _logoService, _layoutCache)
            {
                OnPageEdited = OnPageEdited,
                OnPageDeleted = OnPageDeleted,
                OnPageReordered = async () =>
                {
                    // ★ 拖拽排序已由 PageButtonDragService 在面板内原地完成（避免无感重建导致的多秒卡顿），
                    //   这里只更新按钮偏移缓存（供 IconPage 计算定位）即可。
                    _ = UpdateButtonOffsetsFromUIAsync();
                    await Task.CompletedTask;
                },
                OnAddPageClicked = async () =>
                {
                    // ★ 页面结构变化走差分刷新：只插新增页面的按钮，
                    //   其它页面的按钮与 IconPage 实例原样保留（不会被连带重载图标）。
                    await SyncPagesOrderFromDiskAsync();
                    await RefreshPageStructureAsync();
                    ErrorPresenter.ShowIfHasErrors();
                }
            };
            return builder;
        }

        /// <summary>
        /// 初始化托盘图标事件绑定
        /// </summary>
        private void InitializeTrayIcon()
        {
            _trayService.SetMainWindow(this);
            _trayService.ShowDockRequested += ShowDock;
            _trayService.HideDockRequested += HideDock;
            _trayService.AddPageRequested += () => MenuAddPage_Click(this, new RoutedEventArgs());
            _trayService.SettingsRequested += () => MenuSettings_Click(this, new RoutedEventArgs());
            _trayService.ManagePagesRequested += () => MenuManagePages_Click(this, new RoutedEventArgs());
            _trayService.ExitRequested += () => MenuExit_Click(this, new RoutedEventArgs());
        }

        /// <summary>
        /// 依据当前配置注册主界面“显示/隐藏”全局热键。
        /// 若解析失败或组合被其它程序占用，则记录日志 + 暴露可读原因，窗口仍可通过托盘操作。
        /// </summary>
        private string? _lastRegisteredHotkey;

        /// <summary>
        /// 最近一次热键注册结果；成功为 null，失败为可直接展示给用户的中文原因（#18）。
        /// 由 SettingsDialog 经 HotkeyStatusProvider 读取，做界面内联提示。
        /// </summary>
        public string? LastHotkeyError { get; private set; }

        private void RegisterMainHotkey()
        {
            var combo = _appConfig.HotkeyMainToggle;
            // 只与「上次注册成功」的组合比较，避免每次设置变更都重复注销/注册并刷屏日志。
            // ★ #18 修复：旧实现无论成败都写 _lastRegisteredHotkey = combo。
            //   注册失败后仍把该组合当成「已注册」缓存，用户改回同一组合、或只是改了别的设置，
            //   都不会再触发重试 —— 热键就永久失效了。现在失败时清空缓存，
            //   下一次设置变更 / 重绑会自动重试；占用它的程序退出后即可恢复。
            if (combo == _lastRegisteredHotkey)
                return;

            var parsed = HotkeyHelper.Parse(combo);
            if (parsed == null)
            {
                LastHotkeyError = $"组合键「{combo}」格式无效，请重新设置";
                _loggerService.Warn($"全局热键配置无效，已忽略：{combo}");
                _lastRegisteredHotkey = null;
                return;
            }
            var (modifiers, vk) = parsed.Value;
            bool ok = _hotkeyService.Register(modifiers, vk);
            string display = HotkeyHelper.ToDisplayString(combo);
            if (!ok)
            {
                LastHotkeyError = $"「{display}」注册失败，可能已被其它程序占用，请更换组合键";
                _loggerService.Warn(LogCategory.Hotkey,
                    $"全局热键 {display} 注册失败，可能已被其它程序占用。请到设置中更换组合键。");
            }
            else
            {
                LastHotkeyError = null;
                _loggerService.Info(LogCategory.Hotkey, $"全局热键已注册：{display}（显示/隐藏主界面）");
            }
            _lastRegisteredHotkey = ok ? combo : null;
        }

        /// <summary>
        /// 切换主界面显示/隐藏（全局热键与托盘菜单共用）。
        /// 窗口被 Hide() 后句柄仍有效，全局热键可继续捕获。
        /// </summary>
        private void ToggleMainWindowVisibility()
        {
            if (Visibility == Visibility.Visible)
            {
                HideDock();
                _loggerService.Action(LogCategory.Window, "隐藏主界面（全局快捷键）");
            }
            else
            {
                ShowDock();
                Activate();
                _loggerService.Action(LogCategory.Window, "显示主界面（全局快捷键）");
            }
        }

        /// <summary>统一显示入口：托盘与热键共用，带布局方向感知的滑入动画。</summary>
        private void ShowDock() => _visibilityService.AnimatedShow(_appConfig.CurrentLayoutMode);

        /// <summary>统一隐藏入口：托盘与热键共用，带滑出动画；动画播完才真正 Hide()。</summary>
        private void HideDock() => _visibilityService.AnimatedHide(_appConfig.CurrentLayoutMode);

        /// <summary>
        /// 应用主界面背景动画的互斥选择：扫描光线与其余四种背景动画二者只启用其一。
        /// 总开关关闭时全部停表隐藏。设置变更 / 启动加载都走这里，保证互斥不变量只有一个出口。
        /// </summary>
        private void ApplyDockBackgroundAnimation()
        {
            if (_desktopScene?.IsActive == true)
            {
                _sweepService.SetEnabled(false);
                _ambientService.SetEnabled(false, _appConfig.ActiveDockAnimation);
                return;
            }

            bool on = AnimationsEnabled;
            var kind = _appConfig.ActiveDockAnimation;
            // 扫描光线服务只在选中 Sweep 时启用；未选中时停表并把光条移出视野。
            _sweepService.SetEnabled(on && kind == DockAnimationKind.Sweep);
            // 其余四种由 ambient 服务互斥管理；选中 Sweep 时它保持全部隐藏。
            _ambientService.SetEnabled(on && kind != DockAnimationKind.Sweep, kind);
        }

        /// <summary>
        /// 把「什么时候该停背景动画」接上：鼠标离开、主界面被隐藏。
        /// <para>★ 为什么用光标坐标轮询而不是 MouseEnter/MouseLeave：
        ///   dock 的空白区域不是可命中元素（外壳背景透明），指针从按钮移到按钮之间的空隙时
        ///   <c>IsMouseOver</c> 会变 false、事件根本不来——实测把指针放在 dock 空白处 8 秒，
        ///   一个鼠标事件都没有，于是"离开 5 秒"的计时器永远在跑，动画被误停。</para>
        /// <para>★ 判定范围取「dock 窗口矩形 ∪ 所有打开的图标页矩形」，用屏幕物理像素比较，
        ///   与命中测试无关，按钮之间、padding 上、弹窗里都算"还在用"。</para>
        /// </summary>
        private void AttachBackgroundPauseTriggers()
        {
            // ★ 优先级必须是 Normal：Background 优先级在窗口空闲（没有渲染任务）时会被严重饿死，
            //   实测设 120ms 却 1.2~3.2 秒才回调一次，鼠标移回来要好几秒才接上动画。
            _pointerProbeTimer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(DockMetrics.PointerProbeActiveMs)
            };
            _pointerProbeTimer.Tick += (_, _) => ProbePointer();
            _pointerProbeTimer.Start();

            IsVisibleChanged += (_, _) =>
                BackgroundAnimationPause.Set(BackgroundAnimationPause.Hidden, !IsVisible);

            // 启动时立刻判一次：鼠标通常不在 dock 上，这一判直接把动画停在起点。
            ProbePointer();
        }

        /// <summary>按探针周期判一次指针是否还在 dock / 图标页范围内，按停留时长决定停帧。</summary>
        private void ProbePointer()
        {
            if (!IsVisible)
            {
                // 窗口隐藏时由 Hidden 原因停帧，指针原因不参与，避免恢复显示时误停。
                _pointerOutsideSince = null;
                BackgroundAnimationPause.Set(BackgroundAnimationPause.PointerAway, false);
                SyncProbeInterval();
                return;
            }

            if (IsPointerOverDockOrPage())
            {
                _pointerOutsideSince = null;
                BackgroundAnimationPause.Set(BackgroundAnimationPause.PointerAway, false);
                SyncProbeInterval();
                return;
            }

            _pointerOutsideSince ??= DateTime.UtcNow;
            if ((DateTime.UtcNow - _pointerOutsideSince.Value).TotalSeconds
                >= DockMetrics.BackgroundPauseDelaySeconds)
                BackgroundAnimationPause.Set(BackgroundAnimationPause.PointerAway, true);

            SyncProbeInterval();
        }

        /// <summary>
        /// 探针周期自适应：停帧时 120ms（鼠标一移进来就接上动画），其余时候 600ms
        /// （只需判断"离开满 5 秒"，慢一点不影响判定，还少一半唤醒）。
        /// <para>不动命中测试、不铺不透明填充，空白区点击穿透到桌面的行为保持不变。</para>
        /// </summary>
        private void SyncProbeInterval()
        {
            if (_pointerProbeTimer == null) return;

            // 窗口隐藏时不需要快速恢复，按播放中的慢周期走，避免后台空转。
            int target = DockMetrics.PointerProbeIntervalMs(IsVisible && BackgroundAnimationPause.IsPaused);
            var interval = TimeSpan.FromMilliseconds(target);
            if (_pointerProbeTimer.Interval != interval)
                _pointerProbeTimer.Interval = interval;
        }

        /// <summary>指针是否落在主界面或任一打开的图标页里（屏幕物理像素）。</summary>
        private bool IsPointerOverDockOrPage()
        {
            if (!NativeMethods.GetCursorPos(out var pt))
                return true;   // 取不到光标位置时按"在里面"处理，绝不误停

            var cursor = new Point(pt.x, pt.y);

            if (TryGetScreenBounds(GlassBorder, out var dockBounds) && dockBounds.Contains(cursor))
                return true;

            foreach (var page in IconPageRegistry.Shared.Values)
            {
                if (!page.IsOpen || page.IsDisposed) continue;
                if (page.Child is FrameworkElement child
                    && TryGetScreenBounds(child, out var pageBounds)
                    && pageBounds.Contains(cursor))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 取元素在屏幕上的物理像素矩形。<c>PointToScreen</c> 返回的就是物理像素，
        /// 与 <c>GetCursorPos</c> 同一坐标系，跨 DPI / 多屏都不用换算。
        /// </summary>
        private static bool TryGetScreenBounds(FrameworkElement element, out Rect bounds)
        {
            bounds = Rect.Empty;
            if (element == null || !element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return false;

            try
            {
                var topLeft = element.PointToScreen(new Point(0, 0));
                var bottomRight = element.PointToScreen(
                    new Point(element.ActualWidth, element.ActualHeight));
                bounds = new Rect(topLeft, bottomRight);
                return true;
            }
            catch (InvalidOperationException)
            {
                // 元素尚未接入呈现源（未 Loaded / 已关闭）：当作不在范围内。
                return false;
            }
        }

        /// <summary>
        /// 把「运行模式」展开成具体字段，并把两个全局闸门同步到位。
        /// <para>★ 只处理"明确选了精简 / 全开"的情况；自定义模式不动任何字段，
        /// 保证用户逐项调过的值不会被悄悄改写。</para>
        /// <para>★ 全开模式里的亚克力取 <see cref="AcrylicService.IsSupported"/>：
        /// 系统版本不够或当前是软件渲染时就不开，避免"选了全开却没效果"的错觉。</para>
        /// </summary>
        private void ApplyRunMode()
        {
            RunModePreset.Apply(_appConfig, _appConfig.RunMode, AcrylicService.IsSupported);
            AnimationFrameRate.Set(_appConfig.AnimationFrameRate);
            AnimationGate.Set(_appConfig.EnableBasicAnimations);
        }

        /// <summary>
        /// 软件渲染（Tier 0）首次检测：自动落到精简模式并写一次性标记。
        /// <para>★ 只处理一次：用户之后手动改回全开 / 自定义不会被每次启动反复覆盖，
        /// 这既是"检测到就精简"，也给了误判时的人工出口。</para>
        /// </summary>
        private void ApplySoftwareRenderingFallback()
        {
            if (!RunModePreset.ShouldAutoLite(AcrylicService.IsHardwareRendering,
                    _appConfig.SoftwareRenderingHandled))
                return;

            _appConfig.SoftwareRenderingHandled = true;
            _appConfig.RunMode = UiRunMode.Lite;
            _loggerService.Action(LogCategory.System,
                $"检测到软件渲染（Tier {AcrylicService.RenderTier}），已自动切换到精简模式：停用动画、关闭亚克力");
            _ = _configService.SaveAppConfigAsync(_appConfig);
        }

        /// <summary>把「动画帧率上限」同步到全局。★ 必须在启动时（Attach 之前）和每次设置变更时各调一次：
        /// 新建的 timeline 在创建时读当前值；正在循环的背景 / 扫描光线靠
        /// <see cref="AnimationFrameRate.Changed"/> 自己重启，因此改完即刻生效、无需重启程序。
        /// </summary>
        private void ApplyAnimationFrameRate() => AnimationFrameRate.Set(_appConfig.AnimationFrameRate);
        #endregion

        #region 窗口生命周期
        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            try
            {
                _themeWatcher.Dispose();
                _dragService.Detach();
                _trayService.Dispose();
                _hotkeyService.Dispose();
                _sweepService.Dispose();
                _ambientService.Dispose();
                _entranceService.Reset();
                _visibilityService.Reset();
                // 静态门的计数不能跨实例残留：重启后必须从"未暂停"开始。
                BackgroundAnimationPause.Reset();
                DisposeAllIconPages();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MainWindow] 窗口关闭清理异常: {ex.Message}");
            }
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                // 清理残留的视觉树元素
                CleanupOrphanedElements();

                // 初始化布局状态
                SizeToContent = SizeToContent.WidthAndHeight;
                Height = double.NaN;
                UpdateLayout();

                // 加载配置
                ErrorCollector.Clear();
                _appConfig = await _configService.LoadAppConfigAsync();
                await _layoutCache.LoadAsync();
                EnsureConfigDefaults();
                // 运行模式：软件渲染首次检测 → 精简；再把预设展开成具体字段。
                // 必须在 ApplyAppearance 之前（亚克力开关由这里的 AcrylicEnabled 决定）。
                ApplySoftwareRenderingFallback();
                ApplyRunMode();

                // 悬停缩放为基本效果，恒开（只尊重系统「减少动态效果」）

                // 会话横幅：一天内多次启动时便于分段，同时快照关键配置，便于复现问题
                _loggerService.LogSessionStart(
                    $"程序启动｜版本={AppInfo.Version}｜页面数={_appConfig.PagesOrder.Count}" +
                    $"｜皮肤={SkinCatalog.FindById(_appConfig.ActiveSkinId).Name}" +
                    $"｜锁定={(_appConfig.IsLocked ? "是" : "否")}｜缩放={_appConfig.IconScale:0.##}" +
                    $"｜开机自启={(_appConfig.AutoStart ? "是" : "否")}｜配置目录={_configService.GetConfigFolderPath()}");

                // 同步开机自启注册表状态与配置一致（保证重启后勾选状态与实际行为一致）
                NiceDockCad.Core.Helpers.AutoStartHelper.SyncRegistryWithConfig(_appConfig.AutoStart);

                // 应用外观设置（主界面表面 + 全局对话框/菜单画刷 + 亚克力）
                // 启动路径不重建右键菜单：下方 Dispatcher.InvokeAsync 里会统一创建一次
                ApplyAppearance(rebuildContextMenu: false);

                // 主界面背景动画（互斥单选）：扫描光线 / 呼吸光晕 / 极光流带 / 渐变流动 / 星尘，
                // 同一时刻只启用用户选中的那一种。必须在 ApplyAppearance 之后：画刷由换肤派生。
                // 帧率上限要先于 Attach 应用，服务建 timeline 时才会读到用户设定。
                ApplyAnimationFrameRate();
                _sweepService.Attach(SweepHost, SweepBar, SweepTransform);
                _ambientService.Attach(AmbientHost, GlowRect, GlowBrush, AuroraRect, FlowCanvas,
                    StardustCanvas, AuroraBrushTransform);
                ApplyDockBackgroundAnimation();

                // 显隐滑入滑出 / 启动入场受「基本动画」开关控制（仍尊重系统「减少动态效果」）。
                _visibilityService.Attach(this, GlassBorder);
                _visibilityService.SetEnabled(_appConfig.EnableBasicAnimations);

                // 背景动画按需运行：鼠标离开 / 窗口隐藏 / 图标页打开时停表（详见 BackgroundAnimationPause）。
                AttachBackgroundPauseTriggers();

                _entranceService.SetEnabled(_appConfig.EnableBasicAnimations);
                _entranceService.Attach(GlassBorder, MainContainer);
                _entranceService.PlayIfNeeded();

                // 「跟随系统」：监听 Windows 浅色/深色切换，实时重应用外观。
                // 其余主题模式下事件回调内部会自检（无变化不触发），挂载本身零成本。
                _themeWatcher.SystemThemeChanged += OnSystemThemeChanged;
                _themeWatcher.Attach(this);
                _dragService.IsEnabled = !_appConfig.IsLocked;

                // 挂接并注册主界面“显示/隐藏”全局热键（Shift+` 默认，可在设置中重绑）
                _hotkeyService.HotkeyPressed += ToggleMainWindowVisibility;
                _hotkeyService.Attach(this);
                RegisterMainHotkey();

                // 首次运行初始化
                if (_appConfig.PagesOrder.Count == 0)
                {
                    await _configService.SaveAppConfigAsync(_appConfig);
                    Debug.WriteLine("首次运行，已自动生成默认app.json");
                }

                // 初始化Logo并渲染主界面
                await _logoService.InitializeAsync();
                Debug.WriteLine("LogoService初始化完成，开始渲染界面");
                await RenderToContainer(CurrentContainer);
                _desktopScene?.QueueRender();
                ErrorPresenter.ShowIfHasErrors();

                // UI渲染完成后执行定位和菜单绑定
                await Dispatcher.InvokeAsync(() =>
                {
                    _positionService.PositionWindowOnLoad(this, _appConfig, _layoutDecision, _monitorService);
                    GlassBorder.ContextMenu = _menuService.CreateMainContextMenu(_appConfig.IsLocked);
                }, DispatcherPriority.Render);

                // 后台初始化（不阻塞UI）
                await Dispatcher.BeginInvoke(new Action(() =>
                {
                    UpdateInitialLayout();
                    _ = PreloadAllPageSizesAsync();
                }), DispatcherPriority.Background);

                // 更新按钮偏移缓存
                _ = UpdateButtonOffsetsFromUIAsync();

                _loggerService.Info(LogCategory.System,
                    $"界面渲染完成｜位置=({Left:F0},{Top:F0})｜布局={_appConfig.CurrentLayoutMode}" +
                    $"｜方向={_appConfig.IconOrientation}");
            }
            catch (Exception ex)
            {
                ErrorCollector.Collect($"程序启动失败：{ex.Message}");
                ErrorPresenter.ShowIfHasErrors();
                _loggerService.Error("程序启动失败", ex);
            }
        }

        // ★ 版本号读取已统一到 Core/Helpers/AppInfo.Version（csproj 的 <Version> 是唯一来源）

        /// <summary>
        /// 应用整套外观：主界面表面（亚克力 / 实色）→ 全局对话框与菜单画刷（→ UI 主题）。
        /// 启动、设置保存、系统主题切换三条路径统一走这里，避免三处实现漂移。
        /// </summary>
        /// <param name="rebuildContextMenu">
        /// 是否重建停靠栏右键菜单。启动路径传 false（Loaded 后半段会统一创建一次），
        /// 皮肤 / 主题变化路径传 true 使已创建的菜单立即换色。
        /// </param>
        private void ApplyAppearance(bool rebuildContextMenu = true)
        {
            // ① 先确定是否进入互斥的 3D 桌面背景模式（会改变 Padding / BorderThickness）。
            _desktopScene?.Update(_appConfig);
            ApplyMainSurfaceMode();

            // ② 全局画刷：SkinThemeManager.Apply 内部先应用 UI 主题（浅/深）再派生皮肤画刷，顺序不能反
            SkinThemeManager.Apply(_appConfig);

            // ③ 置顶开关（#18）：由配置驱动，取代 XAML 里写死且改不了的 Topmost="True"。
            //    放在统一外观入口，启动、设置变更、跟随系统切换三条路径都会覆盖到。
            Topmost = _appConfig.AlwaysOnTop;

            if (rebuildContextMenu)
            {
                // ④ 重建停靠栏右键菜单，使其立即应用新皮肤（菜单在加载时创建一次）
                GlassBorder.ContextMenu = _menuService.CreateMainContextMenu(_appConfig.IsLocked);
            }

            // ⑤ 把外观变更推给已打开的 IconPage：旧实现只在构造 / Opened 时上底色，
            //    拖不透明度滑块、换皮肤对已弹出的窗口毫无反应（#17 实时预览 / #20 强调色联动）。
            ReapplyOpenIconPages();
        }

        /// <summary>
        /// 主界面背景二选一：3D 桌面激活时彻底停用原皮肤 / 亚克力表面；
        /// 未激活时走原有 SkinService 路径。两套背景不叠加。
        /// </summary>
        private void ApplyMainSurfaceMode()
        {
            bool desktopActive = _desktopScene?.IsActive == true;

            if (desktopActive)
            {
                if (AcrylicService.GetHandle(this) is { } handle)
                    AcrylicService.Disable(handle);

                GlassBorder.Background = Brushes.Transparent;
                GlassBorder.BorderBrush = Brushes.Transparent;
            }
            else
            {
                _skinService.ApplyMainSurface(GlassBorder, this, _appConfig);
            }

            UpdateDesktopEffectHostVisibility();
        }

        /// <summary>
        /// 3D 桌面启用时隐藏旧的扫描光 / 环境动画层；关闭或切到竖排后恢复宿主可见性。
        /// 动画服务本身的启停由 <see cref="ApplyDockBackgroundAnimation"/> 统一处理。
        /// </summary>
        private void UpdateDesktopEffectHostVisibility()
        {
            bool desktopActive = _desktopScene?.IsActive == true;
            var visibility = desktopActive ? Visibility.Collapsed : Visibility.Visible;
            SweepHost.Visibility = visibility;
            AmbientHost.Visibility = visibility;
        }

        /// <summary>
        /// 对所有存活的 IconPage 重应用表面与选中态。
        /// 注册表遍历先取快照，避免回调中释放实例导致集合被修改。
        /// </summary>
        private void ReapplyOpenIconPages()
        {
            try
            {
                foreach (var page in IconPageRegistry.Shared.Values.ToList())
                {
                    if (page == null || page.IsDisposed) continue;
                    page.ReapplyAppearance();
                }
            }
            catch (Exception ex)
            {
                _loggerService.Error("重应用已打开图标页外观失败", ex);
            }
        }

        /// <summary>
        /// 系统浅色 / 深色切换回调（仅「跟随系统」模式且浅深真正翻转时才会到达）。
        /// 必须回到 UI 线程：事件由 WndProc 经 Dispatcher 派发，但 SkinThemeManager.Apply
        /// 会整体替换 Application 资源字典，须与布局重算同线程串行。
        /// </summary>
        private void OnSystemThemeChanged(object? sender, bool isLight)
        {
            try
            {
                // 只有「跟随系统」模式（且皮肤未启用）时才响应系统浅深切换；
                // 皮肤配色 / 手动浅色 / 手动深色模式下系统切换与本应用外观无关
                if (_appConfig.SkinThemeEnabled || _appConfig.CurrentTheme != AppTheme.System)
                    return;

                _loggerService.Action(LogCategory.Skin,
                    $"跟随系统主题切换（系统现为{(isLight ? "浅色" : "深色")}），已重应用外观");
                ApplyAppearance();
            }
            catch (Exception ex)
            {
                _loggerService.Error("跟随系统主题切换失败", ex);
            }
        }

        /// <summary>
        /// 根据当前位置计算初始布局方向
        /// </summary>
        private void UpdateInitialLayout()
        {
            ScreenInfo screen = _monitorService.GetDecisionScreen(_appConfig, this);
            var (mode, orientation, placement) = _layoutDecision.DecideLayout(this, _appConfig.CurrentLayoutMode, screen, _monitorService, _appConfig.MultiMonitorEnabled);
            _appConfig.CurrentLayoutMode = mode;
            _appConfig.IconOrientation = orientation;
            _appConfig.IconPagePlacement = placement;
            Debug.WriteLine($"[MainWindow] 初始布局：Mode={mode}, Orientation={orientation}, Placement={placement}, Screen={screen.DeviceName}");
        }

        /// <summary>
        /// 当“多显示器支持”关闭且系统存在多块屏幕时，将主界面约束到用户选定（或主）屏幕，
        /// 禁止其停留在其它屏幕上。开启多屏或单屏环境不约束（由 ClampToAllowedScreen 内部判定）。
        /// </summary>
        private void EnsureWindowOnAllowedScreen()
        {
            var (allowed, changed) = _positionService.ClampToAllowedScreen(this, _appConfig, _monitorService);
            if (changed && allowed != null)
                _loggerService.Action(LogCategory.Window, $"主界面锁定在所选屏幕（{allowed.DeviceName}）");
        }
        #endregion

        #region 拖拽事件处理
        /// <summary>
        /// 提供拖拽期间的允许边界（物理像素，供 Win32 消息层直接夹取）：
        ///  - 单屏 → null，无需限制（系统已约束在主屏内）；
        ///  - 多屏支持关闭 且 系统多屏 → 被锁定屏幕的工作区，窗口拖不出该屏；
        ///  - 开启多屏 → 按“窗口中心当前所在屏幕”的物理工作区分别钳制：
        ///    不再使用所有屏幕工作区的并集外接矩形。原因：当两块屏分辨率/高度不同时，
        ///    并集外接矩形的底边取最高那块屏的底部，会把矮屏上“拖到任务栏以下”误判为合法区域，
        ///    表现为副屏能把主界面拖到任务栏之下。改为按中心所在屏钳制后，
        ///    无论在主机还是副屏，窗口都永远被钳在“自身屏幕工作区（排除任务栏）”内。
        /// <param name="proposed">拟移动到的窗口矩形（物理像素），用于判定中心落在哪块屏。</param>
        /// </summary>
        private Rect? GetDragBoundsPhysical(Rect proposed)
        {
            try
            {
                if (!_monitorService.IsMultiMonitor)
                    return null;
                if (!_appConfig.MultiMonitorEnabled)
                {
                    // 多屏支持关闭：锁定到所选/主屏幕，拖拽过程中即限制在锁屏内
                    var allowed = _monitorService.ResolvePreferred(_appConfig.PreferredScreenDeviceName);
                    return _monitorService.GetPhysicalWorkArea(allowed.DeviceName);
                }
                // 开启多屏：按拟移动矩形中心所在屏幕的物理工作区分别钳制。
                // 用 Win32 MonitorFromPoint+GetMonitorInfo 直接取“中心所在屏”的物理工作区，
                // 与 WM_WINDOWPOSCHANGING 的 wp 同处物理像素坐标系，避免 Screen 坐标空间/DPI 换算
                // 不一致导致的选屏错误；不同分辨率/高度的屏各自独立夹回其工作区，
                // 主界面在副屏向下拖时会被副屏任务栏挡住，不再能拖到任务栏之下。
                int cx = (int)(proposed.X + proposed.Width / 2);
                int cy = (int)(proposed.Y + proposed.Height / 2);
                return _monitorService.GetPhysicalWorkAreaAtPoint(new System.Drawing.Point(cx, cy));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Drag] 获取拖拽边界失败：{ex.Message}");
                return null; // 失败时不限制，保证拖拽可用
            }
        }

        /// <summary>
        /// 拖拽开始：关闭所有已打开的IconPage，防止拖拽过程中遮挡
        /// </summary>
        private void DragService_DragStarted(object? sender, EventArgs e)
        {
            DisposeAllIconPages();
        }

        /// <summary>
        /// 拖拽结束：保存位置、更新布局方向、边缘吸附、必要时刷新界面
        /// </summary>
        private async void DragService_DragEnded(object? sender, Rect finalRect)
        {
            try
            {
                // 吸附决策基于的屏幕：
                //  - 关闭多屏且系统多屏：窗口已被限制在所选（或主）屏幕，决策应基于该“被锁定屏幕”，
                //    其四条边（含与主屏相接的 seam）均可吸附，避免拖到邻屏时决策错位；
                //  - 其余（开启多屏 / 单屏）：基于窗口实时所在屏。
                ScreenInfo screen = _monitorService.GetDecisionScreen(_appConfig, this);
                var (newMode, newOrientation, newPlacement) = _layoutDecision.DecideLayout(this, _appConfig.CurrentLayoutMode, screen, _monitorService, _appConfig.MultiMonitorEnabled);
                bool orientationChanged = newOrientation != _appConfig.IconOrientation;

                // 更新配置
                _appConfig.CurrentLayoutMode = newMode;
                _appConfig.IconOrientation = newOrientation;
                _appConfig.IconPagePlacement = newPlacement;
                _desktopScene?.Update(_appConfig);
                ApplyMainSurfaceMode();
                ApplyDockBackgroundAnimation();

                // 手动拖拽结束时执行边缘吸附（仅拖拽时触发，增删按钮等操作不吸附）
                _positionService.SnapToEdgeIfNeeded(this, newMode, screen, _monitorService, _appConfig.MultiMonitorEnabled);

                // 多屏支持关闭且系统有多块屏：将窗口夹回所选/主屏，禁止跨屏停留；
                // 此时保留用户在设置中选定的 PreferredScreenDeviceName（不清空）。
                // 否则（开启多屏或单屏）记住主界面当前所在屏幕，便于关闭时回退。
                if (!_appConfig.MultiMonitorEnabled && _monitorService.IsMultiMonitor)
                {
                    var (allowed, changed) = _positionService.ClampToAllowedScreen(this, _appConfig, _monitorService);
                    if (changed && allowed != null)
                        _loggerService.Action(LogCategory.Window, $"多屏支持关闭，主界面夹回所选屏幕（{allowed.DeviceName}）");
                }
                else if (_appConfig.PreferredScreenDeviceName != screen.DeviceName)
                {
                    // 开启多屏（或单屏）：记住主界面当前所在屏幕，供后续关闭多屏时回退
                    var fromScreen = _appConfig.PreferredScreenDeviceName;
                    _appConfig.PreferredScreenDeviceName = screen.DeviceName;
                    if (_monitorService.IsMultiMonitor)
                        _loggerService.Action(LogCategory.Window,
                            $"主界面跨屏移动｜从 {(string.IsNullOrEmpty(fromScreen) ? "(未记录)" : fromScreen)} 到 {screen.DeviceName}");
                }

                // 更新配置中的位置（吸附后）
                _appConfig.WindowLeft = Left;
                _appConfig.WindowTop = Top;

                // 若排列方向变化，下面会触发重排并在重排结束后再保存一次（保存的是锚点还原后的最终位置），
                // 此处跳过首次保存，避免同一次拖拽动作连续写两遍盘。
                // ★ 条件必须与下方的重排判断完全一致，否则会出现“两次都没保存”导致位置丢失。
                bool willRebuild = orientationChanged && !_isLayoutUpdating;
                if (!willRebuild)
                    await _configService.SaveAppConfigAsync(_appConfig);
                Debug.WriteLine($"[Drag] 拖拽结束：Mode={newMode}, Orientation={newOrientation}, Placement={newPlacement}, Pos=({Left:F0},{Top:F0})");
                _loggerService.Action(LogCategory.Window,
                    $"移动主界面到 ({Left:F0},{Top:F0})｜布局={newMode}｜排列={newOrientation}" +
                    $"｜弹出方向={newPlacement}{(orientationChanged ? "｜排列方向已变化，触发重排" : string.Empty)}");

                // 如果排列方向变化（水平↔垂直），需要刷新界面。
                // 刷新内部会先记锚点、后按锚点还原，因此宽高互换不会把窗口甩离原来的屏幕边。
                if (willRebuild)
                {
                    _isLayoutUpdating = true;
                    await RefreshMainContainerSeamlessAsync();
                    _isLayoutUpdating = false;
                    _desktopScene?.QueueRender();

                    // 重排后位置由锚点还原，与上面那条日志的坐标不同，单独记录便于排查漂移问题
                    _appConfig.WindowLeft = Left;
                    _appConfig.WindowTop = Top;
                    await _configService.SaveAppConfigAsync(_appConfig);
                    _loggerService.Action(LogCategory.Window,
                        $"排列方向切换重排完成｜位置=({Left:F0},{Top:F0})｜尺寸={ActualWidth:F0}x{ActualHeight:F0}｜布局={newMode}");
                }

                // 更新按钮偏移缓存
                _ = UpdateButtonOffsetsFromUIAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Drag] 拖拽结束处理失败：{ex.Message}");
                _loggerService.Error("拖拽结束处理失败", ex);
            }
        }
        #endregion

        #region 初始化辅助
        /// <summary>
        /// 清理视觉树中残留的孤儿元素
        /// </summary>
        private void CleanupOrphanedElements()
        {
            if (MainContainer == null) return;

            UIElement currentContainer = CurrentContainer;
            UIElement backupContainer = BackupContainer;

            var orphanedGrids = MainContainer.Children.OfType<Grid>()
                .Where(g => g != currentContainer && g != backupContainer && g.ActualHeight > 100)
                .ToList();

            foreach (var grid in orphanedGrids)
            {
                MainContainer.Children.Remove(grid);
                Debug.WriteLine($"🗑️ 已清理残留的高Grid，高度={grid.ActualHeight:F0}px");
            }
        }

        /// <summary>
        /// 确保配置默认值有效
        /// </summary>
        private void EnsureConfigDefaults()
        {
            if (_appConfig.IconScale <= 0) _appConfig.IconScale = 1.0;
            if (_appConfig.IconPageMaxHeightRatio <= 0) _appConfig.IconPageMaxHeightRatio = 0.6;
            // 背景动画枚举越界（损坏配置 / 未来版本降级）时回退到扫描光线，避免背景全不播。
            if (!Enum.IsDefined(typeof(DockAnimationKind), _appConfig.ActiveDockAnimation))
                _appConfig.ActiveDockAnimation = DockAnimationKind.Sweep;
        }
        #endregion

        #region 布局缓存
        /// <summary>
        /// 后台预读所有页面尺寸（纯数学计算，零UI元素，不阻塞启动）
        /// </summary>
        private async Task PreloadAllPageSizesAsync()
        {
            try
            {
                Debug.WriteLine("[LayoutCache] 后台预读开始");

                // 弹窗高度固定为 6 行、超出滚动，尺寸与页面内图标数无关，
                // 因此不再遍历各页面目录统计 exe/lnk 数量——原统计结果从未被使用，
                // 却让每次启动都要对每个页面目录做一次磁盘枚举。
                await _layoutCache.RecalculateAllAsync(_appConfig);
                Debug.WriteLine($"[LayoutCache] 后台预读完成，共 {_appConfig.PagesOrder.Count} 个页面");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LayoutCache] 后台预读失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 从当前UI读取按钮偏移，更新布局缓存
        /// </summary>
        private async Task UpdateButtonOffsetsFromUIAsync()
        {
            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    var offsets = new Dictionary<string, (double x, double y)>();
                    if (CurrentContainer.Child is not Panel container) return;

                    foreach (var child in container.Children)
                    {
                        if (child is Button btn && btn.Tag is PageMeta meta)
                        {
                            var pos = btn.TranslatePoint(new Point(0, 0), MainContainer);
                            offsets[meta.Id] = (pos.X, pos.Y);
                        }
                    }

                    _ = _layoutCache.UpdateButtonOffsetsAsync(offsets);
                }, DispatcherPriority.Render);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LayoutCache] 更新按钮偏移失败：{ex.Message}");
            }
        }
        #endregion

        #region 核心刷新逻辑
        /// <summary>
        /// 无感全量刷新（双缓冲+单帧提交，零闪烁）
        /// </summary>
        private async Task RefreshMainContainerSeamlessAsync()
        {
            if (_isRefreshing)
            {
                // ★ 合并：刷新进行中又收到请求时不再静默丢弃（快速新增页面/连点设置会让
                //   最后一次刷新丢失、配置与 UI 分叉），记一个 pending，结束后自动补跑一次。
                _refreshPending = true;
                return;
            }
            _isRefreshing = true;

            // 尺寸变化前捕获“就近边缘锚点”：重排（横竖排切换/增删按钮/缩放变更）会让宽高互换或增减，
            // 若仍以左上角为锚点，贴右/贴底的窗口会向内漂移一整个窗口长度，
            // 并因此在横排↔竖排阈值之间反复横跳。锚点必须在尺寸变化前取。
            var anchorScreen = _monitorService.GetDecisionScreen(_appConfig, this);
            var edgeAnchor = _positionService.CaptureEdgeAnchor(this, anchorScreen);

            try
            {
                DisposeAllIconPages();

                // 后台构建新的UI内容
                var newPanel = await _uiBuilder.BuildMainPanelAsync(_appConfig);

                // 低优先级渲染到备用容器
                await Dispatcher.InvokeAsync(() =>
                {
                    BackupContainer.Child = newPanel;
                    // ★ 原 FreezeVisualTree 已移除：Visual 与 Freezable 是两条不同继承分支，
                    //   递归整棵视觉树几乎不会命中任何 Freezable，属于纯无效遍历。
                    //   真正需要跨线程共享的 BitmapSource 已在 IconCacheManager.GetCachedIcon 显式 Freeze。
                }, DispatcherPriority.Background);

                // 单帧切换（原子操作，无闪烁）
                await Dispatcher.InvokeAsync(() =>
                {
                    CurrentContainer.Visibility = Visibility.Collapsed;
                    BackupContainer.Visibility = Visibility.Visible;
                    (CurrentContainer, BackupContainer) = (BackupContainer, CurrentContainer);
                    BackupContainer.Child = null;
                    BackupContainer.Visibility = Visibility.Collapsed;

                    InvalidateMeasure();
                    UpdateLayout();
                }, DispatcherPriority.Render);

                // 刷新后按锚点重新定位窗口（保留与屏幕边缘的距离，避免漂移）
                await Dispatcher.InvokeAsync(() =>
                {
                    _positionService.ReanchorAfterResize(this, edgeAnchor, _appConfig, _monitorService);
                    // 即发即忘保存配置，失败仅记录日志不影响UI
                    _ = SafeSaveConfigAsync();
                }, DispatcherPriority.Render);

                // 清理未使用的缓存（后台执行，不阻塞UI）
                await CleanupUnusedCachesAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MainWindow] 无感刷新失败：{ex.Message}");
                ErrorCollector.Collect($"界面刷新失败：{ex.Message}");
                _loggerService.Error("界面刷新失败", ex);

                // 刷新失败时回退到直接渲染
                await RenderToContainer(CurrentContainer);
            }
            finally
            {
                _isRefreshing = false;
                if (_refreshPending)
                {
                    _refreshPending = false;
                    // 排队补跑：避免在本方法 finally 内同步递归；async void 包装自带兜底。
                    _ = Dispatcher.BeginInvoke(new Action(async () =>
                    {
                        try { await RefreshMainContainerSeamlessAsync(); }
                        catch (Exception ex) { _loggerService.Error("补跑界面刷新失败", ex); }
                    }), System.Windows.Threading.DispatcherPriority.Background);
                }
            }
        }

        /// <summary>
        /// 直接渲染到指定容器（首次加载或刷新失败回退时使用）
        /// </summary>
        private async Task RenderToContainer(Decorator container)
        {
            try
            {
                var panel = await _uiBuilder.BuildMainPanelAsync(_appConfig);
                container.Child = panel;
                Debug.WriteLine($"📦 [容器完成] StackPanel子元素数={panel.Children.Count}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MainWindow] 渲染容器失败：{ex.Message}");
                _loggerService.Error("渲染容器失败", ex);
                throw;
            }
        }

        /// <summary>
        /// 清理未使用的图标和页面缓存（在后台线程执行，避免UI线程死锁）
        /// </summary>
        private async Task CleanupUnusedCachesAsync()
        {
            try
            {
                // 先清理页面实例缓存
                IconCacheManager.CleanupUnusedPages(_appConfig.PagesOrder);

                // 在后台线程批量加载所有页面元数据，收集图标路径
                var allIconPaths = new List<string> { ButtonBuilder.DefaultIconPath };

                var pageMetas = await Task.Run(async () =>
                {
                    var metas = new List<PageMeta?>();
                    foreach (var pageId in _appConfig.PagesOrder)
                    {
                        try
                        {
                            metas.Add(await _configService.LoadPageMetaAsync(pageId));
                        }
                        catch
                        {
                            metas.Add(null);
                        }
                    }
                    return metas;
                });

                foreach (var meta in pageMetas)
                {
                    if (meta != null && !string.IsNullOrWhiteSpace(meta.ButtonIconPath))
                    {
                        allIconPaths.Add(meta.ButtonIconPath);
                    }
                }

                // 清理图标Bitmap缓存
                IconCacheManager.CleanupUnusedBitmaps(allIconPaths);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MainWindow] 清理缓存失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 安全保存配置（即发即忘，失败仅记录日志不抛出异常）
        /// </summary>
        private async Task SafeSaveConfigAsync()
        {
            try
            {
                await _configService.SaveAppConfigAsync(_appConfig);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MainWindow] 后台保存配置失败：{ex.Message}");
                _loggerService.Error("后台保存配置失败", ex);
            }
        }

        #endregion

        #region 回调方法
        /// <summary>
        /// 页面编辑完成回调
        /// </summary>
        private async Task OnPageEdited(PageMeta updatedMeta)
        {
            // 差分刷新自己会比对元数据，只重建被编辑的这一页按钮
            await RefreshPageStructureAsync();
            ErrorPresenter.ShowIfHasErrors();
        }

        /// <summary>
        /// 页面删除完成回调
        /// </summary>
        private async Task OnPageDeleted()
        {
            await SyncPagesOrderFromDiskAsync();
            await RefreshPageStructureAsync();
            ErrorPresenter.ShowIfHasErrors();
        }
        #endregion

        #region IconPage管理
        /// <summary>
        /// 关闭并释放所有已打开的IconPage
        /// </summary>
        private void DisposeAllIconPages()
        {
            foreach (var page in IconPageRegistry.Shared.Values.ToList())
            {
                try
                {
                    page.CancelCloseDelay();
                    page.IsOpen = false;
                    page.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[DisposeAllIconPages] 关闭IconPage失败: {ex.Message}");
                }
            }
            IconPageRegistry.Shared.Clear();
        }
        #endregion

        #region 菜单事件处理
        /// <summary>
        /// 切换锁定/解锁状态
        /// </summary>
        private async void ToggleLockState()
        {
            try
            {
                _appConfig.IsLocked = !_appConfig.IsLocked;
                _dragService.IsEnabled = !_appConfig.IsLocked;
                await _configService.SaveAppConfigAsync(_appConfig);

                // 重新创建右键菜单以更新锁定/解锁文字
                GlassBorder.ContextMenu = _menuService.CreateMainContextMenu(_appConfig.IsLocked);
                Debug.WriteLine($"[MainWindow] 锁定状态：{_appConfig.IsLocked}");
                _loggerService.Action(LogCategory.Window,
                    _appConfig.IsLocked ? "锁定主界面（禁止拖动）" : "解锁主界面（允许拖动）");
            }
            catch (Exception ex)
            {
                _loggerService.Error("切换锁定状态失败", ex);
            }
        }

        private async void MenuAddPage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new AddPageDialog { Owner = this };
                if (dialog.ShowDialog() == true && dialog.IsConfirmed)
                {
                    // 差分刷新：只追加新页面按钮，其它页面不重建、不重载图标
                    await SyncPagesOrderFromDiskAsync();
                    await RefreshPageStructureAsync();
                    // 页面标题/路径等明细由 PageManagerService.CreatePageAsync 记录，这里补充结果状态
                    _loggerService.Info(LogCategory.Page, $"新增页面流程完成｜当前页面数={_appConfig.PagesOrder.Count}");
                }
            }
            catch (Exception ex)
            {
                _loggerService.Error("新增页面失败", ex);
                ConfirmDialog.Show("错误", $"新增页面失败：{ex.Message}", showCancel: false);
            }
        }

        private void MenuManagePages_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new ManagePagesDialog(_appConfig, _configService, _iconCacheService) { Owner = this };
                // async void 事件处理器：异常无法被调用方的 try-catch 捕获，会直接冒到 Dispatcher 终止进程，
                // 因此每个处理器必须自带 try-catch 并落日志（项目硬约束）。
                dialog.PagesChanged += async () =>
                {
                    try
                    {
                        // ★ 页面增删 / 改属性 / 排序：一律走差分刷新。
                        //   旧实现在这里 ClearAllCache() + 全量重建：既清空了所有页面的图标缓存
                        //   （其它页面因此被迫重新扫描文件夹、重新提取 Shell 图标），
                        //   又销毁了所有 IconPage 实例。现在只动变化的那一页。
                        await _layoutCache.InvalidateAllSizesAsync();
                        await RefreshPageStructureAsync();
                        _ = UpdateButtonOffsetsFromUIAsync();
                        ErrorPresenter.ShowIfHasErrors();
                    }
                    catch (Exception ex)
                    {
                        _loggerService.Error("页面变更后刷新主界面失败", ex);
                    }
                };
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                _loggerService.Error("打开管理页面对话框失败", ex);
            }
        }

        private void MenuSettings_Click(object sender, RoutedEventArgs e)
        {
            // 普通菜单入口：打开设置，不显示默认隐藏的「打赏」选项卡
            OpenSettings();
        }

        /// <summary>
        /// 打开设置对话框。
        /// openRewardTab=true 时直接进入并显示「打赏」选项卡（该选项卡默认隐藏，仅代码显式请求时可见）。
        /// 将来任何业务点（如特定菜单项 / 条件判断）需要弹出打赏，调用 OpenSettings(openRewardTab: true) 即可。
        /// </summary>
        private void OpenSettings(bool openRewardTab = false)
        {
            try
            {
                var dialog = new SettingsDialog(_appConfig, _configService, _iconCacheService, _loggerService, openRewardTab: openRewardTab) { Owner = this };
                // #18：把「最近一次热键注册结果」交给设置界面做内联提示；用委托而非强引用 MainWindow，
                // 对话框保持可独立构造（也方便以后接 DI / 单测）。
                dialog.HotkeyStatusProvider = () => LastHotkeyError;
                // 同上：async void 订阅者自带 try-catch，否则 SaveAndNotify 的 catch 拦不住这里的异常。
                dialog.SettingsChanged += async () =>
                {
                    try
                    {
                        // ★ 外观三件套统一入口：主界面表面（含亚克力开关实时生效）
                        //   + 全局对话框/菜单画刷 + 停靠栏右键菜单重建
                        ApplyAppearance();
                        // 动画帧率上限 + 基本动画总闸：连续循环的动画会自行重启，一次性动画下次播放即生效
                        ApplyAnimationFrameRate();
                        AnimationGate.Set(_appConfig.EnableBasicAnimations);
                        _visibilityService.SetEnabled(_appConfig.EnableBasicAnimations);
                        _entranceService.SetEnabled(_appConfig.EnableBasicAnimations);
                        // 背景动画互斥切换：按总开关 + 当前选择，只启用一种。
                        ApplyDockBackgroundAnimation();
                        // ★ 全局热键组合若被修改，立即重新注册使之生效
                        RegisterMainHotkey();
                        await _layoutCache.InvalidateAllSizesAsync();
                        await RefreshMainContainerSeamlessAsync();
                        _ = UpdateButtonOffsetsFromUIAsync();
                        // ★ 多屏支持关闭时，将主界面约束到选定/主屏幕（开启或单屏则自由）
                        EnsureWindowOnAllowedScreen();
                    }
                    catch (Exception ex)
                    {
                        _loggerService.Error("设置变更后应用外观失败", ex);
                    }
                };
                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                _loggerService.Error("打开设置对话框失败", ex);
            }
        }

        private void MenuExit_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _loggerService.Info("程序退出");
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MainWindow] 退出失败：{ex.Message}");
            }
        }
        #endregion
    }
}
