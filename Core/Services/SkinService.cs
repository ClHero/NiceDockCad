using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 皮肤管理服务：把「皮肤底色 + 不透明度」应用到主界面 / 弹出页面的表面容器上。
    /// </summary>
    /// <remarks>
    /// <para><b>取色单一入口</b>：底色一律来自 <see cref="SkinThemeManager.ResolveDockBase"/>，
    /// 浅色主题用皮肤原色（自定义色优先），深色主题自动切到皮肤深色变体 ——
    /// 「跟随系统」入夜后 dock、弹窗、对话框、菜单会整体翻深。</para>
    ///
    /// <para><b>亚克力分层</b>：启用且系统支持时，DWM 负责实时模糊 + 皮肤色着色，
    /// WPF 层只上玻璃高光渐变（模糊必须看得见，不能再刷实色底）；
    /// 关闭 / 不支持 / 失败时自动退回「实色 + alpha」的旧表现。</para>
    /// </remarks>
    public class SkinService
    {
        /// <summary>应用主界面表面（GlassBorder）。句柄未就绪时自动退回实色底。</summary>
        public void ApplyMainSurface(Border border, Window window, AppConfig config)
            => ApplySurface(border, AcrylicService.GetHandle(window), config, config.MainWindowOpacity);

        /// <summary>
        /// 应用弹出页表面（IconPage 的 RootBorder）。
        /// <para>Popup 的原生句柄要等 <c>Opened</c> 之后才存在 ——
        /// 构造期调用会退回实色底，Opened 时再调一次即可启用亚克力。</para>
        /// </summary>
        public void ApplyPopupSurface(Border border, Visual visual, AppConfig config)
            => ApplySurface(border, AcrylicService.GetHandle(visual), config, config.PopupOpacity);

        private void ApplySurface(Border border, IntPtr? hwnd, AppConfig config, double opacity)
        {
            if (border == null)
                throw new ArgumentNullException(nameof(border));
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            opacity = double.IsFinite(opacity) ? Math.Clamp(opacity, 0.0, 1.0) : 1.0;
            Color tint = SkinThemeManager.ResolveDockBase(config);

            bool acrylicActive = false;
            if (hwnd is { } handle)
            {
                if (config.AcrylicEnabled)
                {
                    // DWM 只管模糊 + 极淡底色（不承担色相/透明度，见 BaseTintAlpha 注释）
                    acrylicActive = AcrylicService.TryEnable(handle, tint);
                    // ★ 必须修圆 DWM 模糊层：ACCENT_ENABLE_ACRYLICBLURBEHIND 按 HWND 矩形
                    //   模糊，分层窗口上 WPF 的圆角裁不到它 —— 不调这句，四个角会露出
                    //   方形模糊块（实测回归）。系统半径与 WPF 16px 略有差异，但模糊层 alpha 极低
                    //   且外壳已去掉白边，差异不可见；圆角统一优先于半径完全一致。
                    if (acrylicActive)
                        AcrylicService.TryRoundCorners(handle);
                }
                else
                {
                    AcrylicService.Disable(handle);   // 实时关闭：设置里取消勾选后立即退回实色
                }
            }

            // 透明度由 WPF 玻璃层承担（亚克力）或实色 alpha 承担（降级），拖滑块即时可见
            AcrylicService.PaintSurface(border, tint, opacity, acrylicActive);

            Debug.WriteLine($"[SkinService] 表面已应用｜皮肤={SkinCatalog.FindById(config.ActiveSkinId).Name} " +
                $"(#{tint.R:X2}{tint.G:X2}{tint.B:X2} @ {opacity:P0})｜亚克力={(acrylicActive ? "开" : "关")}");
        }
    }
}
