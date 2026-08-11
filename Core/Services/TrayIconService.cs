using NiceDockCad.Core.Helpers;
using System.Windows;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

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
            var menu = new WinForms.ContextMenuStrip
            {
                // 隐藏左侧图标列（默认灰色竖条 + 空图标槽位），菜单项顶格显示
                ShowImageMargin = false
            };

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

            // 菜单打开前动态更新显示/隐藏文字 + 应用当前皮肤/全局颜色配色
            // （托盘是 WinForms 菜单，无法用 WPF DynamicResource，故每次打开时读取当前画刷转 WinForms 颜色，实时跟随）
            menu.Opening += (_, _) =>
            {
                if (_mainWindow != null)
                {
                    toggleItem.Text = _mainWindow.Visibility == Visibility.Visible
                        ? "🔲 隐藏 Dock"
                        : "🔳 显示 Dock";
                }
                ApplySkinToTrayMenu(menu);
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

        /// <summary>
        /// 将当前皮肤 / 全局自定义颜色的画刷应用到托盘右键菜单（每次打开时调用，实时跟随）。
        /// 背景与文字色取自 <see cref="SkinThemeManager"/> 写入 Application 资源的画刷
        /// （已含全局自定义颜色的派生结果），并转换为 WinForms 颜色。
        /// </summary>
        private static void ApplySkinToTrayMenu(WinForms.ContextMenuStrip menu)
        {
            try
            {
                var app = System.Windows.Application.Current;
                if (app == null || menu == null) return;

                var bg = app.TryFindResource("SkinDialogBackground") as System.Windows.Media.SolidColorBrush;
                var fg = app.TryFindResource("SkinDialogForeground") as System.Windows.Media.SolidColorBrush;
                if (bg == null || fg == null) return;

                Drawing.Color bgColor = Drawing.Color.FromArgb(bg.Color.A, bg.Color.R, bg.Color.G, bg.Color.B);
                Drawing.Color fgColor = Drawing.Color.FromArgb(fg.Color.A, fg.Color.R, fg.Color.G, fg.Color.B);

                menu.BackColor = bgColor;
                menu.ForeColor = fgColor;
                foreach (WinForms.ToolStripItem item in menu.Items)
                {
                    item.BackColor = bgColor;
                    item.ForeColor = fgColor;
                }
            }
            catch
            {
                // 皮肤应用失败不阻塞托盘菜单
            }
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
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
    }
}
