using Microsoft.Win32;
using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace NiceDockCad.Dialogs
{
    public partial class EditPageDialog : Window
    {
        private readonly IPageManagerService _pageManager;
        private readonly PageMeta _originalMeta;
        private readonly IconSelectionState _iconState = new();
        public bool IsConfirmed { get; private set; } = false;
        public PageMeta? UpdatedPage { get; private set; }
        /// <summary>
        /// 接收待编辑的PageMeta，符合数据传递要求
        /// </summary>
        public EditPageDialog(PageMeta pageMeta)
        {
            InitializeComponent();
            _originalMeta = pageMeta;
            _pageManager = new PageManagerService(new JsonConfigService());
            _iconState.SelectedIconPath = pageMeta.ButtonIconPath;
            // 首次绘制前同步居中到主界面所在屏幕工作区中央（与 AddPageDialog 一致，避免左上角闪现）
            SourceInitialized += (s, e) => IconDialogHelper.CenterOnOwnerMonitorImmediate(this);
            // 初始化表单值为现有PageMeta的内容
            InputTitle.Text = pageMeta.Title;
            InputFolder.Text = pageMeta.FolderPath;
            IconDialogHelper.LoadBuiltinIcons(BuiltinIconsPanel, BuiltinIcon_Click);
            IconDialogHelper.LoadExternalIcons(BuiltinIconsPanel, ExternalSavedIcon_Click);
            UpdatePreview();
        }
        #region 复用AddPageDialog的现有逻辑（无修改，仅适配编辑场景）
        /// <summary>
        /// 点击已保存的外部图标（Icons 目录下的图片）：直接使用，不走裁剪流程
        /// </summary>
        private void ExternalSavedIcon_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string iconPath)
                IconDialogHelper.HandleExternalSavedIconClick(_iconState, btn, iconPath,
                    BtnReCrop, BtnDeleteExternal, UpdatePreview, nameof(EditPageDialog));
        }

        private void BtnDeleteExternal_Click(object sender, RoutedEventArgs e)
        {
            IconDialogHelper.HandleDeleteExternalIcon(_iconState, BuiltinIconsPanel,
                _pageManager, BtnReCrop, BtnDeleteExternal, UpdatePreview, nameof(EditPageDialog));
        }

        private void BuiltinIcon_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string iconPath)
                IconDialogHelper.HandleBuiltinIconClick(_iconState, btn, iconPath,
                    BtnReCrop, BtnDeleteExternal, UpdatePreview, nameof(EditPageDialog));
        }

        private void ExternalIcon_Click(object sender, RoutedEventArgs e)
        {
            IconDialogHelper.HandleExternalIconImport(_iconState,
                BtnReCrop, BtnDeleteExternal, UpdatePreview, nameof(EditPageDialog));
        }

        private void BtnReCrop_Click(object sender, RoutedEventArgs e)
        {
            IconDialogHelper.HandleReCrop(_iconState, BtnReCrop, UpdatePreview, nameof(EditPageDialog));
        }

        private void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderDialog dialog = new() { Title = "选择图标文件夹" };
            if (dialog.ShowDialog() == true)
                InputFolder.Text = dialog.FolderName;
        }

        private void InputTitle_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (PageValidator.ValidateTitle(InputTitle.Text, out string error))
            {
                TitleError.Visibility = Visibility.Collapsed;
                PreviewTitle.Text = TitlePreviewText(InputTitle.Text);
            }
            else
            {
                TitleError.Text = error;
                TitleError.Visibility = Visibility.Visible;
                PreviewTitle.Text = "标题无效";
            }
        }

        private void InputFolder_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (PageValidator.ValidateFolderPath(InputFolder.Text, out string error))
            {
                FolderError.Visibility = Visibility.Collapsed;
                PreviewFolder.Text = FolderPreviewText(InputFolder.Text);
            }
            else
            {
                FolderError.Text = error;
                FolderError.Visibility = Visibility.Visible;
                PreviewFolder.Text = "路径无效";
            }
        }

        private void UpdatePreview()
        {
            // 优先显示裁剪后的外部图片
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
            PreviewTitle.Text = TitlePreviewText(InputTitle.Text);
            PreviewFolder.Text = FolderPreviewText(InputFolder.Text);
        }

        /// <summary>
        /// 预览文本占位：与「新建页面」用同一套文案。
        /// 标题为空是常态（很多页面只挑了图标），空着会让预览卡第一行整条空白，看着像没渲染出来。
        /// </summary>
        private static string TitlePreviewText(string? title)
            => string.IsNullOrEmpty(title) ? "（空标题）" : title;

        private static string FolderPreviewText(string? folder)
            => string.IsNullOrEmpty(folder) ? "（空文件夹）" : folder;
        #endregion

        private async void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            // 复用PageValidator校验逻辑
            if (!PageValidator.ValidateTitle(InputTitle.Text, out string titleError))
            {
                TitleError.Text = titleError;
                TitleError.Visibility = Visibility.Visible;
                return;
            }

            if (!PageValidator.ValidateFolderPath(InputFolder.Text, out string folderError))
            {
                FolderError.Text = folderError;
                FolderError.Visibility = Visibility.Visible;
                return;
            }

            try
            {
                // 构造更新后的PageMeta，保留原有Id
                var updatedMeta = new PageMeta
                {
                    Id = _originalMeta.Id,
                    Title = InputTitle.Text,
                    ButtonIconPath = _iconState.SelectedIconPath,
                    FolderPath = InputFolder.Text
                };

                // 调用PageManagerService更新，复用现有去重/保存逻辑
                bool success = await _pageManager.UpdatePageAsync(updatedMeta, _iconState.SelectedIconPath, _iconState.IsUsingBuiltinIcon, _iconState.CachedCroppedImage);
                if (success)
                {
                    // 确认后清除裁剪缓存
                    _iconState.CachedOriginalImage = null;
                    _iconState.CachedCroppedImage = null;

                    IsConfirmed = true;
                    UpdatedPage = updatedMeta;
                    Debug.WriteLine($"[EditPageDialog] 页面[{_originalMeta.Id}]更新成功");
                    DialogResult = true;
                }
                else
                {
                    ConfirmDialog.Show("错误", "保存失败，请查看日志", showCancel: false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[EditPageDialog] 保存失败：{ex.Message}");
                ConfirmDialog.Show("错误", $"保存失败：{ex.Message}", showCancel: false);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            _iconState.CachedOriginalImage = null;
            _iconState.CachedCroppedImage = null;
            DialogResult = false;
        }
    }
}