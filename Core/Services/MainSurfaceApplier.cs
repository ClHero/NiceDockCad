using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面外观的落盘目标：把 <see cref="MainSurfacePlan"/> 写到真实窗口上。
    /// <para>
    /// 抽成接口是为了让 <see cref="MainSurfaceApplier"/> 的编排逻辑可单测（假目标记录调用序列 /
    /// 终态），真实实现见 <see cref="WpfMainSurfaceTarget"/>。
    /// </para>
    /// </summary>
    public interface IMainSurfaceTarget
    {
        /// <summary>把 DWM 合成状态设成 plan；返回亚克力是否真的生效。</summary>
        bool ApplyWindowComposition(MainSurfacePlan plan);

        /// <summary>给玻璃外壳上底色 / 描边（3D 桌面时整块透明）。</summary>
        void ApplyGlassSurface(MainSurfacePlan plan, bool acrylicActive);

        /// <summary>设置外壳内边距与厚度（3D / 2D 布局不同）。</summary>
        void ApplyLayout(MainSurfacePlan plan);

        /// <summary>切换 3D 桌面场景层（含图标底板显隐与投影）。</summary>
        void ApplyDesktopScene(MainSurfacePlan plan);

        /// <summary>设置旧背景特效宿主（扫描光 / 环境光容器）的可见性。</summary>
        void SetEffectHostsVisibility(Visibility visibility);

        /// <summary>应用互斥背景动画；<c>null</c> 表示全部停用。</summary>
        void ApplyBackgroundAnimation(DockAnimationKind? kind);
    }

    /// <summary>
    /// <b>主界面外观的唯一应用器</b>：把 <see cref="MainSurfacePlan"/> 幂等地落到窗口上。
    /// <para>
    /// ★ 约定：除了本类的真实目标 <see cref="WpfMainSurfaceTarget"/>，任何代码都不允许直接写
    ///   GlassBorder 的背景 / 描边 / 内边距、不允许直接调 DWM 合成接口、不允许直接切
    ///   SweepHost / AmbientHost 可见性或背景动画开关（有守门测试限制）。
    ///   新增背景 / 皮肤特性 → 改 <see cref="MainSurfaceResolver"/> 与 plan，而不是在这里打补丁。
    /// </para>
    /// </summary>
    public sealed class MainSurfaceApplier
    {
        private readonly IMainSurfaceTarget _target;

        /// <summary>最近一次成功应用的 plan（便于诊断与测试断言）。</summary>
        public MainSurfacePlan? LastApplied { get; private set; }

        public MainSurfaceApplier(IMainSurfaceTarget target)
        {
            _target = target ?? throw new ArgumentNullException(nameof(target));
        }

        /// <summary>把窗口整体设成 plan 描述的样子。幂等：不依赖之前处于什么状态。</summary>
        public void Apply(MainSurfacePlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            // ① 先定窗口合成终态（accent + 圆角成对），拿回亚克力是否真的生效
            bool acrylicActive = _target.ApplyWindowComposition(plan);

            // ② 玻璃外壳底色 / 描边（3D 透明；2D 按真实亚克力结果画玻璃层或实色）
            _target.ApplyGlassSurface(plan, acrylicActive);

            // ③ 布局（3D 与 2D 的 Padding / BorderThickness 不同，且必须先于场景层计算）
            _target.ApplyLayout(plan);

            // ④ 3D 桌面场景层
            _target.ApplyDesktopScene(plan);

            // ⑤ 旧背景特效宿主可见性 + 互斥背景动画
            _target.SetEffectHostsVisibility(plan.EffectHostsVisibility);
            _target.ApplyBackgroundAnimation(plan.BackgroundAnimation);

            LastApplied = plan;
        }
    }

    /// <summary>
    /// <see cref="IMainSurfaceTarget"/> 的 WPF 真实实现：唯一直接改写 GlassBorder 外观、
    /// 调 <see cref="AcrylicService.ApplyComposition"/>、切特效宿主与动画服务的地方。
    /// </summary>
    public sealed class WpfMainSurfaceTarget : IMainSurfaceTarget
    {
        private readonly Window _window;
        private readonly Border _glassBorder;
        private readonly FrameworkElement _effectClipHost;
        private readonly FrameworkElement _sweepHost;
        private readonly FrameworkElement _ambientHost;
        private readonly DockSweepAnimationService _sweepService;
        private readonly DockAmbientAnimationService _ambientService;
        private readonly DockDesktopSceneService _desktopScene;

        public WpfMainSurfaceTarget(
            Window window,
            Border glassBorder,
            FrameworkElement effectClipHost,
            FrameworkElement sweepHost,
            FrameworkElement ambientHost,
            DockSweepAnimationService sweepService,
            DockAmbientAnimationService ambientService,
            DockDesktopSceneService desktopScene)
        {
            _window = window ?? throw new ArgumentNullException(nameof(window));
            _glassBorder = glassBorder ?? throw new ArgumentNullException(nameof(glassBorder));
            _effectClipHost = effectClipHost ?? throw new ArgumentNullException(nameof(effectClipHost));
            _sweepHost = sweepHost ?? throw new ArgumentNullException(nameof(sweepHost));
            _ambientHost = ambientHost ?? throw new ArgumentNullException(nameof(ambientHost));
            _sweepService = sweepService ?? throw new ArgumentNullException(nameof(sweepService));
            _ambientService = ambientService ?? throw new ArgumentNullException(nameof(ambientService));
            _desktopScene = desktopScene ?? throw new ArgumentNullException(nameof(desktopScene));

            // 3D 桌面几何变化（首次布局 / 窗口尺寸变化）时，同步更新光效层裁剪范围
            _desktopScene.DesktopClipGeometryChanged += geometry =>
            {
                if (_desktopScene.IsActive)
                    _effectClipHost.Clip = geometry;
            };
        }

        public bool ApplyWindowComposition(MainSurfacePlan plan)
        {
            if (AcrylicService.GetHandle(_window) is not { } handle)
                return false;
            return AcrylicService.ApplyComposition(handle, plan);
        }

        public void ApplyGlassSurface(MainSurfacePlan plan, bool acrylicActive)
        {
            if (plan.Is3DDesktop)
            {
                // 3D 桌面：外壳整块透明，只留场景层画出的梯形桌面
                _glassBorder.Background = Brushes.Transparent;
                _glassBorder.BorderBrush = Brushes.Transparent;
                return;
            }

            // 2D：按真实亚克力状态画玻璃层（皮肤色，alpha 随不透明度）或实色降级
            AcrylicService.PaintSurface(_glassBorder, plan.Tint, plan.Opacity, acrylicActive);
        }

        public void ApplyLayout(MainSurfacePlan plan)
        {
            _glassBorder.Padding = plan.DockPadding;
            _glassBorder.BorderThickness = plan.DockBorderThickness;
            // 光效容器与 3D 桌面场景层共用同一坐标系：负边距抵消外壳 Padding，覆盖整个窗口
            _effectClipHost.Margin = new Thickness(
                -plan.DockPadding.Left, -plan.DockPadding.Top,
                -plan.DockPadding.Right, -plan.DockPadding.Bottom);
        }

        public void ApplyDesktopScene(MainSurfacePlan plan)
        {
            _desktopScene.Update(plan);
            // 3D：光效裁剪到桌面轮廓（几何由场景层在布局后回填）；
            // 2D：撤掉桌面裁剪，交回各动画服务按外壳圆角自行裁剪。
            _effectClipHost.Clip = plan.Is3DDesktop ? _desktopScene.DesktopClipGeometry : null;
        }

        public void SetEffectHostsVisibility(Visibility visibility)
        {
            _sweepHost.Visibility = visibility;
            _ambientHost.Visibility = visibility;
        }

        public void ApplyBackgroundAnimation(DockAnimationKind? kind)
        {
            if (kind is { } active)
            {
                // 扫描光线与其余四种互斥：同一时刻只启用一种
                _sweepService.SetEnabled(active == DockAnimationKind.Sweep);
                _ambientService.SetEnabled(active != DockAnimationKind.Sweep, active);
            }
            else
            {
                // 全部停用：ambient 的 kind 参数在停用态仅作占位，不参与渲染
                _sweepService.SetEnabled(false);
                _ambientService.SetEnabled(false, DockAnimationKind.Sweep);
            }
        }
    }
}