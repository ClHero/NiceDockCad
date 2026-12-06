namespace NiceDockCad.Help
{
    /// <summary>
    /// 帮助 / 工具提示内容中心（单一信息源 Single Source of Truth）。
    /// <para>
    /// 设计目标：
    /// 1. <b>内容与业务 / UI 逻辑彻底分离</b>——本文件只存放"文字"，不引用任何 UI 元素或业务对象。
    /// 2. <b>模块化</b>——按功能模块（Dock / PageButton / IconPage / PageDialog / CropDialog / Confirm）
    ///    分组为嵌套 static class，便于维护、检索与扩展。
    /// 3. <b>可复用</b>——当前供各界面 ToolTip 使用；后续「独立帮助窗口（基于 FlowDocument）」将直接
    ///    通过反射读取本类，自动生成结构化帮助文档，避免在代码与文档间维护两份文案。
    /// 4. <b>命名约定</b>——每个分组为嵌套 static class；字段为 <c>public const string</c>，
    ///    PascalCase 且语义自解释，便于在 XAML 中经 <c>x:Static</c> 引用或在 C# 中直接赋值。
    /// </para>
    /// <para>使用方式：
    /// • XAML 元素：<c>ToolTip="{x:Static help:HelpContent+IconPage.OpenFolder}"</c>
    /// • 代码创建元素：<c>ToolTipHelper.Set(btn, HelpContent.IconPage.OpenFolder);</c>
    /// </para>
    /// </summary>
    public static class HelpContent
    {
        /// <summary>
        /// 主界面停靠栏右键菜单（由 DockContextMenuService 构建）。
        /// </summary>
        public static class Dock
        {
            /// <summary>锁定 / 解锁停靠栏位置</summary>
            public const string LockToggle = "锁定或解锁停靠栏的位置。锁定后将无法通过拖拽移动窗口。";
            /// <summary>新建页面</summary>
            public const string AddPage = "新建一个页面：可设置标题、图标与关联文件夹。";
            /// <summary>管理页面</summary>
            public const string ManagePages = "打开页面管理，查看、排序或删除已创建的页面。";
            /// <summary>设置</summary>
            public const string Settings = "打开设置，调整皮肤、布局与外观等选项。";
            /// <summary>退出程序</summary>
            public const string Exit = "退出 NiceDockCad 程序。";
        }

        /// <summary>
        /// 停靠栏中的页面图标按钮（由 ButtonBuilder 构建）及其右键菜单。
        /// </summary>
        public static class PageButton
        {
            /// <summary>页面图标按钮本体（单击 / 双击打开关联文件夹）</summary>
            public const string Open = "页面按钮，可以修改图标和标题、文件夹。";
            /// <summary>「+」新建页面按钮</summary>
            public const string Add = "新建页面：添加一个新的图标页面，并设置标题、图标与文件夹。";
            /// <summary>右键菜单 - 打开文件夹</summary>
            public const string MenuOpenFolder = "在资源管理器中打开此页面关联的文件夹。";
            /// <summary>右键菜单 - 修改属性</summary>
            public const string MenuEdit = "修改页面属性：标题、图标与关联文件夹路径。";
            /// <summary>右键菜单 - 删除</summary>
            public const string MenuDelete = "删除该页面（含其图标与缓存），操作不可撤销，请谨慎使用。";
        }

        /// <summary>
        /// IconPage 格子内图标管理弹窗（由 UI/IconPage 构建）。
        /// </summary>
        public static class IconPage
        {
            /// <summary>顶部「打开文件夹」按钮</summary>
            public const string OpenFolder = "打开当前页面关联的文件夹。";
            /// <summary>顶部「整理」按钮（已并入「刷新」，常量保留供以后复用）</summary>
            public const string Organize = "自动整理所有图标，按网格顺序排列并清除重叠。";
            /// <summary>顶部「刷新」按钮：扫描 + 整理一次完成</summary>
            public const string Refresh = "重新扫描关联文件夹，整理图标并刷新列表。";
            /// <summary>
            /// 图标按钮的功能性提示后缀：追加在「名称 / 路径」之后，
            /// 帮助用户快速理解图标的基本交互（拖动 / 双击 / 选中 / 右键）。
            /// </summary>
            public const string IconHint = "拖动可移动位置；双击打开；单击选中；右键查看更多操作（F2 重命名、Delete 删除）。";

            /// <summary>图标右键菜单（仅当图标指向真实文件 / 文件夹时显示完整项）</summary>
            public static class IconMenu
            {
                /// <summary>打开</summary>
                public const string Open = "打开该图标指向的文件或文件夹。";
                /// <summary>打开所在文件夹</summary>
                public const string OpenFolder = "在资源管理器中打开该图标所在的文件夹并选中它。";
                /// <summary>剪切</summary>
                public const string Cut = "剪切：将文件 / 文件夹移出，粘贴到目标位置后从本页移除。";
                /// <summary>复制</summary>
                public const string Copy = "复制：复制文件 / 文件夹到目标位置，本页保留原图标。";
                /// <summary>粘贴</summary>
                public const string Paste = "将剪贴板中的文件 / 文件夹粘贴到本页面（剪贴板为空时禁用）。";
                /// <summary>重命名</summary>
                public const string Rename = "重命名图标对应的文件 / 文件夹（等同于按 F2）。";
                /// <summary>删除</summary>
                public const string Delete = "删除该图标（等同于按 Delete 键），文件移入回收站。";
                /// <summary>属性</summary>
                public const string Properties = "查看与修改该图标对应文件的属性。";
            }

            /// <summary>页面级右键菜单（在 IconPage 空白处右键弹出）</summary>
            public static class PageMenu
            {
                /// <summary>打开文件夹</summary>
                public const string OpenFolder = "打开当前页面关联的文件夹。";
                /// <summary>刷新并整理</summary>
                public const string Refresh = "重新扫描文件夹，整理图标（去重、紧凑排列）并刷新。";
                /// <summary>整理（已并入刷新，常量保留供以后复用）</summary>
                public const string Organize = "自动整理本页图标，按网格排列。";
                /// <summary>粘贴</summary>
                public const string Paste = "将剪贴板中的文件 / 文件夹粘贴到本页面（剪贴板为空时禁用）。";
                /// <summary>属性</summary>
                public const string Properties = "查看与修改当前页面的属性。";
            }
        }

        /// <summary>
        /// 新增 / 修改页面对话框（AddPageDialog 与 EditPageDialog 共用同一套控件）。
        /// </summary>
        public static class PageDialog
        {
            /// <summary>标题输入框</summary>
            public const string Title = "页面标题，最多 4 个汉字，可留空。";
            /// <summary>文件夹路径输入框</summary>
            public const string Folder = "图标关联的文件夹路径；留空时该页面仅作展示。";
            /// <summary>浏览文件夹按钮</summary>
            public const string BrowseFolder = "从系统中选择一个文件夹作为关联路径。";
            /// <summary>「+」选择外部图片按钮</summary>
            public const string AddExternal = "选择一张外部图片并裁剪为页面图标。";
            /// <summary>删除外部图标按钮</summary>
            public const string DeleteExternal = "删除当前选中的外部图标。";
            /// <summary>内置图标按钮（灰色 / 蓝色 / 红色及动态加载项）</summary>
            public const string BuiltinIcon = "选择一个内置图标作为页面图标。";
            /// <summary>已保存的外部图标按钮</summary>
            public const string ExternalIcon = "选择一个已保存的外部图标作为页面图标。";
            /// <summary>重新裁剪按钮</summary>
            public const string ReCrop = "对当前外部图标重新裁剪（仅外部图片可用）。";
            /// <summary>确认 / 保存按钮</summary>
            public const string Confirm = "保存当前设置并关闭窗口。";
            /// <summary>取消按钮</summary>
            public const string Cancel = "放弃修改并关闭窗口。";
        }

        /// <summary>
        /// 设置对话框（SettingsDialog）。
        /// </summary>
        public static class Settings
        {
            /// <summary>「允许主界面在主副屏间移动」勾选框</summary>
            public const string MultiMonitor =
                "开启后，主界面可在主副屏之间自由拖动，并在各屏的外侧边缘吸附；" +
                "主副屏相接的交界处不吸附。关闭后，主界面固定在下方所选的屏幕上。";
            /// <summary>单屏环境下多显示器选项被禁用时的提示</summary>
            public const string MultiMonitorSingleScreen =
                "当前仅检测到一块显示器，多显示器相关选项不可用。";
            /// <summary>「显示屏幕」下拉框</summary>
            public const string PreferredScreen =
                "选择主界面固定显示的屏幕（仅在「允许主界面在主副屏间移动」关闭时可选）。";
        }

        /// <summary>
        /// 图片裁剪对话框（CropImageDialog）。
        /// </summary>
        public static class CropDialog
        {
            /// <summary>确认裁剪</summary>
            public const string Confirm = "按选择框裁剪图片并应用为图标。";
            /// <summary>取消</summary>
            public const string Cancel = "放弃裁剪并关闭。";
            /// <summary>重新选择图片</summary>
            public const string Reselect = "重新选择另一张图片进行裁剪。";
        }

        /// <summary>
        /// 通用确认对话框（ConfirmDialog）。
        /// </summary>
        public static class Confirm
        {
            /// <summary>确认按钮</summary>
            public const string Yes = "确认执行该操作。";
            /// <summary>取消按钮</summary>
            public const string No = "取消操作。";
        }
    }
}
