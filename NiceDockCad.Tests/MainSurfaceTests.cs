using System.Windows;
using System.Windows.Media;
using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using Xunit;
using ConfigOrientation = NiceDockCad.Config.Orientation;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 主界面外观状态机（MainSurfaceResolver / MainSurfaceApplier）的契约测试。
    ///
    /// 背景：3D 桌面与 2D 停靠栏互斥靠调用方到处写 if，曾出现 3D 与 2D 叠加、切回 3D 残留
    /// DWM 圆角外框等回归。现在外观由纯函数一次性解析成 MainSurfacePlan，再由应用器幂等落盘：
    /// 这组测试把「互斥不变量」和「DWM accent/圆角成对」变成可执行契约。
    /// </summary>
    public class MainSurfaceTests
    {
        private static AppConfig MakeConfig(
            bool enable3D = false,
            ConfigOrientation orientation = ConfigOrientation.Horizontal,
            bool acrylicEnabled = true,
            bool enableAnimations = true,
            DockAnimationKind animation = DockAnimationKind.Sweep,
            double opacity = 1.0)
            => new()
            {
                Enable3DDesktop = enable3D,
                IconOrientation = orientation,
                AcrylicEnabled = acrylicEnabled,
                EnableAnimations = enableAnimations,
                ActiveDockAnimation = animation,
                MainWindowOpacity = opacity
            };

        // ───────────────────────── Resolver ─────────────────────────

        [Fact]
        public void Resolve_3DDesktop_IsFullyExclusiveAndTransparent()
        {
            var config = MakeConfig(enable3D: true, acrylicEnabled: true, enableAnimations: true,
                animation: DockAnimationKind.Aurora, opacity: 0.5);

            var plan = MainSurfaceResolver.Resolve(config, acrylicSupported: true);

            Assert.True(plan.Is3DDesktop);
            Assert.Equal(MainSurfaceKind.Transparent3D, plan.Surface);
            // 3D 下 DWM 合成必须是「无亚克力 + 不圆角」，且成对出现（不能只关一半）
            Assert.False(plan.Composition.Acrylic);
            Assert.Equal(DwmCornerPreference.DoNotRound, plan.Composition.Corner);
            // 旧的 2D 玻璃描边 / 内边距全部让位给 3D 布局
            Assert.Equal(new Thickness(0), plan.DockBorderThickness);
            Assert.Equal(new Thickness(
                MainSurfaceResolver.DesktopHorizontalPadding,
                MainSurfaceResolver.DesktopTopPadding,
                MainSurfaceResolver.DesktopHorizontalPadding,
                MainSurfaceResolver.DesktopBottomPadding), plan.DockPadding);
            // 背景光效层在 3D 下同样显示并播放（应用器裁剪到桌面轮廓内），与 2D 同源
            Assert.Equal(Visibility.Visible, plan.EffectHostsVisibility);
            Assert.Equal(DockAnimationKind.Aurora, plan.BackgroundAnimation);
            Assert.False(plan.SweepEnabled);
            Assert.True(plan.AmbientEnabled);
        }

        [Fact]
        public void Resolve_3DEnabledButVertical_FallsBackTo2DDock()
        {
            var config = MakeConfig(enable3D: true, orientation: ConfigOrientation.Vertical,
                acrylicEnabled: true, enableAnimations: true, animation: DockAnimationKind.Stardust);

            var plan = MainSurfaceResolver.Resolve(config, acrylicSupported: true);

            Assert.False(plan.Is3DDesktop);
            Assert.Equal(MainSurfaceKind.Acrylic, plan.Surface);
            Assert.Equal(MainWindowComposition.AcrylicRounded, plan.Composition);
            Assert.Equal(new Thickness(MainSurfaceResolver.DefaultPadding), plan.DockPadding);
            Assert.Equal(new Thickness(MainSurfaceResolver.DefaultBorderThickness), plan.DockBorderThickness);
            Assert.Equal(Visibility.Visible, plan.EffectHostsVisibility);
            Assert.Equal(DockAnimationKind.Stardust, plan.BackgroundAnimation);
        }

        [Fact]
        public void Resolve_2DAcrylic_UsesRoundedAcrylicComposition()
        {
            var config = MakeConfig(acrylicEnabled: true, opacity: 0.42);

            var plan = MainSurfaceResolver.Resolve(config, acrylicSupported: true);

            Assert.Equal(MainSurfaceKind.Acrylic, plan.Surface);
            Assert.Equal(new MainWindowComposition(true, DwmCornerPreference.Round), plan.Composition);
            Assert.Equal(0.42, plan.Opacity, 6);
        }

        [Theory]
        [InlineData(true, false)]   // 用户开了亚克力但系统 / 渲染不支持
        [InlineData(false, true)]   // 系统支持但用户关了亚克力
        [InlineData(false, false)]
        public void Resolve_2DWithoutAcrylic_FallsBackToSolidWithoutRoundedCorner(bool acrylicEnabled, bool supported)
        {
            var config = MakeConfig(acrylicEnabled: acrylicEnabled, animation: DockAnimationKind.BreathingGlow);

            var plan = MainSurfaceResolver.Resolve(config, acrylicSupported: supported);

            Assert.Equal(MainSurfaceKind.Solid, plan.Surface);
            Assert.False(plan.Composition.Acrylic);
            Assert.Equal(DwmCornerPreference.DoNotRound, plan.Composition.Corner);
            // 实色降级仍然保留 2D 的光效与背景动画
            Assert.Equal(Visibility.Visible, plan.EffectHostsVisibility);
            Assert.Equal(DockAnimationKind.BreathingGlow, plan.BackgroundAnimation);
        }

        [Fact]
        public void Resolve_AnimationsDisabled_StopsAllBackgroundAnimations()
        {
            var config = MakeConfig(enableAnimations: false, animation: DockAnimationKind.Aurora);

            var plan = MainSurfaceResolver.Resolve(config, acrylicSupported: true);

            Assert.False(plan.Is3DDesktop);
            Assert.Null(plan.BackgroundAnimation);
            Assert.False(plan.SweepEnabled);
            Assert.False(plan.AmbientEnabled);
        }

        [Theory]
        [InlineData(DockAnimationKind.Sweep, true, false)]
        [InlineData(DockAnimationKind.BreathingGlow, false, true)]
        [InlineData(DockAnimationKind.Aurora, false, true)]
        [InlineData(DockAnimationKind.FlowingGradient, false, true)]
        [InlineData(DockAnimationKind.Stardust, false, true)]
        public void Resolve_BackgroundAnimation_IsMutuallyExclusiveSingleChoice(
            DockAnimationKind kind, bool expectSweep, bool expectAmbient)
        {
            var config = MakeConfig(animation: kind);

            var plan = MainSurfaceResolver.Resolve(config, acrylicSupported: true);

            Assert.Equal(kind, plan.BackgroundAnimation);
            Assert.Equal(expectSweep, plan.SweepEnabled);
            Assert.Equal(expectAmbient, plan.AmbientEnabled);
            Assert.False(plan.SweepEnabled && plan.AmbientEnabled);   // 永不叠加
        }

        [Theory]
        [InlineData(double.NaN, 1.0)]
        [InlineData(-1.0, 0.0)]
        [InlineData(2.0, 1.0)]
        [InlineData(0.35, 0.35)]
        public void Resolve_Opacity_IsClampedToOneUnit(double input, double expected)
        {
            var config = MakeConfig(acrylicEnabled: true, opacity: input);

            var plan = MainSurfaceResolver.Resolve(config, acrylicSupported: true);

            Assert.Equal(expected, plan.Opacity, 6);
        }

        [Fact]
        public void Resolve_Tint_FollowsSkinAndThemeResolution()
        {
            // 皮肤模式 + 自定义取色
            var skin = MakeConfig();
            skin.SkinThemeEnabled = true;
            skin.CustomBackgroundColor = "#123456";
            Assert.Equal(Color.FromRgb(0x12, 0x34, 0x56),
                MainSurfaceResolver.Resolve(skin, true).Tint);

            // 主题模式（皮肤不参与）：深色 → 系统中性深底
            var dark = MakeConfig();
            dark.SkinThemeEnabled = false;
            dark.CurrentTheme = AppTheme.Dark;
            Assert.Equal(SkinThemeManager.SystemDarkBase, MainSurfaceResolver.Resolve(dark, true).Tint);

            var light = MakeConfig();
            light.SkinThemeEnabled = false;
            light.CurrentTheme = AppTheme.Light;
            Assert.Equal(SkinThemeManager.SystemLightBase, MainSurfaceResolver.Resolve(light, true).Tint);
        }

        [Fact]
        public void Resolve_AllConfigCombinations_NeverOverlap3DAnd2D()
        {
            foreach (bool enable3D in new[] { false, true })
            foreach (var orientation in new[] { ConfigOrientation.Horizontal, ConfigOrientation.Vertical })
            foreach (bool acrylicEnabled in new[] { false, true })
            foreach (bool acrylicSupported in new[] { false, true })
            foreach (bool enableAnimations in new[] { false, true })
            foreach (var kind in Enum.GetValues<DockAnimationKind>())
            {
                var config = MakeConfig(enable3D, orientation, acrylicEnabled, enableAnimations, kind);
                var plan = MainSurfaceResolver.Resolve(config, acrylicSupported);

                bool expect3D = enable3D && orientation == ConfigOrientation.Horizontal;
                string tag = $"3D={enable3D},Ori={orientation},Acrylic={acrylicEnabled},Supported={acrylicSupported},Anim={enableAnimations},Kind={kind}";

                Assert.Equal(expect3D, plan.Is3DDesktop);
                Assert.Equal(expect3D ? MainSurfaceKind.Transparent3D : (acrylicEnabled && acrylicSupported ? MainSurfaceKind.Acrylic : MainSurfaceKind.Solid), plan.Surface);

                if (expect3D)
                {
                    // 3D 激活时不允许残留任何 2D 表面 / 亚克力 / DWM 合成要素
                    Assert.False(plan.Composition.Acrylic, tag);
                    Assert.Equal(DwmCornerPreference.DoNotRound, plan.Composition.Corner);
                    // 背景光效在 3D 桌面同样生效（裁剪到桌面轮廓内）
                    Assert.Equal(Visibility.Visible, plan.EffectHostsVisibility);
                    Assert.Equal(enableAnimations ? kind : (DockAnimationKind?)null, plan.BackgroundAnimation);
                }
                else
                {
                    bool acrylic = acrylicEnabled && acrylicSupported;
                    Assert.Equal(acrylic, plan.Composition.Acrylic);
                    Assert.Equal(plan.Composition.Acrylic ? DwmCornerPreference.Round : DwmCornerPreference.DoNotRound, plan.Composition.Corner);
                    Assert.Equal(Visibility.Visible, plan.EffectHostsVisibility);
                    Assert.Equal(enableAnimations ? kind : (DockAnimationKind?)null, plan.BackgroundAnimation);
                }
            }
        }

        // ───────────────────────── 设置可用性 ─────────────────────────

        [Fact]
        public void SettingAvailability_3DDesktop_GreysOutOnlyMainDockSurfaceSettings()
        {
            var config = MakeConfig(enable3D: true, acrylicEnabled: true, enableAnimations: true);

            var a = MainSurfaceResolver.ResolveSettingAvailability(config, acrylicSupported: true);

            // 只作用于 2D 停靠栏表面本身的项：3D 下不生效 → 禁用变灰
            Assert.False(a.Acrylic);
            Assert.False(a.MainOpacity);
            // 仍然生效的项：保持可用（背景光效在 3D 桌面轮廓内同样播放）
            Assert.True(a.BackgroundAnimation);
            Assert.True(a.PopupOpacity);
            Assert.True(a.SkinAndTheme);
            Assert.True(a.BasicAnimations);
            Assert.True(a.FrameRate);
        }

        [Fact]
        public void SettingAvailability_2D_AllApplicableExceptUnsupportedAcrylic()
        {
            var config = MakeConfig(enable3D: false);

            var supported = MainSurfaceResolver.ResolveSettingAvailability(config, acrylicSupported: true);
            Assert.True(supported.BackgroundAnimation);
            Assert.True(supported.Acrylic);
            Assert.True(supported.MainOpacity);
            Assert.True(supported.PopupOpacity);
            Assert.True(supported.SkinAndTheme);
            Assert.True(supported.BasicAnimations);
            Assert.True(supported.FrameRate);

            var unsupported = MainSurfaceResolver.ResolveSettingAvailability(config, acrylicSupported: false);
            Assert.False(unsupported.Acrylic);          // 系统不支持：亚克力项同样变灰
            Assert.True(unsupported.BackgroundAnimation);
            Assert.True(unsupported.MainOpacity);
        }

        [Fact]
        public void SettingAvailability_IsMonotonic_3DNeverEnablesWhat2DDisables()
        {
            foreach (bool acrylicEnabled in new[] { false, true })
            foreach (bool supported in new[] { false, true })
            foreach (var orientation in new[] { ConfigOrientation.Horizontal, ConfigOrientation.Vertical })
            {
                var config2D = MakeConfig(enable3D: false, orientation: orientation, acrylicEnabled: acrylicEnabled);
                var config3D = MakeConfig(enable3D: true, orientation: orientation, acrylicEnabled: acrylicEnabled);

                var a2D = MainSurfaceResolver.ResolveSettingAvailability(config2D, supported);
                var a3D = MainSurfaceResolver.ResolveSettingAvailability(config3D, supported);

                // 3D 只会让「2D 停靠栏表面专属」的亚克力与不透明度失效，其余可用性不受影响
                Assert.Equal(a2D.BackgroundAnimation, a3D.BackgroundAnimation);
                Assert.Equal(a2D.PopupOpacity, a3D.PopupOpacity);
                Assert.Equal(a2D.SkinAndTheme, a3D.SkinAndTheme);
                Assert.Equal(a2D.BasicAnimations, a3D.BasicAnimations);
                Assert.Equal(a2D.FrameRate, a3D.FrameRate);
                Assert.True(a3D.BackgroundAnimation);
                Assert.False(a3D.Acrylic);
                Assert.False(a3D.MainOpacity);
                Assert.True(a2D.BackgroundAnimation);
            }
        }

        // ───────────────────────── 3D 桌面配色 ─────────────────────────

        [Fact]
        public void Resolve_3DDesktopPalette_FollowsThemeLightDark()
        {
            var light = MakeConfig(enable3D: true);
            light.SkinThemeEnabled = false;
            light.CurrentTheme = AppTheme.Light;

            var dark = MakeConfig(enable3D: true);
            dark.SkinThemeEnabled = false;
            dark.CurrentTheme = AppTheme.Dark;

            var lightPlan = MainSurfaceResolver.Resolve(light, true);
            var darkPlan = MainSurfaceResolver.Resolve(dark, true);

            // 浅色：台面顶接近白，瓦片底色为深色半透明（在浅桌面上可见）
            Assert.True(SkinThemeManager.Luminance(lightPlan.Desktop.SurfaceTop) > 0.85);
            Assert.True(SkinThemeManager.Luminance(lightPlan.Desktop.TileBackground) < 0.35);

            // 深色：台面压暗（仍比底色略亮以体现台面受光），瓦片底色为白色半透明（延续 2D 深色图标底板）
            Assert.True(SkinThemeManager.Luminance(darkPlan.Desktop.SurfaceTop) < 0.45);
            Assert.True(SkinThemeManager.Luminance(darkPlan.Desktop.TileBackground) > 0.85);

            // 深浅模式必须让 3D 桌面真的不同
            Assert.NotEqual(lightPlan.Desktop.SurfaceTop, darkPlan.Desktop.SurfaceTop);
        }

        [Fact]
        public void Resolve_3DDesktopPalette_FollowsSkinAndCustomColor()
        {
            var defaultSkin = MakeConfig(enable3D: true);
            defaultSkin.SkinThemeEnabled = true;
            defaultSkin.ActiveSkinId = "default";

            var honey = MakeConfig(enable3D: true);
            honey.SkinThemeEnabled = true;
            honey.ActiveSkinId = "cream_honey";

            var purple = MakeConfig(enable3D: true);
            purple.SkinThemeEnabled = true;
            purple.ActiveSkinId = "logo_lavender";

            var defaultPlan = MainSurfaceResolver.Resolve(defaultSkin, true);
            var honeyPlan = MainSurfaceResolver.Resolve(honey, true);
            var purplePlan = MainSurfaceResolver.Resolve(purple, true);

            Assert.Equal(SkinCatalog.FindById("default").BackgroundColor, defaultPlan.Tint);
            Assert.Equal(defaultPlan.Desktop, DesktopSurfacePalette.Resolve(defaultPlan.Tint));
            Assert.NotEqual(defaultPlan.Desktop.SurfaceTop, honeyPlan.Desktop.SurfaceTop);
            Assert.NotEqual(honeyPlan.Desktop.SurfaceTop, purplePlan.Desktop.SurfaceTop);

            // 自定义主题色同样驱动 3D 桌面
            var custom = MakeConfig(enable3D: true);
            custom.SkinThemeEnabled = true;
            custom.CustomBackgroundColor = "#123456";
            var customPlan = MainSurfaceResolver.Resolve(custom, true);
            Assert.Equal(Color.FromRgb(0x12, 0x34, 0x56), customPlan.Tint);
            Assert.Equal(DesktopSurfacePalette.Resolve(Color.FromRgb(0x12, 0x34, 0x56)), customPlan.Desktop);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void DesktopPalette_HasDepthFromTopToBottom_AndVisibleTileOnAnyBase(bool light)
        {
            Color tint = light ? Color.FromRgb(0xF1, 0xF2, 0xF4) : Color.FromRgb(0x24, 0x2F, 0x3D);
            var p = DesktopSurfacePalette.Resolve(tint);

            double top = SkinThemeManager.Luminance(p.SurfaceTop);
            double mid = SkinThemeManager.Luminance(p.SurfaceMid);
            double bottom = SkinThemeManager.Luminance(p.SurfaceBottom);
            double frontTop = SkinThemeManager.Luminance(p.FrontTop);
            double frontBottom = SkinThemeManager.Luminance(p.FrontBottom);

            Assert.True(top > mid && mid > bottom && bottom > frontTop && frontTop > frontBottom,
                $"台面到前沿应逐级变暗：{top:F2}/{mid:F2}/{bottom:F2}/{frontTop:F2}/{frontBottom:F2}");

            // 瓦片底板必须与台面形成明暗差，不能白底叠白片
            double tile = SkinThemeManager.Luminance(p.TileBackground);
            if (light) Assert.True(tile < bottom - 0.3);
            else Assert.True(tile > bottom + 0.2);
        }

        // ───────────────────────── Applier ─────────────────────────

        /// <summary>假目标：只记录调用顺序与最终状态，不碰任何真实窗口。</summary>
        private sealed class FakeTarget : IMainSurfaceTarget
        {
            public readonly List<string> Calls = new();
            public bool AcrylicSucceeds = true;

            // ---- 目标“窗口”终态 ----
            public bool AccentOn;
            public DwmCornerPreference Corner;
            public bool? GlassTransparent;
            public bool? GlassAcrylicActive;
            public Thickness Padding;
            public Thickness BorderThickness;
            public bool SceneActive;
            public Visibility Hosts;
            public DockAnimationKind? Animation;

            public bool ApplyWindowComposition(MainSurfacePlan plan)
            {
                Calls.Add("composition");
                bool active = plan.Composition.Acrylic && AcrylicSucceeds;
                AccentOn = active;
                // 与真实 AcrylicService.ApplyComposition 同一条规则：亚克力没生效就绝不圆角
                Corner = active ? plan.Composition.Corner : DwmCornerPreference.DoNotRound;
                return active;
            }

            public void ApplyGlassSurface(MainSurfacePlan plan, bool acrylicActive)
            {
                Calls.Add("glass");
                GlassTransparent = plan.Is3DDesktop;
                GlassAcrylicActive = acrylicActive;
            }

            public void ApplyLayout(MainSurfacePlan plan)
            {
                Calls.Add("layout");
                Padding = plan.DockPadding;
                BorderThickness = plan.DockBorderThickness;
            }

            public void ApplyDesktopScene(MainSurfacePlan plan)
            {
                Calls.Add("scene");
                SceneActive = plan.Is3DDesktop;
            }

            public void SetEffectHostsVisibility(Visibility visibility)
            {
                Calls.Add("hosts");
                Hosts = visibility;
            }

            public void ApplyBackgroundAnimation(DockAnimationKind? kind)
            {
                Calls.Add("animation");
                Animation = kind;
            }
        }

        [Fact]
        public void Applier_AppliesWholePlanInSinglePass()
        {
            var target = new FakeTarget();
            var applier = new MainSurfaceApplier(target);
            var plan = MainSurfaceResolver.Resolve(MakeConfig(acrylicEnabled: true), acrylicSupported: true);

            applier.Apply(plan);

            Assert.Equal(
                new[] { "composition", "glass", "layout", "scene", "hosts", "animation" },
                target.Calls);
            Assert.Same(plan, applier.LastApplied);
            Assert.True(target.AccentOn);
            Assert.Equal(DwmCornerPreference.Round, target.Corner);
            Assert.False(target.GlassTransparent);
            Assert.True(target.GlassAcrylicActive);
            Assert.False(target.SceneActive);
            Assert.Equal(Visibility.Visible, target.Hosts);
            Assert.Equal(plan.BackgroundAnimation, target.Animation);
        }

        [Fact]
        public void Applier_WhenAcrylicFails_PaintsSolidInsteadOfGlass()
        {
            var target = new FakeTarget { AcrylicSucceeds = false };
            var applier = new MainSurfaceApplier(target);
            var plan = MainSurfaceResolver.Resolve(MakeConfig(acrylicEnabled: true), acrylicSupported: true);

            applier.Apply(plan);

            Assert.False(target.AccentOn);
            Assert.Equal(DwmCornerPreference.DoNotRound, target.Corner);
            // 玻璃层必须知道亚克力实际没生效，否则会画出半透明窟窿
            Assert.False(target.GlassAcrylicActive);
        }

        [Fact]
        public void Applier_TransitionsBetween3DAnd2D_AlwaysConvergeToPlanTerminalState()
        {
            var target = new FakeTarget();
            var applier = new MainSurfaceApplier(target);

            var plan3D = MainSurfaceResolver.Resolve(
                MakeConfig(enable3D: true, enableAnimations: true, animation: DockAnimationKind.Aurora),
                acrylicSupported: true);
            var plan2D = MainSurfaceResolver.Resolve(
                MakeConfig(enable3D: false, enableAnimations: true, animation: DockAnimationKind.BreathingGlow),
                acrylicSupported: true);

            void Assert3D()
            {
                Assert.True(target.SceneActive);
                Assert.True(target.GlassTransparent);
                Assert.False(target.AccentOn);
                Assert.Equal(DwmCornerPreference.DoNotRound, target.Corner);
                // 背景光效在 3D 下继续生效（3D plan 用的是 Aurora）
                Assert.Equal(Visibility.Visible, target.Hosts);
                Assert.Equal(DockAnimationKind.Aurora, target.Animation);
                Assert.Equal(new Thickness(0), target.BorderThickness);
            }

            void Assert2D()
            {
                Assert.False(target.SceneActive);
                Assert.False(target.GlassTransparent);
                Assert.True(target.AccentOn);
                Assert.Equal(DwmCornerPreference.Round, target.Corner);
                Assert.Equal(Visibility.Visible, target.Hosts);
                Assert.Equal(DockAnimationKind.BreathingGlow, target.Animation);
                Assert.Equal(new Thickness(MainSurfaceResolver.DefaultBorderThickness), target.BorderThickness);
            }

            // 首次启动即 3D
            applier.Apply(plan3D);
            Assert3D();

            // 设置里关 3D → 2D 亚克力回归（圆角与 accent 都要回来）
            applier.Apply(plan2D);
            Assert2D();

            // 再开 3D：圆角必须被撤销，不能残留 DWM 外框（历史回归点）
            applier.Apply(plan3D);
            Assert3D();

            // 重复应用同一 plan 结果不变（幂等）
            applier.Apply(plan3D);
            Assert3D();
        }

        [Fact]
        public void Applier_NullPlan_Throws()
        {
            var applier = new MainSurfaceApplier(new FakeTarget());
            Assert.Throws<ArgumentNullException>(() => applier.Apply(null!));
        }
    }
}