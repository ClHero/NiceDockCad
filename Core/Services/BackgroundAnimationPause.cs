using System;
using System.Collections.Generic;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主界面背景动画的「暂时停帧」门：把常驻逐帧循环改成按需运行。
    /// <para>
    /// ★ 为什么需要它：背景动画（扫描光线 / 呼吸光晕 / 极光 / 渐变 / 星尘）是 Forever 时钟，
    ///   只要窗口显示着，WPF 每帧都要对这些 timeline 求值并合成一次，空闲 CPU 稳定在 2% 上下。
    ///   而实际上绝大多数时间里用户根本没在看 dock——鼠标不在上面、图标页盖住了它、或者窗口已隐藏。
    ///   这些时刻停表，CPU 直接归零，画面停在最后一帧，用户看不到任何突变。
    /// </para>
    /// <para>
    /// ★ 多原因模型：暂停是「任一原因成立即暂停，全部解除才恢复」。
    ///   各调用方只负责自己那一个原因，互不覆盖。
    /// </para>
    /// <para>★ 刻意【不】因为图标页弹窗打开而暂停：弹窗浮在 dock 上方，dock 仍然可见，
    ///   暂停会让人看到"鼠标一碰就定格"。停帧只由「鼠标真的离开」和「主界面隐藏」触发。</para>
    /// <para>★ 停的方式是「基值对齐 + 暂停时钟」，不是撤掉图层：
    ///   这些图层的 XAML 基值是兜底的 <c>Opacity="0"</c>，一旦暂停时钟、属性回落到基值，
    ///   那一帧整层就透明，下一帧又出现——这才是背景每 ~250~300ms 闪一下（帧差 37）的真正原因。
    ///   停帧前把基值写成当前显示值，回落目标与画面一致，闪的前提消失，且相位得以保留。</para>
    /// <para>★ 判定"鼠标还在不在"必须用光标坐标，不能用 MouseEnter/IsMouseOver：
    ///   dock 空白区域是逐像素 alpha 的全透明像素，Windows 命中测试会直接把鼠标消息判给下层窗口，
    ///   事件根本不会来。</para>
    /// </summary>
    public static class BackgroundAnimationPause
    {
        /// <summary>鼠标离开主界面超过宽限期。</summary>
        public const string PointerAway = "pointer-away";

        /// <summary>主界面处于隐藏状态。</summary>
        public const string Hidden = "hidden";

        private static readonly Dictionary<string, int> _reasons = new(StringComparer.Ordinal);

        /// <summary>是否需要停帧。为 true 时各动画服务应暂停自己的时钟。</summary>
        public static bool IsPaused => _reasons.Count > 0;

        /// <summary>暂停状态变化（含原因增删导致的状态翻转，或原因变化但状态不变）。</summary>
        public static event Action? Changed;

        /// <summary>
        /// 设置某个原因是否成立。值未变时不触发事件，避免定时器重复回调把时钟连续 Pause。
        /// </summary>
        public static void Set(string reason, bool paused)
        {
            bool changed = paused ? _reasons.TryAdd(reason, 1)
                                  : _reasons.Remove(reason);
            if (!changed) return;
            Changed?.Invoke();
        }

        /// <summary>清空所有原因（退出 / 重置用），保证下次启动从"运行"状态开始。</summary>
        public static void Reset()
        {
            if (_reasons.Count == 0) return;
            _reasons.Clear();
            Changed?.Invoke();
        }
    }
}
