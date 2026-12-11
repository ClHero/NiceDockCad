using NiceDockCad.Config;
using NiceDockCad.Core.Services;
using System.Windows.Media.Animation;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 动画帧率上限（设置 → 动画 → 30 / 60 / 144）。
    ///
    /// <para>★ 背景：WPF 动画默认跟随刷新率，143 Hz 屏上一条 5 s 光带每秒要算并提交 143 次。
    /// 这个上限是全局唯一旋钮，所有 timeline 都经 <see cref="AnimationFrameRate.Apply{T}"/> 创建。</para>
    /// </summary>
    [Collection("AnimationFrameRate")]
    public class AnimationFrameRateTests : IDisposable
    {
        private readonly int _original = AnimationFrameRate.Current;

        public void Dispose() => AnimationFrameRate.Set(_original);

        [Theory]
        [InlineData(30, 30)]
        [InlineData(60, 60)]
        [InlineData(144, 144)]
        [InlineData(0, AnimationFrameRate.Default)]
        [InlineData(-30, AnimationFrameRate.Default)]
        [InlineData(45, AnimationFrameRate.Default)]
        [InlineData(1000, AnimationFrameRate.Default)]
        public void Normalize_AcceptsOnlyWhitelistedValues(int raw, int expected)
            => Assert.Equal(expected, AnimationFrameRate.Normalize(raw));

        [Fact]
        public void Apply_StampsCurrentCapOnTimeline()
        {
            AnimationFrameRate.Set(30);
            var anim = AnimationFrameRate.Apply(new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1)));
            Assert.Equal(30, Timeline.GetDesiredFrameRate(anim));
            Assert.Same(anim, AnimationFrameRate.Apply(anim)); // 原样返回，便于链式写法
        }

        [Fact]
        public void Apply_UsesLatestValueForNewTimelines()
        {
            AnimationFrameRate.Set(60);
            var sixty = AnimationFrameRate.Apply(new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1)));
            Assert.Equal(60, Timeline.GetDesiredFrameRate(sixty));

            AnimationFrameRate.Set(144);
            var unlimited = AnimationFrameRate.Apply(new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1)));
            Assert.Equal(144, Timeline.GetDesiredFrameRate(unlimited));
        }

        [Fact]
        public void Set_RaisesChangedOnlyWhenValueActuallyChanges()
        {
            AnimationFrameRate.Set(60);
            int fired = 0;
            void Handler() => fired++;
            AnimationFrameRate.Changed += Handler;
            try
            {
                AnimationFrameRate.Set(60);   // 同值：不应触发（避免设置保存时动画闪一下）
                Assert.Equal(0, fired);
                AnimationFrameRate.Set(30);
                Assert.Equal(1, fired);
            }
            finally
            {
                AnimationFrameRate.Changed -= Handler;
            }
        }

        [Fact]
        public void AppConfig_DefaultsToUnlimited_AndRoundTripsThroughSettingsCopy()
        {
            Assert.Equal(AnimationFrameRate.Default, new AppConfig().AnimationFrameRate);

            var live = new AppConfig();
            var draft = new AppConfig { AnimationFrameRate = 30 };
            live.ApplySettingsFrom(draft);
            Assert.Equal(30, live.AnimationFrameRate);
            Assert.Equal(30, live.Clone().AnimationFrameRate);
        }
    }
}
