using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace NiceDockCad.Config
{
    public enum AppTheme
    {
        Light,  // 亮色主题
        Dark    // 暗色主题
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

        /// <summary>
        /// 文件校验和（SHA256），用于检测配置损坏
        /// </summary>
        public string Checksum { get; set; } = string.Empty;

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
        /// 主题相关
        /// </summary>
        [JsonPropertyName("current_theme")]
        public AppTheme CurrentTheme { get; set; } = AppTheme.Light;
        //窗口位置（用double?，避免首次运行无值）
        public double? WindowLeft { get; set; }
        public double? WindowTop { get; set; }
        // 布局模式（存为字符串，避免WPF依赖）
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
        /// 弹出页面（IconPage）背景不透明度（0.0~1.0，默认0.20）
        /// </summary>
        public double PopupOpacity { get; set; } = 0.20;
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
    /// 页面按钮尺寸
    /// </summary>
    public enum ButtonSize
    {
        Small,   // 小：48px
        Medium,  // 中：60px（默认）
        Large    // 大：72px
    }
}
