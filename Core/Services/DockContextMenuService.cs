using System;
using System.Windows.Controls;
using NiceDockCad.Help;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 停靠栏右键菜单构建服务
    /// 负责创建主窗口和各元素的右键菜单
    /// </summary>
    public class DockContextMenuService
    {
        /// <summary>
        /// 锁定/解锁点击回调
        /// </summary>
        public Action? OnToggleLock { get; set; }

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

            // 锁定/解锁
            var lockItem = new MenuItem
            {
                Header = isLocked ? "🔓 解锁位置" : "🔒 锁定位置",
                IsChecked = isLocked
            };
            if (OnToggleLock != null)
                lockItem.Click += (s, e) => OnToggleLock();
            ToolTipHelper.Set(lockItem, HelpContent.Dock.LockToggle);
            menu.Items.Add(lockItem);

            menu.Items.Add(new Separator());

            // 新建页面
            var addItem = new MenuItem { Header = "新建页面" };
            if (OnAddPage != null)
                addItem.Click += (s, e) => OnAddPage();
            ToolTipHelper.Set(addItem, HelpContent.Dock.AddPage);
            menu.Items.Add(addItem);

            // 管理页面
            var manageItem = new MenuItem { Header = "管理页面" };
            if (OnManagePages != null)
                manageItem.Click += (s, e) => OnManagePages();
            ToolTipHelper.Set(manageItem, HelpContent.Dock.ManagePages);
            menu.Items.Add(manageItem);

            menu.Items.Add(new Separator());

            // 设置
            var settingsItem = new MenuItem { Header = "设置" };
            if (OnSettings != null)
                settingsItem.Click += (s, e) => OnSettings();
            ToolTipHelper.Set(settingsItem, HelpContent.Dock.Settings);
            menu.Items.Add(settingsItem);

            menu.Items.Add(new Separator());

            // 退出
            var exitItem = new MenuItem { Header = "退出" };
            if (OnExit != null)
                exitItem.Click += (s, e) => OnExit();
            ToolTipHelper.Set(exitItem, HelpContent.Dock.Exit);
            menu.Items.Add(exitItem);

            // ★ 应用皮肤画刷（与对话框/IconPage 右键菜单一致，跟随主界面皮肤）
            SkinThemeManager.ApplyToContextMenu(menu);

            return menu;
        }
    }
}
