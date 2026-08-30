using Microsoft.Win32;
using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using NiceDockCad.Help;
using System.Diagnostics;
using System.IO;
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
        /// 从程序集内嵌资源枚举 Resources/PageButtons 下的全部内置图标到选择区。
        /// 不再区分「XAML 命名按钮 / 动态按钮」：所有内置图标一律由内嵌资源 + <see cref="BuiltInIconCatalog"/>
        /// 统一生成（单文件发布后 Resources 为外部文件，必须枚举程序集内嵌资源，新增图标重新编译即自动出现）。
        /// 内置图标与外置图标的核心区别是<b>不可删除</b>，因此默认图标取内置序列第一条（
        /// <see cref="BuiltInIconCatalog.Default"/>）永远不会出现「默认文件被删导致加载失败」。
        /// </summary>
        /// <param name="panel">目标 WrapPanel</param>
        /// <param name="clickHandler">按钮点击事件处理器</param>
        public static void LoadBuiltinIcons(WrapPanel panel, RoutedEventHandler clickHandler)
        {
            // 清空面板上之前的按钮（重复打开时避免累积）
            panel.Children.Clear();

            // 枚举程序集内嵌资源：NiceDockCad.Resources.PageButtons.*（单文件发布后目录不存在）
            var assembly = typeof(BuiltInIconCatalog).Assembly;
            string prefix = $"{assembly.GetName().Name}.Resources.PageButtons.";

            var resourceNames = assembly.GetManifestResourceNames()
                .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (resourceNames.Count == 0)
            {
                Debug.WriteLine("[IconDialogHelper] 未找到内嵌的 PageButtons 图标资源");
                return;
            }

            foreach (string resourceName in resourceNames)
            {
                string fileName = resourceName.Substring(prefix.Length);
                if (!BuiltinSupportedExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase))
                    continue;

                try
                {
                    string relativePath = $"Resources/PageButtons/{fileName}";
                    Button dynamicBtn = new()
                    {
                        Width = 40,
                        Height = 40,
                        Margin = new Thickness(4),
                        Tag = relativePath,
                        // ToolTip 优先取 BuiltInIconCatalog 中定义的名字（如「蓝色_1」），未定义则回退文件名
                        ToolTip = BuiltInIconCatalog.BuiltInIcons
                            .FirstOrDefault(i => string.Equals(Path.GetFileName(i.ImagePath), fileName,
                                StringComparison.OrdinalIgnoreCase))?.Name ?? fileName,
                        Background = Brushes.Transparent,
                        BorderBrush = Brushes.Transparent,
                        Cursor = Cursors.Hand
                    };
                    LoadBuiltinIcon(dynamicBtn, relativePath);
                    // ★ 使用 ND.IconTile 样式（设计系统图标瓦片）：悬停只加极淡叠加，
                    //   不会像 WPF 默认模板那样用高亮底色盖住图标图片导致图标"发灰"
                    dynamicBtn.Style = (Style?)Application.Current?.TryFindResource("ND.IconTile");
                    // ★ 工具提示：选择一个内置图标作为页面图标
                    ToolTipHelper.Set(dynamicBtn, HelpContent.PageDialog.BuiltinIcon);
                    dynamicBtn.Click += clickHandler;
                    panel.Children.Add(dynamicBtn);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconDialogHelper] 动态图标加载失败：{resourceName}，{ex.Message}");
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
            externalBtn.Style = (Style?)Application.Current?.TryFindResource("ND.IconTile");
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
            // 选中高亮改走语义令牌 Accent.Default（原为硬编码 #2A82DA）。
            // 用资源引用而非画刷快照：主题切换（浅→深）时已选中的图标会跟着变，
            // 否则深色主题下仍是浅蓝高亮，在深底上对比度不足。
            btn.SetResourceReference(Control.BorderBrushProperty, "Accent.Default");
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
        /// 将窗口同步居中到「主窗口（Owner）所在屏幕的工作区中央」，并在首次绘制前完成，
        /// 彻底消除「先出现在左上角、再跳到中间」的闪烁。
        /// <para>
        /// 必须在 <see cref="Window.SourceInitialized"/> 中调用：此时窗口已获得句柄但尚未绘制第一帧。
        /// 方法内部强制一次同步布局（UpdateLayout）以取得真实渲染尺寸（含 SizeToContent=Height 的自适应高度），
        /// 再直接设置 Left/Top，无需等待异步 Render 调度。
        /// </para>
        /// </summary>
        public static void CenterOnOwnerMonitorImmediate(Window window)
        {
            var anchor = window.Owner ?? Application.Current?.MainWindow;
            var workArea = MonitorService.Default.GetWorkAreaForWindow(anchor);

            // 尺寸约束（与 AddPageDialog 一致）：避免小屏上超出工作区
            window.MaxHeight = workArea.Height * 0.85;
            window.MaxWidth = workArea.Width * 0.9;

            // 强制同步布局，使 ActualWidth/ActualHeight 此刻即为真实渲染尺寸
            // （SizeToContent=Height 的窗口高度也由此得到，无需读取 NaN 的 Height）
            window.UpdateLayout();

            double w = window.ActualWidth > 0
                ? window.ActualWidth
                : (double.IsNaN(window.Width) ? window.DesiredSize.Width : window.Width);
            double h = window.ActualHeight > 0
                ? window.ActualHeight
                : (double.IsNaN(window.Height) ? window.DesiredSize.Height : window.Height);

            window.Left = (workArea.Width - w) / 2 + workArea.Left;
            window.Top = (workArea.Height - h) / 2 + workArea.Top;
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
                ConfirmDialog.Show("提示", "无法删除内部图标。", showCancel: false);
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
                    ConfirmDialog.Show("错误", "删除文件失败，请检查文件权限。", showCancel: false);
                    return;
                }

                Button btnToRemove = state.HighlightedButton;
                ClearSelectionHighlight(ref state.HighlightedButton, btnDeleteExternal);
                state.IsExternalSelected = false;
                panel.Children.Remove(btnToRemove);

                state.SelectedIconPath = BuiltInIconCatalog.Default.ImagePath;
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
                ConfirmDialog.Show("错误", $"删除失败：{ex.Message}", showCancel: false);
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
                    ConfirmDialog.Show("图片导入失败", validationError, showCancel: false);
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
                ConfirmDialog.Show("导入失败", "图片导入失败，请选择有效的 PNG/JPG 图片。", showCancel: false);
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
                ConfirmDialog.Show("错误", "重新裁剪失败，请重试。", showCancel: false);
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
        // 默认图标 = 内置图标序列第一条（BuiltInIcons[0]）。
        // 内置图标与外置图标的本质区别是「不可删除」，因此默认图标永远存在，不会出现加载错误。
        public string SelectedIconPath = BuiltInIconCatalog.Default.ImagePath;
        public bool IsUsingBuiltinIcon = true;
        public BitmapSource? CachedOriginalImage;
        public BitmapSource? CachedCroppedImage;
        public Button? HighlightedButton;
        public bool IsExternalSelected;
    }
}
