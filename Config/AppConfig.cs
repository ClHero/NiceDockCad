using System.Text.Json.Serialization;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 应用主题。
    /// ★ 序列化兼容性：本枚举以【数字】持久化（CurrentTheme 未加 JsonStringEnumConverter），
    /// 因此只能在末尾追加新值，禁止重排或插入，否则旧配置会被解读成别的主题。
    /// </summary>
    public enum AppTheme
    {
        Light,  // 亮色主题（默认，值 0）
        Dark,   // 暗色主题（值 1）
        System  // 跟随 Windows 系统主题（值 2）：SystemThemeWatcher 监听 WM_SETTINGCHANGE，浅深切换时实时跟随
    }
    /// <summary>
    /// 布局模式（独立于WPF，存为字符串）
    /// </summary>
    public enum LayoutMode
    {
        Left,
        Right,
        Top,
        Bottom,
        Center
    }
    /// 全局配置模型，对应/config/app.json
    public class AppConfig
    {
        /// <summary>
        /// 配置版本号（用于后续兼容性升级）
        /// </summary>
        public string ConfigVersion { get; set; } = "1.0";

        // 原 Checksum 字段已移除：保存时计算写入、读取时从未校验，属"只写不验"的死机制；
        // 且序列化往返不保证字节级一致，真接上校验反而可能误判并回滚掉用户最新配置。
        // 配置损坏的容错由 JsonConfigService 的「解析失败 → 回滚 .bak → PagesOrder 从磁盘恢复」承担。

        /// <summary>
        /// 主界面新增按钮（+号）是否显示（基础信息设置约定内容）
        /// </summary>
        public bool ShowAddButton { get; set; } = true;

        /// <summary>
        /// 主界面 Logo 是否显示（默认显示；与 ShowAddButton 同为“勾选显示”语义，
        /// 受设置对话框“显示 Logo”控制）。旧字段 HideLogo（勾选隐藏）在配置加载时迁移为 ShowLogo = !HideLogo。
        /// </summary>
        public bool ShowLogo { get; set; } = true;

        /// <summary>
        /// 主界面“显示/隐藏”全局快捷键，持久化格式为 "修饰键+WPF键枚举名"（如 "Shift+Oem3"）。
        /// 默认 Shift+`（反引号）：占用率低、单手可达，且不与 Windows PowerShell 的 Win+` 冲突；解析/展示见 HotkeyHelper。
        /// 必须包含至少一个修饰键（Win/Ctrl/Alt/Shift），避免与其他软件单键全局热键冲突。
        /// </summary>
        public string HotkeyMainToggle { get; set; } = "Shift+Oem3";

        /// <summary>
        /// 页面ID有序列表（管理页面排序约定内容）
        /// </summary>
        public List<string> PagesOrder { get; set; } = [];

        /// <summary>
        /// 图标缩放比例（1.0=正常，1.5/2.0倍，设置功能预留接口）
        /// </summary>
        public double IconScale { get; set; } = 1.0;

        /// <summary>
        /// 主界面页面按钮尺寸
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public ButtonSize PageButtonSize { get; set; } = ButtonSize.Medium;

        /// <summary>
        /// 图标页最大高度占屏幕工作区比例（当前固定为0.6，后续可移至设置）
        /// </summary>
        public double IconPageMaxHeightRatio { get; set; } = 0.6;
        /// <summary>
        /// 主题相关。
        /// </summary>
        [JsonPropertyName("current_theme")]
        public AppTheme CurrentTheme { get; set; } = AppTheme.Light;

        /// <summary>
        /// 是否启用皮肤配色（★ 与主题模式互斥，二者组成一组单选）。
        /// <para>
        /// true（默认）→ 停靠栏 / 弹窗 / 对话框配色由 <see cref="ActiveSkinId"/>（或自定义色）决定，
        /// 旧配置升级后外观不变（该字段缺省即为 true）；
        /// false → 整套界面使用系统中性配色（浅色 / 深色 / 跟随系统由 CurrentTheme 决定），皮肤不参与。
        /// </para>
        /// </summary>
        public bool SkinThemeEnabled { get; set; } = true;
        //窗口位置（用double?，避免首次运行无值）
        public double? WindowLeft { get; set; }
        public double? WindowTop { get; set; }
        // 布局模式：用字符串转换器持久化，避免枚举重排后旧配置被解释成别的模式
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public LayoutMode CurrentLayoutMode { get; set; } = LayoutMode.Bottom;
        // 图标排列方向（存字符串）
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public Orientation IconOrientation { get; set; } = Orientation.Horizontal;

        // IconPage弹出方向（存字符串）
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public PlacementMode IconPagePlacement { get; set; } = PlacementMode.Top;

        /// <summary>
        /// 是否锁定主界面位置（锁定后不可拖拽）
        /// </summary>
        public bool IsLocked { get; set; } = false;

        /// <summary>
        /// 是否开机自启（默认未勾选）
        /// 通过写入注册表 HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run 实现
        /// </summary>
        public bool AutoStart { get; set; } = false;

        /// <summary>
        /// 当前激活的皮肤 ID（对应 SkinCatalog.BuiltInSkins 中的 Id）
        /// </summary>
        public string ActiveSkinId { get; set; } = "default";

        /// <summary>
        /// 全局自定义主题背景色（格式 "#RRGGBB" 或 "#AARRGGBB"）。
        /// 设置后优先于皮肤内置背景色，作为整组画刷（对话框/菜单/输入控件/按钮/强调色）的派生基准，
        /// 即"取色确认后全局应用"；为 null / 空字符串时回退使用皮肤内置色。
        /// </summary>
        public string? CustomBackgroundColor { get; set; }

        /// <summary>
        /// 主界面背景不透明度（0.0~1.0，默认1.0完全不透明）
        /// </summary>
        public double MainWindowOpacity { get; set; } = 1.0;

        /// <summary>
        /// 是否启用多显示器支持（默认关闭，保留单屏行为）。
        /// 开启：主界面可在主副屏间自由拖动并响应所在屏边缘吸附（主副屏相接的 seam 忽略吸附）。
        /// 关闭且系统存在多块屏幕：主界面被限制在用户选定（PreferredScreenDeviceName）的屏幕上。
        /// </summary>
        public bool MultiMonitorEnabled { get; set; } = false;

        /// <summary>
        /// 多显示器支持关闭时，主界面应显示的屏幕设备名（来自 MonitorService 的 ScreenInfo.DeviceName）。
        /// 为空或对应屏幕已断开时回退到主显示器。开启多屏或单屏环境下不使用。
        /// </summary>
        public string? PreferredScreenDeviceName { get; set; }

        /// <summary>
        /// 弹出页面（IconPage）背景不透明度（0.0~1.0）。
        /// ★ 旧默认 0.20 让面板几乎全透明，图标文字/加载提示直接压在壁纸上，可读性很差；
        ///   通透感改由亚克力 DWM 层承担，底色需保证文字对比度。
        /// </summary>
        public double PopupOpacity { get; set; } = 0.88;

        /// <summary>
        /// 是否启用亚克力毛玻璃效果（DWM 实时背景模糊 + 皮肤色着色）。
        /// <para>
        /// 默认开启；系统不支持（低于 Windows 10 1803）或 DWM 调用失败时自动退回
        /// 「皮肤实色 + 透明度」的旧表现，不会留半透明窟窿。
        /// </para>
        /// </summary>
        public bool AcrylicEnabled { get; set; } = true;

        /// <summary>
        /// 是否启用主界面 3D 桌面装饰（默认关闭）。
        /// 仅在横向排列时显示透视桌面与图标接触阴影；纵向停靠时自动暂时停用。
        /// </summary>
        public bool Enable3DDesktop { get; set; }

        /// <summary>
        /// 主界面是否始终置顶（默认 true，与历史行为一致）。
        /// <para>#18：原为 MainWindow.xaml 里写死的 <c>Topmost="True"</c>，用户无法关闭。
        /// 关闭后退化为普通窗口，会被其它应用遮挡，但仍可通过托盘菜单 / 全局热键唤出。</para>
        /// </summary>
        public bool AlwaysOnTop { get; set; } = true;

        /// <summary>
        /// 图标页是否使用 Windows 经典原生右键菜单（IContextMenu）。
        /// <para>默认开启：图标的菜单与动词全部由 Shell 提供，与资源管理器一致；
        /// 关闭或 COM 调用失败时自动回退到内置 WPF 菜单，不会让右键失效。</para>
        /// </summary>
        public bool UseNativeContextMenu { get; set; } = true;

        /// <summary>
        /// 主界面背景动画总开关（默认开启）。
        /// ★ 语义已收缩：仅控制【主界面背景动画】这一组（扫描光线 / 呼吸光晕 / 极光流带 / 渐变流动 / 星尘闪烁）。
        /// 其余动画（启动入场、显隐滑动、图标错峰、页面切换、按钮悬停缩放）为软件基本效果，恒开、
        /// 不再受任何软件内开关控制，只尊重 Windows 系统级「减少动态效果」无障碍设置。
        /// </summary>
        public bool EnableAnimations { get; set; } = true;

        /// <summary>
        /// 当前选中的主界面背景动画（互斥单选）。以【数字】持久化，只能在末尾追加，禁止重排。
        /// 默认 Sweep=0：旧配置没有本字段时反序列化得到 0，行为与历史一致（仍是扫描光线）。
        /// </summary>
        public DockAnimationKind ActiveDockAnimation { get; set; } = DockAnimationKind.Sweep;

        /// <summary>
        /// 动画帧率上限（30 / 60 / 144），对所有动画统一生效（背景、启动入场、图标入场、
        /// 页面切换、悬停缩放、拖拽回弹）。见 <see cref="Core.Services.AnimationFrameRate"/>。
        /// <para>
        /// 默认 144 = 不设限（跟随显示器刷新率），保证老配置升级后观感与历史完全一致。
        /// 反序列化得到非法值时由 <c>AnimationFrameRate.Normalize</c> 回落默认，不影响启动。
        /// </para>
        /// </summary>
        public int AnimationFrameRate { get; set; } = Core.Services.AnimationFrameRate.Default;

        /// <summary>
        /// 基本动画总开关（默认开）：启动入场、图标错峰入场、页面滑入 / 淡入、显示隐藏滑动、
        /// 悬停缩放、拖拽补位回弹。见 <see cref="Core.Services.AnimationGate"/>。
        /// <para>与 <see cref="EnableAnimations"/>（只管背景光效）是两个独立维度：
        /// 精简模式两者都关，自定义模式下可只关其中一个。</para>
        /// </summary>
        public bool EnableBasicAnimations { get; set; } = true;

        /// <summary>
        /// 运行模式（精简 / 全开 / 自定义）。作为"一键预设"使用：
        /// 切换模式会成套改写动画、帧率、亚克力等字段；用户手动改任何一项即自动落到
        /// <see cref="UiRunMode.Custom"/>，以便下次打开设置能如实显示"自定义"。
        /// </summary>
        public UiRunMode RunMode { get; set; } = UiRunMode.Full;

        /// <summary>
        /// 是否已经处理过「软件渲染自动精简」（Tier 0）。只处理一次：
        /// 首次检测到就切精简并写标记，之后用户手动改回全开/自定义不会被反复覆盖。
        /// </summary>
        public bool SoftwareRenderingHandled { get; set; }

        #region 设置草稿（#18：设置对话框不再直接持有主窗口的配置实例）

        /// <summary>
        /// 创建完整副本（<c>PagesOrder</c> 单独复制列表，避免两实例共享同一个 List 引用）。
        /// 供 SettingsDialog 打开时生成「草稿」与「打开前快照」。
        /// </summary>
        public AppConfig Clone()
        {
            var copy = (AppConfig)MemberwiseClone();
            copy.PagesOrder = new List<string>(PagesOrder);
            return copy;
        }

        /// <summary>
        /// 只把「设置对话框管辖」的字段从 <paramref name="source"/> 复制到本实例。
        /// <para>
        /// ★ 刻意【不】复制运行时状态：<c>PagesOrder</c> / <c>WindowLeft</c> / <c>WindowTop</c> /
        /// <c>CurrentLayoutMode</c> / <c>IconOrientation</c> / <c>IconPagePlacement</c> /
        /// <c>IsLocked</c> / <c>IconPageMaxHeightRatio</c> / <c>ConfigVersion</c>。
        /// 这些字段由主窗口、拖拽层、页面管理器各自维护；若一并回滚，
        /// 用户「点取消」时窗口位置、页面顺序、锁定状态会意外退回打开设置之前。
        /// </para>
        /// </summary>
        public void ApplySettingsFrom(AppConfig source)
        {
            if (source == null || ReferenceEquals(this, source)) return;

            ShowAddButton = source.ShowAddButton;
            ShowLogo = source.ShowLogo;
            AutoStart = source.AutoStart;
            HotkeyMainToggle = source.HotkeyMainToggle;
            IconScale = source.IconScale;
            PageButtonSize = source.PageButtonSize;
            CurrentTheme = source.CurrentTheme;
            SkinThemeEnabled = source.SkinThemeEnabled;
            ActiveSkinId = source.ActiveSkinId;
            CustomBackgroundColor = source.CustomBackgroundColor;
            MainWindowOpacity = source.MainWindowOpacity;
            PopupOpacity = source.PopupOpacity;
            AcrylicEnabled = source.AcrylicEnabled;
            Enable3DDesktop = source.Enable3DDesktop;
            MultiMonitorEnabled = source.MultiMonitorEnabled;
            PreferredScreenDeviceName = source.PreferredScreenDeviceName;
            AlwaysOnTop = source.AlwaysOnTop;
            UseNativeContextMenu = source.UseNativeContextMenu;
            EnableAnimations = source.EnableAnimations;
            ActiveDockAnimation = source.ActiveDockAnimation;
            AnimationFrameRate = source.AnimationFrameRate;
            EnableBasicAnimations = source.EnableBasicAnimations;
            RunMode = source.RunMode;
            SoftwareRenderingHandled = source.SoftwareRenderingHandled;
        }

        /// <summary>
        /// 把本页可设置的选项恢复为出厂默认；运行时状态（页面列表 / 窗口位置 / 布局方向）保持不动。
        /// </summary>
        public void ResetSettingsToDefaults() => ApplySettingsFrom(new AppConfig());

        #endregion
    }
    // ✅ 必须：定义Orientation和PlacementMode（否则AppConfig不认识）
    public enum Orientation
    {
        Horizontal,
        Vertical
    }

    public enum PlacementMode
    {
        Top,
        Bottom,
        Left,
        Right
    }

    /// <summary>
    /// 主界面背景动画类型（互斥单选，同一时刻只播放一种）。
    /// ★ 以数字持久化，只能在末尾追加新值，禁止重排 / 插入，否则旧配置会被解读成别的动画。
    /// </summary>
    public enum DockAnimationKind
    {
        Sweep = 0,           // 原生扫描光线：一条高光从左到右循环
        BreathingGlow = 1,   // 呼吸光晕：面板中心柔光缓慢明灭
        Aurora = 2,          // 极光流带：宽而柔的彩色光带横移 + 明灭
        FlowingGradient = 3, // 渐变流动：底色渐变光斑沿对角线流动
        Stardust = 4         // 星尘闪烁：几个微光点错峰明灭
    }

    /// <summary>
    /// 页面按钮尺寸
    /// </summary>
    public enum ButtonSize
    {
        Small,   // 小：48px
        Medium,  // 中：60px（默认）
        Large    // 大：72px
    }

    /// <summary>
    /// 运行模式（一键预设）。★ 以数字持久化，只能在末尾追加，禁止重排。
    /// <list type="bullet">
    /// <item><b>Lite 精简</b>：停用全部动画（背景光效 + 基本动画）、关闭亚克力、帧率降到 30。</item>
    /// <item><b>Full 全开</b>：效果拉满（背景光效 + 全部动画 + 亚克力可用的前提下 + 帧率 144）。</item>
    /// <item><b>Custom 自定义</b>：不套预设，逐项按用户自己的开关来。</item>
    /// </list>
    /// </summary>
    public enum UiRunMode
    {
        Lite = 0,
        Full = 1,
        Custom = 2
    }
}
