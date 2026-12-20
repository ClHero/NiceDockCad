using Microsoft.Win32;
using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Help;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NiceDockCad.Dialogs
{
    public partial class SettingsDialog : Window
    {
        /// <summary>
        /// 草稿配置（#18）：所有控件编辑只作用于它，不直接改主窗口持有的实例。
        /// 保留变量名 _config，使下方既有逻辑无需逐行改写。
        /// </summary>
        private readonly AppConfig _config;

        /// <summary>主窗口持有的共享配置实例；仅在广播 SettingsChanged 前同步，保证即时预览拿到新值。</summary>
        private readonly AppConfig _live;

        /// <summary>打开对话框瞬间的快照；「取消」时用它整体回滚。</summary>
        private readonly AppConfig _snapshot;

        /// <summary>控件事件是否已订阅（SyncUIFromDraft 可能被「恢复默认」重复调用，不能叠加订阅）。</summary>
        private bool _eventsSubscribed;

        /// <summary>程序化回填 UI 期间抑制「值变化即保存」，避免恢复默认时把每个控件写一遍盘。</summary>
        private bool _suppressEvents;

        /// <summary>
        /// 正在应用「运行模式」预设：期间成套改写动画 / 帧率 / 亚克力字段与控件，
        /// 必须抑制"手动改动即转自定义"的判定，否则刚选中「精简」就会立刻变成「自定义」。
        /// </summary>
        private bool _applyingMode;

        /// <summary>
        /// 本次打开设置以来用户是否真的改过东西（任何 SaveAndNotify / NotifyLive 都会置位）。
        /// <para>★ 供「取消」判断是否需要回滚 + 广播 SettingsChanged：什么都没改时广播会让主窗口
        ///   走一遍全量重建（DisposeAllIconPages + 重建页面按钮），纯属无谓开销。</para>
        /// </summary>
        private bool _settingsDirty;

        /// <summary>
        /// 由主窗口注入：读取最近一次全局热键注册结果（null=成功）。
        /// 用委托而非强引用 MainWindow，保持对话框可独立构造。
        /// </summary>
        public Func<string?>? HotkeyStatusProvider { get; set; }

        private readonly IConfigService _configService;
        private readonly IconCacheService _iconCache;
        private readonly LoggerService _logger;

        /// <summary>
        /// 屏幕拓扑服务：仅在设置对话框内用于枚举屏幕、构建下拉框，不持有状态。
        /// 主界面的实际定位/约束由 MainWindow 配合 MonitorService 完成。
        /// </summary>
        private readonly MonitorService _monitor = new();

        /// <summary>
        /// 防抖保存定时器（滑块等高频操作时延迟写入文件，避免IO冲突）
        /// </summary>
        private readonly DispatcherTimer _saveDebounceTimer;

        public event Action? SettingsChanged;

        /// <summary>
        /// 是否正处于“捕获快捷键”状态（点击重绑按钮后、按下新组合键前为 true）
        /// </summary>
        private bool _isCapturingHotkey;

        /// <summary>
        /// 初始化填充屏幕下拉框时抑制 SelectionChanged，避免打开设置即误写“选择屏幕”日志/配置
        /// </summary>
        private bool _suppressScreenChange;

        /// <summary>
        /// 左侧导航点击引发的滚动期间：忽略 ScrollChanged 的反写，避免两边互相拉扯。
        /// 由 ScrollToElement 的延后回调负责清零。
        /// </summary>
        private bool _navDrivenScroll;

        /// <summary>
        /// 右侧滚动反写左侧选中期间：抑制 SelectionChanged 再次触发滚动。
        /// </summary>
        private bool _scrollDrivenNav;

        /// <summary>
        /// 皮肤列表项 ViewModel，避免匿名类型绑定不稳定。
        /// </summary>
        private sealed class SkinItemViewModel
        {
            public string Id { get; init; } = string.Empty;
            public string Name { get; init; } = string.Empty;
            public bool IsSelected { get; init; }
            public ImageSource Preview { get; init; } = null!;
        }

        /// <summary>
        /// 屏幕下拉框项：DisplayName 用于展示，DeviceName 用于持久化（稳定标识）
        /// </summary>
        private sealed class ScreenComboItem
        {
            public string DeviceName { get; init; } = string.Empty;
            public string DisplayName { get; init; } = string.Empty;
        }

        public SettingsDialog(AppConfig config, IConfigService configService,
            IconCacheService iconCache, LoggerService logger, bool openRewardTab = false)
        {
            InitializeComponent();
            _live = config;
            // ★ 深拷贝两份：草稿供 UI 编辑，快照供「取消」回滚。
            //   Clone() 会单独复制 PagesOrder 列表，杜绝草稿与主实例共享同一个 List 引用。
            _config = config.Clone();
            _snapshot = config.Clone();
            _configService = configService;
            _iconCache = iconCache;
            _logger = logger;

            // 显示真实程序版本（与反馈问卷 q5 参数同一来源，统一经 AppInfo.Version 读取；XAML 默认 "1.0.0" 仅为占位）
            VersionText.Text = AppInfo.Version;

            // 打赏选项卡：加载默认二维码（微信 6.6 元）
            UpdatePayQr();

            // 初始化防抖定时器：350ms后保存，避免滑块高频触发导致文件锁冲突
            _saveDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            // async void 事件处理器：防抖保存遇文件锁/磁盘满时会抛，必须在此层兜住，
            // 否则异常冒到 Dispatcher 直接终止进程（调用方无法捕获 async void 的异常）。
            _saveDebounceTimer.Tick += async (s, e) =>
            {
                _saveDebounceTimer.Stop();
                try
                {
                    await _configService.SaveAppConfigAsync(_config);
                    // 防抖写盘同样要把草稿同步给主实例：滑块的即时预览走的是 SettingsChanged，
                    // 主窗口读自己的 _appConfig，不同步会一直显示旧透明度。
                    _live.ApplySettingsFrom(_config);
                    _logger.Action(LogCategory.Settings,
                        $"设置透明度｜主窗口={_config.MainWindowOpacity:P0}，弹窗={_config.PopupOpacity:P0}");
                }
                catch (Exception ex)
                {
                    _logger.Error("防抖保存设置失败", ex);
                }
            };

            LoadSettings();   // 内部完成 UI 回填 + 一次性事件订阅 + 皮肤卡片刷新

            // 打赏区块 / 分隔线 / 左侧导航项默认隐藏；
            // 仅当调用方显式请求（如后续业务触发）时才显示并滚动定位到该区块。
            SectionReward.Visibility = Visibility.Collapsed;
            RewardSeparator.Visibility = Visibility.Collapsed;
            RewardNavItem.Visibility = Visibility.Collapsed;
            if (openRewardTab)
                ShowRewardTab();

            // ★ 与 AddPageDialog 一致：窗口首次绘制前同步居中到主窗口所在屏幕工作区中央，
            //    用 SourceInitialized + 同步定位，消除 CenterWindow 异步导致的左上角闪现。
            SourceInitialized += (s, e) => IconDialogHelper.CenterOnOwnerMonitorImmediate(this);
        }

        /// <summary>
        /// 显示默认隐藏的「打赏」区块，并滚动定位到它。
        /// 供将来通过代码触发打赏场景（如特定菜单项 / 条件判断）调用。
        /// 也可在已打开的对话框实例上调用，使其即时显示打赏区块。
        /// </summary>
        public void ShowRewardTab()
        {
            SectionReward.Visibility = Visibility.Visible;
            RewardSeparator.Visibility = Visibility.Visible;
            RewardNavItem.Visibility = Visibility.Visible;
            NavList.SelectedItem = RewardNavItem;
            // 延后到布局完成后再滚动：此时 SectionReward 刚从 Collapsed 变为 Visible，
            // 需要一轮布局才能得到正确的目标偏移。
            Dispatcher.BeginInvoke(new Action(() => ScrollToElement(SectionReward)),
                DispatcherPriority.Loaded);
        }

        /// <summary>
        /// 左侧锚点导航点击：把目标区块滚动到滚动区顶部。
        /// Tag 存目标区块的 x:Name，与 XAML 中 ListBoxItem.Tag 对应。
        /// </summary>
        private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // 右侧滚动反写选中时不能再滚回去，否则用户滚轮会被“吸”回旧位置。
            if (_scrollDrivenNav) return;
            if (e.AddedItems.Count == 0) return;
            if (e.AddedItems[0] is not ListBoxItem item) return;
            if (item.Tag is not string sectionName) return;
            var section = FindName(sectionName) as FrameworkElement;
            if (section == null || section.Visibility != Visibility.Visible) return;

            _navDrivenScroll = true;
            ScrollToElement(section, () => _navDrivenScroll = false);
        }

        /// <summary>
        /// 右侧连续滚动时反写左侧导航高亮：滚动到哪个区块，左侧就选中哪一项。
        /// </summary>
        private void SettingsScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            // 由左侧点击触发的滚动：此时左侧已经是正确目标，反写只会引起来回拉扯。
            if (_navDrivenScroll) return;

            _scrollDrivenNav = true;
            try
            {
                var sections = new[] { SectionBasic, SectionAnimation, SectionSkin, SectionOps, SectionReward }
                    .Where(s => s.Visibility == Visibility.Visible)
                    .ToArray();
                if (sections.Length == 0) return;

                var tops = new double[sections.Length];
                for (int i = 0; i < sections.Length; i++)
                {
                    try
                    {
                        tops[i] = sections[i].TransformToVisual(ContentStack)
                            .Transform(new Point(0, 0)).Y;
                    }
                    catch (InvalidOperationException)
                    {
                        // 区块正在切换可视化树（打赏按需显示），本次不同步。
                        return;
                    }
                }

                int index = SettingsNavMetrics.ResolveActiveIndex(
                    tops, SettingsScroll.VerticalOffset,
                    SettingsScroll.ViewportHeight, SettingsScroll.ExtentHeight);
                if (index < 0 || index >= sections.Length) return;

                string name = sections[index].Name;
                var target = NavList.Items.OfType<ListBoxItem>()
                    .FirstOrDefault(i => i.Visibility == Visibility.Visible && i.Tag as string == name);
                if (target != null && !ReferenceEquals(NavList.SelectedItem, target))
                    NavList.SelectedItem = target;
            }
            finally
            {
                _scrollDrivenNav = false;
            }
        }

        /// <summary>
        /// 把指定区块滚动到右侧滚动区视野顶部（留一点上边距）。
        /// 延后到 Loaded 优先级执行，确保刚显示/刚布局的区块已有正确偏移。
        /// <paramref name="afterScroll"/>用于清除调用方的防重入守卫，异常时也会执行。
        /// </summary>
        private void ScrollToElement(FrameworkElement element, Action? afterScroll = null)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (element.IsLoaded)
                    {
                        // 相对滚动内容换算偏移；减去上边距让标题不被贴顶裁切。
                        var offset = element.TransformToVisual(ContentStack)
                            .Transform(new Point(0, 0));
                        SettingsScroll.ScrollToVerticalOffset(Math.Max(0, offset.Y - 4));
                    }
                }
                catch (InvalidOperationException)
                {
                    // 区块与滚动内容不在同一可视化树（快速切换中），忽略本次定位。
                }
                finally
                {
                    afterScroll?.Invoke();
                }
            }), DispatcherPriority.Loaded);
        }


        /// <summary>
        /// 初始化设置界面：UI 回填 + 一次性事件订阅。
        /// §18：拆成两步，使「恢复默认 / 取消回滚」可以只重跑回填而不重复订阅事件。
        /// </summary>
        private void LoadSettings()
        {
            SyncUIFromDraft();
            SubscribeSettingEvents();
        }

        /// <summary>
        /// 把草稿配置回填到全部控件。可重复调用（恢复默认、取消回滚后即时刷新界面）。
        /// 回填期间 <c>_suppressEvents=true</c>，所有保存入口短路，避免触发连锁写盘与噪声日志。
        /// </summary>
        private void SyncUIFromDraft()
        {
            _suppressEvents = true;
            try
            {
                // 缩放
                switch (_config.IconScale)
                {
                    case 1.5: Scale15.IsChecked = true; break;
                    case 2.0: Scale2.IsChecked = true; break;
                    default: Scale1.IsChecked = true; break;
                }

                // 页面按钮大小
                switch (_config.PageButtonSize)
                {
                    case ButtonSize.Small: BtnSizeSmall.IsChecked = true; break;
                    case ButtonSize.Large: BtnSizeLarge.IsChecked = true; break;
                    default: BtnSizeMedium.IsChecked = true; break;
                }

                ShowAddButtonCheck.IsChecked = _config.ShowAddButton;
                ShowLogoCheck.IsChecked = _config.ShowLogo;
                AlwaysOnTopCheck.IsChecked = _config.AlwaysOnTop;
                UseNativeMenuCheck.IsChecked = _config.UseNativeContextMenu;
                AnimationsCheck.IsChecked = _config.EnableAnimations;
                BasicAnimationsCheck.IsChecked = _config.EnableBasicAnimations;
                SetAnimationKindRadio(_config.ActiveDockAnimation);
                SetFrameRateRadio(_config.AnimationFrameRate);
                SetRunModeRadio(_config.RunMode);
                UpdateRunModeHint();

                // 全局热键：按钮初始显示当前组合
                HotkeyRebindBtn.Content = HotkeyHelper.ToDisplayString(_config.HotkeyMainToggle);

                // 开机自启（默认未勾选；从配置读取持久化状态）
                AutoStartCheck.IsChecked = _config.AutoStart;

                // 透明度滑块初始化
                MainOpacitySlider.Value = _config.MainWindowOpacity;
                PopupOpacitySlider.Value = _config.PopupOpacity;
                UpdateOpacityDisplay();

                // 主题模式（浅 / 深 / 跟随系统）与皮肤互斥：皮肤启用时三项都不勾选。
                bool skinMode = _config.SkinThemeEnabled;
                ThemeLightRadio.IsChecked = !skinMode && _config.CurrentTheme == AppTheme.Light;
                ThemeDarkRadio.IsChecked = !skinMode && _config.CurrentTheme == AppTheme.Dark;
                ThemeSystemRadio.IsChecked = !skinMode && _config.CurrentTheme == AppTheme.System;
                UpdateThemeModeHint();

                // 亚克力勾选状态；可用性 / 变灰与提示文字由 UpdateSurfaceSettingAvailability 统一处理
                AcrylicCheck.IsChecked = _config.AcrylicEnabled;

                Desktop3DCheck.IsChecked = _config.Enable3DDesktop;
                // 3D 桌面下 2D 主界面专属设置（背景光效 / 亚克力 / 主界面不透明度）变灰禁用，
                // 其余仍生效的设置保持可用（规则见 MainSurfaceResolver.ResolveSettingAvailability）
                UpdateSurfaceSettingAvailability();

                // 多显示器
                MultiMonitorCheck.IsChecked = _config.MultiMonitorEnabled;
                _suppressScreenChange = true;
                LoadScreenOptions();
                _suppressScreenChange = false;

                // 单屏环境下整组多屏选项无意义：禁用并替换提示，避免用户误以为设置无效
                bool multiScreen = _monitor.IsMultiMonitor;
                MultiMonitorCheck.IsEnabled = multiScreen;
                ScreenSelectPanel.IsEnabled = multiScreen;
                if (!multiScreen)
                {
                    MultiMonitorCheck.ToolTip = HelpContent.Settings.MultiMonitorSingleScreen;
                    ScreenSelectPanel.ToolTip = HelpContent.Settings.MultiMonitorSingleScreen;
                }
                // 下拉框仅在「多屏支持关闭」时可用：开启时为自由跨屏，无需选屏
                ScreenCombo.IsEnabled = multiScreen && !_config.MultiMonitorEnabled;

                // 皮肤卡片高亮 + 全局自定义色预览
                RefreshSkinCards();
            }
            finally
            {
                _suppressEvents = false;
            }
            UpdateHotkeyStatusHint();
        }

        /// <summary>
        /// 控件事件只订阅一次。所有写入口内部均带 <c>_suppressEvents</c> 守卫，
        /// 因此 SyncUIFromDraft 的程序化赋值（含 RadioButton 互斥引发的 Checked）不会误触发保存。
        /// </summary>
        private void SubscribeSettingEvents()
        {
            if (_eventsSubscribed) return;
            _eventsSubscribed = true;

            ThemeLightRadio.Checked += (_, _) => SaveThemeMode(AppTheme.Light);
            ThemeDarkRadio.Checked += (_, _) => SaveThemeMode(AppTheme.Dark);
            ThemeSystemRadio.Checked += (_, _) => SaveThemeMode(AppTheme.System);

            AcrylicCheck.Checked += (_, _) => SaveAcrylic(true);
            AcrylicCheck.Unchecked += (_, _) => SaveAcrylic(false);

            Desktop3DCheck.Checked += (_, _) => SetDesktop3D(true);
            Desktop3DCheck.Unchecked += (_, _) => SetDesktop3D(false);

            Scale1.Checked += (_, _) => SaveScale(1.0);
            Scale15.Checked += (_, _) => SaveScale(1.5);
            Scale2.Checked += (_, _) => SaveScale(2.0);

            BtnSizeSmall.Checked += (_, _) => SaveButtonSize(ButtonSize.Small);
            BtnSizeMedium.Checked += (_, _) => SaveButtonSize(ButtonSize.Medium);
            BtnSizeLarge.Checked += (_, _) => SaveButtonSize(ButtonSize.Large);

            // 勾选即显示 / 开启：统一走带守卫的小方法，避免恢复默认时叠加保存
            ShowAddButtonCheck.Checked += (_, _) => SetShowAddButton(true);
            ShowAddButtonCheck.Unchecked += (_, _) => SetShowAddButton(false);
            ShowLogoCheck.Checked += (_, _) => SetShowLogo(true);
            ShowLogoCheck.Unchecked += (_, _) => SetShowLogo(false);
            AlwaysOnTopCheck.Checked += (_, _) => SetAlwaysOnTop(true);
            AlwaysOnTopCheck.Unchecked += (_, _) => SetAlwaysOnTop(false);
            UseNativeMenuCheck.Checked += (_, _) => SetUseNativeMenu(true);
            UseNativeMenuCheck.Unchecked += (_, _) => SetUseNativeMenu(false);
            AnimationsCheck.Checked += (_, _) => SetAnimations(true);
            AnimationsCheck.Unchecked += (_, _) => SetAnimations(false);
            BasicAnimationsCheck.Checked += (_, _) => SetBasicAnimations(true);
            BasicAnimationsCheck.Unchecked += (_, _) => SetBasicAnimations(false);
            ModeLite.Checked += (_, _) => SetRunMode(UiRunMode.Lite);
            ModeFull.Checked += (_, _) => SetRunMode(UiRunMode.Full);
            ModeCustom.Checked += (_, _) => SetRunMode(UiRunMode.Custom);
            AnimSweep.Checked += (_, _) => SetAnimationKind(DockAnimationKind.Sweep);
            AnimBreathingGlow.Checked += (_, _) => SetAnimationKind(DockAnimationKind.BreathingGlow);
            AnimAurora.Checked += (_, _) => SetAnimationKind(DockAnimationKind.Aurora);
            AnimFlowingGradient.Checked += (_, _) => SetAnimationKind(DockAnimationKind.FlowingGradient);
            AnimStardust.Checked += (_, _) => SetAnimationKind(DockAnimationKind.Stardust);
            AnimFps30.Checked += (_, _) => SetAnimationFrameRate(30);
            AnimFps60.Checked += (_, _) => SetAnimationFrameRate(60);
            AnimFps144.Checked += (_, _) => SetAnimationFrameRate(144);
            AutoStartCheck.Checked += (_, _) => ApplyAutoStart(true);
            AutoStartCheck.Unchecked += (_, _) => ApplyAutoStart(false);

            MultiMonitorCheck.Checked += (_, _) => SetMultiMonitor(true);
            MultiMonitorCheck.Unchecked += (_, _) => SetMultiMonitor(false);
        }

        private void SetShowAddButton(bool value)
        {
            if (_suppressEvents) return;
            _config.ShowAddButton = value;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"显示新增页面按钮：{(value ? "开" : "关")}");
        }

        private void SetShowLogo(bool value)
        {
            if (_suppressEvents) return;
            _config.ShowLogo = value;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"显示Logo：{(value ? "开" : "关")}");
        }

        private void SetAlwaysOnTop(bool value)
        {
            if (_suppressEvents) return;
            _config.AlwaysOnTop = value;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"始终置顶：{(value ? "开" : "关")}");
        }

        /// <summary>切换「系统原生右键菜单」。仅影响新弹出的菜单，已打开的 IconPage 无需重建。</summary>
        private void SetUseNativeMenu(bool value)
        {
            if (_suppressEvents) return;
            _config.UseNativeContextMenu = value;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"系统原生右键菜单：{(value ? "开" : "关")}");
        }

        /// <summary>
        /// 主界面背景动画开关：只管背景光效开/关，不影响恒开的其它动画。
        /// 关闭时仅禁用单选组，选择值仍保留以便重新打开时恢复。
        /// </summary>
        private void SetAnimations(bool value)
        {
            if (_suppressEvents) return;
            _config.EnableAnimations = value;
            MarkCustomMode();
            UpdateSurfaceSettingAvailability();
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"主界面背景动画：{(value ? "开" : "关")}");
        }

        /// <summary>基本动画总开关：入场 / 页面滑入 / 显隐滑动 / 悬停 / 拖拽补位。</summary>
        private void SetBasicAnimations(bool value)
        {
            if (_suppressEvents) return;
            _config.EnableBasicAnimations = value;
            MarkCustomMode();
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"基本动画：{(value ? "开" : "关")}");
        }

        /// <summary>
        /// 运行模式：一键预设，成套改写动画 / 帧率 / 亚克力。
        /// <para>★ 自定义模式只改标记、不动任何字段 —— 用户此前的逐项选择必须原样保留。</para>
        /// </summary>
        private void SetRunMode(UiRunMode mode)
        {
            if (_suppressEvents) return;

            _applyingMode = true;
            try
            {
                RunModePreset.Apply(_config, mode, AcrylicService.IsSupported);

                if (mode != UiRunMode.Custom)
                {
                    AnimationsCheck.IsChecked = _config.EnableAnimations;
                    BasicAnimationsCheck.IsChecked = _config.EnableBasicAnimations;
                    AcrylicCheck.IsChecked = _config.AcrylicEnabled;
                    SetAnimationKindRadio(_config.ActiveDockAnimation);
                    SetFrameRateRadio(_config.AnimationFrameRate);
                }
            }
            finally
            {
                _applyingMode = false;
            }

            UpdateSurfaceSettingAvailability();
            UpdateRunModeHint();
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"运行模式：{RunModeText(mode)}");
        }

        /// <summary>
        /// 任何动画 / 帧率 / 亚克力相关的单项改动都会落到「自定义」，
        /// 这样模式标签永远与实际配置一致。应用预设期间不触发。
        /// </summary>
        private void MarkCustomMode()
        {
            if (_applyingMode || _suppressEvents) return;
            if (_config.RunMode == UiRunMode.Custom) return;

            _config.RunMode = UiRunMode.Custom;
            SetRunModeRadio(UiRunMode.Custom);
            UpdateRunModeHint();
        }

        private static string RunModeText(UiRunMode mode) => mode switch
        {
            UiRunMode.Lite => "精简",
            UiRunMode.Full => "全开",
            _ => "自定义"
        };

        private void SetRunModeRadio(UiRunMode mode)
        {
            ModeLite.IsChecked = mode == UiRunMode.Lite;
            ModeFull.IsChecked = mode == UiRunMode.Full;
            ModeCustom.IsChecked = mode == UiRunMode.Custom;
        }

        /// <summary>软件渲染提示：只在 Tier 0 时出现，说明自动精简的原因与当前选择。</summary>
        private void UpdateRunModeHint()
        {
            if (AcrylicService.IsHardwareRendering)
            {
                RunModeHint.Visibility = Visibility.Collapsed;
                return;
            }

            RunModeHint.Visibility = Visibility.Visible;
            RunModeHint.Text = _config.RunMode == UiRunMode.Lite
                ? $"当前为软件渲染（Tier {AcrylicService.RenderTier}），已自动精简：动画全部停用、亚克力关闭。"
                : $"当前为软件渲染（Tier {AcrylicService.RenderTier}），建议使用「精简」；" +
                  "你选择的模式会照常生效，但动画与毛玻璃可能明显卡顿。";
        }

        /// <summary>互斥选择主界面背景动画，选择即时持久化并通知主界面切换。</summary>
        private void SetAnimationKind(DockAnimationKind kind)
        {
            if (_suppressEvents) return;
            _config.ActiveDockAnimation = kind;
            MarkCustomMode();
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"主界面背景动画切换：{kind}");
        }

        /// <summary>把枚举值回填到互斥单选组（回调由 _suppressEvents 守卫，不会误存）。</summary>
        private void SetAnimationKindRadio(DockAnimationKind kind)
        {
            AnimSweep.IsChecked = kind == DockAnimationKind.Sweep;
            AnimBreathingGlow.IsChecked = kind == DockAnimationKind.BreathingGlow;
            AnimAurora.IsChecked = kind == DockAnimationKind.Aurora;
            AnimFlowingGradient.IsChecked = kind == DockAnimationKind.FlowingGradient;
            AnimStardust.IsChecked = kind == DockAnimationKind.Stardust;
        }

        /// <summary>动画帧率上限（30 / 60 / 144）：全局唯一旋钮，所有动画共用。</summary>
        private void SetAnimationFrameRate(int fps)
        {
            if (_suppressEvents) return;
            fps = AnimationFrameRate.Normalize(fps);
            _config.AnimationFrameRate = fps;
            MarkCustomMode();
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"动画帧率上限：{(fps >= AnimationFrameRate.Default ? "不设限（跟随屏幕）" : fps + " fps")}");
        }

        /// <summary>把帧率值回填到单选组（回调由 _suppressEvents 守卫，不会误存）。</summary>
        private void SetFrameRateRadio(int fps)
        {
            switch (AnimationFrameRate.Normalize(fps))
            {
                case 30: AnimFps30.IsChecked = true; break;
                case 60: AnimFps60.IsChecked = true; break;
                default: AnimFps144.IsChecked = true; break;
            }
        }

        /// <summary>
        /// 刷新外观设置的可用性（设置界面变灰联动）。
        /// <para>
        /// ★ 规则唯一来源是 <see cref="MainSurfaceResolver.ResolveSettingAvailability"/>：
        /// 3D 桌面开关打开后，只作用于 2D 停靠栏表面本身的项（亚克力毛玻璃、
        /// 主界面背景不透明度）不生效 → 整行变灰不可点；
        /// 仍然生效的项（背景光效 / 动画——3D 下裁剪到桌面轮廓内播放、弹出页面背景不透明度、
        /// 皮肤 / 深浅模式、自定义主题背景色、基本动画、动画帧率）保持可调。
        /// </para>
        /// </summary>
        private void UpdateSurfaceSettingAvailability()
        {
            MainSurfaceSettingAvailability availability =
                MainSurfaceResolver.ResolveSettingAvailability(_config, AcrylicService.IsSupported);
            bool is3D = _config.Enable3DDesktop;

            // ① 背景光效：3D 桌面上同样生效（应用器把光效层裁剪到桌面轮廓内），保持可用
            AnimationsRow.IsEnabled = availability.BackgroundAnimation;
            AnimationKindPanel.IsEnabled = availability.BackgroundAnimation && AnimationsCheck.IsChecked == true;

            // ② 亚克力毛玻璃（2D 主界面专属；系统不支持时同样变灰）
            AcrylicRow.IsEnabled = availability.Acrylic;
            AcrylicCheck.IsEnabled = AcrylicService.IsSupported;
            if (!availability.Acrylic)
            {
                AcrylicHint.Text = is3D
                    ? "3D 桌面模式下不适用（3D 桌面不使用亚克力毛玻璃），关闭 3D 桌面后恢复。"
                    : $"{AcrylicService.SupportSummary}。已自动退回实色背景。";
                AcrylicHint.Visibility = Visibility.Visible;
            }
            else
            {
                AcrylicHint.Visibility = Visibility.Collapsed;
            }

            // ③ 主界面背景不透明度（3D 桌面为固定桌面底色，无透明度可调）
            MainOpacityRow.IsEnabled = availability.MainOpacity;

            // 其余（弹出页不透明度 / 皮肤 / 深浅模式 / 自定义色 / 基本动画 / 帧率）保持可用，
            // 与 availability 对应字段无关，故意不做禁用。

            // 变灰行补一句悬浮说明，避免用户以为坏了（仅对当前被禁用的行生效）
            string? hint = is3D ? "3D 桌面模式下不适用，关闭 3D 桌面后可用。" : null;
            AnimationsRow.ToolTip = availability.BackgroundAnimation ? null : hint;
            AnimationKindPanel.ToolTip = availability.BackgroundAnimation ? null : hint;
            AcrylicRow.ToolTip = availability.Acrylic ? null : hint;
            MainOpacityRow.ToolTip = availability.MainOpacity ? null : hint;
        }

        private void SetMultiMonitor(bool value)
        {
            if (_suppressEvents) return;
            _config.MultiMonitorEnabled = value;
            ScreenCombo.IsEnabled = !value && _monitor.IsMultiMonitor;
            // 若尚未选定屏幕，默认落到主显示器
            if (!value && string.IsNullOrEmpty(_config.PreferredScreenDeviceName))
            {
                var primary = _monitor.Primary;
                _config.PreferredScreenDeviceName = primary.DeviceName;
                SyncScreenComboSelection(primary.DeviceName);
            }
            SaveAndNotify();
            _logger.Action(LogCategory.Settings,
                value ? "多显示器支持：开（主界面可在主副屏间移动）"
                      : "多显示器支持：关（主界面锁定在所选屏幕）");
        }

        /// <summary>
        /// 枚举当前屏幕，填充“显示屏幕”下拉框，并选中当前偏好（无偏好则主屏）。
        /// </summary>
        private void LoadScreenOptions()
        {
            var screens = _monitor.GetScreens();
            var items = screens.Select((s, i) => new ScreenComboItem
            {
                DeviceName = s.DeviceName,
                // 主屏显示“主显示器”，其余按序号“显示器 N”
                DisplayName = s.IsPrimary ? "主显示器" : $"显示器 {i + 1}"
            }).ToList();

            ScreenCombo.ItemsSource = items;
            ScreenCombo.DisplayMemberPath = nameof(ScreenComboItem.DisplayName);

            var preferred = _monitor.ResolvePreferred(_config.PreferredScreenDeviceName);
            SyncScreenComboSelection(preferred.DeviceName);
        }

        /// <summary>
        /// 将下拉框选中项对齐到指定 DeviceName
        /// </summary>
        private void SyncScreenComboSelection(string deviceName)
        {
            foreach (ScreenComboItem item in ScreenCombo.Items)
            {
                if (item.DeviceName == deviceName)
                {
                    ScreenCombo.SelectedItem = item;
                    return;
                }
            }
            if (ScreenCombo.Items.Count > 0)
                ScreenCombo.SelectedIndex = 0;
        }

        /// <summary>
        /// 下拉框选择屏幕：持久化偏好并即时通知主界面移动窗口到该屏幕
        /// </summary>
        private void ScreenCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressScreenChange || _suppressEvents) return;
            if (ScreenCombo.SelectedItem is not ScreenComboItem item) return;
            if (_config.PreferredScreenDeviceName == item.DeviceName) return;
            _config.PreferredScreenDeviceName = item.DeviceName;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"选择显示屏幕：{item.DisplayName}（{item.DeviceName}）");
        }

        /// <summary>
        /// 应用开机自启设置：写入/删除注册表 Run 项，并持久化配置。
        /// 若注册表操作失败，回滚勾选状态并提示用户，保证 UI 与实际行为一致。
        /// </summary>
        private void ApplyAutoStart(bool enable)
        {
            if (_suppressEvents) return;
            bool ok = AutoStartHelper.SetAutoStart(enable);
            if (!ok)
            {
                // 操作失败：回滚勾选状态与配置，避免 UI 与实际行为不一致
                _config.AutoStart = !enable;
                AutoStartCheck.IsChecked = !enable;
                ConfirmDialog.Show("开机自启",
                    enable ? "启用开机自启失败，请检查注册表权限后重试。"
                           : "取消开机自启失败，请检查注册表权限后重试。",
                    showCancel: false);
                return;
            }

            _config.AutoStart = enable;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"开机自启：{(enable ? "开" : "关")}");
        }

        /// <summary>
        /// 更新透明度百分比显示
        /// </summary>
        private void UpdateOpacityDisplay()
        {
            MainOpacityValue.Text = $"{(int)(MainOpacitySlider.Value * 100)}%";
            PopupOpacityValue.Text = $"{(int)(PopupOpacitySlider.Value * 100)}%";
        }

        /// <summary>
        /// 透明度滑块值变化处理
        /// 实时触发UI预览，但文件写入使用防抖避免IO冲突
        /// </summary>
        private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // 防止初始化时触发；SyncUIFromDraft 回填期间也不得触发保存
            if (!IsLoaded || _suppressEvents) return;

            UpdateOpacityDisplay();
            _config.MainWindowOpacity = MainOpacitySlider.Value;
            _config.PopupOpacity = PopupOpacitySlider.Value;

            // 立即通知 UI 更新预览（不写文件）。
            // ★ 必须走 NotifyLive：主窗口的 SettingsChanged 处理器读的是自己的 _appConfig，
            //   不先同步草稿，滑块预览会一直显示旧透明度（#17）。
            NotifyLive();

            // 防抖：重置定时器，停止拖动350ms后才真正写文件
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }

        #region 全局热键重绑
        /// <summary>
        /// 点击“重绑”按钮：进入捕获模式，提示用户按下新组合键。
        /// 捕获期间在对话框级别拦截键盘，避免触发其它控件；Esc 可取消。
        /// </summary>
        private void HotkeyRebindBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCapturingHotkey) return;
            _isCapturingHotkey = true;
            HotkeyRebindBtn.Content = "请按下快捷键… (Esc 取消)";
            HotkeyHint.Text = "按下 修饰键+主键，例如 Win + `";
            // 在对话框级别捕获键盘
            PreviewKeyDown += SettingsDialog_PreviewKeyDown;
            // 让按钮失焦，避免空格/回车再次触发点击
            FocusManager.SetFocusedElement(this, this);
        }

        private void SettingsDialog_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 捕获期间拦截所有按键，避免影响其它控件
            e.Handled = true;

            // Esc 取消捕获
            if (e.Key == Key.Escape)
            {
                CancelHotkeyCapture();
                return;
            }

            // 仅按下修饰键时继续等待主键
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            {
                return;
            }

            var mods = Keyboard.Modifiers;
            // 必须包含至少一个修饰键，杜绝单键全局热键（冲突风险高）
            if (!mods.HasFlag(ModifierKeys.Windows) && !mods.HasFlag(ModifierKeys.Control)
                && !mods.HasFlag(ModifierKeys.Alt) && !mods.HasFlag(ModifierKeys.Shift))
            {
                HotkeyHint.Text = "无效：必须包含 Win / Ctrl / Alt / Shift 之一";
                return;
            }

            var combo = HotkeyHelper.BuildCombo(mods, e.Key);
            if (combo == null)
            {
                CancelHotkeyCapture();
                return;
            }

            _config.HotkeyMainToggle = combo;
            HotkeyRebindBtn.Content = HotkeyHelper.ToDisplayString(combo);
            CancelHotkeyCapture();
            // 保存并通知主界面重新注册热键
            SaveAndNotify();
            _logger.Action(LogCategory.Hotkey, $"重绑主界面显隐快捷键：{HotkeyHelper.ToDisplayString(combo)}");
        }

        private void CancelHotkeyCapture()
        {
            _isCapturingHotkey = false;
            PreviewKeyDown -= SettingsDialog_PreviewKeyDown;
            HotkeyRebindBtn.Content = HotkeyHelper.ToDisplayString(_config.HotkeyMainToggle);
            HotkeyHint.Text = "（点击按钮后按下组合键）";
        }
        #endregion

        #region 皮肤设置
        private SkinDefinition? _selectedSkin;

        /// <summary>
        /// 刷新皮肤卡片与全局自定义色预览（纯 UI 回填，不订阅任何事件，可重复调用）。
        /// 旧名 LoadSkinList 里混了初始化语义，改名以免与 LoadSettings 混淆。
        /// </summary>
        private void RefreshSkinCards()
        {
            _selectedSkin = SkinCatalog.FindById(_config.ActiveSkinId);

            // 使用显式 ViewModel，确保 Id/Name/IsSelected/Preview 绑定稳定。
            // ★ 高亮只在皮肤配色启用时出现（主题模式激活时全部不高亮 —— 互斥语义）
            var items = SkinCatalog.BuiltInSkins.Select(skin => new SkinItemViewModel
            {
                Id = skin.Id,
                Name = skin.Name,
                IsSelected = _config.SkinThemeEnabled && skin.Id == _selectedSkin.Id,
                Preview = LoadSkinPreview(skin.LogoRelativePath)
            }).ToList();

            SkinList.ItemsSource = items;

            // 全局自定义颜色预览同步
            UpdateGlobalColorPreview();
        }

        /// <summary>
        /// 刷新「全局颜色设置」预览：显示当前生效的自定义主题色（未自定义时显示占位提示）。
        /// </summary>
        private void UpdateGlobalColorPreview()
        {
            var color = SkinThemeManager.TryParseCustomColor(_config.CustomBackgroundColor);
            if (color.HasValue)
            {
                GlobalColorPreview.Background = new SolidColorBrush(color.Value);
                GlobalColorHex.Text = $"#{color.Value.R:X2}{color.Value.G:X2}{color.Value.B:X2}";
            }
            else
            {
                GlobalColorPreview.Background = Brushes.Transparent;
                GlobalColorHex.Text = "未自定义（使用皮肤默认色）";
            }
        }

        /// <summary>
        /// 打开取色器选择全局主题色：确认后写入配置并全局应用
        /// （经 SaveAndNotify → SettingsChanged → MainWindow 调用 SkinThemeManager.Apply 整体替换画刷）。
        /// </summary>
        private void PickGlobalColor_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var current = SkinThemeManager.TryParseCustomColor(_config.CustomBackgroundColor);
                // 初始色：已有自定义色则用它，否则用当前皮肤内置背景色（转 WinForms Color）
                var startColor = current.HasValue
                    ? System.Drawing.Color.FromArgb(current.Value.A, current.Value.R, current.Value.G, current.Value.B)
                    : System.Drawing.Color.FromArgb(
                        SkinCatalog.FindById(_config.ActiveSkinId).BackgroundColor.A,
                        SkinCatalog.FindById(_config.ActiveSkinId).BackgroundColor.R,
                        SkinCatalog.FindById(_config.ActiveSkinId).BackgroundColor.G,
                        SkinCatalog.FindById(_config.ActiveSkinId).BackgroundColor.B);

                using var dialog = new System.Windows.Forms.ColorDialog
                {
                    FullOpen = true,
                    AnyColor = true,
                    Color = startColor
                };

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    var c = dialog.Color;
                    _config.CustomBackgroundColor = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                    SaveAndNotify();
                    _logger.Action(LogCategory.Skin, $"设置全局自定义主题色：{_config.CustomBackgroundColor}");
                    UpdateGlobalColorPreview();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SettingsDialog] 取色失败：{ex.Message}");
                ConfirmDialog.Show("错误", $"打开取色器失败：{ex.Message}", showCancel: false);
            }
        }

        /// <summary>
        /// 清除全局自定义主题色，恢复当前皮肤内置配色。
        /// </summary>
        private void ResetGlobalColor_Click(object sender, RoutedEventArgs e)
        {
            _config.CustomBackgroundColor = null;
            SaveAndNotify();
            _logger.Action(LogCategory.Skin, "恢复皮肤默认色（清除全局自定义主题色）");
            UpdateGlobalColorPreview();
        }

        private static BitmapSource LoadSkinPreview(string relativePath)
        {
            try
            {
                var source = IconHelper.LoadBitmapSource(relativePath);
                if (source != null) return source;
            }
            catch { }
            return IconHelper.CreateTransparentPlaceholder();
        }

        private void SkinItem_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Border border) return;
            if (border.DataContext is not { } data) return;

            // 获取 Id（用反射或者直接用 Tag）
            string? skinId = (data.GetType().GetProperty("Id")?.GetValue(data)) as string;
            if (string.IsNullOrEmpty(skinId)) return;

            var skin = SkinCatalog.FindById(skinId);
            bool hasCustomColor = !string.IsNullOrEmpty(_config.CustomBackgroundColor);
            // 点当前已选皮肤且没有自定义全局颜色 → 无操作；
            // 有自定义全局颜色时允许“重选当前皮肤”以弹出确认并清除自定义色（恢复该皮肤默认配色）。
            // ★ 守卫必须带上 SkinThemeEnabled：用户先选皮肤 → 切到跟随系统/深浅 → 再点回同一款皮肤时，
            //   皮肤主题是未激活的，必须放行让它重新生效（否则点击无反应，只能先点别的皮肤再点回来）。
            if (_config.SkinThemeEnabled && skin.Id == _selectedSkin?.Id && !hasCustomColor) return;

            // 选择内置皮肤前弹确认窗口；若当前存在全局自定义颜色，一并提示会被覆盖清除
            string msg = string.IsNullOrEmpty(_config.CustomBackgroundColor)
                ? $"确定切换为「{skin.Name}」皮肤吗？"
                : $"确定切换为「{skin.Name}」皮肤吗？\n\n当前自定义的全局颜色（{_config.CustomBackgroundColor}）将被清除，恢复该皮肤的默认配色。";
            if (!ConfirmDialog.Show("确认切换皮肤", msg)) return;

            string oldSkinName = _selectedSkin?.Name ?? "(未知)";
            _selectedSkin = skin;
            _config.ActiveSkinId = skin.Id;
            // 选择内置皮肤 → 覆盖（清除）自定义全局颜色，使用皮肤自身主题色
            _config.CustomBackgroundColor = null;
            // ★ 互斥：选皮肤 = 退出主题模式（中性色），恢复皮肤配色
            _config.SkinThemeEnabled = true;
            _config.CurrentTheme = AppTheme.Light;
            // 三个主题单选取消勾选（无 Unchecked 订阅，不会触发保存循环）
            ThemeLightRadio.IsChecked = false;
            ThemeDarkRadio.IsChecked = false;
            ThemeSystemRadio.IsChecked = false;
            UpdateThemeModeHint();
            SaveAndNotify();
            _logger.Action(LogCategory.Skin,
                $"切换主题：{oldSkinName} → {skin.Name}（已清除自定义全局颜色）");

            // 刷新选中状态
            RefreshSkinCards();
        }
        #endregion

        /// <summary>主题模式的日志/界面用名称。</summary>
        private static string ThemeName(AppTheme theme) => theme switch
        {
            AppTheme.Light => "浅色",
            AppTheme.Dark => "深色",
            _ => "跟随系统"
        };

        /// <summary>保存主题模式并通知主界面重应用外观（SkinThemeManager.Apply 整体替换画刷）。
        /// 主题模式与皮肤互斥：选中任一项即退出皮肤配色，皮肤卡片高亮随之清除。</summary>
        private void SaveThemeMode(AppTheme theme)
        {
            if (_suppressEvents) return;
            if (!_config.SkinThemeEnabled && _config.CurrentTheme == theme) return;

            _config.CurrentTheme = theme;
            _config.SkinThemeEnabled = false;   // 退出皮肤配色
            UpdateThemeModeHint();
            RefreshSkinCards();                  // 清除皮肤卡片高亮（IsSelected 依赖 SkinThemeEnabled）
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"切换主题模式：{ThemeName(theme)}");
        }

        /// <summary>保存亚克力开关并通知主界面立即生效（开启/关闭都不需要重启）。</summary>
        private void SaveAcrylic(bool enabled)
        {
            if (_suppressEvents) return;
            if (_config.AcrylicEnabled == enabled) return;

            _config.AcrylicEnabled = enabled;
            MarkCustomMode();
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"亚克力毛玻璃：{(enabled ? "开" : "关")}");
        }

        /// <summary>保存 3D 桌面开关并通知主界面立即刷新。</summary>
        private void SetDesktop3D(bool enabled)
        {
            if (_suppressEvents) return;
            if (_config.Enable3DDesktop == enabled) return;

            _config.Enable3DDesktop = enabled;
            // 开关切换立即联动变灰 / 恢复（2D 专属项变灰，其它可应用项继续可用）
            UpdateSurfaceSettingAvailability();
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"3D桌面效果：{(enabled ? "开" : "关")}");
        }

        /// <summary>
        /// 刷新主题模式说明。跟随系统时附带系统当前实际值，
        /// 让用户能立刻验证「跟随」是否真的生效，而不是等入夜才发现没变。
        /// </summary>
        private void UpdateThemeModeHint()
        {
            if (!_config.SkinThemeEnabled)
            {
                ThemeModeHint.Text = _config.CurrentTheme switch
                {
                    AppTheme.Dark => "深色：整套界面（含停靠栏）使用深色中性配色，皮肤与自定义色不参与。",
                    AppTheme.System => $"跟随系统：整套界面（含停靠栏）使用系统中性配色并随 Windows 浅色 / 深色自动切换（当前为{(ThemeManager.IsSystemLightTheme() ? "浅色" : "深色")}），皮肤与自定义色不参与。",
                    _ => "浅色：整套界面（含停靠栏）使用浅色中性配色，皮肤与自定义色不参与。"
                };
            }
            else
            {
                ThemeModeHint.Text = "当前使用皮肤配色：停靠栏 / 弹窗 / 对话框由上方皮肤（或自定义色）决定。";
            }
        }

        private void SaveScale(double scale)
        {
            if (_suppressEvents) return;
            _config.IconScale = scale;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"设置图标缩放={scale}x");
        }

        private void SaveButtonSize(ButtonSize size)
        {
            if (_suppressEvents) return;
            _config.PageButtonSize = size;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"设置页面按钮大小={size}");
        }

        /// <summary>
        /// 把草稿同步到主窗口的共享配置实例，再广播变更。
        /// <para>
        /// ★ 顺序不能反：MainWindow 的 SettingsChanged 处理器读自己的 <c>_appConfig</c>，
        /// 先广播后同步会让外观 / 热键 / 置顶 / 多屏约束全部使用上一帧的值。
        /// 同步只覆盖「设置管辖字段」，页面列表、窗口位置、布局方向等运行时状态不受影响
        /// （见 AppConfig.ApplySettingsFrom）。
        /// </para>
        /// </summary>
        private void NotifyLive()
        {
            // 只有真正走「用户改动」这条链路才会到这里（调用方均已过 _suppressEvents 守卫）
            _settingsDirty = true;
            _live.ApplySettingsFrom(_config);
            SettingsChanged?.Invoke();
            // 热键注册在 SettingsChanged 处理器里同步执行，故此时读到的已是最新结果
            UpdateHotkeyStatusHint();
        }

        /// <summary>
        /// 显示 / 隐藏热键注册失败的内联提示（#18）。
        /// 旧实现只写日志，用户在设置里看到按钮文字已变，却不知道组合其实没生效。
        /// </summary>
        private void UpdateHotkeyStatusHint()
        {
            string? error = null;
            try { error = HotkeyStatusProvider?.Invoke(); }
            catch { /* 宿主未注入或读取失败时按「无错误」处理 */ }

            bool hasError = !string.IsNullOrEmpty(error);
            HotkeyErrorTip.Text = hasError ? error! : string.Empty;
            HotkeyErrorTip.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void SaveAndNotify()
        {
            if (_suppressEvents) return;
            // async void：异常无法被调用方捕获，会直接冒到 Dispatcher，故自带 try-catch
            try
            {
                await _configService.SaveAppConfigAsync(_config);
                NotifyLive();
            }
            catch (Exception ex)
            {
                _logger.Error("保存设置失败", ex);
            }
        }

        private void OpenLogBtn_Click(object sender, RoutedEventArgs e)
        {
            _logger.OpenLogFolder();
        }

        private void ClearCacheBtn_Click(object sender, RoutedEventArgs e)
        {
            if (ConfirmDialog.Show("确认清空", "确定要清空所有图标缓存吗？\n下次打开页面时会重新扫描。"))
            {
                _iconCache.ClearAllCache();
                _logger.Action(LogCategory.Settings, "清空所有图标缓存");
                ConfirmDialog.Show("完成", "缓存已清空", showCancel: false);
            }
        }

        /// <summary>
        /// 检查更新：用系统默认浏览器打开项目主页（GitHub Releases 页）。
        /// 注意：.NET Core 下打开 URL 必须 UseShellExecute=true，否则会抛 Win32Exception。
        /// </summary>
        private void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                const string repoUrl = "https://github.com/ClHero/NiceDockCad";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = repoUrl,
                    UseShellExecute = true
                });
                _logger.Action(LogCategory.Settings,
                    $"点击检查更新｜当前版本={AppInfo.Version}｜打开 {repoUrl}");
            }
            catch (Exception ex)
            {
                _logger.Error("打开项目主页失败", ex);
                ConfirmDialog.Show("错误", $"打开项目主页失败：{ex.Message}", showCancel: false);
            }
        }

        /// <summary>
        /// 提交反馈：用系统默认浏览器打开腾讯问卷，并利用问卷 URL 参数预填
        /// q5=程序版本、q6=系统版本（版本不写死，动态读取程序集版本）。
        /// 问卷内的「返回官网」/提交后跳转等链接由浏览器自身以新标签/新窗口处理，应用内不干预。
        /// </summary>
        private void FeedbackBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string version = AppInfo.Version;
                string osVer = Environment.OSVersion.VersionString;
                // q5 是“程序版本”，q6 是“系统版本”
                string url = $"https://wj.qq.com/s2/27551193/685u/?q5={Uri.EscapeDataString(version)}&q6={Uri.EscapeDataString(osVer)}";
                // UseShellExecute=true：.NET Core 下打开 URL 必须显式指定，否则会抛异常
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                _logger.Action(LogCategory.Settings, $"打开反馈问卷｜程序版本={version}，系统版本={osVer}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SettingsDialog] 打开反馈问卷失败：{ex.Message}");
                ConfirmDialog.Show("错误", $"打开反馈问卷失败：{ex.Message}", showCancel: false);
            }
        }

        // ★ 版本号读取已统一到 Core/Helpers/AppInfo.Version（csproj 的 <Version> 是唯一来源），
        //   设置界面 / 反馈问卷 q5 / 启动日志三处显示一致，无需各自维护。

        // ==================== 打赏 ====================

        /// <summary>当前打赏渠道：wx=微信赞赏，zp=支付宝赏饭</summary>
        private string _payChannel = "wx";
        /// <summary>当前打赏金额（如 6.6 / 8.8 / 66）</summary>
        private string _payAmount = "6.6";

        /// <summary>
        /// 根据当前渠道与金额加载对应二维码图片。
        /// 图片命名规则：Resources/PayImg/{渠道}_{金额}_c.png（wx=微信，zp=支付宝）。
        /// </summary>
        private void UpdatePayQr()
        {
            try
            {
                string path = $"Resources/PayImg/{_payChannel}_{_payAmount}_c.png";
                var source = IconHelper.LoadBitmapSource(path);
                if (source != null)
                {
                    if (source.CanFreeze && !source.IsFrozen)
                        source.Freeze();
                    PayQrImage.Source = source;
                    PayQrImage.ToolTip = $"{(_payChannel == "wx" ? "微信赞赏" : "支付宝赏饭")} {_payAmount} 元";
                }
                else
                {
                    PayQrImage.Source = null;
                    ConfirmDialog.Show("提示", $"未找到打赏二维码图片：{path}", showCancel: false);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SettingsDialog] 打赏二维码加载失败：{ex.Message}");
                PayQrImage.Source = null;
            }
        }

        /// <summary>切换打赏渠道（微信 / 支付宝），刷新对应二维码</summary>
        private void PayChannel_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string channel &&
                (channel == "wx" || channel == "zp"))
            {
                _payChannel = channel;
                UpdatePayQr();
                _logger.Action(LogCategory.Settings,
                    $"切换打赏渠道｜{(_payChannel == "wx" ? "微信赞赏" : "支付宝赏饭")}，金额={_payAmount}元");
            }
        }

        /// <summary>切换打赏金额，刷新对应二维码</summary>
        private void PayAmount_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string amount)
            {
                _payAmount = amount;
                UpdatePayQr();
                _logger.Action(LogCategory.Settings,
                    $"切换打赏金额｜{(_payChannel == "wx" ? "微信赞赏" : "支付宝赏饭")}，金额={_payAmount}元");
            }
        }

        private void ExportConfigBtn_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                FileName = $"NiceDockCad_backup_{DateTime.Now:yyyyMMdd}.zip",
                Filter = "配置备份 (*.zip)|*.zip"
            };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var configDir = _configService.GetConfigFolderPath();
                    if (System.IO.Directory.Exists(configDir))
                    {
                        System.IO.Compression.ZipFile.CreateFromDirectory(configDir, dialog.FileName);
                        _logger.Action(LogCategory.Config, $"导出配置备份：{dialog.FileName}");
                        ConfirmDialog.Show("完成", "配置已导出", showCancel: false);
                    }
                }
                catch (Exception ex)
                {
                    ConfirmDialog.Show("错误", $"导出失败：{ex.Message}", showCancel: false);
                }
            }
        }

        private void ImportConfigBtn_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "配置备份 (*.zip)|*.zip" };
            if (dialog.ShowDialog() == true)
            {
                var result = ConfirmDialog.Show("确认导入", "导入将覆盖当前所有配置，确定继续吗？");
                if (result)
                {
                    try
                    {
                        var configDir = _configService.GetConfigFolderPath();
                        if (System.IO.Directory.Exists(configDir))
                            System.IO.Directory.Delete(configDir, true);

                        System.IO.Compression.ZipFile.ExtractToDirectory(dialog.FileName, configDir);
                        _logger.Action(LogCategory.Config, $"导入配置备份：{dialog.FileName}");
                        ConfirmDialog.Show("完成", "配置已导入，请重启程序生效", showCancel: false);
                    }
                    catch (Exception ex)
                    {
                        ConfirmDialog.Show("错误", $"导入失败：{ex.Message}", showCancel: false);
                    }
                }
            }
        }

        private async void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            // 「确定」：改动在编辑时已实时写盘，这里只补齐防抖定时器尚未落盘的最后一次。
            // 用 await 而非 GetAwaiter().GetResult()——后者会在 UI 同步上下文上阻塞，有死锁风险。
            // async void 事件处理器自带 try-catch，异常不得冒到 Dispatcher。
            try
            {
                if (_saveDebounceTimer.IsEnabled)
                {
                    _saveDebounceTimer.Stop();
                    await _configService.SaveAppConfigAsync(_config);
                }
                _live.ApplySettingsFrom(_config);
            }
            catch (Exception ex)
            {
                _logger.Error("关闭设置时保存配置失败", ex);
            }
            Close();
        }

        /// <summary>
        /// 「取消」（#18）：把打开对话框瞬间的快照写回草稿、主实例与磁盘，并通知主界面重应用外观。
        /// <para>
        /// 旧实现边改边即时写盘且没有任何回滚入口，误触开关只能手动一项项改回。
        /// 这里只回滚「设置管辖字段」，页面顺序、窗口位置、布局方向等运行时状态不受影响。
        /// 开机自启是注册表副作用，配置回滚的同时必须同步 Registry，避免勾选框与系统状态不一致。
        /// </para>
        /// </summary>
        private async void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            // ★ 什么都没改就直接关：无需回滚、无需写盘，更不能广播 SettingsChanged ——
            //   广播会让主窗口全量重建（销毁全部 IconPage 实例 + 重建页面按钮），
            //   既是无谓开销，也会让图标页丢掉已加载状态。
            if (!_settingsDirty)
            {
                _saveDebounceTimer.Stop();
                _logger.Action(LogCategory.Settings, "取消设置：本次未做任何改动");
                Close();
                return;
            }

            try
            {
                _saveDebounceTimer.Stop();
                _suppressEvents = true;   // 阻止回滚过程中的 UI 回填再次触发保存
                _config.ApplySettingsFrom(_snapshot);
                _live.ApplySettingsFrom(_snapshot);
                SyncUIFromDraft();

                try { NiceDockCad.Core.Helpers.AutoStartHelper.SyncRegistryWithConfig(_snapshot.AutoStart); }
                catch (Exception ex) { _logger.Error("取消设置时同步开机自启失败", ex); }

                // 写 _live 而非草稿：它包含最新的运行时状态（页面顺序 / 窗口位置等）
                await _configService.SaveAppConfigAsync(_live);
                SettingsChanged?.Invoke();
                _logger.Action(LogCategory.Settings, "取消设置：已回滚本次全部改动");
            }
            catch (Exception ex)
            {
                _logger.Error("取消设置并回滚配置失败", ex);
            }
            finally
            {
                _suppressEvents = false;
            }
            Close();
        }

        /// <summary>
        /// 「恢复默认设置」（#18）：只把本页可设置的选项恢复为出厂值，
        /// 页面列表、窗口位置、布局方向、锁定状态一律保留（见 AppConfig.ResetSettingsToDefaults）。
        /// </summary>
        private void ResetDefaultsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmDialog.Show("恢复默认设置",
                    "将把本页所有选项恢复为出厂默认值（页面列表、窗口位置与布局方向不变）。\n\n确定继续吗？"))
                return;

            try
            {
                _saveDebounceTimer.Stop();
                _config.ResetSettingsToDefaults();
                // 开机自启是注册表副作用，需同步；其余外观 / 热键 / 置顶由 NotifyLive 重应用
                NiceDockCad.Core.Helpers.AutoStartHelper.SyncRegistryWithConfig(_config.AutoStart);
                SyncUIFromDraft();
                SaveAndNotify();
                _logger.Action(LogCategory.Settings, "恢复默认设置（保留页面列表与窗口位置）");
            }
            catch (Exception ex)
            {
                _logger.Error("恢复默认设置失败", ex);
                ConfirmDialog.Show("错误", $"恢复默认设置失败：{ex.Message}", showCancel: false);
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            // 窗口关闭时停止定时器
            _saveDebounceTimer.Stop();
            base.OnClosed(e);
        }
    }
}
