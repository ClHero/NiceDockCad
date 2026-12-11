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
    ///   各调用方只负责自己那一个原因，互不覆盖（例如图标页关闭时鼠标仍不在 dock 上，就不能恢复）。
    /// </para>
    /// <para>★ 停的是时钟而不是动画：<c>ClockController.Pause/Resume</c> 保留当前进度，
    ///   恢复时从原位置继续，不会跳回起点。</para>
    /// </summary>
    public static class BackgroundAnimationPause
    {
        /// <summary>鼠标离开主界面超过宽限期。</summary>
        public const string PointerAway = "pointer-away";

        /// <summary>有图标页弹窗打开（背景已被遮挡，画它没意义）。</summary>
        public const string PageOpen = "page-open";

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

        /// <summary>
        /// 引用计数式登记：图标页可能同时存在两个实例（旧页淡出 + 新页淡入），
        /// 用计数才不会因为旧页关闭而把新页仍在需要的暂停提前解除。
        /// </summary>
        public static void Add(string reason)
        {
            _reasons[reason] = _reasons.TryGetValue(reason, out int n) ? n + 1 : 1;
            if (_reasons[reason] == 1) Changed?.Invoke();
        }

        /// <summary>引用计数式解除；计数减到 0 才真正解除该原因。</summary>
        public static void Remove(string reason)
        {
            if (!_reasons.TryGetValue(reason, out int n)) return;
            if (n <= 1)
            {
                _reasons.Remove(reason);
                Changed?.Invoke();
            }
            else
            {
                _reasons[reason] = n - 1;
            }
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
