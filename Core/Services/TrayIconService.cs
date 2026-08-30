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
        /// <summary>
        /// 托盘菜单专用渲染器：从皮肤色派生 ProfessionalColorTable，
        /// 使右键菜单获得圆角、渐变、悬停高亮等现代外观，且配色跟随皮肤切换。
        /// </summary>
        private readonly SkinAwareMenuRenderer _menuRenderer = new();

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
                ShowImageMargin = false,
                // 使用皮肤感知的专业渲染器（圆角、渐变、悬停高亮，配色跟随皮肤）
                Renderer = _menuRenderer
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

            // 圆角：WinForms 菜单没有 WPF 的 CornerRadius，只能在 Win32 层裁剪窗口区域。
            // ★ 必须等 Visible 后（尺寸已确定）再套 region —— Opening 时宽高还是 0。
            menu.VisibleChanged += (_, _) =>
            {
                if (menu.Visible)
                    ApplyRoundedRegion(menu);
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
        /// 给托盘菜单套圆角区域。
        /// <para>
        /// WinForms ContextMenuStrip 是普通顶层窗口（非分层），<c>SetWindowRgn</c> 有效；
        /// region 的所有权在调用后移交系统，由系统在替换 / 销毁时释放，无需手动 DeleteObject。
        /// 半径随 DPI 缩放（96 DPI 下 10px），避免高 DPI 下圆角过小看不出来。
        /// </para>
        /// </summary>
        private static void ApplyRoundedRegion(WinForms.ContextMenuStrip menu)
        {
            try
            {
                if (menu.Width <= 0 || menu.Height <= 0) return;

                double scale;
                try { scale = menu.DeviceDpi / 96.0; }
                catch { scale = 1.0; }

                int radius = (int)Math.Round(10 * scale);
                if (radius < 4) radius = 4;

                IntPtr rgn = NativeMethods.CreateRoundRectRgn(
                    0, 0, menu.Width + 1, menu.Height + 1, radius, radius);
                NativeMethods.SetWindowRgn(menu.Handle, rgn, true);
            }
            catch
            {
                // 圆角属于纯装饰，失败静默：菜单仍以方角正常显示，不影响任何功能
            }
        }

        /// <summary>
        /// 将当前皮肤 / 全局自定义颜色的画刷应用到托盘右键菜单（每次打开时调用，实时跟随）。
        /// 背景与文字色取自 <see cref="SkinThemeManager"/> 写入 Application 资源的画刷
        /// （已含全局自定义颜色的派生结果），并转换为 WinForms 颜色。
        /// 同时更新渲染器的 ProfessionalColorTable，使渐变/悬停/边框等高级效果也跟随皮肤。
        /// </summary>
        private static void ApplySkinToTrayMenu(WinForms.ContextMenuStrip menu)
        {
            try
            {
                var app = System.Windows.Application.Current;
                if (app == null || menu == null) return;

                // 托盘菜单是 WinForms 控件（拿不到 WPF 样式），只能取实际颜色值。
                //
                // ★ 与主菜单（WPF ContextMenu）保持视觉一致：
                //   主菜单用 ND.ContextMenu 样式 → 底色 Surface.Dialog、文字 Text.Primary，
                //   二者均由 SkinThemeManager 从皮肤集中派生。托盘菜单读取同一对画刷，
                //   即可得到与主菜单完全一致的底色与文字色（WinForms 做不了圆角，但配色一致）。
                //
                //   注意这里【不】读 Skin.Base / Skin.Text —— 那是 dock 栏本身的装饰色，
                //   若托盘菜单用它，就会与主菜单（对话框风格）产生割裂。
                var bg = app.TryFindResource("Surface.Dialog") as System.Windows.Media.SolidColorBrush;
                var fg = app.TryFindResource("Text.Primary") as System.Windows.Media.SolidColorBrush;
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

                // 同步更新渲染器颜色表（渐变、悬停高亮、选中态、边框）
                if (menu.Renderer is SkinAwareMenuRenderer renderer)
                    renderer.UpdateColors(bgColor, fgColor);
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

    /// <summary>
    /// 皮肤感知的 WinForms 菜单渲染器：从皮肤底色/文字色派生 ProfessionalColorTable，
    /// 使托盘右键菜单获得现代视觉外观（渐变背景、圆角、悬停高亮），且配色实时跟随皮肤切换。
    /// </summary>
    /// <remarks>
    /// <para>WinForms ContextMenuStrip 无法使用 WPF 样式，唯一的美化途径是自定义
    /// ToolStripProfessionalRenderer + ProfessionalColorTable。本类据此实现：</para>
    /// <list type="bullet">
    ///   <item>菜单背景：使用皮肤底色的轻微渐变（比纯色更有层次）</item>
    ///   <item>悬停/选中项：从皮肤底色派生高亮色（亮底加深，暗底提亮）</item>
    ///   <item>边框/分隔线：半透明衍生色，不抢夺内容注意力</item>
    ///   <item>图片边距区域：与菜单背景一致（隐藏图标列后此区仍占位）</item>
    /// </list>
    /// </remarks>
    internal class SkinAwareMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        private Drawing.Color _bgColor = Drawing.Color.FromArgb(0xFF, 0xC5, 0xDC, 0xFF); // 默认蓝
        private Drawing.Color _fgColor = Drawing.Color.FromArgb(0xFF, 0x1F, 0x1F, 0x1F);   // 默认深字

        public SkinAwareMenuRenderer() : base(new SkinColorTable())
        {
        }

        /// <summary>
        /// 每次托盘菜单打开前调用，用当前皮肤色更新颜色表。
        /// </summary>
        public void UpdateColors(Drawing.Color bg, Drawing.Color fg)
        {
            _bgColor = bg;
            _fgColor = fg;
            if (ColorTable is SkinColorTable tbl)
                tbl.UpdateFrom(bg, fg);
        }
    }

    /// <summary>
    /// 从皮肤底色和文字色派生全部 ProfessionalColorTable 色值的颜色表。
    /// 所有颜色均从 bg/fg 计算，无硬编码 —— 切换皮肤时整体跟随。
    /// </summary>
    internal class SkinColorTable : WinForms.ProfessionalColorTable
    {
        private Drawing.Color _bg;
        private Drawing.Color _fg;

        public void UpdateFrom(Drawing.Color bg, Drawing.Color fg)
        {
            _bg = bg;
            _fg = fg;
        }

        // ★ 所有派生色一律【朝文字色 fg 的方向混合】，与 SkinThemeManager.ApplyShellPalette 完全同源：
        //   亮底 → fg 是深色 → 悬停变暗；暗底 → fg 是浅色 → 悬停变亮。
        //   这样无论底色明暗，悬停/描边与底色的差异只会增大、不会消失（历史 Darken 写法在暗底会失效）。
        //   混合比例也与主菜单令牌一一对应，保证两者视觉一致。

        // ---- 菜单背景 / 边框（对应 Border.Default = Mix(surface, text, 0.20)）----
        public override Drawing.Color MenuBorder => Mix(_bg, _fg, 0.20f);
        public override Drawing.Color MenuStripGradientBegin => _bg;
        public override Drawing.Color MenuStripGradientEnd => _bg;

        // ---- 菜单项（悬停对应 Surface.Hover ≈ 8%，按下对应 Surface.Pressed ≈ 14%）----
        public override Drawing.Color MenuItemBorder => Mix(_bg, _fg, 0.20f);
        public override Drawing.Color MenuItemPressedGradientBegin => Mix(_bg, _fg, 0.14f);
        public override Drawing.Color MenuItemPressedGradientEnd => Mix(_bg, _fg, 0.14f);
        public override Drawing.Color MenuItemSelectedGradientBegin => Mix(_bg, _fg, 0.08f);
        public override Drawing.Color MenuItemSelectedGradientEnd => Mix(_bg, _fg, 0.08f);

        // ---- 图片边距（隐藏图标列后仍需与背景融合）----
        public override Drawing.Color ImageMarginGradientBegin => _bg;
        public override Drawing.Color ImageMarginGradientEnd => _bg;
        public override Drawing.Color ImageMarginRevealedGradientBegin => _bg;
        public override Drawing.Color ImageMarginRevealedGradientEnd => _bg;

        // ---- 分隔线（对应 Border.Subtle = 10%）----
        public override Drawing.Color SeparatorDark => Mix(_bg, _fg, 0.10f);
        public override Drawing.Color SeparatorLight => Mix(_bg, _fg, 0.06f);

        // ---- 选中/悬停时的文字色由菜单项 Foreground 属性控制（已在 ApplySkinToTrayMenu 中设置）----

        // ---- 工具栏相关（ContextMenuStrip 不使用，但必须重写避免默认蓝色泄漏）----
        public override Drawing.Color ToolStripBorder => Mix(_bg, _fg, 0.20f);
        public override Drawing.Color ToolStripGradientBegin => _bg;
        public override Drawing.Color ToolStripGradientEnd => _bg;
        public override Drawing.Color ToolStripContentPanelGradientBegin => _bg;
        public override Drawing.Color ToolStripContentPanelGradientEnd => _bg;
        public override Drawing.Color OverflowButtonGradientBegin => _bg;
        public override Drawing.Color OverflowButtonGradientEnd => _bg;
        public override Drawing.Color ButtonSelectedHighlight => Transparent(_bg);
        public override Drawing.Color ButtonPressedHighlight => Transparent(_bg);
        public override Drawing.Color ButtonSelectedBorder => Transparent(_bg);
        public override Drawing.Color ButtonPressedBorder => Transparent(_bg);
        public override Drawing.Color CheckBackground => Transparent(_bg);
        public override Drawing.Color CheckPressedBackground => Transparent(_bg);
        public override Drawing.Color CheckSelectedBackground => Transparent(_bg);
        public override Drawing.Color GripDark => Transparent(_bg);
        public override Drawing.Color GripLight => Transparent(_bg);

        #region 颜色工具方法

        /// <summary>
        /// 线性混合两色（t 为 b 的占比）。
        /// 与 SkinThemeManager.Mix 同源 —— 保证托盘菜单与主菜单的派生结果完全一致。
        /// Lighten / Darken / AlphaBlend 已移除：它们朝固定黑白方向派生，
        /// 在暗底上会让悬停变得更暗而不可见。
        /// </summary>
        private static Drawing.Color Mix(Drawing.Color a, Drawing.Color b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return Drawing.Color.FromArgb(a.A,
                (byte)(a.R + (b.R - a.R) * t),
                (byte)(a.G + (b.G - a.G) * t),
                (byte)(a.B + (b.B - a.B) * t));
        }

        private static Drawing.Color Transparent(Drawing.Color c)
        {
            return Drawing.Color.FromArgb(0, c.R, c.G, c.B);
        }

        #endregion
    }
}
