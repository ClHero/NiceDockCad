using System.Windows.Media;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 皮肤定义：包含 logo 路径、背景色、名称等。
    /// 如需新增皮肤，只需在 BuiltInSkins 数组中追加一条定义即可。
    /// <para>
    /// ★ 2026-12 配色方向：从「低饱和粉彩」改为「低明度烟熏中性」。
    ///   粉彩底 + 壁纸模糊会读成一团发灰的半透明片，没有明度层次；
    ///   深色中性底（保留一丝原色相）才让彩色图标成为唯一焦点 —— 这是当代 Dock / 启动器的共识。
    ///   四款仍以色相区分（蓝 / 暖棕 / 墨绿 / 紫），但明度压到 0.12~0.16 区间。
    /// </para>
    /// </summary>
    public record SkinDefinition
    {
        /// <summary>唯一标识（存入 app.json）</summary>
        public string Id { get; init; } = string.Empty;

        /// <summary>皮肤显示名称</summary>
        public string Name { get; init; } = string.Empty;

        /// <summary>Logo 图片相对路径</summary>
        public string LogoRelativePath { get; init; } = string.Empty;

        /// <summary>主界面背景色（浅色主题 / 强制浅色时使用）</summary>
        public Color BackgroundColor { get; init; }

        /// <summary>
        /// 深色变体背景色。★ 当前<b>不参与派生</b>（跟随系统与皮肤已定为同级互斥，
        /// 见 SkinThemeManager.ResolveDockBase），保留作为将来推出「独立深色皮肤」时的数据储备。
        /// </summary>
        public Color DarkBackgroundColor { get; init; } = Color.FromRgb(0x1A, 0x1F, 0x26);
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
                BackgroundColor = Color.FromRgb(0x24, 0x2F, 0x3D),   // 烟熏蓝灰
                DarkBackgroundColor = Color.FromRgb(0x1E, 0x2C, 0x3C),   // 深蓝灰
                //BackgroundOpacity = 0.20
            },
            new()
            {
                Id = "cream_honey",
                Name = "奶油蜜糖",
                LogoRelativePath = "Resources/Main/logo_cream.png",
                BackgroundColor = Color.FromRgb(0x34, 0x2E, 0x26),   // 烟熏暖棕
                DarkBackgroundColor = Color.FromRgb(0x33, 0x29, 0x1D),   // 深暖棕
                //BackgroundOpacity = 0.2
            },
            new()
            {
                Id = "logo_cyan",
                Name = "薄荷黑巧",
                LogoRelativePath = "Resources/Main/logo_cyan.png",
                BackgroundColor = Color.FromRgb(0x26, 0x32, 0x2B),   // 烟熏墨绿
                DarkBackgroundColor = Color.FromRgb(0x24, 0x30, 0x26),   // 深墨绿
                //BackgroundOpacity = 0.2
            },
            new()
            {
                Id = "logo_lavender",
                Name = "薰衣草日出",
                LogoRelativePath = "Resources/Main/logo_lavender.png",
                BackgroundColor = Color.FromRgb(0x30, 0x29, 0x35),   // 烟熏灰紫
                DarkBackgroundColor = Color.FromRgb(0x2E, 0x24, 0x34)    // 深紫
            },
        };

        /// <summary>根据 Id 查找皮肤定义，找不到则返回默认</summary>
        public static SkinDefinition FindById(string skinId)
        {
            return BuiltInSkins.FirstOrDefault(s => s.Id == skinId) ?? BuiltInSkins[0];
        }
    }
}
