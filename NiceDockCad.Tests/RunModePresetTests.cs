using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 运行模式（精简 / 全开 / 自定义）与软件渲染自动降级。
    /// <para>★ 这三档是"一键预设"，只允许改写四个字段：背景光效、基本动画、亚克力、帧率。
    /// 其它外观设置（主题、皮肤、不透明度…）必须原样保留 —— 单测锁死这条边界。</para>
    /// </summary>
    public class RunModePresetTests
    {
        [Fact]
        public void Lite_TurnsEverythingOff_AndDropsFrameRateTo30()
        {
            var config = new AppConfig();

            RunModePreset.Apply(config, UiRunMode.Lite, acrylicSupported: true);

            Assert.Equal(UiRunMode.Lite, config.RunMode);
            Assert.False(config.EnableAnimations);
            Assert.False(config.EnableBasicAnimations);
            Assert.False(config.AcrylicEnabled);
            Assert.Equal(30, config.AnimationFrameRate);
        }

        [Fact]
        public void Full_TurnsEverythingOn_ButAcrylicOnlyWhenSupported()
        {
            var config = new AppConfig
            {
                EnableAnimations = false,
                EnableBasicAnimations = false,
                AcrylicEnabled = false,
                AnimationFrameRate = 30
            };

            RunModePreset.Apply(config, UiRunMode.Full, acrylicSupported: true);
            Assert.True(config.EnableAnimations);
            Assert.True(config.EnableBasicAnimations);
            Assert.True(config.AcrylicEnabled);
            Assert.Equal(AnimationFrameRate.Default, config.AnimationFrameRate);

            // 系统不支持亚克力（软件渲染 / 版本过低）时不能假装开着
            RunModePreset.Apply(config, UiRunMode.Full, acrylicSupported: false);
            Assert.False(config.AcrylicEnabled);
            Assert.True(config.EnableBasicAnimations);
        }

        [Fact]
        public void Custom_KeepsEveryFieldUntouched()
        {
            var config = new AppConfig
            {
                EnableAnimations = false,
                EnableBasicAnimations = true,
                AcrylicEnabled = false,
                AnimationFrameRate = 60,
                CurrentTheme = AppTheme.Light,
                MainWindowOpacity = 0.7
            };

            RunModePreset.Apply(config, UiRunMode.Custom, acrylicSupported: true);

            Assert.Equal(UiRunMode.Custom, config.RunMode);
            Assert.False(config.EnableAnimations);
            Assert.True(config.EnableBasicAnimations);
            Assert.False(config.AcrylicEnabled);
            Assert.Equal(60, config.AnimationFrameRate);
            Assert.Equal(AppTheme.Light, config.CurrentTheme);
            Assert.Equal(0.7, config.MainWindowOpacity);
        }

        [Theory]
        [InlineData(true, false, false)]    // 硬件渲染：不降级
        [InlineData(false, false, true)]    // 软件渲染 + 未处理过 → 自动精简
        [InlineData(false, true, false)]    // 软件渲染但用户已选过 → 不再覆盖
        public void ShouldAutoLite_OnlyFiresOnceForSoftwareRendering(
            bool hardware, bool handled, bool expected)
            => Assert.Equal(expected, RunModePreset.ShouldAutoLite(hardware, handled));

        [Fact]
        public void AppConfig_DefaultsToFullMode_WithBasicAnimationsOn()
        {
            var config = new AppConfig();
            Assert.Equal(UiRunMode.Full, config.RunMode);
            Assert.True(config.EnableBasicAnimations);
            Assert.False(config.SoftwareRenderingHandled);
        }

        [Fact]
        public void AppConfig_CopiesRunModeFieldsThroughSettingsApply()
        {
            var live = new AppConfig();
            var draft = new AppConfig
            {
                RunMode = UiRunMode.Lite,
                EnableBasicAnimations = false,
                SoftwareRenderingHandled = true
            };

            live.ApplySettingsFrom(draft);

            Assert.Equal(UiRunMode.Lite, live.RunMode);
            Assert.False(live.EnableBasicAnimations);
            Assert.True(live.SoftwareRenderingHandled);
            Assert.Equal(UiRunMode.Lite, live.Clone().RunMode);
        }
    }

    /// <summary>基本动画总闸。</summary>
    public class AnimationGateTests
    {
        [Fact]
        public void Set_TogglesAndRaisesChangedOnce()
        {
            bool original = AnimationGate.Enabled;
            int fired = 0;
            void Handler() => fired++;
            AnimationGate.Changed += Handler;
            try
            {
                AnimationGate.Set(false);
                Assert.False(AnimationGate.Enabled);
                Assert.Equal(1, fired);

                AnimationGate.Set(false);   // 同值不触发
                Assert.Equal(1, fired);

                AnimationGate.Set(true);
                Assert.True(AnimationGate.Enabled);
                Assert.Equal(2, fired);
            }
            finally
            {
                AnimationGate.Changed -= Handler;
                AnimationGate.Set(original);
            }
        }
    }
}
