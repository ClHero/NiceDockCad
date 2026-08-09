using Microsoft.Win32;
using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using NiceDockCad.Help;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 对话框图标选择通用助手。
    /// 将 AddPageDialog / EditPageDialog 中的重复图标加载、选中等逻辑抽离为静态方法。
    /// </summary>
    public static class IconDialogHelper
    {
        /// <summary>外部图标目录中支持的图片扩展名（统一来源：ImageImportHelper）</summary>
        public static string[] SupportedImageExtensions => ImageImportHelper.SupportedImageExtensions;

        /// <summary>内置图标目录中支持的图片扩展名（小写，含点号）</summary>
        private static readonly string[] BuiltinSupportedExtensions =
        {
            ".png", ".jpg", ".jpeg"
        };

        // ==================== 内置图标加载 ====================

        /// <summary>
        /// 设置内置图标的按钮背景。
        /// </summary>
        public static void SetBuiltinButtonBackground(Button button, string iconPath)
        {
            try
            {
                string fullPath = PathHelper.GetFullPath(iconPath);
                if (File.Exists(fullPath))
                {
                    button.Background = new ImageBrush(new BitmapImage(new Uri(fullPath, UriKind.Absolute)));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconDialogHelper] 设置内置按钮背景失败：{iconPath}，{ex.Message}");
            }
        }

        /// <summary>
        /// 加载内置图标到按钮（统一使用 IconHelper）。
        /// </summary>
        public static void LoadBuiltinIcon(Button btn, string relativePath)
        {
            try
            {
                var source = IconHelper.LoadBitmapSource(relativePath);
                if (source != null)
                {
                    btn.Background = new ImageBrush(source);
                }
                btn.BorderBrush = Brushes.Transparent;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconDialogHelper] 内置图标加载失败：{relativePath}，{ex.Message}");
            }
        }

        /// <summary>
        /// 扫描 Resources/PageButtons 目录，动态加载所有内置图标。
        /// </summary>
        /// <param name="panel">目标 WrapPanel</param>
        /// <param name="btnGrey">预定义的灰色按钮</param>
        /// <param name="btnBlue">预定义的蓝色按钮</param>
        /// <param name="btnRed">预定义的红色按钮</param>
        /// <param name="clickHandler">按钮点击事件处理器</param>
        public static void LoadBuiltinIcons(WrapPanel panel, Button btnGrey, Button btnBlue, Button btnRed,
            RoutedEventHandler clickHandler)
        {
            // 1. 设置三个默认按钮的背景
            SetBuiltinButtonBackground(btnGrey, "Resources/PageButtons/btn_gray.png");
            SetBuiltinButtonBackground(btnBlue, "Resources/PageButtons/btn_blue.png");
            SetBuiltinButtonBackground(btnRed, "Resources/PageButtons/btn_red.png");

            // 2. 清空之前动态添加的按钮（保留 XAML 中命名的三个）
            var childrenToRemove = panel.Children
                .OfType<Button>()
                .Where(b => string.IsNullOrEmpty(b.Name))
                .ToList();
            foreach (var child in childrenToRemove)
            {
                panel.Children.Remove(child);
            }

            // 3. 扫描目录加载额外内置图标
            string iconsDir = PathHelper.GetFullPath("Resources/PageButtons");
            if (!Directory.Exists(iconsDir)) return;

            var skipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "btn_gray.png", "btn_blue.png", "btn_red.png"
            };

            foreach (string filePath in Directory.GetFiles(iconsDir, "*.*")
                .Where(f => BuiltinSupportedExtensions.Contains(Path.GetExtension(f),
                    StringComparer.OrdinalIgnoreCase)))
            {
                string fileName = Path.GetFileName(filePath);
                if (skipNames.Contains(fileName)) continue;

                try
                {
                    string relativePath = PathHelper.GetRelativePath(filePath);
                    Button dynamicBtn = new()
                    {
                        Width = 40,
                        Height = 40,
                        Margin = new Thickness(4),
                        Tag = relativePath,
                        ToolTip = fileName,
                        Background = Brushes.Transparent,
                        BorderBrush = Brushes.Transparent,
                        Cursor = Cursors.Hand
                    };
                    LoadBuiltinIcon(dynamicBtn, relativePath);
                    // ★ 使用 IconTileButton 样式，避免鼠标悬停时默认模板用高亮背景覆盖图标图片
                    dynamicBtn.Style = (Style?)Application.Current?.TryFindResource("IconTileButton");
                    // ★ 工具提示：选择一个内置图标作为页面图标
                    ToolTipHelper.Set(dynamicBtn, HelpContent.PageDialog.BuiltinIcon);
                    dynamicBtn.Click += clickHandler;
                    panel.Children.Add(dynamicBtn);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconDialogHelper] 动态图标加载失败：{filePath}，{ex.Message}");
                }
            }
        }

        // ==================== 外部图标加载 ====================

        /// <summary>
        /// 扫描 %LOCALAPPDATA%\NiceDockCad\Icons\ 目录，加载已保存的外部图标到选择区。
        /// </summary>
        public static void LoadExternalIcons(WrapPanel panel, RoutedEventHandler clickHandler)
        {
            string iconsDir = Path.Combine(PathHelper.AppDataDir, "Icons");
            if (!Directory.Exists(iconsDir)) return;

            foreach (string filePath in EnumerateSupportedImages(iconsDir))
            {
                try
                {
                    Button externalBtn = CreateExternalIconButton(filePath, clickHandler);
                    panel.Children.Add(externalBtn);
                    Debug.WriteLine($"[IconDialogHelper] 加载已保存外部图标：{filePath}");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconDialogHelper] 加载外部图标失败：{filePath}，{ex.Message}");
                }
            }
        }

        /// <summary>
        /// 枚举目录下所有支持格式的图片文件。
        /// </summary>
        private static IEnumerable<string> EnumerateSupportedImages(string directory)
        {
            if (!Directory.Exists(directory)) yield break;

            foreach (string ext in SupportedImageExtensions)
            {
                foreach (string file in Directory.GetFiles(directory, "*" + ext))
                {
                    yield return file;
                }
            }
        }

        /// <summary>
        /// 创建外部图标的缩略图按钮。
        /// </summary>
        public static Button CreateExternalIconButton(string filePath, RoutedEventHandler clickHandler)
        {
            Button externalBtn = new()
            {
                Width = 40,
                Height = 40,
                Margin = new Thickness(4),
                Tag = filePath,
                ToolTip = Path.GetFileName(filePath),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                Cursor = Cursors.Hand
            };

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
            bitmap.DecodePixelWidth = 36;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            if (bitmap.CanFreeze) bitmap.Freeze();
            externalBtn.Background = new ImageBrush(bitmap);
            // ★ 使用 IconTileButton 样式，避免鼠标悬停时默认模板用高亮背景覆盖图标图片
            externalBtn.Style = (Style?)Application.Current?.TryFindResource("IconTileButton");
            // ★ 工具提示：选择一个已保存的外部图标作为页面图标
            ToolTipHelper.Set(externalBtn, HelpContent.PageDialog.ExternalIcon);

            externalBtn.Click += clickHandler;
            return externalBtn;
        }

        // ==================== 选中高亮 ====================

        /// <summary>
        /// 设置图标按钮的选中高亮边框。
        /// </summary>
        /// <param name="btn">要选中的按钮</param>
        /// <param name="deleteBtn">删除按钮（外部图标时启用）</param>
        /// <param name="selectedBtn">当前选中按钮引用（会被更新）</param>
        /// <param name="isExternal">是否为外部图标</param>
        public static void SelectIconButton(Button btn, bool isExternal, ref Button? selectedBtn, ref bool isExternalSelected, Button deleteBtn)
        {
            // 清除旧选中
            ClearSelectionHighlight(ref selectedBtn, deleteBtn);
            // 设置新高亮
            selectedBtn = btn;
            isExternalSelected = isExternal;
            btn.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x82, 0xDA));
            btn.BorderThickness = new Thickness(2);
            deleteBtn.IsEnabled = isExternal;
        }

        /// <summary>
        /// 清除当前选中高亮。
        /// </summary>
        public static void ClearSelectionHighlight(ref Button? selectedBtn, Button deleteBtn)
        {
            if (selectedBtn != null)
            {
                selectedBtn.BorderBrush = Brushes.Transparent;
                selectedBtn.BorderThickness = new Thickness(0);
                selectedBtn = null;
            }
            deleteBtn.IsEnabled = false;
        }

        // ==================== 删除外部图标 ====================

        /// <summary>
        /// 删除外部图标文件并通过 PageManagerService 更新 hash map。
        /// </summary>
        /// <returns>是否删除成功</returns>
        public static bool DeleteExternalIconFile(string iconPath, IPageManagerService pageManager)
        {
            try
            {
                // 1. 删除文件（IO 操作保留在 Helper 中）
                if (File.Exists(iconPath))
                {
                    File.Delete(iconPath);
                    Debug.WriteLine($"[IconDialogHelper] 已删除图标文件：{iconPath}");
                }

                // 2. 通过 PageManagerService 统一管理 hash map
                pageManager.RemoveIconHashMapping(iconPath);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconDialogHelper] 删除外部图标异常：{ex.Message}");
                return false;
            }
        }

        // ==================== 窗口居中 ====================

        /// <summary>
        /// 将窗口居中显示在工作区中央。
        /// <para>
        /// 多显示器：以宿主窗口（Owner，通常为主界面）所在屏幕的工作区居中，
        /// 而非固定的主屏工作区；无宿主时回退主界面、再无则主屏，单屏行为与此前一致。
        /// </para>
        /// </summary>
        public static void CenterWindow(Window window)
        {
            window.Dispatcher.InvokeAsync(() =>
            {
                var anchor = window.Owner ?? Application.Current?.MainWindow;
                var workArea = MonitorService.Default.GetWorkAreaForWindow(anchor);
                window.Left = (workArea.Width - window.ActualWidth) / 2 + workArea.Left;
                window.Top = (workArea.Height - window.ActualHeight) / 2 + workArea.Top;
            }, DispatcherPriority.Render);
        }

        // ==================== 图标对话框通用交互 ====================

        /// <summary>
        /// 处理内置图标点击：更新状态 → 高亮 → 刷新预览。
        /// </summary>
        public static void HandleBuiltinIconClick(IconSelectionState state, Button btn, string iconPath,
            Button btnReCrop, Button btnDeleteExternal, Action updatePreview, string logPrefix)
        {
            state.SelectedIconPath = iconPath;
            state.IsUsingBuiltinIcon = true;
            state.CachedOriginalImage = null;
            state.CachedCroppedImage = null;
            btnReCrop.IsEnabled = false;
            SelectIconButton(btn, isExternal: false, ref state.HighlightedButton, ref state.IsExternalSelected, btnDeleteExternal);
            updatePreview();
            Debug.WriteLine($"[{logPrefix}] 选中内置图标：{iconPath}");
        }

        /// <summary>
        /// 处理已保存外部图标点击：更新状态 → 高亮 → 刷新预览。
        /// </summary>
        public static void HandleExternalSavedIconClick(IconSelectionState state, Button btn, string iconPath,
            Button btnReCrop, Button btnDeleteExternal, Action updatePreview, string logPrefix)
        {
            state.SelectedIconPath = iconPath;
            state.IsUsingBuiltinIcon = false;
            state.CachedOriginalImage = null;
            state.CachedCroppedImage = null;
            btnReCrop.IsEnabled = false;
            SelectIconButton(btn, isExternal: true, ref state.HighlightedButton, ref state.IsExternalSelected, btnDeleteExternal);
            updatePreview();
            Debug.WriteLine($"[{logPrefix}] 选中已保存外部图标：{iconPath}");
        }

        /// <summary>
        /// 处理删除外部图标：确认 → 删文件 → 更新 hash map → 移除按钮 → 重置状态。
        /// </summary>
        public static void HandleDeleteExternalIcon(IconSelectionState state, WrapPanel panel,
            IPageManagerService pageManager,
            Button btnReCrop, Button btnDeleteExternal, Action updatePreview, string logPrefix)
        {
            if (state.HighlightedButton == null || !state.IsExternalSelected)
            {
                MessageBox.Show("无法删除内部图标。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string? iconPath = state.HighlightedButton.Tag as string;
            if (string.IsNullOrEmpty(iconPath)) return;

            string fileName = Path.GetFileName(iconPath);

            bool confirm = ConfirmDialog.Show(
                "确认删除",
                $"确定删除该图标吗？删除后使用该图标的页面将显示为默认图标。");

            if (!confirm) return;

            try
            {
                if (!DeleteExternalIconFile(iconPath, pageManager))
                {
                    MessageBox.Show("删除文件失败，请检查文件权限。", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                Button btnToRemove = state.HighlightedButton;
                ClearSelectionHighlight(ref state.HighlightedButton, btnDeleteExternal);
                state.IsExternalSelected = false;
                panel.Children.Remove(btnToRemove);

                state.SelectedIconPath = "Resources/PageButtons/btn_gray.png";
                state.IsUsingBuiltinIcon = true;
                state.CachedOriginalImage = null;
                state.CachedCroppedImage = null;
                btnReCrop.IsEnabled = false;
                updatePreview();

                Debug.WriteLine($"[{logPrefix}] 外部图标删除完成：{iconPath}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[{logPrefix}] 删除外部图标异常：{ex.Message}");
                MessageBox.Show($"删除失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 处理外部图片导入：打开文件对话框 → 校验 → 裁剪 → 缓存。
        /// </summary>
        public static void HandleExternalIconImport(IconSelectionState state,
            Button btnReCrop, Button btnDeleteExternal, Action updatePreview, string logPrefix)
        {
            OpenFileDialog dialog = new()
            {
                Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff;*.tif|所有文件|*.*",
                Title = "选择页面图标"
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                string sourcePath = dialog.FileName;

                if (!ImageImportHelper.IsValidImage(sourcePath, out string validationError))
                {
                    MessageBox.Show(validationError, "图片导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var originalImage = BitmapFrame.Create(new Uri(sourcePath, UriKind.Absolute));
                if (originalImage.CanFreeze) originalImage.Freeze();

                var cropDialog = new CropImageDialog(originalImage);
                // 跟随宿主窗口所在屏幕弹出（多显示器），解析失败则退化为主屏居中
                DialogOwnerHelper.ApplyOwner(cropDialog);
                if (cropDialog.ShowDialog() == true && cropDialog.Result != null)
                {
                    state.CachedOriginalImage = cropDialog.SourceBitmap;
                    state.CachedCroppedImage = cropDialog.Result;
                    state.IsUsingBuiltinIcon = false;
                    state.SelectedIconPath = sourcePath;

                    ClearSelectionHighlight(ref state.HighlightedButton, btnDeleteExternal);
                    state.IsExternalSelected = false;
                    btnReCrop.IsEnabled = true;
                    updatePreview();
                    Debug.WriteLine($"[{logPrefix}] 外部图片裁剪完成：{sourcePath}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[{logPrefix}] 外部图标选择异常：{ex.Message}");
                MessageBox.Show("图片导入失败，请选择有效的 PNG/JPG 图片。", "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// 处理重新裁剪：从缓存原始图弹出裁剪对话框。
        /// </summary>
        public static void HandleReCrop(IconSelectionState state, Button btnReCrop,
            Action updatePreview, string logPrefix)
        {
            if (state.CachedOriginalImage == null)
            {
                btnReCrop.IsEnabled = false;
                return;
            }

            try
            {
                var cropDialog = new CropImageDialog(state.CachedOriginalImage);
                // 跟随宿主窗口所在屏幕弹出（多显示器），解析失败则退化为主屏居中
                DialogOwnerHelper.ApplyOwner(cropDialog);
                if (cropDialog.ShowDialog() == true && cropDialog.Result != null)
                {
                    // ★ 关键修复：重新裁剪时若用户在裁剪框中点了“重新选择”换了原图，
                    //   SourceBitmap 会指向新选的图片，必须把新的原图写回缓存，
                    //   否则下次点“重新裁剪”仍会打开上一次保存的（第一张）原图。
                    state.CachedOriginalImage = cropDialog.SourceBitmap;
                    state.CachedCroppedImage = cropDialog.Result;
                    updatePreview();
                    Debug.WriteLine($"[{logPrefix}] 重新裁剪完成");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[{logPrefix}] 重新裁剪异常：{ex.Message}");
                MessageBox.Show("重新裁剪失败，请重试。", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    /// <summary>
    /// 图标选择共享状态。
    /// AddPageDialog 和 EditPageDialog 共用此状态对象，
    /// 由 IconDialogHelper 的静态方法统一操作。
    /// </summary>
    public class IconSelectionState
    {
        public string SelectedIconPath = "Resources/PageButtons/btn_gray.png";
        public bool IsUsingBuiltinIcon = true;
        public BitmapSource? CachedOriginalImage;
        public BitmapSource? CachedCroppedImage;
        public Button? HighlightedButton;
        public bool IsExternalSelected;
    }
}
