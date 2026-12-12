using NiceDockCad.Help;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 停靠栏右键菜单构建服务
    /// 负责创建主窗口和各元素的右键菜单
    /// </summary>
    public class DockContextMenuService
    {
        // 图标字形：与设置页 / 各对话框同一套 Segoe MDL2 Assets，
        // 避免再出现 "🔒/🔓" 这类彩色 emoji —— emoji 会跟随系统 emoji 字体，
        // 在深色皮肤下颜色不可控，且与设计系统的 18px 图标列对不齐。
        internal const string GlyphLock = "\uE72E";
        internal const string GlyphUnlock = "\uE785";
        // 隐藏/显示用「移出视野 / 移回视野」字形（E89F / E8A0），不随停靠方向变化；
        // 不用 E921（一条横线）—— 在菜单里会被误读成分隔线。
        internal const string GlyphHide = "\uE89F";
        internal const string GlyphShow = "\uE8A0";
        internal const string GlyphAdd = "\uE710";
        internal const string GlyphManage = "\uE8FD";
        internal const string GlyphSettings = "\uE713";
        internal const string GlyphExit = "\uE7E8";

        /// <summary>
        /// 锁定/解锁点击回调
        /// </summary>
        public Action? OnToggleLock { get; set; }

        /// <summary>
        /// 隐藏界面点击回调（带滑出动画，与托盘 / 全局热键走同一个 HideDock 入口）
        /// </summary>
        public Action? OnHide { get; set; }

        /// <summary>
        /// 新建页面点击回调
        /// </summary>
        public Action? OnAddPage { get; set; }

        /// <summary>
        /// 管理页面点击回调
        /// </summary>
        public Action? OnManagePages { get; set; }

        /// <summary>
        /// 设置点击回调
        /// </summary>
        public Action? OnSettings { get; set; }

        /// <summary>
        /// 退出点击回调
        /// </summary>
        public Action? OnExit { get; set; }

        /// <summary>
        /// 创建主窗口右键菜单
        /// </summary>
        /// <param name="isLocked">当前是否锁定位置</param>
        public ContextMenu CreateMainContextMenu(bool isLocked)
        {
            var menu = new ContextMenu();
            ApplyMenuChrome(menu);

            // 锁定/解锁
            var lockItem = CreateItem(isLocked ? "解锁位置" : "锁定位置",
                                      isLocked ? GlyphUnlock : GlyphLock,
                                      OnToggleLock);
            lockItem.IsChecked = isLocked;
            ToolTipHelper.Set(lockItem, HelpContent.Dock.LockToggle);
            menu.Items.Add(lockItem);

            // 隐藏界面（新增）：与托盘「隐藏 Dock」同一动作，带滑出动画
            var hideItem = CreateItem("隐藏界面", GlyphHide, OnHide);
            ToolTipHelper.Set(hideItem, "把主界面滑出屏幕隐藏，可从托盘图标或全局快捷键唤回");
            menu.Items.Add(hideItem);

            menu.Items.Add(new Separator());

            // 新建页面
            var addItem = CreateItem("新建页面", GlyphAdd, OnAddPage);
            ToolTipHelper.Set(addItem, HelpContent.Dock.AddPage);
            menu.Items.Add(addItem);

            // 管理页面
            var manageItem = CreateItem("管理页面", GlyphManage, OnManagePages);
            ToolTipHelper.Set(manageItem, HelpContent.Dock.ManagePages);
            menu.Items.Add(manageItem);

            menu.Items.Add(new Separator());

            // 设置
            var settingsItem = CreateItem("设置", GlyphSettings, OnSettings);
            ToolTipHelper.Set(settingsItem, HelpContent.Dock.Settings);
            menu.Items.Add(settingsItem);

            menu.Items.Add(new Separator());

            // 退出
            var exitItem = CreateItem("退出", GlyphExit, OnExit);
            ToolTipHelper.Set(exitItem, HelpContent.Dock.Exit);
            menu.Items.Add(exitItem);

            // ★ 应用皮肤画刷（与对话框/IconPage 右键菜单一致，跟随主界面皮肤）
            SkinThemeManager.ApplyToContextMenu(menu);

            return menu;
        }

        /// <summary>
        /// 创建托盘图标的右键菜单。
        /// <para>
        /// ★ 这里也用 WPF <see cref="ContextMenu"/>（而不是 WinForms ContextMenuStrip）：
        /// 托盘菜单此前只能用 ToolStripProfessionalRenderer 拿圆角/配色"凑"出来，
        /// 图标列、圆角、阴影、间距全都与主界面菜单不一致。改用 WPF 菜单后两者共用
        /// ND.ContextMenu / ND.MenuItem，皮肤切换也是同一条 DynamicResource 通路。
        /// 托盘侧只多一项「显示/隐藏 Dock」，由调用方按当前可见性设置 <paramref name="isDockVisible"/>。
        /// </para>
        /// </summary>
        public ContextMenu CreateTrayContextMenu(bool isDockVisible)
        {
            var menu = new ContextMenu();
            ApplyMenuChrome(menu);

            var toggleItem = CreateItem(isDockVisible ? "隐藏 Dock" : "显示 Dock",
                                        isDockVisible ? GlyphHide : GlyphShow,
                                        OnToggleDock);
            ToolTipHelper.Set(toggleItem, "显示或隐藏主界面（双击托盘图标同样有效）");
            menu.Items.Add(toggleItem);

            menu.Items.Add(new Separator());

            var addItem = CreateItem("新建页面", GlyphAdd, OnAddPage);
            ToolTipHelper.Set(addItem, HelpContent.Dock.AddPage);
            menu.Items.Add(addItem);

            var manageItem = CreateItem("管理页面", GlyphManage, OnManagePages);
            ToolTipHelper.Set(manageItem, HelpContent.Dock.ManagePages);
            menu.Items.Add(manageItem);

            menu.Items.Add(new Separator());

            var settingsItem = CreateItem("设置", GlyphSettings, OnSettings);
            ToolTipHelper.Set(settingsItem, HelpContent.Dock.Settings);
            menu.Items.Add(settingsItem);

            menu.Items.Add(new Separator());

            var exitItem = CreateItem("退出", GlyphExit, OnExit);
            ToolTipHelper.Set(exitItem, HelpContent.Dock.Exit);
            menu.Items.Add(exitItem);

            SkinThemeManager.ApplyToContextMenu(menu);
            return menu;
        }

        /// <summary>
        /// 显示/隐藏 Dock 切换回调（仅托盘菜单用）。
        /// ★ 传动作而不是布尔值：菜单是复用实例，点击时才真正判断方向，
        /// 否则会按"菜单创建那一刻"的可见性去切，主界面状态一变就切反。
        /// </summary>
        public Action? OnToggleDock { get; set; }

        /// <summary>
        /// 菜单整体外观：最小宽度与设计系统的度量对齐，避免短项把菜单挤成窄条。
        /// </summary>
        private static void ApplyMenuChrome(ContextMenu menu)
        {
            menu.MinWidth = 176;
            // 从托盘图标（任务栏附近）弹出时，菜单默认向下展开会超出屏幕下沿，
            // 允许系统自动翻转/贴边，避免只看到半个菜单。
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        }

        /// <summary>
        /// 统一构造带图标字形菜单项。图标用 14px 的等宽字形列，与设置页 28px 行的视觉重量一致。
        /// </summary>
        private static MenuItem CreateItem(string header, string glyph, Action? action)
        {
            var icon = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            TextOptions.SetTextFormattingMode(icon, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(icon, TextRenderingMode.ClearType);
            // 图标用二级灰：不抢标题，但比纯文字菜单多一层结构
            icon.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");

            var item = new MenuItem
            {
                Header = header,
                Icon = icon
            };

            if (action != null)
                item.Click += (_, _) => action();

            return item;
        }
    }
}
