using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NiceDockCad.Dialogs
{
    /// <summary>
    /// 页面列表项ViewModel
    /// </summary>
    public class PageListItem
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string FolderPath { get; set; } = string.Empty;
        public ImageSource? IconSource { get; set; }
    }

    public partial class ManagePagesDialog : Window
    {
        private readonly AppConfig _appConfig;
        private readonly IConfigService _configService;
        private readonly IconCacheService _iconCache;
        private readonly ObservableCollection<PageListItem> _items = new();

        public event Action? PagesChanged;

        public ManagePagesDialog(AppConfig appConfig, IConfigService configService, IconCacheService iconCache)
        {
            InitializeComponent();
            _appConfig = appConfig;
            _configService = configService;
            _iconCache = iconCache;

            PagesListBox.ItemsSource = _items;
            _ = LoadPagesAsync();

            // ★ 与 AddPageDialog 一致：窗口首次绘制前同步居中到主窗口所在屏幕工作区中央，
            //    用 SourceInitialized + 同步定位，消除 CenterWindow 异步导致的左上角闪现。
            SourceInitialized += (s, e) => IconDialogHelper.CenterOnOwnerMonitorImmediate(this);
        }

        #region 横向滚动支持
        /// <summary>
        /// 鼠标滚轮横向滚动：当鼠标悬停在标题/路径的 ScrollViewer 上时，
        /// 滚轮直接控制横向滚动（无需按 Shift）
        /// </summary>
        private void PagesListBox_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            // 从鼠标事件源向上查找 Tag="ScrollText" 的 ScrollViewer
            var scrollViewer = FindScrollTextParent(e.OriginalSource as DependencyObject);
            if (scrollViewer == null) return;

            // 只有当内容确实超出时才处理横向滚动
            if (scrollViewer.ScrollableWidth <= 0) return;

            double newOffset = scrollViewer.HorizontalOffset - e.Delta;
            scrollViewer.ScrollToHorizontalOffset(newOffset);
            e.Handled = true;
        }

        /// <summary>
        /// 向上查找 Tag="ScrollText" 的 ScrollViewer 父元素
        /// </summary>
        private static ScrollViewer? FindScrollTextParent(DependencyObject? obj)
        {
            while (obj != null)
            {
                if (obj is ScrollViewer sv && sv.Tag?.ToString() == "ScrollText")
                    return sv;
                obj = VisualTreeHelper.GetParent(obj);
            }
            return null;
        }
        #endregion

        private async Task LoadPagesAsync()
        {
            _items.Clear();
            foreach (var pageId in _appConfig.PagesOrder)
            {
                var meta = await _configService.LoadPageMetaAsync(pageId);
                if (meta == null) continue;

                var item = new PageListItem
                {
                    Id = pageId,
                    Title = meta.Title,
                    FolderPath = meta.FolderPath
                };

                // 加载按钮图标
                if (!string.IsNullOrEmpty(meta.ButtonIconPath))
                {
                    item.IconSource = Core.Helpers.IconHelper.LoadBitmapSource(meta.ButtonIconPath);
                }

                _items.Add(item);
            }
        }

        // ★ 以下四个事件处理器是 async void：异常无法被调用方捕获，会直接冒到 Dispatcher 导致崩溃，
        //   因此每个方法体内都必须自带 try-catch（MainWindow 与其余对话框的 async void 处理器此前均已具备）。

        private async void MoveUp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is not Button btn || btn.Tag is not string id) return;
                int index = _appConfig.PagesOrder.IndexOf(id);
                if (index <= 0) return;

                _appConfig.PagesOrder.RemoveAt(index);
                _appConfig.PagesOrder.Insert(index - 1, id);
                await _configService.SaveAppConfigAsync(_appConfig);
                RefreshListOrder();
                PagesChanged?.Invoke();

                var item = _items.FirstOrDefault(i => i.Id == id);
                string title = item?.Title ?? string.Empty;
                string label = string.IsNullOrEmpty(title) ? $"ID={id}" : $"「{title}」(ID={id})";
                int newPos = _appConfig.PagesOrder.IndexOf(id) + 1;
                AppLog.Action(LogCategory.Page,
                    $"上移页面 {label}｜新位置={newPos}/{_appConfig.PagesOrder.Count}");
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Page, "上移页面失败", ex);
            }
        }

        private async void MoveDown_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is not Button btn || btn.Tag is not string id) return;
                int index = _appConfig.PagesOrder.IndexOf(id);
                if (index < 0 || index >= _appConfig.PagesOrder.Count - 1) return;

                _appConfig.PagesOrder.RemoveAt(index);
                _appConfig.PagesOrder.Insert(index + 1, id);
                await _configService.SaveAppConfigAsync(_appConfig);
                RefreshListOrder();
                PagesChanged?.Invoke();

                var item = _items.FirstOrDefault(i => i.Id == id);
                string title = item?.Title ?? string.Empty;
                string label = string.IsNullOrEmpty(title) ? $"ID={id}" : $"「{title}」(ID={id})";
                int newPos = _appConfig.PagesOrder.IndexOf(id) + 1;
                AppLog.Action(LogCategory.Page,
                    $"下移页面 {label}｜新位置={newPos}/{_appConfig.PagesOrder.Count}");
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Page, "下移页面失败", ex);
            }
        }

        private void RefreshListOrder()
        {
            // 按PagesOrder顺序重排列表
            var ordered = _appConfig.PagesOrder
                .Select(id => _items.FirstOrDefault(i => i.Id == id))
                .Where(i => i != null)
                .ToList();

            _items.Clear();
            foreach (var item in ordered)
                _items.Add(item!);
        }

        private async void Edit_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is not Button btn || btn.Tag is not string id) return;
                var meta = await _configService.LoadPageMetaAsync(id);
                if (meta == null) return;
                string oldTitle = meta.Title;

                var dialog = new EditPageDialog(meta);
                dialog.Owner = this;
                if (dialog.ShowDialog() == true && dialog.IsConfirmed && dialog.UpdatedPage != null)
                {
                    await _configService.SavePageMetaAsync(dialog.UpdatedPage);
                    await LoadPagesAsync();
                    PagesChanged?.Invoke();
                    AppLog.Action(LogCategory.Page,
                        $"修改页面属性｜ID={id}｜旧标题={oldTitle}｜新标题={dialog.UpdatedPage.Title}｜文件夹={dialog.UpdatedPage.FolderPath}");
                }
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Page, "编辑页面失败", ex);
            }
        }

        private async void Delete_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is not Button btn || btn.Tag is not string id) return;

                // 统一走 PageManagerService 的带确认删除入口（与主界面右键删除共用同一逻辑，
                // 确认框会带上页面标题，让用户明确知道删的是哪一个）
                var manager = new PageManagerService(_configService);
                if (!await manager.DeletePageWithConfirmAsync(id)) return;

                // 同步内存中的 AppConfig（与 MainWindow 共享同一对象引用，无需重新从文件加载）
                _appConfig.PagesOrder.Remove(id);
                // ★ 这里不再 ClearAllCache()：删除页面时 PageManagerService.DeletePageAsync 已按页清理
                //   该页的磁盘缓存 / 内存图标数据。整库清空会让「没动的页面」也被迫重新扫描、重新提取图标，
                //   表现为“删一个页面，别的页面全在重载图标”。
                await LoadPagesAsync();
                PagesChanged?.Invoke();
            }
            catch (Exception ex)
            {
                AppLog.Error(LogCategory.Page, "删除页面失败", ex);
            }
        }

        private void DoneBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
