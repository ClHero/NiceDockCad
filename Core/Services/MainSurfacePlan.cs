using System.Windows;
using System.Windows.Media;
using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面表面形态（三选一，结构上互斥）。
    /// <para>
    /// ★ 新增背景类型（例如动态壁纸桌面）时在这里加一种，并在
    /// <see cref="MainSurfaceResolver"/> 里给出完整分支 —— 不再允许调用方各自写 if 叠加。
    /// </para>
    /// </summary>
    public enum MainSurfaceKind
    {
        /// <summary>2D 停靠栏 + DWM 亚克力磨砂。</summary>
        Acrylic,

        /// <summary>2D 停靠栏 + 皮肤实色（亚克力关闭、系统不支持或 DWM 启用失败时降级）。</summary>
        Solid,

        /// <summary>3D 桌面：整窗透明，只画一块透视桌面，停用一切 2D 表面 / 亚克力 / 背景光效。</summary>
        Transparent3D
    }

    /// <summary>DWM 窗口圆角偏好（数值与 Win32 <c>DWMWCP_*</c> 一致）。</summary>
    public enum DwmCornerPreference
    {
        Default = 0,
        DoNotRound = 1,
        Round = 2
    }

    /// <summary>
    /// 主界面窗口的 DWM 合成状态：accent（亚克力模糊）与圆角偏好必须成对出现。
    /// <para>
    /// ★ 历史事故：2D 亚克力开启时把圆角设为 Round，切回 3D 只关了 accent 没还圆角，
    ///   DWM 仍按圆角矩形给分层窗口留一圈外框。把两者收进同一个值对象后，
    ///   “只改一半”在类型层面就写不出来。
    /// </para>
    /// </summary>
    public readonly record struct MainWindowComposition(bool Acrylic, DwmCornerPreference Corner)
    {
        /// <summary>无亚克力、不圆角（3D 桌面 / 实色降级）。</summary>
        public static MainWindowComposition None { get; } = new(false, DwmCornerPreference.DoNotRound);

        /// <summary>亚克力 + 圆角（2D 磨砂玻璃）。</summary>
        public static MainWindowComposition AcrylicRounded { get; } = new(true, DwmCornerPreference.Round);
    }

    /// <summary>
    /// 主界面最终外观的不可变快照：由 <see cref="MainSurfaceResolver.Resolve"/> 从
    /// <see cref="AppConfig"/> 一次性算出，由 <see cref="MainSurfaceApplier"/> 一次性落盘到窗口。
    /// <para>
    /// 所有字段都是“终态”而非“增量指令”：应用器不关心上一次是什么状态，
    /// 因此启动即 3D、2D→3D、3D→2D 走的是同一条路径。
    /// </para>
    /// </summary>
    public sealed record MainSurfacePlan
    {
        /// <summary>表面形态（与 <see cref="Is3DDesktop"/> 一致）。</summary>
        public required MainSurfaceKind Surface { get; init; }

        /// <summary>当前是否处于 3D 桌面模式。</summary>
        public bool Is3DDesktop => Surface == MainSurfaceKind.Transparent3D;

        /// <summary>皮肤装饰底色（2D 玻璃着色 / 实色降级 / 亚克力 DWM 着色共用）。</summary>
        public required Color Tint { get; init; }

        /// <summary>
        /// 3D 桌面场景配色：由 <see cref="Tint"/> 经 <see cref="DesktopSurfacePalette.Resolve"/> 派生，
        /// 保证深浅模式 / 皮肤 / 自定义色同样作用在 3D 桌面上。2D 模式下不消费，但始终填好终态。
        /// </summary>
        public required DesktopSurfacePalette Desktop { get; init; }

        /// <summary>界面不透明度（已钳制到 0..1）。3D 桌面不使用该值。</summary>
        public required double Opacity { get; init; }

        /// <summary>外壳内边距（3D 桌面需要更大留白放桌面纵深与前沿）。</summary>
        public required Thickness DockPadding { get; init; }

        /// <summary>外壳厚度（3D 桌面不要玻璃描边，为 0）。</summary>
        public required Thickness DockBorderThickness { get; init; }

        /// <summary>窗口 DWM 合成终态（accent + 圆角偏好）。</summary>
        public required MainWindowComposition Composition { get; init; }

        /// <summary>扫描光 / 环境光等旧背景特效宿主的可见性。</summary>
        public required Visibility EffectHostsVisibility { get; init; }

        /// <summary>允许运行的背景动画；<c>null</c> 表示全部停用（3D 桌面或总开关关闭）。</summary>
        public DockAnimationKind? BackgroundAnimation { get; init; }

        /// <summary>是否启用扫描光线。</summary>
        public bool SweepEnabled => BackgroundAnimation == DockAnimationKind.Sweep;

        /// <summary>是否启用呼吸光晕 / 极光流带 / 渐变流动 / 星尘之一。</summary>
        public bool AmbientEnabled => BackgroundAnimation is { } kind && kind != DockAnimationKind.Sweep;
    }
}