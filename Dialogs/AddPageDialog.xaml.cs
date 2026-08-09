// 新增文件：Dialogs/AddPageDialog.xaml.cs
using Microsoft.Win32;
using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace NiceDockCad.Dialogs
{
    public partial class AddPageDialog : Window
    {
        private readonly PageManagerService _pageManager = new(new JsonConfigService());
        private readonly IconSelectionState _iconState = new();
        private bool _isConfirmed; // 标记是否点击确认

        public AddPageDialog()
        {
            InitializeComponent();
            _pageManager = new PageManagerService(new JsonConfigService());

            IconDialogHelper.LoadBuiltinIcons(BuiltinIconsPanel, BtnGrey, BtnBlue, BtnRed, BuiltinIcon_Click);
            IconDialogHelper.LoadExternalIcons(BuiltinIconsPanel, ExternalSavedIcon_Click);
            UpdatePreview();
            Loaded += Dialog_Loaded;
            this.Loaded += (s, e) =>
            {
                // 多显示器：按宿主窗口（主界面）所在屏幕的工作区约束尺寸与边界，
                // 用 SystemParameters.WorkArea 会在主界面位于副屏时错误地按主屏计算。
                var workArea = MonitorService.Default.GetWorkAreaForWindow(
                    this.Owner ?? Application.Current?.MainWindow);
                this.MaxHeight = workArea.Height * 0.85;
                this.MaxWidth = workArea.Width * 0.9;
                if (this.Left + this.Width > workArea.Right)
                    this.Left = workArea.Right - this.Width;
                if (this.Top + this.Height > workArea.Bottom)
                    this.Top = workArea.Bottom - this.Height;
            };
        }
        private void Dialog_Loaded(object sender, RoutedEventArgs e)
        {
            IconDialogHelper.CenterWindow(this);
        }
        #region 图标选择逻辑
        /// <summary>
        /// 点击已保存的外部图标（Icons 目录下的图片）：直接使用，不走裁剪流程
        /// </summary>
        private void ExternalSavedIcon_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string iconPath)
                IconDialogHelper.HandleExternalSavedIconClick(_iconState, btn, iconPath,
                    BtnReCrop, BtnDeleteExternal, UpdatePreview, nameof(AddPageDialog));
        }

        private void BtnDeleteExternal_Click(object sender, RoutedEventArgs e)
        {
            IconDialogHelper.HandleDeleteExternalIcon(_iconState, BuiltinIconsPanel,
                _pageManager, BtnReCrop, BtnDeleteExternal, UpdatePreview, nameof(AddPageDialog));
        }

        #region 预览更新逻辑（完全匹配需求）
        private void UpdatePreview()
        {
            // 更新标题预览
            PreviewTitle.Text = string.IsNullOrEmpty(InputTitle.Text) ? "（空标题）" : InputTitle.Text;
            // 更新图标预览（使用 IconHelper 统一加载，与 EditPageDialog 保持一致）
            try
            {
                if (_iconState.CachedCroppedImage != null)
                {
                    PreviewIcon.Source = _iconState.CachedCroppedImage;
                }
                else
                {
                    var iconBitmap = IconHelper.LoadBitmapSource(_iconState.SelectedIconPath);
                    if (iconBitmap != null)
                    {
                        if (iconBitmap.CanFreeze && !iconBitmap.IsFrozen)
                            iconBitmap.Freeze();
                        PreviewIcon.Source = iconBitmap;
                    }
                    else
                    {
                        PreviewIcon.Source = null;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AddPageDialog] 图标预览失败：{ex.Message}");
                PreviewIcon.Source = null;
            }
            // 更新文件夹预览
            PreviewFolder.Text = string.IsNullOrEmpty(InputFolder.Text) ? "（空文件夹）" : InputFolder.Text;
        }
        #endregion

        #region 标题输入逻辑（完全匹配需求：最多4个汉字、可为空）
        private void InputTitle_TextChanged(object sender, RoutedEventArgs e)
        {
            // 使用 PageValidator 统一校验（复用公共模块）
            if (PageValidator.ValidateTitle(InputTitle.Text, out string error))
            {
                TitleError.Visibility = Visibility.Collapsed;
            }
            else
            {
                TitleError.Text = error;
                TitleError.Visibility = Visibility.Visible;
                Debug.WriteLine($"[AddPageDialog] 标题校验失败：{error}");
            }
            UpdatePreview();
        }
        #endregion
        #region 图标选择逻辑（完全匹配需求：3个内置+1个外部）
        // 内置图标点击
        private void BuiltinIcon_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string iconPath)
                IconDialogHelper.HandleBuiltinIconClick(_iconState, btn, iconPath,
                    BtnReCrop, BtnDeleteExternal, UpdatePreview, nameof(AddPageDialog));
        }

        private void ExternalIcon_Click(object sender, RoutedEventArgs e)
        {
            IconDialogHelper.HandleExternalIconImport(_iconState,
                BtnReCrop, BtnDeleteExternal, UpdatePreview, nameof(AddPageDialog));
        }

        private void BtnReCrop_Click(object sender, RoutedEventArgs e)
        {
            IconDialogHelper.HandleReCrop(_iconState, BtnReCrop, UpdatePreview, nameof(AddPageDialog));
        }
        #endregion

        #region 文件夹路径逻辑（完全匹配需求：手动输入/系统选择、存在校验、可为空）
        private void InputFolder_TextChanged(object sender, RoutedEventArgs e)
        {
            // 使用 PageValidator 统一校验格式
            if (string.IsNullOrEmpty(InputFolder.Text))
            {
                FolderError.Visibility = Visibility.Collapsed;
            }
            else if (!PageValidator.ValidateFolderPath(InputFolder.Text, out string pathError))
            {
                FolderError.Text = pathError;
                FolderError.Visibility = Visibility.Visible;
            }
            else if (!Directory.Exists(InputFolder.Text))
            {
                FolderError.Text = "文件夹不存在";
                FolderError.Visibility = Visibility.Visible;
                Debug.WriteLine($"[AddPageDialog] 文件夹校验失败：{InputFolder.Text}不存在");
            }
            else
            {
                FolderError.Visibility = Visibility.Collapsed;
            }
            UpdatePreview();
        }

        private void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderDialog dialog = new()
            {
                Title = "选择图标文件夹"
            };

            if (dialog.ShowDialog() == true)
            {
                InputFolder.Text = dialog.FolderName;
                // InputFolder_TextChanged 会自动触发校验和预览更新
            }
        }

        #endregion

        #region 操作按钮逻辑（完全匹配需求：防错、取消删临时图、确认保存）
        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            //// 取消时删除临时复制的外部图标
            //if (!string.IsNullOrEmpty(_tempExternalIconPath) && File.Exists(_tempExternalIconPath))
            //{
            //    try
            //    {
            //        File.Delete(_tempExternalIconPath);
            //        Debug.WriteLine($"[AddPageDialog] 取消操作，删除临时图标：{_tempExternalIconPath}");
            //    }
            //    catch (Exception ex)
            //    {
            //        Debug.WriteLine($"[AddPageDialog] 删除临时图标失败：{ex.Message}");
            //    }
            //}

            _isConfirmed = false;
            // 取消时清除裁剪缓存
            _iconState.CachedOriginalImage = null;
            _iconState.CachedCroppedImage = null;
            Debug.WriteLine("[AddPageDialog] 对话框已取消关闭");
            Close();
        }

        private async void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            // 校验1：标题汉字数量（使用 PageValidator 统一校验）
            if (!PageValidator.ValidateTitle(InputTitle.Text, out string titleError))
            {
                TitleError.Text = titleError;
                TitleError.Visibility = Visibility.Visible;
                Debug.WriteLine("[AddPageDialog] 确认失败：标题超限");
                return;
            }

            // 校验2：文件夹路径存在（非空时校验）
            if (!string.IsNullOrEmpty(InputFolder.Text) && !Directory.Exists(InputFolder.Text))
            {
                FolderError.Text = "文件夹不存在";
                FolderError.Visibility = Visibility.Visible;
                Debug.WriteLine("[AddPageDialog] 确认失败：文件夹不存在");
                return;
            }

            try
            {
                // 生成唯一页面ID
                string pageId = $"page_{Guid.NewGuid():N}";
                Debug.WriteLine($"[AddPageDialog] 生成页面ID：{pageId}");

                // 创建页面元数据
                PageMeta meta = new()
                {
                    Id = pageId,
                    Title = InputTitle.Text,
                    ButtonIconPath = _iconState.SelectedIconPath.TrimStart('/', '\\'),
                    FolderPath = InputFolder.Text,
                    CacheFilePath = $"page_{pageId}_cache.bin"
                };
                await _pageManager.CreatePageAsync(meta, _iconState.SelectedIconPath, _iconState.IsUsingBuiltinIcon, _iconState.CachedCroppedImage);

                // 确认后清除裁剪缓存
                _iconState.CachedOriginalImage = null;
                _iconState.CachedCroppedImage = null;

                _isConfirmed = true;
                DialogResult = true;
                Debug.WriteLine("[AddPageDialog] 对话框已确认关闭");
                Close();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AddPageDialog] 保存失败：{ex.Message}");
                MessageBox.Show($"保存失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // 对外暴露是否确认的状态
        public bool IsConfirmed => _isConfirmed;
        #endregion
    }
}
#endregion