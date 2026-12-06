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
        /// - 有真实文件路径 → ShellContextMenuService 弹出系统右键菜单（含第三方扩展）
        /// - 无文件路径（内置图标） → WPF ContextMenu 回退
        /// 菜单命令执行后自动刷新页面图标以反映文件系统变化。
        /// </summary>
        private void ShowItemContextMenu(Button btn, CachedIcon icon)
        {
            _suppressAutoClose = true;
            CancelCloseDelay();

            // ★ 右键时自动选中该图标
            SelectIcon(icon);

            // 使用自定义右键菜单
            ShowCustomContextMenu(btn, icon);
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
                        if (_selectedIcon != null)
                        {
                            var selBtn = FindButtonForIcon(_selectedIcon);
                            if (selBtn != null)
                                Keyboard.Focus(selBtn);
                            else
                                Keyboard.Focus(RootBorder);
                        }
                        else
                        {
                            Keyboard.Focus(RootBorder);
                        }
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
        /// 包含：打开文件夹、刷新、整理、粘贴、属性。
        /// 「打开文件夹 / 刷新 / 整理」直接复用顶部按钮的现有事件，不新建事件；
        /// 「属性」打开 EditPageDialog 编辑当前页面。
        /// ★ 同样使用 AbsolutePoint 定位 + 主窗口作为 PlacementTarget，确保层级高于 IconPage Popup。
        /// </summary>
        private void ShowPageContextMenu()
        {
            _suppressAutoClose = true;
            CancelCloseDelay();

            var menu = new ContextMenu();

            // 1. 打开文件夹（触发右上角「打开文件夹」按钮事件）
            var openFolderItem = new MenuItem { Header = "打开文件夹" };
            ToolTipHelper.Set(openFolderItem, HelpContent.IconPage.PageMenu.OpenFolder);
            openFolderItem.Click += (s, e) => OpenFolderBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, OpenFolderBtn));
            menu.Items.Add(openFolderItem);

            // 2. 刷新（触发「刷新」按钮事件）
            var refreshItem = new MenuItem { Header = "刷新" };
            ToolTipHelper.Set(refreshItem, HelpContent.IconPage.PageMenu.Refresh);
            refreshItem.Click += (s, e) => RefreshBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, RefreshBtn));
            menu.Items.Add(refreshItem);

            // 3. 整理
            var organizeItem = new MenuItem { Header = "整理" };
            ToolTipHelper.Set(organizeItem, HelpContent.IconPage.PageMenu.Organize);
            organizeItem.Click += (s, e) => OrganizeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, OrganizeBtn));
            menu.Items.Add(organizeItem);

            // 4. 粘贴
            var pasteItem = new MenuItem { Header = "粘贴" };
            ToolTipHelper.Set(pasteItem, HelpContent.IconPage.PageMenu.Paste);
            pasteItem.Click += (s, e) => PasteFromClipboard();
            pasteItem.IsEnabled = Clipboard.ContainsFileDropList();
            menu.Items.Add(pasteItem);

            menu.Items.Add(new Separator());

            // 5. 属性（打开 EditPageDialog 编辑当前页面）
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
