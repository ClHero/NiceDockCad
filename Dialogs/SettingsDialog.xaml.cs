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
        private readonly AppConfig _config;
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
            _config = config;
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
                    _logger.Action(LogCategory.Settings,
                        $"设置透明度｜主窗口={_config.MainWindowOpacity:P0}，弹窗={_config.PopupOpacity:P0}");
                }
                catch (Exception ex)
                {
                    _logger.Error("防抖保存设置失败", ex);
                }
            };

            LoadSettings();
            LoadSkinList();

            // 打赏选项卡默认隐藏（TabControl 自动跳过 Collapsed 的 TabItem）；
            // 仅当调用方显式请求（如后续业务触发）时才显示并定位到该选项卡。
            RewardTab.Visibility = Visibility.Collapsed;
            if (openRewardTab)
                ShowRewardTab();

            // ★ 与 AddPageDialog 一致：窗口首次绘制前同步居中到主窗口所在屏幕工作区中央，
            //    用 SourceInitialized + 同步定位，消除 CenterWindow 异步导致的左上角闪现。
            SourceInitialized += (s, e) => IconDialogHelper.CenterOnOwnerMonitorImmediate(this);
        }

        /// <summary>
        /// 显示默认隐藏的「打赏」选项卡，并切换到该选项卡。
        /// 供将来通过代码触发打赏场景（如特定菜单项 / 条件判断）调用。
        /// 也可在已打开的对话框实例上调用，使其即时显示打赏选项卡。
        /// </summary>
        public void ShowRewardTab()
        {
            RewardTab.Visibility = Visibility.Visible;
            SettingsTabs.SelectedItem = RewardTab;
        }

        private void LoadSettings()
        {
            // 缩放
            switch (_config.IconScale)
            {
                case 1.0: Scale1.IsChecked = true; break;
                case 1.5: Scale15.IsChecked = true; break;
                case 2.0: Scale2.IsChecked = true; break;
            }

            // 页面按钮大小
            switch (_config.PageButtonSize)
            {
                case ButtonSize.Small: BtnSizeSmall.IsChecked = true; break;
                case ButtonSize.Medium: BtnSizeMedium.IsChecked = true; break;
                case ButtonSize.Large: BtnSizeLarge.IsChecked = true; break;
            }

            ShowAddButtonCheck.IsChecked = _config.ShowAddButton;
            ShowLogoCheck.IsChecked = _config.ShowLogo;

            // 全局热键：按钮初始显示当前组合
            HotkeyRebindBtn.Content = HotkeyHelper.ToDisplayString(_config.HotkeyMainToggle);

            // 开机自启（默认未勾选；从配置读取持久化状态）
            AutoStartCheck.IsChecked = _config.AutoStart;

            // 透明度滑块初始化
            MainOpacitySlider.Value = _config.MainWindowOpacity;
            PopupOpacitySlider.Value = _config.PopupOpacity;
            UpdateOpacityDisplay();

            // ===== 主题模式（浅色 / 深色 / 跟随系统 —— 与上方皮肤互斥的一组单选）=====
            // 先赋值再订阅：避免 Load 阶段 Checked 触发一次无谓的保存。
            // 皮肤启用时三个单选都不选（皮肤卡片高亮代表当前外观）；主题模式启用时才勾选对应项。
            if (!_config.SkinThemeEnabled)
            {
                switch (_config.CurrentTheme)
                {
                    case AppTheme.Dark: ThemeDarkRadio.IsChecked = true; break;
                    case AppTheme.System: ThemeSystemRadio.IsChecked = true; break;
                    default: ThemeLightRadio.IsChecked = true; break;
                }
            }
            UpdateThemeModeHint();

            ThemeLightRadio.Checked += (_, _) => SaveThemeMode(AppTheme.Light);
            ThemeDarkRadio.Checked += (_, _) => SaveThemeMode(AppTheme.Dark);
            ThemeSystemRadio.Checked += (_, _) => SaveThemeMode(AppTheme.System);

            // ===== 亚克力效果 =====
            // 说明文字只在系统不支持时出现（正常情况一行勾选框，不占空间）
            AcrylicCheck.IsChecked = _config.AcrylicEnabled;
            AcrylicCheck.IsEnabled = AcrylicService.IsSupported;
            if (!AcrylicService.IsSupported)
            {
                AcrylicHint.Text = $"{AcrylicService.SupportSummary}。已自动退回实色背景。";
                AcrylicHint.Visibility = Visibility.Visible;
            }

            AcrylicCheck.Checked += (_, _) => SaveAcrylic(true);
            AcrylicCheck.Unchecked += (_, _) => SaveAcrylic(false);

            Scale1.Checked += (_, _) => SaveScale(1.0);
            Scale15.Checked += (_, _) => SaveScale(1.5);
            Scale2.Checked += (_, _) => SaveScale(2.0);

            BtnSizeSmall.Checked += (_, _) => SaveButtonSize(ButtonSize.Small);
            BtnSizeMedium.Checked += (_, _) => SaveButtonSize(ButtonSize.Medium);
            BtnSizeLarge.Checked += (_, _) => SaveButtonSize(ButtonSize.Large);

            ShowAddButtonCheck.Checked += (_, _) => { _config.ShowAddButton = true; SaveAndNotify(); _logger.Action(LogCategory.Settings, "显示新增页面按钮：开"); };
            ShowAddButtonCheck.Unchecked += (_, _) => { _config.ShowAddButton = false; SaveAndNotify(); _logger.Action(LogCategory.Settings, "显示新增页面按钮：关"); };

            // 显示 Logo：勾选即显示，与"显示新增页面 + 按钮"同为"勾选显示"语义，即时保存并通知主界面重建
            ShowLogoCheck.Checked += (_, _) => { _config.ShowLogo = true; SaveAndNotify(); _logger.Action(LogCategory.Settings, "显示Logo：开"); };
            ShowLogoCheck.Unchecked += (_, _) => { _config.ShowLogo = false; SaveAndNotify(); _logger.Action(LogCategory.Settings, "显示Logo：关"); };

            AutoStartCheck.Checked += (_, _) => ApplyAutoStart(true);
            AutoStartCheck.Unchecked += (_, _) => ApplyAutoStart(false);

            // ===== 多显示器支持 =====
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

            // 下拉框仅在“多屏支持关闭”时可用：开启时为自由跨屏，无需选屏
            ScreenCombo.IsEnabled = multiScreen && !_config.MultiMonitorEnabled;

            MultiMonitorCheck.Checked += (_, _) =>
            {
                _config.MultiMonitorEnabled = true;
                ScreenCombo.IsEnabled = false;
                SaveAndNotify();
                _logger.Action(LogCategory.Settings, "多显示器支持：开（主界面可在主副屏间移动）");
            };
            MultiMonitorCheck.Unchecked += (_, _) =>
            {
                _config.MultiMonitorEnabled = false;
                ScreenCombo.IsEnabled = true;
                // 若尚未选定屏幕，默认落到主显示器
                if (string.IsNullOrEmpty(_config.PreferredScreenDeviceName))
                {
                    var primary = _monitor.Primary;
                    _config.PreferredScreenDeviceName = primary.DeviceName;
                    SyncScreenComboSelection(primary.DeviceName);
                }
                SaveAndNotify();
                _logger.Action(LogCategory.Settings, "多显示器支持：关（主界面锁定在所选屏幕）");
            };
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
            if (_suppressScreenChange) return;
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
            // 防止初始化时触发
            if (!IsLoaded) return;

            UpdateOpacityDisplay();
            _config.MainWindowOpacity = MainOpacitySlider.Value;
            _config.PopupOpacity = PopupOpacitySlider.Value;

            // 立即通知UI更新预览（不写文件）
            SettingsChanged?.Invoke();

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

        private void LoadSkinList()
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
            LoadSkinList();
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
            if (!_config.SkinThemeEnabled && _config.CurrentTheme == theme) return;

            _config.CurrentTheme = theme;
            _config.SkinThemeEnabled = false;   // 退出皮肤配色
            UpdateThemeModeHint();
            LoadSkinList();                      // 清除皮肤卡片高亮（IsSelected 依赖 SkinThemeEnabled）
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"切换主题模式：{ThemeName(theme)}");
        }

        /// <summary>保存亚克力开关并通知主界面立即生效（开启/关闭都不需要重启）。</summary>
        private void SaveAcrylic(bool enabled)
        {
            if (_config.AcrylicEnabled == enabled) return;

            _config.AcrylicEnabled = enabled;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"亚克力毛玻璃：{(enabled ? "开" : "关")}");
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
            _config.IconScale = scale;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"设置图标缩放={scale}x");
        }

        private void SaveButtonSize(ButtonSize size)
        {
            _config.PageButtonSize = size;
            SaveAndNotify();
            _logger.Action(LogCategory.Settings, $"设置页面按钮大小={size}");
        }

        private async void SaveAndNotify()
        {
            // async void：异常无法被调用方捕获，会直接冒到 Dispatcher，故自带 try-catch
            try
            {
                await _configService.SaveAppConfigAsync(_config);
                SettingsChanged?.Invoke();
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
            // 关闭前：如果防抖定时器还有待保存内容，立即停止定时器并保存。
            // 用 await 而非 GetAwaiter().GetResult()——后者会在 UI 同步上下文上阻塞，有死锁风险。
            if (_saveDebounceTimer.IsEnabled)
            {
                _saveDebounceTimer.Stop();
                try
                {
                    await _configService.SaveAppConfigAsync(_config);
                }
                catch (Exception ex)
                {
                    _logger.Error("关闭设置时保存配置失败", ex);
                }
            }
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            // 窗口关闭时停止定时器
            _saveDebounceTimer.Stop();
            base.OnClosed(e);
        }
    }
}
