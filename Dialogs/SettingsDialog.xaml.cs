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

namespace NiceDockCad.Dialogs
{
    public partial class SettingsDialog : Window
    {
        private readonly AppConfig _config;
        private readonly IConfigService _configService;
        private readonly IconCacheService _iconCache;
        private readonly LoggerService _logger;

        /// <summary>
        /// 防抖保存定时器（滑块等高频操作时延迟写入文件，避免IO冲突）
        /// </summary>
        private readonly DispatcherTimer _saveDebounceTimer;

        public event Action? SettingsChanged;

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

            ShowAddButtonCheck.Checked += (_, _) => { _config.ShowAddButton = true; SaveAndNotify(); };
            ShowAddButtonCheck.Unchecked += (_, _) => { _config.ShowAddButton = false; SaveAndNotify(); };

            AutoStartCheck.Checked += (_, _) => ApplyAutoStart(true);
            AutoStartCheck.Unchecked += (_, _) => ApplyAutoStart(false);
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

            _selectedSkin = skin;
            _config.ActiveSkinId = skin.Id;
            SaveAndNotify();

            // 刷新选中状态
            LoadSkinList();
        }
        #endregion

        private void SaveScale(double scale)
        {
            _config.IconScale = scale;
            SaveAndNotify();
        }

        private void SaveButtonSize(ButtonSize size)
        {
            _config.PageButtonSize = size;
            SaveAndNotify();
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
