using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 运行模式的唯一展开逻辑：把「精简 / 全开 / 自定义」翻译成具体字段。
    ///
    /// <para><b>为什么单独抽出来</b>：主窗口启动时要用一次、设置对话框切换时要用一次、
    /// 软件渲染自动降级时还要用一次。三处各写一份 switch 迟早会分叉
    /// （典型症状：对话框里选"全开"看着生效了，重启后主窗口展开成另一套值）。</para>
    ///
    /// <para><b>自定义模式不改任何字段</b>——用户逐项调过的值必须原样保留，
    /// 它只是一个"不再套预设"的标记。</para>
    /// </summary>
    public static class RunModePreset
    {
        /// <summary>
        /// 把模式展开到配置上。只改"由模式管辖"的四个字段：
        /// 背景光效、基本动画、亚克力、动画帧率；其它外观设置一概不碰。
        /// </summary>
        /// <param name="config">目标配置（就地修改）。</param>
        /// <param name="mode">要应用的模式。</param>
        /// <param name="acrylicSupported">当前系统是否真的能用亚克力（版本 + 硬件渲染）。</param>
        public static void Apply(AppConfig config, UiRunMode mode, bool acrylicSupported)
        {
            if (config == null) return;
            config.RunMode = mode;

            switch (mode)
            {
                case UiRunMode.Lite:
                    config.EnableAnimations = false;        // 背景光效全停
                    config.EnableBasicAnimations = false;   // 入场 / 切换 / 悬停 / 拖拽全停
                    config.AcrylicEnabled = false;          // 软件渲染下毛玻璃只会更卡
                    config.AnimationFrameRate = 30;
                    break;

                case UiRunMode.Full:
                    config.EnableAnimations = true;
                    config.EnableBasicAnimations = true;
                    // 全开也只在真能用的时候开亚克力，避免"选了全开却没效果"的错觉
                    config.AcrylicEnabled = acrylicSupported;
                    config.AnimationFrameRate = AnimationFrameRate.Default;
                    break;

                // Custom：只落标记，字段保持用户当前值
            }
        }

        /// <summary>
        /// 是否应该因为"软件渲染"而自动降级到精简。
        /// ★ 只降级一次：<paramref name="alreadyHandled"/> 为真时不再覆盖用户后来的选择。
        /// </summary>
        public static bool ShouldAutoLite(bool hardwareRendering, bool alreadyHandled)
            => !hardwareRendering && !alreadyHandled;
    }
}
