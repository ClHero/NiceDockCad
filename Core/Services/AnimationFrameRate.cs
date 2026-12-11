using System;
using System.Windows.Media.Animation;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 全局动画帧率上限（设置 → 动画 → 动画帧率：30 / 60 / 144）。
    ///
    /// <para><b>为什么需要它</b>：WPF 动画默认跟随显示器刷新率逐帧求值。在 143 Hz 屏幕上，
    /// 一条 5 秒周期的极光光带每秒要算并提交 143 次，实测常驻空闲 CPU 约 2.4%（12 核占全机）；
    /// 同一份动画在 60 Hz 屏上只有约 1.0%，30 fps 约 0.5%。帧率上限是这类装饰动画最直接的省电旋钮。</para>
    ///
    /// <para><b>作用范围</b>：<see cref="Apply{T}"/> 要包住<b>每一个</b>新建的 timeline ——
    /// 背景动画、扫描光线、启动入场、图标错峰入场、页面滑入、悬停缩放、拖拽回弹都算。
    /// WPF 会取所有活动 timeline 的最小 DesiredFrameRate 作为实际帧率，
    /// 因此"所有动画共用同一个上限"是天然成立的，不需要逐类单独调度。</para>
    ///
    /// <para><b>持续循环的动画</b>（背景 / 扫描光线）不会因为改设置自动变速：
    /// 它们由 <see cref="Changed"/> 通知各自服务重启，见
    /// <c>DockAmbientAnimationService</c> / <c>DockSweepAnimationService</c>。</para>
    ///
    /// <para><b>默认 144</b>：等于"不设限"（现有屏幕 143 Hz），保证老配置升级后观感与历史完全一致，
    /// 用户自己去设置里往下调才能感受到差别。</para>
    /// </summary>
    public static class AnimationFrameRate
    {
        /// <summary>可选项。允许的值之外一律回落到默认值。</summary>
        public static readonly int[] Options = { 30, 60, 144 };

        /// <summary>默认值 = 不设限（跟随显示器刷新率）。</summary>
        public const int Default = 144;

        /// <summary>当前生效的上限（fps）。</summary>
        public static int Current { get; private set; } = Default;

        /// <summary>上限变化时触发（在 UI 线程上）。持续循环的动画服务订阅它重启自己。</summary>
        public static event Action? Changed;

        /// <summary>把任意输入收敛到 <see cref="Options"/> 里的合法值；非法值回落默认。</summary>
        public static int Normalize(int raw)
        {
            foreach (int option in Options)
                if (option == raw) return option;
            return Default;
        }

        /// <summary>设置上限。值未变时什么都不做（避免设置保存时动画重启一次）。</summary>
        public static void Set(int fps)
        {
            int value = Normalize(fps);
            if (value == Current) return;
            Current = value;
            Changed?.Invoke();
        }

        /// <summary>
        /// 给 timeline 套上当前上限，原样返回以便链式使用：
        /// <c>var anim = AnimationFrameRate.Apply(new DoubleAnimation(...) { ... });</c>
        /// </summary>
        public static T Apply<T>(T timeline) where T : Timeline
        {
            Timeline.SetDesiredFrameRate(timeline, Current);
            return timeline;
        }
    }
}
