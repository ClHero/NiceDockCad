namespace NiceDockCad.Config
{
    /// <summary>
    /// 内置页图标（按钮图片）定义：包含唯一标识、显示名称、图片相对路径。
    /// 与皮肤 <see cref="SkinDefinition"/> 同模式：新增图标只需在 <see cref="BuiltInIconCatalog.BuiltInIcons"/>
    /// 数组中追加一条定义，并把图片放到 Resources/PageButtons/ 下，对话框与页面创建逻辑自动感知，
    /// 无需再改动任何硬编码路径。
    /// </summary>
    public record BuiltInIconDefinition
    {
        /// <summary>唯一标识（如 gray / blue / red，可用于配置持久化）</summary>
        public string Id { get; init; } = string.Empty;

        /// <summary>显示名称（用于 ToolTip / 选择 UI）</summary>
        public string Name { get; init; } = string.Empty;

        /// <summary>图片相对路径（如 Resources/PageButtons/btn_gray.png）</summary>
        public string ImagePath { get; init; } = string.Empty;
    }

    /// <summary>
    /// 内置图标库 —— 所有内置页图标的唯一定义源。
    /// 添加新图标只需在 <see cref="BuiltInIcons"/> 数组中追加条目并放入对应图片资源即可；
    /// 代码侧统一经 <see cref="FindById"/> / <see cref="Default"/> 取路径，不再散落硬编码字符串。
    /// </summary>
    public static class BuiltInIconCatalog
    {
        public static readonly BuiltInIconDefinition[] BuiltInIcons =
        {
            new() { Id = "gray", Name = "灰色", ImagePath = "Resources/PageButtons/btn_gray.png" },
            new() { Id = "blue", Name = "蓝色", ImagePath = "Resources/PageButtons/btn_blue.png" },
            new() { Id = "red",  Name = "红色", ImagePath = "Resources/PageButtons/btn_red.png" },
            new() { Id = "blue_1",  Name = "蓝色_1", ImagePath = "Resources/PageButtons/blue_1.png" },
            new() { Id = "red_1",  Name = "红色_1", ImagePath = "Resources/PageButtons/red_1.png" },

        };

        /// <summary>默认图标（灰色），新建页面 / 缺省兜底使用</summary>
        public static BuiltInIconDefinition Default => BuiltInIcons[0];

        /// <summary>按 Id 查找图标定义，找不到返回默认（灰色）</summary>
        public static BuiltInIconDefinition FindById(string? id)
            => BuiltInIcons.FirstOrDefault(i => i.Id == id) ?? Default;
    }
}
