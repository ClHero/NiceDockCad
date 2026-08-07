using NiceDockCad.Config;
using NiceDockCad.Core.ErrorHandling;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using NiceDockCad.UI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
        private readonly FolderScanService _folderScanService;
        private readonly IconExtractService _iconExtractService;
        private readonly IconCacheService _iconCacheService;
        private readonly LoggerService _loggerService;
        private readonly TrayIconService _trayService;
        private readonly LayoutCacheService _layoutCache;
        private readonly WindowDragService _dragService;
        private readonly LayoutDecisionService _layoutDecision;

        // 新增的拆分服务
        private readonly SkinService _skinService;
        private readonly WindowPositionService _positionService;
        private readonly DockContextMenuService _menuService;
        private readonly MainUiBuilderService _uiBuilder;
        private readonly GlobalHotkeyService _hotkeyService = new();
        #endregion

        #region 状态字段
        private AppConfig _appConfig = new();
        private bool _isRefreshing;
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

            // 初始化基础服务
            _configService = new JsonConfigService();
            _folderScanService = new FolderScanService();
            _iconExtractService = new IconExtractService();
            _logoService = new LogoService(_configService);
            _iconCacheService = new IconCacheService(_configService, _folderScanService, _iconExtractService);
            _loggerService = new LoggerService(_configService.GetLogFolderPath());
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

            // 窗口关闭时释放资源
            Closed += MainWindow_Closed;

            // 初始化托盘
            InitializeTrayIcon();
        }

        /// <summary>
        /// 初始化右键菜单服务并绑定回调
        /// </summary>
        private DockContextMenuService InitializeMenuService()
        {
            return new DockContextMenuService
            {
                OnToggleLock = ToggleLockState,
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
                OnAddPageClicked = async () =>
                {
                    _appConfig = await _configService.LoadAppConfigAsync();
                    await RefreshMainContainerSeamlessAsync();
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
            _trayService.ShowDockRequested += () => Show();
            _trayService.HideDockRequested += () => Hide();
            _trayService.AddPageRequested += () => MenuAddPage_Click(this, new RoutedEventArgs());
            _trayService.SettingsRequested += () => MenuSettings_Click(this, new RoutedEventArgs());
            _trayService.ManagePagesRequested += () => MenuManagePages_Click(this, new RoutedEventArgs());
            _trayService.ExitRequested += () => MenuExit_Click(this, new RoutedEventArgs());
        }

        /// <summary>
        /// 依据当前配置注册主界面“显示/隐藏”全局热键。
        /// 若解析失败或组合被其它程序占用，则仅记录日志并继续（窗口仍可通过托盘操作）。
        /// </summary>
        private string? _lastRegisteredHotkey;

        private void RegisterMainHotkey()
        {
            var combo = _appConfig.HotkeyMainToggle;
            // 组合键与上次注册一致时跳过：避免每次设置变更都重复注销/注册并刷屏日志
            if (combo == _lastRegisteredHotkey)
                return;

            var parsed = HotkeyHelper.Parse(combo);
            if (parsed == null)
            {
                _loggerService.Warn($"全局热键配置无效，已忽略：{combo}");
                return;
            }
            var (modifiers, vk) = parsed.Value;
            bool ok = _hotkeyService.Register(modifiers, vk);
            string display = HotkeyHelper.ToDisplayString(combo);
            if (!ok)
            {
                _loggerService.Warn(LogCategory.Hotkey,
                    $"全局热键 {display} 注册失败，可能已被其它程序占用。请到设置中更换组合键。");
            }
            else
            {
                _loggerService.Info(LogCategory.Hotkey, $"全局热键已注册：{display}（显示/隐藏主界面）");
            }
            _lastRegisteredHotkey = combo;
        }

        /// <summary>
        /// 切换主界面显示/隐藏（全局热键与托盘菜单共用）。
        /// 窗口被 Hide() 后句柄仍有效，全局热键可继续捕获。
        /// </summary>
        private void ToggleMainWindowVisibility()
        {
            if (Visibility == Visibility.Visible)
            {
                Hide();
                _loggerService.Action(LogCategory.Window, "隐藏主界面（全局快捷键）");
            }
            else
            {
                Show();
                Activate();
                _loggerService.Action(LogCategory.Window, "显示主界面（全局快捷键）");
            }
        }
        #endregion

        #region 窗口生命周期
        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            try
            {
                _dragService.Detach();
                _trayService.Dispose();
                _hotkeyService.Dispose();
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

                // 会话横幅：一天内多次启动时便于分段，同时快照关键配置，便于复现问题
                _loggerService.LogSessionStart(
                    $"程序启动｜版本={GetAppVersion()}｜页面数={_appConfig.PagesOrder.Count}" +
                    $"｜皮肤={SkinCatalog.FindById(_appConfig.ActiveSkinId).Name}" +
                    $"｜锁定={(_appConfig.IsLocked ? "是" : "否")}｜缩放={_appConfig.IconScale:0.##}" +
                    $"｜开机自启={(_appConfig.AutoStart ? "是" : "否")}｜配置目录={_configService.GetConfigFolderPath()}");

                // 同步开机自启注册表状态与配置一致（保证重启后勾选状态与实际行为一致）
                NiceDockCad.Core.Helpers.AutoStartHelper.SyncRegistryWithConfig(_appConfig.AutoStart);

                // 应用外观设置（主界面皮肤 + 全局对话框/菜单画刷）
                _skinService.ApplyMainBackground(GlassBorder, _appConfig);
                SkinThemeManager.Apply(_appConfig);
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
                ErrorPresenter.ShowIfHasErrors();

                // UI渲染完成后执行定位和菜单绑定
                await Dispatcher.InvokeAsync(() =>
                {
                    _positionService.PositionWindowOnLoad(this, _appConfig, _layoutDecision);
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

        /// <summary>
        /// 读取程序集版本号（写入启动日志，便于区分不同构建产生的问题）
        /// </summary>
        private static string GetAppVersion()
        {
            try
            {
                var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                return ver?.ToString() ?? "未知";
            }
            catch { return "未知"; }
        }

        /// <summary>
        /// 根据当前位置计算初始布局方向
        /// </summary>
        private void UpdateInitialLayout()
        {
            var (mode, orientation, placement) = _layoutDecision.DecideLayout(this, _appConfig.CurrentLayoutMode);
            _appConfig.CurrentLayoutMode = mode;
            _appConfig.IconOrientation = orientation;
            _appConfig.IconPagePlacement = placement;
            Debug.WriteLine($"[MainWindow] 初始布局：Mode={mode}, Orientation={orientation}, Placement={placement}");
        }
        #endregion

        #region 拖拽事件处理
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
                // 根据新位置计算布局决策
                var (newMode, newOrientation, newPlacement) = _layoutDecision.DecideLayout(this, _appConfig.CurrentLayoutMode);
                bool orientationChanged = newOrientation != _appConfig.IconOrientation;

                // 更新配置
                _appConfig.CurrentLayoutMode = newMode;
                _appConfig.IconOrientation = newOrientation;
                _appConfig.IconPagePlacement = newPlacement;

                // 手动拖拽结束时执行边缘吸附（仅拖拽时触发，增删按钮等操作不吸附）
                _positionService.SnapToEdgeIfNeeded(this, newMode);

                // 更新配置中的位置（吸附后）
                _appConfig.WindowLeft = Left;
                _appConfig.WindowTop = Top;

                // 保存位置到配置文件
                await _configService.SaveAppConfigAsync(_appConfig);
                Debug.WriteLine($"[Drag] 拖拽结束：Mode={newMode}, Orientation={newOrientation}, Placement={newPlacement}, Pos=({Left:F0},{Top:F0})");
                _loggerService.Action(LogCategory.Window,
                    $"移动主界面到 ({Left:F0},{Top:F0})｜布局={newMode}｜排列={newOrientation}" +
                    $"｜弹出方向={newPlacement}{(orientationChanged ? "｜排列方向已变化，触发重排" : string.Empty)}");

                // 如果排列方向变化（水平↔垂直），需要刷新界面
                if (orientationChanged && !_isLayoutUpdating)
                {
                    _isLayoutUpdating = true;
                    await RefreshMainContainerSeamlessAsync();
                    _isLayoutUpdating = false;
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
                var iconCounts = new Dictionary<string, int>();

                foreach (var pageId in _appConfig.PagesOrder)
                {
                    var cached = _layoutCache.GetPageSize(pageId);
                    if (cached.HasValue) continue;

                    var meta = await _configService.LoadPageMetaAsync(pageId);
                    if (meta == null || string.IsNullOrEmpty(meta.FolderPath) || !Directory.Exists(meta.FolderPath))
                    {
                        iconCounts[pageId] = 0;
                        continue;
                    }

                    try
                    {
                        var files = Directory.GetFiles(meta.FolderPath, "*.*")
                            .Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                                        f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase));
                        iconCounts[pageId] = files.Count();
                    }
                    catch
                    {
                        iconCounts[pageId] = 0;
                    }
                }

                await _layoutCache.RecalculateAllAsync(_appConfig, iconCounts);
                Debug.WriteLine($"[LayoutCache] 后台预读完成，共计算 {iconCounts.Count} 个页面尺寸");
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
            if (_isRefreshing) return;
            _isRefreshing = true;

            try
            {
                DisposeAllIconPages();

                // 后台构建新的UI内容
                var newPanel = await _uiBuilder.BuildMainPanelAsync(_appConfig);

                // 低优先级渲染到备用容器
                await Dispatcher.InvokeAsync(() =>
                {
                    BackupContainer.Child = newPanel;
                    FreezeVisualTree(BackupContainer.Child);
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

                // 刷新后重新定位窗口
                await Dispatcher.InvokeAsync(() =>
                {
                    _positionService.RecenterWindow(this, _appConfig);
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
                FreezeVisualTree(container.Child);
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
                IconCacheManager.CleanupUnused(_appConfig.PagesOrder);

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
                IconCacheManager.CleanupUnused(allIconPaths);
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

        /// <summary>
        /// 递归冻结视觉树中的Freezable对象，降低UI开销
        /// </summary>
        private void FreezeVisualTree(DependencyObject? obj)
        {
            if (obj == null) return;

            if (obj is Freezable freezable && !freezable.IsFrozen)
                freezable.Freeze();

            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
                FreezeVisualTree(VisualTreeHelper.GetChild(obj, i));
        }
        #endregion

        #region 回调方法
        /// <summary>
        /// 页面编辑完成回调
        /// </summary>
        private async Task OnPageEdited(PageMeta updatedMeta)
        {
            await RefreshMainContainerSeamlessAsync();
            ErrorPresenter.ShowIfHasErrors();
        }

        /// <summary>
        /// 页面删除完成回调
        /// </summary>
        private async Task OnPageDeleted()
        {
            _appConfig = await _configService.LoadAppConfigAsync();
            await RefreshMainContainerSeamlessAsync();
            ErrorPresenter.ShowIfHasErrors();
        }
        #endregion

        #region IconPage管理
        /// <summary>
        /// 关闭并释放所有已打开的IconPage
        /// </summary>
        private void DisposeAllIconPages()
        {
            foreach (var page in IconCacheManager.PageInstances.Values.ToList())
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
            IconCacheManager.PageInstances.Clear();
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
                    _appConfig = await _configService.LoadAppConfigAsync();
                    await RefreshMainContainerSeamlessAsync();
                    // 页面标题/路径等明细由 PageManagerService.CreatePageAsync 记录，这里补充结果状态
                    _loggerService.Info(LogCategory.Page, $"新增页面流程完成｜当前页面数={_appConfig.PagesOrder.Count}");
                }
            }
            catch (Exception ex)
            {
                _loggerService.Error("新增页面失败", ex);
                MessageBox.Show($"新增页面失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void MenuManagePages_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new ManagePagesDialog(_appConfig, _configService, _iconCacheService) { Owner = this };
                dialog.PagesChanged += async () =>
                {
                    _iconCacheService.ClearAllCache();
                    await _layoutCache.InvalidateAllSizesAsync();
                    IconCacheManager.CleanupUnused(_appConfig.PagesOrder);
                    await RefreshMainContainerSeamlessAsync();
                    _ = UpdateButtonOffsetsFromUIAsync();
                    ErrorPresenter.ShowIfHasErrors();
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
            try
            {
                var dialog = new SettingsDialog(_appConfig, _configService, _iconCacheService, _loggerService) { Owner = this };
                dialog.SettingsChanged += async () =>
                {
                    _skinService.ApplyMainBackground(GlassBorder, _appConfig);
                    // ★ 皮肤变化时同步刷新对话框/菜单画刷，使所有弹出窗口跟随主界面皮肤
                    SkinThemeManager.Apply(_appConfig);
                    // ★ 重建停靠栏右键菜单，使其立即应用新皮肤（菜单在加载时创建一次）
                    GlassBorder.ContextMenu = _menuService.CreateMainContextMenu(_appConfig.IsLocked);
                    // ★ 全局热键组合若被修改，立即重新注册使之生效
                    RegisterMainHotkey();
                    await _layoutCache.InvalidateAllSizesAsync();
                    await RefreshMainContainerSeamlessAsync();
                    _ = UpdateButtonOffsetsFromUIAsync();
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
