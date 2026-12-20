using System.Windows;
using System.Windows.Media;
using NiceDockCad.Config;
using ConfigOrientation = NiceDockCad.Config.Orientation;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面外观的<b>纯函数解析器</b>：<see cref="AppConfig"/> → <see cref="MainSurfacePlan"/>。
    /// <para>
    /// ★ 这里是主界面外观规则的<b>唯一决策点</b>：3D 与 2D 互斥、亚克力开关 / 系统支持、
    ///   背景动画单选、DWM 圆角偏好，全部在这一处算完。调用方只负责“把配置喂进来、
    ///   把算出的 plan 交给应用器”，不允许再自己判断 Enable3DDesktop / AcrylicEnabled。
    /// </para>
    /// <para>
    /// 纯计算、无副作用：单测可以穷举所有配置组合，互斥不变量（3D 时必定无亚克力、
    /// 无旧光效、无背景动画）由测试守住，而不是靠注释提醒。
    /// </para>
    /// </summary>
    public static class MainSurfaceResolver
    {
        /// <summary>2D 停靠栏默认内边距（与 MainWindow.xaml 中 GlassBorder 初值一致）。</summary>
        public const double DefaultPadding = 8;

        /// <summary>2D 停靠栏默认外壳厚度。</summary>
        public const double DefaultBorderThickness = 1;

        // ---- 3D 桌面布局常量（主界面内边距）----
        /// <summary>3D 模式下外壳左右留白：容纳桌面近边相对图标行的外扩。</summary>
        public const double DesktopHorizontalPadding = 24;

        /// <summary>3D 模式下外壳顶部留白：图标顶部呼吸区。</summary>
        public const double DesktopTopPadding = 8;

        /// <summary>3D 模式下外壳底部留白：桌面纵深 + 前沿厚度 + 底部间隙。</summary>
        public const double DesktopBottomPadding = 48;

        /// <summary>3D 桌面是否激活：开关开启且为横排（竖排停靠栏没有“桌面”可站）。</summary>
        public static bool Is3DDesktopActive(AppConfig config)
            => config != null
               && config.Enable3DDesktop
               && config.IconOrientation == ConfigOrientation.Horizontal;

        /// <summary>
        /// 计算主界面最终外观。
        /// </summary>
        /// <param name="config">当前配置。</param>
        /// <param name="acrylicSupported">当前系统 / 渲染能力是否支持 DWM 亚克力（见 <see cref="AcrylicService.IsSupported"/>）。</param>
        public static MainSurfacePlan Resolve(AppConfig config, bool acrylicSupported)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            Color tint = SkinThemeManager.ResolveDockBase(config);

            // ── 3D 桌面：整窗透明，彻底停用 2D 表面 / 亚克力 / 旧光效 / 背景动画 ──
            if (Is3DDesktopActive(config))
            {
                return new MainSurfacePlan
                {
                    Surface = MainSurfaceKind.Transparent3D,
                    Tint = tint,
                    Opacity = 0,
                    DockPadding = new Thickness(
                        DesktopHorizontalPadding, DesktopTopPadding,
                        DesktopHorizontalPadding, DesktopBottomPadding),
                    DockBorderThickness = new Thickness(0),
                    Composition = MainWindowComposition.None,
                    EffectHostsVisibility = Visibility.Collapsed,
                    BackgroundAnimation = null
                };
            }

            // ── 2D 停靠栏：亚克力磨砂（系统支持且用户开启）或皮肤实色降级 ──
            bool acrylic = config.AcrylicEnabled && acrylicSupported;
            double opacity = double.IsFinite(config.MainWindowOpacity)
                ? Math.Clamp(config.MainWindowOpacity, 0.0, 1.0)
                : 1.0;

            return new MainSurfacePlan
            {
                Surface = acrylic ? MainSurfaceKind.Acrylic : MainSurfaceKind.Solid,
                Tint = tint,
                Opacity = opacity,
                DockPadding = new Thickness(DefaultPadding),
                DockBorderThickness = new Thickness(DefaultBorderThickness),
                Composition = acrylic ? MainWindowComposition.AcrylicRounded : MainWindowComposition.None,
                EffectHostsVisibility = Visibility.Visible,
                BackgroundAnimation = config.EnableAnimations ? config.ActiveDockAnimation : null
            };
        }
    }
}