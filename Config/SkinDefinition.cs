using System.Windows.Media;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 皮肤定义：包含 logo 路径、背景色、名称等。
    /// 如需新增皮肤，只需在 BuiltInSkins 数组中追加一条定义即可。
    /// </summary>
    public record SkinDefinition
    {
        /// <summary>唯一标识（存入 app.json）</summary>
        public string Id { get; init; } = string.Empty;

        /// <summary>皮肤显示名称</summary>
        public string Name { get; init; } = string.Empty;

        /// <summary>Logo 图片相对路径</summary>
        public string LogoRelativePath { get; init; } = string.Empty;

        /// <summary>主界面背景色</summary>
        public Color BackgroundColor { get; init; }

        /// <summary>主界面背景不透明度（0.0～1.0）</summary>
        public double BackgroundOpacity { get; init; } = 0.20;
    }

    /// <summary>
    /// 内置皮肤库 —— 所有可用皮肤的唯一定义源。
    /// 添加新皮肤只需在此数组中追加条目，SettingsDialog 和 LogoService 会自动感知。
    /// </summary>
    public static class SkinCatalog
    {
        public static readonly SkinDefinition[] BuiltInSkins =
        {
            new()
            {
                Id = "default",
                Name = "默认",
                LogoRelativePath = "Resources/Main/logo.png",
                BackgroundColor = Color.FromRgb(0xC5, 0xDC, 0xEF),
                //BackgroundOpacity = 0.20
            },
            new()
            {
                Id = "cream_honey",
                Name = "奶油蜜糖",
                LogoRelativePath = "Resources/Main/logo_cream.png",
                BackgroundColor = Color.FromRgb(0xF5, 0xE3, 0xCD),
                //BackgroundOpacity = 0.2
            },
            new()
            {
                Id = "logo_cyan",
                Name = "薄荷黑巧",
                LogoRelativePath = "Resources/Main/logo_cyan.png",
                BackgroundColor = Color.FromRgb(0xCC, 0xDC, 0xC9),
                //BackgroundOpacity = 0.2
            },
            new()
            {
                Id = "logo_blue",
                Name = "珊瑚海洋",
                LogoRelativePath = "Resources/Main/logo_blue.png",
                BackgroundColor = Color.FromRgb(0xE5, 0xDC, 0xD7)
            },
            new()
            {
                Id = "logo_lavender",
                Name = "薰衣草日出",
                LogoRelativePath = "Resources/Main/logo_lavender.png",
                BackgroundColor = Color.FromRgb(0xE2, 0xC8, 0xE2)
            },
            new()
            {
                Id = "logo_strawberry",
                Name = "抹茶草莓",
                LogoRelativePath = "Resources/Main/logo_strawberry.png",
                BackgroundColor = Color.FromRgb(0xE2, 0xDE, 0xCC)
            },
            new()
            {
                Id = "logo_midnight",
                Name = "深夜模式",
                LogoRelativePath = "Resources/Main/logo_midnight.png",
                BackgroundColor = Color.FromRgb(0x1E, 0x22, 0x2A)
            },
        };

        /// <summary>根据 Id 查找皮肤定义，找不到则返回默认</summary>
        public static SkinDefinition FindById(string skinId)
        {
            return BuiltInSkins.FirstOrDefault(s => s.Id == skinId) ?? BuiltInSkins[0];
        }
    }
}
