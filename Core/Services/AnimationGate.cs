using System;
using System.Windows;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 基本动画总闸：入场（启动 / 图标 / 页面滑入）、显隐滑动、悬停缩放、拖拽回弹这些
    /// "非背景光效"的动画统一从这里取开关。
    ///
    /// <para><b>与 <see cref="AnimationFrameRate"/> 的分工</b>：这里是"播不播"，
    /// 那边是"播多快"。精简模式下两者都会降到最低（关+30fps），全开则拉满。</para>
    ///
    /// <para><b>为什么要做成静态</b>：动画散落在 IconPage、拖拽服务、页面按钮与若干工具类里，
    /// 逐个注入配置会牵动一大片构造签名。开关是进程级常量语义，静态最省事，
    /// 也保证"关掉后不会因为某处忘了传参而又动起来"。</para>
    ///
    /// <para><b>系统级尊重</b>：<see cref="ShouldAnimate"/> 同时包含 Windows
    /// 「减少动态效果」（<c>SystemParameters.ClientAreaAnimation</c>）；
    /// 所有动画入口都应该只判断它，而不是自己组合两个条件。</para>
    /// </summary>
    public static class AnimationGate
    {
        /// <summary>配置里的「基本动画」开关（默认开）。</summary>
        public static bool Enabled { get; private set; } = true;

        /// <summary>开关变化时触发（UI 线程）。需要即时停表的服务订阅它。</summary>
        public static event Action? Changed;

        /// <summary>最终判断：配置开关 且 系统没有要求减少动态效果。</summary>
        public static bool ShouldAnimate => Enabled && SystemParameters.ClientAreaAnimation;

        /// <summary>设置开关；值未变时什么都不做（避免设置保存时动画重启）。</summary>
        public static void Set(bool enabled)
        {
            if (enabled == Enabled) return;
            Enabled = enabled;
            Changed?.Invoke();
        }
    }
}
