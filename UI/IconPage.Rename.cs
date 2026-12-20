using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using NiceDockCad.Dialogs;
using NiceDockCad.Help;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinBrush = System.Windows.Media.Brushes;
using WinImage = System.Windows.Controls.Image;
using WinPoint = System.Windows.Point;
using WinProcess = System.Diagnostics.Process;
using WpfPlacementMode = System.Windows.Controls.Primitives.PlacementMode;

namespace NiceDockCad.UI
{
    /// <summary>
    /// IconPage 分部：键盘快捷键处理与内联重命名（F2 编辑、提交/取消、文本标签还原）。
    /// </summary>
    public partial class IconPage
    {
        #region 键盘快捷键 + 内联重命名
        /// <summary>当前正在编辑的 TextBox（重命名时非 null）</summary>
        private TextBox? _renameBox;

        /// <summary>宿主正在提交重命名：期间文件夹监听事件不重复改列表。</summary>
        private bool _isCommittingRename;

        /// <summary>
        /// 选中/编辑时，承载图标网格的 ScrollViewer 原高度。
        /// 选中图标框需要加高以完整显示多行文件名时临时调高 ScrollViewer，
        /// 取消选中后还原——整个过程不改动整个 IconPage 弹窗边框。
        /// </summary>
        private double? _svHeightBeforeGrow;

        /// <summary>
        /// 进入「选中加高」前的滚动位置。视口被临时撑大时 ScrollViewer 会夹取 VerticalOffset，
        /// 只有记住这个基准值，还原高度后才能把视图放回原处。
        /// </summary>
        private double? _svOffsetBeforeGrow;

        /// <summary>
        /// 键盘快捷键路由：F2 重命名 / Delete 删除 / Escape 取消。
        /// </summary>
        /// <summary>
        /// 打开当前选中图标（与资源管理器 Enter / 双击行为一致）。
        /// 供 RootBorder.PreviewKeyDown 与全局键盘钩子共用。
        /// </summary>
        private void OpenSelectedIcon()
        {
            if (_selectedIcon == null) return;
            try
            {
                string path = _selectedIcon.FilePath ?? _selectedIcon.ExePath;
                if (!string.IsNullOrEmpty(path))
                {
                    AppLog.Action(LogCategory.Icon, $"打开图标「{_selectedIcon.Name}」｜页面(ID={_pageMeta.Id})");
                    ShellItemService.Instance.OpenItem(path);
                }
                IsOpen = false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] Enter 打开失败：{ex.Message}");
            }
        }

        private void IconPage_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 重命名编辑中：只响应 Enter / Escape（兜底，主路径为全局键盘钩子）
            if (_renameBox != null)
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    CommitRename();
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    CancelRename();
                }
                return;
            }

            if (e.Key == Key.F2 && _selectedIcon != null)
            {
                e.Handled = true;
                BeginRenameIcon(_selectedIcon);
            }
            else if (e.Key == Key.Delete && _selectedIcon != null)
            {
                e.Handled = true;
                DeleteSelectedIcon();
            }
            else if (e.Key == Key.Enter && _selectedIcon != null)
            {
                e.Handled = true;
                OpenSelectedIcon();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DeselectAll();
            }
            // 空格（兜底）：低层钩子已对「文件系统项」接管并拦截（管道发送 Toggle + 阻止按钮打开），
            // 此处仅作防御——若钩子因故未命中（如焦点判定边界），同样阻止聚焦按钮被 Space 误激活。
            else if (e.Key == Key.Space && _selectedIcon != null)
            {
                e.Handled = true;
            }
            // Ctrl + C：复制
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _selectedIcon != null)
            {
                e.Handled = true;
                CopySelectedIcon();
            }
            // Ctrl + X：剪切
            else if (e.Key == Key.X && Keyboard.Modifiers == ModifierKeys.Control && _selectedIcon != null)
            {
                e.Handled = true;
                CutSelectedIcon();
            }
            // Ctrl + V：粘贴
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                PasteFromClipboard();
            }
            // Ctrl + A：全选（当前为单选模式，选中第一个图标）
            else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (_iconData.TryGetValue(_pageMeta.Id, out var icons) && icons.Count > 0)
                {
                    SelectIcon(icons[0]);
                }
            }
        }


        /// <summary>
        /// 对选中图标启动内联重命名（F2）。
        /// 将图标标签的 TextBlock 替换为 TextBox，选中文件名（不含扩展名），与资源管理器一致。
        /// </summary>
        private void BeginRenameIcon(CachedIcon icon)
        {
            if (!icon.IsFileSystemItem || string.IsNullOrEmpty(icon.FilePath))
            {
                Debug.WriteLine("[IconPage] 重命名跳过：非文件系统对象");
                return;
            }
            if (!File.Exists(icon.FilePath) && !Directory.Exists(icon.FilePath))
            {
                Debug.WriteLine($"[IconPage] 重命名跳过：文件不存在 {icon.FilePath}");
                return;
            }

            // 若已有编辑态，先取消（不保存），避免残留
            if (_renameBox != null)
                CancelRename();

            // ★ 确保 _selectedIcon 与当前重命名的图标一致
            //    右键菜单路径中 SelectIcon 的 toggle 逻辑可能把 _selectedIcon 设为 null
            if (_selectedIcon != icon)
            {
                if (_selectedIcon != null)
                {
                    var prevBtn = FindButtonForIcon(_selectedIcon);
                    if (prevBtn != null) ApplyNormalVisual(prevBtn);
                }
                _selectedIcon = icon;
                var selBtn = FindButtonForIcon(icon);
                if (selBtn != null) ApplySelectedVisual(selBtn);
            }

            var btn = FindButtonForIcon(icon);
            if (btn?.Content is not StackPanel panel) return;

            // 找到文本标签（StackPanel 的第二个子元素）
            if (panel.Children.Count < 2 || panel.Children[1] is not TextBlock label) return;

            bool isDirectory = Directory.Exists(icon.FilePath);
            string originalExt = isDirectory ? string.Empty : (Path.GetExtension(icon.FilePath) ?? string.Empty);

            // ★ 后缀是否隐藏由「当前标签是否带后缀」决定（.lnk / .url / .exe 等都一致）：
            //    隐藏后缀时编辑框只显示主名，提交时自动补回原后缀，不改变文件类型；
            //    标签本身带后缀的类型则显示完整文件名，由用户输入决定是否保留 / 修改后缀。
            bool hideExtension = !isDirectory
                && IconPageMetrics.ShouldHideRenameExtension(icon.Name, originalExt);
            string initialText = hideExtension
                ? Path.GetFileNameWithoutExtension(icon.FilePath ?? icon.Name)
                : Path.GetFileName(icon.FilePath ?? icon.Name);

            // 选中范围：隐藏后缀与文件夹全选；显式带后缀的文件只选「最后一个点之前」的主名（保护后缀）
            int selectLen = initialText.Length;
            if (!hideExtension && !isDirectory)
            {
                int dotIndex = initialText.LastIndexOf('.');
                if (dotIndex > 0)
                    selectLen = dotIndex;
            }

            // 创建编辑 TextBox：与标签同宽换行、不设固定高度 → 随换行行数自由增高
            _renameBox = new TextBox
            {
                Text = initialText,
                FontSize = 12 * _scale,
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
                Foreground = WinBrush.Black,
                BorderBrush = IconSelectedBorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                MaxWidth = _itemSize - 16,
                Margin = new Thickness(0, 2, 0, 0),
                Padding = new Thickness(2, 0, 2, 0),
                Focusable = true,
            };

            // 若有在编辑态之前就已启动的关闭倒计时，立刻作废；
            // StartCloseDelay 也会因 _renameBox != null 主动短路，双保险。
            CancelCloseDelay();

            // ★ 编辑框直接替换按钮内的 TextBlock 标签（置于按钮 StackPanel 第二子元素）。
            //    按钮在选中时已设为自适应高度（GrowSelectedButton），编辑框换行增高时
            //    按钮随之增高、图标顶部锚定不动，向下延展临时遮挡下方图标——
            //    不再使用独立 Popup（会抢焦点导致 IconPage 失焦消失），也不改动整个弹窗边框。
            int labelIndex = panel.Children.IndexOf(label);
            panel.Children.RemoveAt(labelIndex);
            panel.Children.Insert(labelIndex, _renameBox);

            // 文本变化时重新适配 ScrollViewer 高度，确保输入过程中新增行也完整显示
            _renameBox.TextChanged += (s, e) =>
            {
                this.UpdateLayout();
                FitScrollViewerToSelectedButton(btn);
            };

            // 确保按钮已处于「自适应加高」状态（首次进入编辑时同步一次，幂等：不重复记录基准高度）
            GrowSelectedButton(btn);

            // ★ 直接在 TextBox 上订阅 PreviewKeyDown，确保 Enter/Escape 可靠响应
            _renameBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    CommitRename();
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    CancelRename();
                }
            };

            // ★ 延迟聚焦到下一帧，确保 TextBox 已完全加入视觉树
            //    关键：先 ActivatePopup() 把 Popup 窗口置为前台，否则 Keyboard.Focus 静默失败、无法输入。
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_renameBox == null) return;
                // TextBox 已加入视觉树，重新测量并适配多行高度
                this.UpdateLayout();
                FitScrollViewerToSelectedButton(btn);
                ActivatePopup();
                _renameBox.Focus();
                Keyboard.Focus(_renameBox);
                _renameBox.Select(0, selectLen);

                // ★ 二次确认焦点（Input 优先级重试）
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (_renameBox == null || _renameBox.IsKeyboardFocused) return;
                    ActivatePopup();
                    _renameBox.Focus();
                    Keyboard.Focus(_renameBox);
                    _renameBox.Select(0, selectLen);

                    // ★ 三次确认（Background 优先级最终重试，确保 ContextMenu 清理完毕后仍能获焦）
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        if (_renameBox == null || _renameBox.IsKeyboardFocused) return;
                        ActivatePopup();
                        _renameBox.Focus();
                        Keyboard.Focus(_renameBox);
                        _renameBox.Select(0, selectLen);
                    }));
                }));
            }));

            // ★ 不使用 LostFocus 自动提交！
            //    右键菜单关闭时 WPF 会异步恢复焦点，与 Keyboard.Focus 竞争导致
            //    TextBox 刚获焦就失焦 → LostFocus 触发 → CommitRename 提前执行 →
            //    _renameBox 被置 null 但 TextBox 残留 → F2 失效、无法退出编辑。
            //    改用 RootBorder.PreviewMouseLeftButtonDown 隧道事件统一处理点击外部退出。
        }

        /// <summary>
        /// 提交重命名：以磁盘上的实际结果为准更新缓存，并全量重绘本页。
        /// ★ 不再只替换那一个文本标签、也不再依赖文件夹监听来同步——两者都会让改名后
        ///   图标图像 / 名称停留旧状态，必须手动点刷新才正确。
        /// </summary>
        private void CommitRename()
        {
            if (_renameBox == null || _selectedIcon == null) return;

            var box = _renameBox;
            var icon = _selectedIcon;
            _renameBox = null; // 先清空引用，防止 LostFocus 二次触发

            string rawInput = box.Text.Trim();

            // 空名 → 还原为原显示名并直接返回
            if (string.IsNullOrEmpty(rawInput))
            {
                RestoreTextLabel(icon, box, icon.Name);
                return;
            }

            string oldPath = icon.FilePath ?? string.Empty;
            bool moved = false;
            try
            {
                bool isDir = Directory.Exists(oldPath);
                bool isFile = File.Exists(oldPath);
                if (!isFile && !isDir)
                {
                    // 外部已删除 / 改名：还原标签，不凭空报错，交给静默刷新校正列表
                    RestoreTextLabel(icon, box, icon.Name);
                    AppLog.Warn(LogCategory.Icon,
                        $"重命名跳过：源文件已不存在「{Path.GetFileName(oldPath)}」｜页面(ID={_pageMeta.Id})");
                    ScheduleRescan();
                    return;
                }

                string originalExt = isFile ? (Path.GetExtension(oldPath) ?? string.Empty) : string.Empty;
                bool hideExtension = isFile
                    && IconPageMetrics.ShouldHideRenameExtension(icon.Name, originalExt);

                // 命名规则抽成纯函数：隐藏后缀的类型只改主名并补回原后缀；其它类型输入即所得。
                var (newFileName, displayName) =
                    IconPageMetrics.BuildRenameName(rawInput, originalExt, hideExtension);

                // 还原 TextBlock（无论成功失败都要恢复 UI）；最终显示名由后面的重绘以磁盘结果覆盖。
                RestoreTextLabel(icon, box, displayName);

                string dir = Path.GetDirectoryName(oldPath)!;
                string desiredPath = Path.Combine(dir, newFileName);

                // ★ 新旧路径相同（含仅大小写 / 未改动）→ 无需操作
                if (string.Equals(desiredPath, oldPath, StringComparison.OrdinalIgnoreCase))
                    return;

                // 防止覆盖已有文件
                if (File.Exists(desiredPath) || Directory.Exists(desiredPath))
                {
                    AppLog.Warn(LogCategory.Icon,
                        $"重命名被拒绝：目标名称已存在「{newFileName}」（源「{Path.GetFileName(oldPath)}」）｜页面(ID={_pageMeta.Id})");
                    ConfirmDialog.Show("重命名", $"目标名称已存在：\n{newFileName}", showCancel: false);
                    return;
                }

                string? actualPath;
                _isCommittingRename = true;
                _dataRevision++; // 让在途的后台扫描丢弃旧快照，避免覆盖本次提交
                try
                {
                    // ★ 直接走文件系统改名（原子操作 + 重试瞬时占用）：
                    //   不再经过 IShellFolder.SetNameOf —— 它失败时 HRESULT 易被忽略、
                    //   目标冲突时会自动改成「name (2).ext」、且与资源管理器/外壳扩展互相占用时
                    //   容易出现“已占用”假象。File.Move / Directory.Move 结果确定，失败原因清晰。
                    MovePathWithRetry(oldPath, desiredPath, isDir);
                    moved = true;
                }
                finally
                {
                    _isCommittingRename = false;
                }

                actualPath = desiredPath;
                string finalFileName = Path.GetFileName(actualPath);
                string finalDisplayName = hideExtension
                    ? Path.GetFileNameWithoutExtension(finalFileName)
                    : finalFileName;

                // ★ 布局以 FilePath 为稳定键：先迁移再重绘，否则新键查不到布局、图标会跳格。
                IconLayoutStore.RenameKey(_pageMeta.Id, oldPath, actualPath);

                // ★ 防止操作对象与当前列表脱节：若 _iconData 里已换了新列表，按旧路径找到真实项更新。
                List<CachedIcon>? currentIcons = null;
                _iconData.TryGetValue(_pageMeta.Id, out currentIcons);
                CachedIcon liveIcon = icon;
                if (currentIcons != null && !currentIcons.Contains(icon))
                {
                    liveIcon = currentIcons.Find(i =>
                        string.Equals(i.FilePath, oldPath, StringComparison.OrdinalIgnoreCase)) ?? icon;
                }

                bool isLnk = string.Equals(originalExt, ".lnk", StringComparison.OrdinalIgnoreCase);
                liveIcon.Name = finalDisplayName;
                liveIcon.FilePath = actualPath;
                // 快捷方式：ExePath 保持目标不变；普通文件/目录：ExePath 跟随 FilePath
                if (!isLnk) liveIcon.ExePath = actualPath;

                // ★ 全量重绘：刷新图标图像 / 标签 / 布局缓存，RenderIcons 内部保留滚动位置。
                if (currentIcons != null)
                {
                    _dataRevision++;
                    RenderIcons(currentIcons);
                    // RenderIcons 会清空 _selectedIcon，这里恢复轻量选中并把焦点交回 RootBorder
                    //（PreviewKeyDown 快捷键仍生效，且不会触发 BringIntoView 改动滚动位置）。
                    _selectedIcon = liveIcon;
                    var newBtn = FindButtonForIcon(liveIcon);
                    if (newBtn != null) ApplySelectedVisual(newBtn);
                    ActivatePopup();
                    Keyboard.Focus(RootBorder);
                    _ = SaveIconCacheAsync(currentIcons);
                }

                Debug.WriteLine($"[IconPage] 重命名成功：{Path.GetFileName(oldPath)} → {finalFileName}");
                AppLog.Action(LogCategory.Icon, $"重命名图标「{Path.GetFileName(oldPath)}」→「{finalFileName}」｜页面(ID={_pageMeta.Id})");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 重命名失败：{ex.Message}");
                AppLog.Error(LogCategory.Icon,
                    $"重命名失败「{Path.GetFileName(oldPath)}」→「{rawInput}」｜页面(ID={_pageMeta.Id})", ex);
                if (moved)
                {
                    // 磁盘已改名，仅界面更新环节出错：交给静默刷新确保列表与磁盘一致
                    ScheduleRescan();
                }
                else
                {
                    ConfirmDialog.Show("重命名", $"重命名失败：\n{ex.Message}", showCancel: false);
                }
            }
        }

        /// <summary>
        /// 文件/文件夹改名：对该类瞬时占用（杀毒扫描、缩略图缓存、外壳通知）做短暂重试。
        /// 目标已存在时立即抛出，不白等。
        /// </summary>
        private static void MovePathWithRetry(string oldPath, string desiredPath, bool isDirectory, int attempts = 3)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (isDirectory) Directory.Move(oldPath, desiredPath);
                    else File.Move(oldPath, desiredPath);
                    return;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException)
                    && attempt < attempts
                    && !File.Exists(desiredPath) && !Directory.Exists(desiredPath))
                {
                    System.Threading.Thread.Sleep(60);
                }
            }
        }

        /// <summary>
        /// 取消重命名：还原 TextBlock，不修改文件。
        /// </summary>
        private void CancelRename()
        {
            if (_renameBox == null || _selectedIcon == null) return;

            var box = _renameBox;
            var icon = _selectedIcon;
            _renameBox = null;

            RestoreTextLabel(icon, box, icon.Name);
        }

        /// <summary>
        /// 将 TextBox 还原为 TextBlock 标签（编辑框始终位于按钮内，无需关闭独立 Popup）。
        /// </summary>
        private void RestoreTextLabel(CachedIcon icon, TextBox box, string displayText)
        {
            _renameBox = null;

            try
            {
                var btn = FindButtonForIcon(icon);
                // ★ 重命名取消/提交后，按钮内第二子元素可能是 TextBox（编辑态）或旧 TextBlock。
                //    只要结构正确就替换为新的 TextBlock 标签，避免编辑框白底残留。
                if (btn?.Content is StackPanel panel && panel.Children.Count >= 2)
                {
                    int idx = 1;
                    var newLabel = CreateIconNameLabel(displayText, _selectedIcon == icon);
                    panel.Children.RemoveAt(idx);
                    panel.Children.Insert(idx, newLabel);
                }

                // 还原按钮高度/ZIndex：仍选中则保持自适应加高并重新适配；否则还原为固定高度
                if (btn != null)
                {
                    if (_selectedIcon == icon)
                    {
                        // 保持「有地板的自适应高度」：短名仍与悬停/焦点态同尺寸，长名才增高
                        GrowSelectedButton(btn);
                    }
                    else
                    {
                        RestoreSelectedButton(btn);
                    }
                }

                // 重新聚焦按钮以保持键盘焦点
                var btn2 = FindButtonForIcon(icon);
                btn2?.Focus();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 还原标签失败：{ex.Message}");
            }

            // 编辑态结束：解除「编辑期间禁止自动关闭」的短路，若鼠标已不在页面上则重启判定。
            if (IsOpen && !_popupHasMouse && !_targetButton.IsMouseOver)
                _ = StartCloseDelay();
        }

        // ★ 「剪切/复制/粘贴」已移至 UI/IconPage.Clipboard.cs（partial class 分部）

        /// <summary>
        /// 删除当前选中的图标（快捷键 Delete 调用）。内部委托给 DeleteIcon。
        /// </summary>
        private void DeleteSelectedIcon()
        {
            if (_selectedIcon != null)
                DeleteIcon(_selectedIcon);
        }

        /// <summary>
        /// 删除指定图标文件/文件夹（发送到回收站），并更新缓存。
        /// 右键菜单直接传入被右键的图标（闭包捕获），不依赖 _selectedIcon 状态，
        /// 避免 SelectIcon 的 toggle 行为在菜单打开期间清空选中导致删除无效。
        /// </summary>
        private void DeleteIcon(CachedIcon icon)
        {
            if (icon == null) return;

            if (!icon.IsFileSystemItem || string.IsNullOrEmpty(icon.FilePath))
            {
                Debug.WriteLine("[IconPage] 删除跳过：非文件系统对象");
                return;
            }

            // ★ 原生优先：Shell 的 delete 动词提供系统确认框 / 回收站 / 进度 / 撤销，与桌面一致。
            //   成功时跳过自绘确认框与自行删文件，只走下面的「画面同步」。
            bool shellDeleted = false;
            if (_appConfig.UseNativeContextMenu
                && TryInvokeShellDelete(icon.FilePath, out bool fileGone))
            {
                // 用户在系统确认框里点了取消：静默返回，不要又弹一次自绘确认框
                if (!fileGone) return;
                shellDeleted = true;
            }

            if (!shellDeleted)
            {
                // 回退路径：自绘确认对话框
                bool confirmed = ConfirmDialog.Show(
                    "删除确认",
                    $"确定要将以下项目发送到回收站吗？\n\n{icon.Name}",
                    showCancel: true);
                if (!confirmed) return;
            }

            try
            {
                if (!shellDeleted)
                {
                    bool ok = SendToRecycleBin(icon.FilePath);
                    if (!ok)
                    {
                        // 回收站失败，尝试直接删除
                        if (File.Exists(icon.FilePath))
                            File.Delete(icon.FilePath);
                        else if (Directory.Exists(icon.FilePath))
                            Directory.Delete(icon.FilePath, true);
                    }
                }

                // 从缓存中移除
                if (_iconData.TryGetValue(_pageMeta.Id, out var currentIcons))
                {
                    string iconKey = icon.FilePath ?? icon.Name;
                    for (int i = currentIcons.Count - 1; i >= 0; i--)
                    {
                        string key = currentIcons[i].FilePath ?? currentIcons[i].Name;
                        if (string.Equals(key, iconKey, StringComparison.OrdinalIgnoreCase))
                        {
                            currentIcons.RemoveAt(i);
                            break;
                        }
                    }

                    // 重新排列
                    for (int i = 0; i < currentIcons.Count; i++)
                    {
                        currentIcons[i].GridRow = i / GridColumns;
                        currentIcons[i].GridColumn = i % GridColumns;
                        currentIcons[i].OrderIndex = i;
                    }

                    if (_selectedIcon == icon)
                        _selectedIcon = null;
                    RenderIcons(currentIcons);
                    SaveLayout();
                    _ = SaveIconCacheAsync(currentIcons);

                    Debug.WriteLine($"[IconPage] 删除成功：{icon.Name}，剩余 {currentIcons.Count} 个图标");
                    AppLog.Action(LogCategory.Icon, $"删除图标到回收站「{icon.Name}」｜页面(ID={_pageMeta.Id})｜剩余 {currentIcons.Count} 个");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconPage] 删除失败：{ex.Message}");
                ConfirmDialog.Show("删除", $"删除失败：\n{ex.Message}", showCancel: false);
            }
        }

        /// <summary>
        /// 把 Delete 键转交给 Shell 的 delete 动词。
        /// ★ 返回 true 表示「Shell 已接管这次删除」；fileGone 区分用户确认删除还是点了取消，
        ///   避免取消后又弹一次自绘确认框、或误把还在磁盘上的图标从页面清掉。
        /// ★ 系统确认框是模态的，期间用 _menuActive 短路低层键盘钩子与自动关闭倒计时。
        /// </summary>
        private bool TryInvokeShellDelete(string path, out bool fileGone)
        {
            fileGone = false;
            try
            {
                IntPtr hwnd = GetPopupHwnd();
                if (hwnd == IntPtr.Zero) return false;

                _menuActive = true;
                try
                {
                    if (!ShellContextMenuService.InvokeVerb(hwnd, path, "delete"))
                    {
                        AppLog.Warn(LogCategory.Icon, "Shell delete 动词不可用，已回退到内置删除");
                        return false;
                    }
                }
                finally
                {
                    _menuActive = false;
                }

                fileGone = !File.Exists(path) && !Directory.Exists(path);
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, "转交 Shell 删除失败", ex);
                return false;
            }
        }
        #endregion
    }
}
