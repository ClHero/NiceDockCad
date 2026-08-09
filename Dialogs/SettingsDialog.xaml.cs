using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Help;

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
            IconCacheService iconCache, LoggerService logger)
        {
            InitializeComponent();
            _config = config;
            _configService = configService;
            _iconCache = iconCache;
            _logger = logger;

            // 初始化防抖定时器：350ms后保存，避免滑块高频触发导致文件锁冲突
            _saveDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _saveDebounceTimer.Tick += async (s, e) =>
            {
                _saveDebounceTimer.Stop();
                await _configService.SaveAppConfigAsync(_config);
                _logger.Action(LogCategory.Settings,
                    $"设置透明度｜主窗口={_config.MainWindowOpacity:P0}，弹窗={_config.PopupOpacity:P0}");
            };

            LoadSettings();
            LoadSkinList();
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
                MessageBox.Show(
                    enable ? "启用开机自启失败，请检查注册表权限后重试。"
                           : "取消开机自启失败，请检查注册表权限后重试。",
                    "开机自启", MessageBoxButton.OK, MessageBoxImage.Warning);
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

            // 使用显式 ViewModel，确保 Id/Name/IsSelected/Preview 绑定稳定
            var items = SkinCatalog.BuiltInSkins.Select(skin => new SkinItemViewModel
            {
                Id = skin.Id,
                Name = skin.Name,
                IsSelected = skin.Id == _selectedSkin.Id,
                Preview = LoadSkinPreview(skin.LogoRelativePath)
            }).ToList();

            SkinList.ItemsSource = items;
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
            if (skin.Id == _selectedSkin?.Id) return; // 已选中，不重复操作

            string oldSkinName = _selectedSkin?.Name ?? "(未知)";
            _selectedSkin = skin;
            _config.ActiveSkinId = skin.Id;
            SaveAndNotify();
            _logger.Action(LogCategory.Skin, $"切换主题：{oldSkinName} → {skin.Name}");

            // 刷新选中状态
            LoadSkinList();
        }
        #endregion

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
            await _configService.SaveAppConfigAsync(_config);
            SettingsChanged?.Invoke();
        }

        private void OpenLogBtn_Click(object sender, RoutedEventArgs e)
        {
            _logger.OpenLogFolder();
        }

        private void ClearCacheBtn_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show("确定要清空所有图标缓存吗？\n下次打开页面时会重新扫描。",
                "确认清空", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (result == MessageBoxResult.OK)
            {
                _iconCache.ClearAllCache();
                _logger.Action(LogCategory.Settings, "清空所有图标缓存");
                MessageBox.Show("缓存已清空", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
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
                        MessageBox.Show("配置已导出", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ImportConfigBtn_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "配置备份 (*.zip)|*.zip" };
            if (dialog.ShowDialog() == true)
            {
                var result = MessageBox.Show("导入将覆盖当前所有配置，确定继续吗？",
                    "确认导入", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                if (result == MessageBoxResult.OK)
                {
                    try
                    {
                        var configDir = _configService.GetConfigFolderPath();
                        if (System.IO.Directory.Exists(configDir))
                            System.IO.Directory.Delete(configDir, true);

                        System.IO.Compression.ZipFile.ExtractToDirectory(dialog.FileName, configDir);
                        _logger.Action(LogCategory.Config, $"导入配置备份：{dialog.FileName}");
                        MessageBox.Show("配置已导入，请重启程序生效", "完成", 
                            MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"导入失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            // 关闭前：如果防抖定时器还有待保存内容，立即停止定时器并同步保存
            if (_saveDebounceTimer.IsEnabled)
            {
                _saveDebounceTimer.Stop();
                try
                {
                    _configService.SaveAppConfigAsync(_config).GetAwaiter().GetResult();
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
