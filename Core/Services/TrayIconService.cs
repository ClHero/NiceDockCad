using NiceDockCad.Core.Helpers;
using System.Windows;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 系统托盘服务 - 基于WinForms NotifyIcon
    /// 双击显示/隐藏Dock，右键菜单提供快捷操作
    /// </summary>
    public class TrayIconService : IDisposable
    {
        private readonly WinForms.NotifyIcon _notifyIcon;
        private Window? _mainWindow;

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

            // 构建右键菜单（与主界面菜单功能一致、名称一致、排列一致）
            // 托盘独有：显示/隐藏 Dock；主界面独有：锁定/解锁位置
            var menu = new WinForms.ContextMenuStrip();

            var toggleItem = new WinForms.ToolStripMenuItem("显示/隐藏 Dock");
            toggleItem.Click += (_, _) => ToggleDock();
            menu.Items.Add(toggleItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());

            menu.Items.Add("新建页面", null, (_, _) => AddPageRequested?.Invoke());
            menu.Items.Add("管理页面", null, (_, _) => ManagePagesRequested?.Invoke());
            menu.Items.Add(new WinForms.ToolStripSeparator());

            menu.Items.Add("设置", null, (_, _) => SettingsRequested?.Invoke());
            menu.Items.Add(new WinForms.ToolStripSeparator());

            menu.Items.Add("退出", null, (_, _) => ExitRequested?.Invoke());

            // 菜单打开前动态更新显示/隐藏文字（参照主界面锁定/解锁的 Header 切换模式）
            menu.Opening += (_, _) =>
            {
                if (_mainWindow != null)
                {
                    toggleItem.Text = _mainWindow.Visibility == Visibility.Visible
                        ? "🔲 隐藏 Dock"
                        : "🔳 显示 Dock";
                }
            };

            _notifyIcon.ContextMenuStrip = menu;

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

        private void ToggleDock()
        {
            if (_mainWindow == null) return;

            if (_mainWindow.Visibility == Visibility.Visible)
                HideDockRequested?.Invoke();
            else
                ShowDockRequested?.Invoke();
        }

        private static Drawing.Icon BuildDefaultIcon()
        {
            // 从 logo.png 加载图标，替换 logo.png 即可更新托盘图标
            string logoPath = PathHelper.GetFullPath("Resources/Main/logo.png");
            if (System.IO.File.Exists(logoPath))
            {
                try
                {
                    using var bitmap = new Drawing.Bitmap(logoPath);
                    // 缩放为适合系统托盘的尺寸
                    using var resized = new Drawing.Bitmap(bitmap, new Drawing.Size(64, 64));
                    var iconHandle = resized.GetHicon();
                    return Drawing.Icon.FromHandle(iconHandle);
                }
                catch
                {
                    // 加载失败时回退到蓝色方块
                }
            }

            // 回退图标：蓝色方块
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
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
    }
}
