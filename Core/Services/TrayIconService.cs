using NiceDockCad.Core.Helpers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 系统托盘服务 - 基于WinForms NotifyIcon（图标/气泡仍走 WinForms，菜单改用 WPF）
    /// 双击显示/隐藏Dock，右键菜单提供快捷操作
    /// </summary>
    public class TrayIconService : IDisposable
    {
        private readonly WinForms.NotifyIcon _notifyIcon;
        private Window? _mainWindow;

        /// <summary>
        /// 托盘右键菜单：WPF ContextMenu（懒建，之后复用）。
        /// <para>
        /// ★ 为什么不再用 WinForms ContextMenuStrip：它拿不到 WPF 样式，只能靠
        /// ToolStripProfessionalRenderer 凑颜色和圆角，图标列、圆角、阴影、行高、间距
        /// 与主界面菜单永远对不齐。换成 WPF 菜单后，两个菜单共用
        /// ND.ContextMenu / ND.MenuItem（同一份皮肤 DynamicResource），改一处两处同时生效。
        /// </para>
        /// </summary>
        private ContextMenu? _wpfMenu;
        private MenuItem? _toggleItem;
        private TextBlock? _toggleIcon;

        public event Action? ShowDockRequested;
        public event Action? HideDockRequested;
        public event Action? AddPageRequested;
        public event Action? ManagePagesRequested;
        public event Action? SettingsRequested;
        public event Action? ExitRequested;

        public TrayIconService()
        {
            _notifyIcon = new WinForms.NotifyIcon
            {
                Visible = true,
                Text = "NiceDockCad"
            };

            // 双击切换显示/隐藏
            _notifyIcon.MouseDoubleClick += OnDoubleClick;
            // 右键弹出 WPF 菜单（必须等按钮抬起再开，否则右键事件会接着落到刚弹出的菜单上）
            _notifyIcon.MouseUp += OnMouseUp;

            // 默认图标（灰色方块占位，后续可替换为资源图标）
            _notifyIcon.Icon = BuildDefaultIcon();
        }

        public void SetMainWindow(Window window)
        {
            _mainWindow = window;
        }

        public void UpdateTooltip(string text)
        {
            _notifyIcon.Text = text.Length > 63 ? text.Substring(0, 60) + "..." : text;
        }

        private void OnDoubleClick(object? sender, WinForms.MouseEventArgs e)
        {
            if (e.Button == WinForms.MouseButtons.Left)
                ToggleDock();
        }

        private void OnMouseUp(object? sender, WinForms.MouseEventArgs e)
        {
            if (e.Button == WinForms.MouseButtons.Right)
                ShowContextMenu();
        }

        private void ToggleDock()
        {
            if (_mainWindow == null) return;

            if (_mainWindow.Visibility == Visibility.Visible)
                HideDockRequested?.Invoke();
            else
                ShowDockRequested?.Invoke();
        }

        /// <summary>
        /// 在光标位置弹出 WPF 右键菜单。
        /// <para>
        /// 托盘回调来自 WinForms 消息循环，排到 WPF 队列里再开菜单，保证在 UI 线程上构造/打开。
        /// Placement=MousePoint 由 WPF 自己取当前光标位置并按 DPI 换算，不需要手动算坐标。
        /// </para>
        /// </summary>
        private void ShowContextMenu()
        {
            var app = Application.Current;
            if (app == null) return;

            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var menu = _wpfMenu ??= BuildContextMenu();
                    UpdateToggleState();

                    // 同一实例重复打开：先关再开，否则第二次点托盘图标不会重新定位
                    if (menu.IsOpen) menu.IsOpen = false;
                    menu.Placement = PlacementMode.MousePoint;
                    menu.IsOpen = true;
                }
                catch
                {
                    // 菜单弹出失败不影响托盘其它功能（双击显示/隐藏仍可用）
                }
            }), DispatcherPriority.Normal);
        }

        private ContextMenu BuildContextMenu()
        {
            var builder = new DockContextMenuService
            {
                OnToggleDock = ToggleDock,
                OnHide = () => HideDockRequested?.Invoke(),
                OnAddPage = () => AddPageRequested?.Invoke(),
                OnManagePages = () => ManagePagesRequested?.Invoke(),
                OnSettings = () => SettingsRequested?.Invoke(),
                OnExit = () => ExitRequested?.Invoke()
            };

            var menu = builder.CreateTrayContextMenu(IsDockVisible);

            // 缓存首项（显示/隐藏 Dock），每次弹出按真实可见性刷新文字与图标
            if (menu.Items.Count > 0 && menu.Items[0] is MenuItem toggle)
            {
                _toggleItem = toggle;
                _toggleIcon = toggle.Icon as TextBlock;
            }

            return menu;
        }

        private bool IsDockVisible => _mainWindow != null && _mainWindow.Visibility == Visibility.Visible;

        /// <summary>
        /// 菜单弹出前刷新「显示 / 隐藏 Dock」这一项：
        /// 文字与字形同步换，避免出现"文字说显示、图标还是隐藏"的错位。
        /// </summary>
        private void UpdateToggleState()
        {
            if (_toggleItem == null) return;

            bool visible = IsDockVisible;
            _toggleItem.Header = visible ? "隐藏 Dock" : "显示 Dock";
            if (_toggleIcon != null)
                _toggleIcon.Text = visible
                    ? DockContextMenuService.GlyphHide
                    : DockContextMenuService.GlyphShow;
        }

        private static Drawing.Icon BuildDefaultIcon()
        {
            // 优先从程序集内嵌资源加载 logo（单文件发布后 exe 复制到任意目录，托盘图标仍正常）
            try
            {
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                string resourceName = $"{assembly.GetName().Name}.Resources.Main.logo.png";
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream != null)
                {
                    using var bitmap = new Drawing.Bitmap(stream);
                    // 缩放为适合系统托盘的尺寸
                    using var resized = new Drawing.Bitmap(bitmap, new Drawing.Size(64, 64));
                    var iconHandle = resized.GetHicon();
                    return Drawing.Icon.FromHandle(iconHandle);
                }
            }
            catch
            {
                // 加载失败时回退到文件系统 / 蓝色方块
            }

            // 回退：从 exe 旁文件加载（开发环境 / 遗留目录）
            string logoPath = PathHelper.GetFullPath("Resources/Main/logo.png");
            if (System.IO.File.Exists(logoPath))
            {
                try
                {
                    using var bitmap = new Drawing.Bitmap(logoPath);
                    using var resized = new Drawing.Bitmap(bitmap, new Drawing.Size(64, 64));
                    var iconHandle = resized.GetHicon();
                    return Drawing.Icon.FromHandle(iconHandle);
                }
                catch
                {
                    // 继续回退到蓝色方块
                }
            }

            // 最终回退图标：蓝色方块
            var fallback = new Drawing.Bitmap(16, 16);
            using (var g = Drawing.Graphics.FromImage(fallback))
            {
                g.Clear(Drawing.Color.Transparent);
                g.FillRectangle(Drawing.Brushes.DodgerBlue, 2, 2, 12, 12);
            }
            var fallbackHandle = fallback.GetHicon();
            return Drawing.Icon.FromHandle(fallbackHandle);
        }

        public void Dispose()
        {
            if (_wpfMenu != null)
            {
                _wpfMenu.IsOpen = false;
                _wpfMenu = null;
            }

            _notifyIcon.Visible = false;
            _notifyIcon.MouseUp -= OnMouseUp;
            _notifyIcon.MouseDoubleClick -= OnDoubleClick;
            _notifyIcon.Dispose();
        }
    }
}
