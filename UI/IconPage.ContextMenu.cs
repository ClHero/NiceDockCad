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
    /// IconPage 分部：右键菜单。
    /// 含图标项菜单（有真实路径走 Shell 系统菜单、内置图标走 WPF 回退）、页面空白区菜单，
    /// 以及区分「点中图标 / 点中空白」的命中判定。
    /// </summary>
    public partial class IconPage
    {
        /// <summary>
        /// 为格子项弹出上下文菜单。
        /// - 默认：Windows 经典 Shell 原生菜单（含 7-Zip / 发送到等第三方扩展）
        /// - 关闭开关、内置图标（无 FilePath）、或 COM 调用失败 → 回退到内置 WPF 菜单
        /// 菜单命令由 Shell 原生执行，执行后的画面同步交给 ShellFolderWatcher。
        /// </summary>
        private void ShowItemContextMenu(Button btn, CachedIcon icon)
        {
            _suppressAutoClose = true;
            CancelCloseDelay();

            // ★ 右键只做轻量选中（高亮，不加高按钮 / 不抢焦点）：
            //   Explorer 右键不会改变图标尺寸；GrowSelectedButton 会改 ScrollViewer 高度，
            //   在图标数超过一屏时把滚动位置夹回顶部（本项目 >36 个图标时必现）。
            SelectIcon(icon, growAndFocus: false);

            if (_appConfig.UseNativeContextMenu && TryShowNativeItemMenu(btn, icon))
                return;

            // 回退分支：TryShowNativeItemMenu 的 finally 会清掉抑制位，这里重新挂住。
            _suppressAutoClose = true;
            ShowCustomContextMenu(btn, icon);
        }

        /// <summary>
        /// 弹出图标项的原生 Shell 菜单。
        /// ★ PointToScreen 返回的就是物理像素，TrackPopupMenuEx 也吃物理像素，这里不做任何 DPI 换算；
        ///   与项目「DIP 族 / 物理族各自自洽」的多屏铁律一致。
        /// </summary>
        private bool TryShowNativeItemMenu(Button btn, CachedIcon icon)
        {
            bool shown = false;
            try
            {
                IntPtr hwnd = GetPopupHwnd();
                string? path = icon.FilePath;
                if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(path)) return false;

                var p = btn.PointToScreen(new WinPoint(0, btn.ActualHeight));
                _menuActive = true;
                ActivatePopup(); // 菜单要一个前台 owner，否则方向键 / 首次点击 / Escape 会失灵

                shown = ShellContextMenuService.ShowContextMenu(hwnd, path,
                    (int)Math.Round(p.X), (int)Math.Round(p.Y),
                    // Shell 的 rename 动词在本宿主里无法启动就地编辑，拦截后交给本页内联编辑框。
                    // 这里只记下目标，由 FinishNativeMenu 在菜单收尾、焦点恢复之后延迟进入编辑态。
                    onRenameIntercept: () => _pendingRenameIcon = icon);
                if (!shown) AppLog.Warn(LogCategory.Icon, "系统右键菜单不可用，已回退到内置菜单");
                return shown;
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, "弹出系统右键菜单异常", ex);
                return false;
            }
            finally
            {
                FinishNativeMenu(shown);
            }
        }

        /// <summary>
        /// 弹出文件夹空白处的原生背景菜单（查看 / 排序方式 / 刷新 / 新建 / 粘贴 / 属性）。
        /// 页面没有绑定真实文件夹时返回 false，交回内置页面菜单。
        /// </summary>
        private bool TryShowNativeBackgroundMenu()
        {
            bool shown = false;
            try
            {
                IntPtr hwnd = GetPopupHwnd();
                string folder = _pageMeta?.FolderPath ?? string.Empty;
                if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                    return false;

                var pos = Mouse.GetPosition(RootBorder);
                var p = RootBorder.PointToScreen(new WinPoint(pos.X, pos.Y));
                _menuActive = true;
                ActivatePopup();

                shown = ShellContextMenuService.ShowFolderBackgroundMenu(hwnd, folder,
                    (int)Math.Round(p.X), (int)Math.Round(p.Y));
                if (!shown) AppLog.Warn(LogCategory.Icon, "文件夹背景菜单不可用，已回退到内置菜单");
                return shown;
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Icon, "弹出文件夹背景菜单异常", ex);
                return false;
            }
            finally
            {
                FinishNativeMenu(shown);
            }
        }

        /// <summary>
        /// 原生菜单统一收尾。TrackPopupMenuEx 是同步模态循环，回来后必须：
        /// 解除键盘钩子抑制 → 恢复自动关闭 → 把 Popup 置前并交还焦点 → 允许按鼠标位置启动关闭倒计时。
        /// 放在 finally，成功 / 取消 / 异常都不留悬挂状态。
        /// </summary>
        private void FinishNativeMenu(bool menuShown)
        {
            _menuActive = false;
            _suppressAutoClose = false;

            // 原生菜单没弹出来时，接下来会走内置 WPF 菜单：
            // 焦点与自动关闭由那个菜单的 Closed 事件收尾，这里不要抢焦点、也不要起关闭倒计时。
            if (!menuShown) return;

            // ★ 菜单里选了「重命名」：交给本页内联编辑框（与 F2、WPF 回退菜单同一条路径）。
            //   延迟到 Background 优先级，避开 ContextMenu / Shell 菜单的焦点恢复竞态；
            //   编辑期间 StartCloseDelay 会被 _renameBox 短路，Popup 不会在输入时消失。
            var pending = _pendingRenameIcon;
            _pendingRenameIcon = null;
            if (pending != null)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (IsDisposed || !IsOpen) return;
                    BeginRenameIcon(pending);
                }));
                return;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (IsDisposed) return;
                ActivatePopup();
                // ★ 焦点只交回 RootBorder（ScrollViewer 的祖先）：RootBorder.PreviewKeyDown
                //   仍可收到 F2 / Delete；若聚焦到滚动内容里的图标按钮，ScrollViewer 的
                //   BringIntoView 可能把已恢复的 VerticalOffset 又改掉。
                Keyboard.Focus(RootBorder);
                // StartCloseDelay 内部会自行判断 _popupHasMouse / _targetButton.IsMouseOver
                _ = StartCloseDelay();
            }));
        }

        /// <summary>
        /// 自定义右键菜单（核心功能菜单）。
        /// 包含：打开、打开所在文件夹、剪切、复制、粘贴、重命名、删除、属性等常用功能。
        /// ★ 使用 AbsolutePoint 定位 + 主窗口作为 PlacementTarget，确保菜单层级高于 IconPage Popup。
        /// </summary>
        private void ShowCustomContextMenu(Button btn, CachedIcon icon)
        {
            var menu = new ContextMenu();
            bool isFileSystemItem = icon.IsFileSystemItem && !string.IsNullOrEmpty(icon.FilePath) &&
                                    (File.Exists(icon.FilePath) || Directory.Exists(icon.FilePath));

            // 1. 打开
            var openItem = new MenuItem { Header = "打开" };
            ToolTipHelper.Set(openItem, HelpContent.IconPage.IconMenu.Open);
            openItem.Click += (s, e) =>
            {
                try
                {
                    string path = icon.FilePath ?? icon.ExePath;
                    if (!string.IsNullOrEmpty(path))
                    {
                        AppLog.Action(LogCategory.Icon, $"打开图标「{icon.Name}」｜页面(ID={_pageMeta.Id})");
                        ShellItemService.Instance.OpenItem(path);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] 打开文件失败：{ex.Message}");
                }
                IsOpen = false;
            };
            menu.Items.Add(openItem);

            if (isFileSystemItem)
            {
                // 2. 打开所在文件夹
                var openFolderItem = new MenuItem { Header = "打开所在文件夹" };
                ToolTipHelper.Set(openFolderItem, HelpContent.IconPage.IconMenu.OpenFolder);
                openFolderItem.Click += (s, e) =>
                {
                    try
                    {
                        string path = icon.FilePath ?? string.Empty;
                        if (!string.IsNullOrEmpty(path))
                        {
                            // 用 /select, 参数打开所在文件夹并选中文件
                            WinProcess.Start(new ProcessStartInfo
                            {
                                FileName = "explorer.exe",
                                Arguments = $"/select,\"{path}\"",
                                UseShellExecute = true
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 打开所在文件夹失败：{ex.Message}");
                    }
                };
                menu.Items.Add(openFolderItem);

                menu.Items.Add(new Separator());

                // 3. 剪切
                var cutItem = new MenuItem { Header = "剪切" };
                ToolTipHelper.Set(cutItem, HelpContent.IconPage.IconMenu.Cut);
                cutItem.Click += (s, e) => CutSelectedIcon();
                menu.Items.Add(cutItem);

                // 4. 复制
                var copyItem = new MenuItem { Header = "复制" };
                ToolTipHelper.Set(copyItem, HelpContent.IconPage.IconMenu.Copy);
                copyItem.Click += (s, e) => CopySelectedIcon();
                menu.Items.Add(copyItem);

                // 5. 粘贴
                var pasteItem = new MenuItem { Header = "粘贴" };
                ToolTipHelper.Set(pasteItem, HelpContent.IconPage.IconMenu.Paste);
                pasteItem.Click += (s, e) => PasteFromClipboard();
                pasteItem.IsEnabled = Clipboard.ContainsFileDropList();
                menu.Items.Add(pasteItem);

                menu.Items.Add(new Separator());

                // 6. 重命名
                var renameItem = new MenuItem { Header = "重命名(F2)" };
                ToolTipHelper.Set(renameItem, HelpContent.IconPage.IconMenu.Rename);
                renameItem.Click += (s, e) =>
                {
                    // ★ 不直接调用 BeginRenameIcon，因为 ContextMenu 还未关闭，
                    //    关闭时会抢走焦点导致 TextBox 立刻 LostFocus。
                    //    改为设置标记，在 menu.Closed 中延迟执行。
                    _pendingRenameIcon = icon;
                };
                menu.Items.Add(renameItem);

                // 7. 删除
                var deleteItem = new MenuItem { Header = "删除" };
                ToolTipHelper.Set(deleteItem, HelpContent.IconPage.IconMenu.Delete);
                deleteItem.Click += (s, e) => DeleteIcon(icon);
                menu.Items.Add(deleteItem);

                menu.Items.Add(new Separator());

                // 8. 属性
                var propertiesItem = new MenuItem { Header = "属性" };
                ToolTipHelper.Set(propertiesItem, HelpContent.IconPage.IconMenu.Properties);
                propertiesItem.Click += (s, e) =>
                {
                    try
                    {
                        string path = icon.FilePath ?? string.Empty;
                        if (!string.IsNullOrEmpty(path))
                        {
                            // 调用 Shell 显示属性对话框
                            ShellItemService.Instance.ShowProperties(path);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconPage] 打开属性失败：{ex.Message}");
                    }
                };
                menu.Items.Add(propertiesItem);
            }

            // 菜单关闭后恢复自动关闭逻辑
            menu.Closed += (s, e) =>
            {
                _suppressAutoClose = false;

                // ★ 如果有待执行的重命名，延迟到菜单完全关闭后执行
                if (_pendingRenameIcon != null)
                {
                    var iconToRename = _pendingRenameIcon;
                    _pendingRenameIcon = null;
                    // ★ 用 Background 优先级确保 ContextMenu 的焦点恢复完全完成后才执行
                    //    Input 优先级可能与 ContextMenu 内部焦点恢复竞争导致 TextBox 无法获焦
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        BeginRenameIcon(iconToRename);
                    }));
                }
                else
                {
                    // ★ 将 Popup 窗口重新置为前台并聚焦，确保 F2 / Delete 等快捷键可用
                    //    （ContextMenu 关闭后焦点常回到桌面，单纯 Focus() 会静默失败）
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    {
                        ActivatePopup();
                        // ★ 与原生菜单收尾一致：焦点交回 RootBorder，不交给滚动内容里的按钮，
                        //   避免 BringIntoView 改动滚动位置（PreviewKeyDown 快捷键不受影响）。
                        Keyboard.Focus(RootBorder);
                    }));
                }

                // 如果鼠标不在页面区域，启动延迟关闭
                if (!IsMouseOver && !_targetButton.IsMouseOver)
                {
                    // StartCloseDelay 自带异常兜底并返回 Task，无需再包一层 async void Action
                    //（async void 的异常无法被调用方捕获，会直接冒到 Dispatcher 终止进程）。
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                    {
                        _ = StartCloseDelay();
                    }));
                }
            };

            // ★ 层级修复：使用 AbsolutePoint 定位 + 主窗口作为 PlacementTarget
            // 避免 AllowsTransparency=True Popup 内 ContextMenu 被遮挡
            try
            {
                var screenPoint = btn.PointToScreen(new WinPoint(0, btn.ActualHeight));
                var mainWindow = System.Windows.Application.Current.MainWindow;
                if (mainWindow != null)
                {
                    menu.PlacementTarget = mainWindow;
                    menu.Placement = WpfPlacementMode.AbsolutePoint;
                    menu.HorizontalOffset = screenPoint.X;
                    menu.VerticalOffset = screenPoint.Y;
                }
            }
            catch
            {
                // 定位失败时回退到默认（鼠标位置）
            }

            ApplySkinToContextMenu(menu);
            menu.IsOpen = true;
        }

        /// <summary>
        /// 页面级右键菜单（在 IconPage 空白处右键弹出）。
        /// 包含：打开文件夹、刷新并整理、粘贴、属性。
        /// 默认弹出文件夹背景的原生 Shell 菜单；开关关闭 / 页面无真实文件夹 / COM 失败时
        /// 回退到下方的内置 WPF 菜单（打开文件夹、刷新并整理、粘贴、属性）。
        /// </summary>
        private void ShowPageContextMenu()
        {
            _suppressAutoClose = true;
            CancelCloseDelay();

            if (_appConfig.UseNativeContextMenu && TryShowNativeBackgroundMenu())
                return;

            _suppressAutoClose = true;
            var menu = new ContextMenu();

            // 1. 打开文件夹（触发右上角「打开文件夹」按钮事件）
            var openFolderItem = new MenuItem { Header = "打开文件夹" };
            ToolTipHelper.Set(openFolderItem, HelpContent.IconPage.PageMenu.OpenFolder);
            openFolderItem.Click += (s, e) => OpenFolderBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, OpenFolderBtn));
            menu.Items.Add(openFolderItem);

            // 2. 刷新并整理（触发「刷新」按钮事件；整理已并入刷新流程，不再单列入口）
            var refreshItem = new MenuItem { Header = "刷新并整理" };
            ToolTipHelper.Set(refreshItem, HelpContent.IconPage.PageMenu.Refresh);
            refreshItem.Click += (s, e) => RefreshBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, RefreshBtn));
            menu.Items.Add(refreshItem);

            // 3. 粘贴
            var pasteItem = new MenuItem { Header = "粘贴" };
            ToolTipHelper.Set(pasteItem, HelpContent.IconPage.PageMenu.Paste);
            pasteItem.Click += (s, e) => PasteFromClipboard();
            pasteItem.IsEnabled = Clipboard.ContainsFileDropList();
            menu.Items.Add(pasteItem);

            menu.Items.Add(new Separator());

            // 4. 属性（打开 EditPageDialog 编辑当前页面）
            var propertiesItem = new MenuItem { Header = "属性" };
            ToolTipHelper.Set(propertiesItem, HelpContent.IconPage.PageMenu.Properties);
            propertiesItem.Click += (s, e) =>
            {
                try
                {
                    var dialog = new EditPageDialog(_pageMeta) { Owner = System.Windows.Application.Current.MainWindow };
                    bool? result = dialog.ShowDialog();
                    if (result == true && dialog.IsConfirmed && dialog.UpdatedPage != null)
                    {
                        // 同步页面元数据（标题/文件夹/图标），并刷新图标反映文件夹变化
                        _pageMeta.Title = dialog.UpdatedPage.Title;
                        _pageMeta.FolderPath = dialog.UpdatedPage.FolderPath;
                        _pageMeta.ButtonIconPath = dialog.UpdatedPage.ButtonIconPath;
                        UpdatePageFolderPath(_pageMeta.FolderPath);
                        _ = RefreshIconsAsync();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[IconPage] 打开页面属性失败：{ex.Message}");
                }
            };
            menu.Items.Add(propertiesItem);

            // 菜单关闭后恢复自动关闭逻辑并重新置前台
            menu.Closed += (s, e) =>
            {
                _suppressAutoClose = false;
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    ActivatePopup();
                    Keyboard.Focus(RootBorder);
                }));
                if (!IsMouseOver && !_targetButton.IsMouseOver)
                {
                    // StartCloseDelay 自带异常兜底并返回 Task，无需再包一层 async void Action
                    //（async void 的异常无法被调用方捕获，会直接冒到 Dispatcher 终止进程）。
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                    {
                        _ = StartCloseDelay();
                    }));
                }
            };

            // ★ 层级修复：使用 AbsolutePoint 定位 + 主窗口作为 PlacementTarget
            try
            {
                var pos = Mouse.GetPosition(RootBorder);
                var screenPoint = RootBorder.PointToScreen(new WinPoint(pos.X, pos.Y));
                var mainWindow = System.Windows.Application.Current.MainWindow;
                if (mainWindow != null)
                {
                    menu.PlacementTarget = mainWindow;
                    menu.Placement = WpfPlacementMode.AbsolutePoint;
                    menu.HorizontalOffset = screenPoint.X;
                    menu.VerticalOffset = screenPoint.Y;
                }
            }
            catch
            {
                // 定位失败时回退到默认（鼠标位置）
            }

            ApplySkinToContextMenu(menu);
            menu.IsOpen = true;
        }

        /// <summary>
        /// 判断右键源是否落在某个图标按钮内部（其 Tag 为 CachedIcon）。
        /// 用于区分「点中图标」和「空白区域」，决定弹出图标菜单还是页面菜单。
        /// </summary>
        private static bool IsInsideIconButton(DependencyObject source)
        {
            var d = source;
            while (d != null)
            {
                if (d is Button btn && btn.Tag is CachedIcon)
                    return true;
                d = VisualTreeHelper.GetParent(d);
            }
            return false;
        }

    }
}
