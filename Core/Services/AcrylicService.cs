using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using NiceDockCad.Core.Helpers;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 亚克力（磨砂玻璃）服务：为窗口启用系统级背景实时模糊，并用皮肤色着色。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么用 SetWindowCompositionAttribute 而不是 Mica</b>：
    /// 主界面（<c>MainWindow</c>）与弹出页（<c>IconPage</c>）都是
    /// <c>AllowsTransparency=True</c> 的<b>分层窗口</b>（WS_EX_LAYERED）——
    /// 圆角、阴影、以及 IconPage 在 Win32 层注册的文件拖放都依赖它。
    /// Windows 11 的 Mica（<c>DWMWA_SYSTEMBACKDROP_TYPE</c>）在分层窗口上<b>不渲染</b>；
    /// 而 <c>ACCENT_ENABLE_ACRYLICBLURBEHIND</c> 正是为分层窗口设计的，
    /// 且自 Windows 10 1803 起一直到 Windows 11 都可用。因此这是本项目唯一可行的实时模糊方案。</para>
    ///
    /// <para><b>分层结构（缺一不可）</b>：
    /// <list type="number">
    /// <item><b>DWM 层</b>：对窗口背后的桌面内容做高斯模糊，再叠加 <c>GradientColor</c> 着色。
    ///       着色 alpha 由不透明度换算（见 <see cref="TintAlphaFrom"/>）。</item>
    /// <item><b>WPF 层</b>：玻璃高光 + 皮肤色渐变（<see cref="CreateGlassSurface"/>），
    ///       皮肤色 alpha 由不透明度滑块直接驱动 —— 不再刷实色（否则盖掉模糊），
    ///       也不把滑块映射进 DWM（DWM 的 alpha 启用后更新不刷新，会调不动）。</item>
    /// <item><b>边框层</b>：外壳<b>不描边</b>（描边透明）——亮边会和 DWM 模糊层的圆角
    ///       掺成两条不一致的轮廓（实测回归）。边界感交给圆角本身 + 皮肤色与壁纸的对比。</item>
    /// </list>
    /// </para>
    ///
    /// <para><b>降级</b>：系统不支持、用户关闭、或 DWM 调用失败时，
    /// <see cref="PaintSurface"/> 自动退回原来的「皮肤实色 + alpha」，
    /// 行为与本次改造前完全一致，不会留下半透明的窟窿。</para>
    /// </remarks>
    public static class AcrylicService
    {
        /// <summary>亚克力所需的最低系统版本：Windows 10 1803 = build 17134。</summary>
        public const int MinSupportedBuild = 17134;

        /// <summary>
        /// 实际探测到的系统 build 号（#20：修正版本误判）。
        /// <para>
        /// ★ <c>Environment.OSVersion.Version</c> 在应用没有声明 Win10/11 支持清单时会命中
        /// Windows 的「版本兼容层」，把 Windows 10/11 谎报成 6.2 (build 9200)。
        /// 本项目没有 app.manifest，单靠 OSVersion 会把一台 Windows 11 判成「不支持亚克力」，
        /// 表现为设置里勾选框被禁用、用户怎么开都没反应。
        /// 因此以注册表 <c>HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\CurrentBuild</c>
        /// 为权威值兜底，取 OSVersion 与注册表两者较大者；注册表不可读时静默回退，不影响启动。
        /// </para>
        /// </summary>
        public static int DetectedBuild { get; } = DetectBuild();

        /// <summary>
        /// 当前 WPF 渲染层级：0 = 软件渲染，1 = 部分硬件，2 = 全硬件。
        /// <para>★ 读的是 WPF 启动时就算好并缓存的静态值，没有额外探测、没有轮询、每帧零开销。
        /// 0 的典型来源：没有可用显卡、驱动被拉黑、注册表里关了硬件加速、虚拟机 / 远程桌面无 3D 加速。</para>
        /// </summary>
        public static int RenderTier { get; } = ReadRenderTier();

        private static int ReadRenderTier()
        {
            try
            {
                // Tier 的高 16 位是主版本（0/1/2），低 16 位是子分数。
                return System.Windows.Media.RenderCapability.Tier >> 16;
            }
            catch
            {
                return 0;   // 取不到就按软件渲染对待，宁可少开效果
            }
        }

        /// <summary>当前是否走硬件渲染（Tier ≥ 1）。软件渲染下亚克力只会拖慢整机。</summary>
        public static bool IsHardwareRendering => RenderTier > 0;

        /// <summary>当前系统是否支持亚克力实时模糊（系统版本 + 硬件渲染能力双重判断）。</summary>
        public static bool IsSupported { get; } = DetectedBuild >= MinSupportedBuild && IsHardwareRendering;

        /// <summary>人类可读的支持情况（用于设置界面的提示文案）。</summary>
        public static string SupportSummary => !IsHardwareRendering
            ? "当前为软件渲染（未启用显卡加速），已自动关闭亚克力"
            : IsSupported
                ? $"当前系统支持（Windows build {DetectedBuild}）"
                : $"当前系统不支持（需要 Windows 10 1803 / build {MinSupportedBuild} 及以上，当前为 {DetectedBuild}）";

        private static int DetectBuild()
        {
            int reported = Environment.OSVersion.Version.Build;
            if (reported >= MinSupportedBuild) return reported;
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (key == null) return reported;
                object? raw = key.GetValue("CurrentBuild") ?? key.GetValue("CurrentBuildNumber");
                if (raw is string s && int.TryParse(s, out int build) && build > reported)
                    return build;
                if (raw is int i && i > reported)
                    return i;
            }
            catch { /* 注册表无权限 / 键不存在时静默回退 OSVersion */ }
            return reported;
        }

        /// <summary>
        /// 外壳描边（亚克力态）：<b>完全透明</b>。
        /// <para>★ 曾用亮白高光描边，但它与 DWM 模糊层的圆角不重合，会掺成两条突兀轮廓（实测回归）；
        /// 去掉后边界只由圆角 + 皮肤色与壁纸的对比表达，观感更干净。</para>
        /// </summary>
        public static SolidColorBrush GlassEdgeBrush { get; } =
            new(Colors.Transparent);

        /// <summary>非亚克力（降级）外壳描边：同样透明，与亚克力态保持一致。</summary>
        public static SolidColorBrush PlainEdgeBrush { get; } =
            new(Colors.Transparent);

        /// <summary>
        /// DWM 着色层的 alpha（约 0.02，刻意压到近乎透明）。
        /// <para>
        /// ★ 为什么从 0x47 降下来：<c>ACCENT_ENABLE_ACRYLICBLURBEHIND</c> 按 <b>HWND 矩形</b>
        ///   着色，而 <c>AllowsTransparency=True</c> 的分层窗口无法用 <c>SetWindowRgn</c>
        ///   裁成 WPF 的圆角。旧值 0x47（28%）会在四个圆角外漏出一圈暗色着色，
        ///   与 <c>GlassBorder</c> 的白边形成两条不同心的弧线。
        ///   压到 0x06 后这层漏色肉眼不可见，DWM 仍只负责模糊，
        ///   色相完全交给有圆角的 WPF 玻璃层（<see cref="CreateGlassSurface"/>）。
        /// </para>
        /// <para>
        /// ★ 不用 0x00：部分系统版本会把全透明 GradientColor 连同模糊一起判为无效；
        ///   留极小非零值确保亚克力模糊稳定生效。
        /// </para>
        /// <para>
        /// ★ 透明度也不走这里：上一版把滑块映射进 GradientColor alpha，实测启用亚克力后
        ///   该值经常不刷新（「拖不透明度滑块没反应」）。透明度全部由 WPF 层承担。
        /// </para>
        /// </summary>
        private const byte BaseTintAlpha = 0x06;

        static AcrylicService()
        {
            // 两个描边画刷是常量，冻结后可跨线程共享、且不再参与资源失效计算
            GlassEdgeBrush.Freeze();
            PlainEdgeBrush.Freeze();
        }

        /// <summary>取 WPF 窗口的原生句柄；未创建或取不到时返回 null。</summary>
        public static IntPtr? GetHandle(Window window)
        {
            if (window == null) return null;
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                return handle == IntPtr.Zero ? null : handle;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 取任意可视元素所在窗口的原生句柄（<c>Popup</c> 用的是这一路：
        /// Popup 不是 Window，只能通过 <c>PresentationSource</c> 拿 HwndSource）。
        /// </summary>
        public static IntPtr? GetHandle(Visual visual)
        {
            if (visual == null) return null;
            try
            {
                var handle = (PresentationSource.FromVisual(visual) as HwndSource)?.Handle;
                if (handle == null || handle.Value == IntPtr.Zero) return null;
                return handle;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 由「界面不透明度」换算 WPF 玻璃层的皮肤色 alpha。
        /// <para>
        /// 映射为 <c>0.10 + 0.72 × opacity</c>（上限 0.85）：
        /// 滑到 1.0 是接近实色的深玻璃，滑到 0.2 是通透的磨砂 ——
        /// 全程都在 WPF 层生效，拖动即时可见（DWM 的 alpha 不参与调节，见 <see cref="BaseTintAlpha"/>）。
        /// </para>
        /// </summary>
        public static byte TintAlphaFrom(double opacity)
        {
            double alpha = 0.10 + 0.72 * (double.IsFinite(opacity) ? Math.Clamp(opacity, 0.0, 1.0) : 1.0);
            return (byte)Math.Round(Math.Clamp(alpha, 0.0, 0.85) * 255);
        }

        /// <summary>
        /// <b>主界面窗口合成的唯一公开入口</b>：把 DWM 状态（accent 亚克力 + 圆角偏好）
        /// 一次性设成 <paramref name="plan"/> 描述的样子，幂等，不依赖之前是什么状态。
        /// <para>
        /// ★ 为什么 accent 与圆角必须成对设置：2D 亚克力开启时圆角为 Round，切回 3D 只关
        ///   accent 不还圆角，DWM 会继续按圆角矩形给分层窗口留一圈外框（实测回归）。
        ///   现在亚克力未真正生效时圆角恒为 DoNotRound，不会再出现“只改一半”。
        /// </para>
        /// </summary>
        /// <returns>亚克力是否<b>真正</b>启用成功（句柄无效、系统不支持或 DWM 失败均为 false，调用方据此退回实色）。</returns>
        public static bool ApplyComposition(IntPtr hwnd, MainSurfacePlan plan)
        {
            if (hwnd == IntPtr.Zero || plan == null) return false;

            try
            {
                bool acrylicActive = plan.Composition.Acrylic && TryEnable(hwnd, plan.Tint);

                if (!acrylicActive)
                    SetAccentDisabled(hwnd);

                DwmCornerPreference corner = acrylicActive
                    ? plan.Composition.Corner
                    : DwmCornerPreference.DoNotRound;
                SetCornerPreference(hwnd, corner);

                return acrylicActive;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AcrylicService] 应用窗口合成状态异常：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 对指定句柄启用亚克力：实时背景模糊 + 皮肤色着色。
        /// <para>★ 仅限 <see cref="ApplyComposition"/> 与弹出页（IconPage）表面使用；
        /// 主界面不要直接调用 —— 走 <see cref="MainSurfaceApplier"/> 统一落盘。</para>
        /// </summary>
        /// <returns>是否真的启用成功（失败时调用方应退回实色底）。</returns>
        internal static bool TryEnable(IntPtr hwnd, Color tint)
        {
            if (!IsSupported || hwnd == IntPtr.Zero) return false;

            try
            {
                var accent = new NativeMethods.ACCENT_POLICY
                {
                    AccentState = NativeMethods.AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND,
                    // 传 2：让着色铺满整个客户区（传 0 时部分系统版本只在边框附近着色）
                    AccentFlags = 2,
                    // ★ DWM 要求 0xAABBGGRR（BGRA 字节序），与 WPF Color 的 AARRGGBB 相反，别写反
                    GradientColor = ((uint)BaseTintAlpha << 24)
                                  | ((uint)tint.B << 16)
                                  | ((uint)tint.G << 8)
                                  | tint.R,
                    AnimationId = 0
                };

                int size = Marshal.SizeOf<NativeMethods.ACCENT_POLICY>();
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(accent, buffer, false);
                    var data = new NativeMethods.WINCOMPATTRDATA
                    {
                        Attribute = NativeMethods.WindowCompositionAttribute.WCA_ACCENT_POLICY,
                        Data = buffer,
                        SizeOfData = size
                    };

                    bool ok = NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
                    if (!ok)
                    {
                        Debug.WriteLine($"[AcrylicService] SetWindowCompositionAttribute 失败（hwnd={hwnd}）");
                        AppLog.Warn(LogCategory.Skin, "亚克力启用失败，已退回实色背景");
                        return false;
                    }

                    Debug.WriteLine($"[AcrylicService] 亚克力已启用（hwnd={hwnd}, tint=#{tint.R:X2}{tint.G:X2}{tint.B:X2}, alpha={BaseTintAlpha}）");
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AcrylicService] 启用亚克力异常：{ex.Message}");
                AppLog.Warn(LogCategory.Skin, $"亚克力启用异常，已退回实色背景｜{ex.Message}");
                return false;
            }
        }

        /// <summary>关闭指定句柄的亚克力并撤销 DWM 圆角偏好，恢复普通分层窗口（弹出页 / 内部使用）。</summary>
        internal static void Disable(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;

            try
            {
                SetAccentDisabled(hwnd);
                // ★ 必须同时撤销圆角偏好：只关 accent 会让 DWM 的圆角外框残留在分层窗口上。
                SetCornerPreference(hwnd, DwmCornerPreference.DoNotRound);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AcrylicService] 关闭亚克力异常：{ex.Message}");
            }
        }

        /// <summary>把 accent 策略设为 DISABLED（撤销 DWM 模糊 / 着色）。</summary>
        private static void SetAccentDisabled(IntPtr hwnd)
        {
            var accent = new NativeMethods.ACCENT_POLICY
            {
                AccentState = NativeMethods.AccentState.ACCENT_DISABLED,
                AccentFlags = 0,
                GradientColor = 0,
                AnimationId = 0
            };

            int size = Marshal.SizeOf<NativeMethods.ACCENT_POLICY>();
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, buffer, false);
                var data = new NativeMethods.WINCOMPATTRDATA
                {
                    Attribute = NativeMethods.WindowCompositionAttribute.WCA_ACCENT_POLICY,
                    Data = buffer,
                    SizeOfData = size
                };
                NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>
        /// 亚克力下的 WPF 玻璃层：<b>均匀</b>皮肤色（alpha 随不透明度变化）。
        /// <para>
        /// ★ 刻意不做渐变。上一版是"顶部白色高光 + 皮肤色 alpha 渐变"，
        /// 实测在高饱和皮肤色（如玫红）上会读成<b>上下两截颜色分层</b>，
        /// 且 DWM 模糊采样的是每块窗口背后的真实壁纸，两块窗口各糊各的，
        /// WPF 层再叠渐变会把这种分层进一步放大。
        /// 玻璃的"高级感"交给三件事承担：DWM 实时模糊、均匀皮肤着色、更亮的高光描边 ——
        /// 大面积渐变一概不要（Fluent 规范里 luminosity 层也是近乎均匀的）。
        /// </para>
        /// </summary>
        public static Brush CreateGlassSurface(Color tint, double opacity)
        {
            var brush = new SolidColorBrush(
                Color.FromArgb(TintAlphaFrom(opacity), tint.R, tint.G, tint.B));
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// 按「是否真的启用了亚克力」为目标容器上底色，并同步切换边框。
        /// <list type="bullet">
        /// <item>亚克力生效 → 玻璃层（皮肤色，alpha 随滑块）+ 透明边；</item>
        /// <item>否则 → 退回「皮肤实色 + alpha」+ 透明边。</item>
        /// </list>
        /// <para>★ 两态都不描边：任何可见描边都会与 DWM 模糊层的圆角掺成两条不一致的轮廓。</para>
        /// </summary>
        /// <param name="target">目标容器（MainWindow 的 GlassBorder / IconPage 的 RootBorder）。</param>
        /// <param name="tint">皮肤底色（亚克力下为玻璃层的着色，降级时直接铺实色）。</param>
        /// <param name="opacity">界面不透明度。</param>
        /// <param name="acrylicActive">DWM 亚克力是否已启用成功。</param>
        public static void PaintSurface(Border target, Color tint, double opacity, bool acrylicActive)
        {
            if (target == null) return;

            if (acrylicActive)
            {
                target.Background = CreateGlassSurface(tint, opacity);
                target.BorderBrush = GlassEdgeBrush;
            }
            else
            {
                double safe = double.IsFinite(opacity) ? Math.Clamp(opacity, 0.0, 1.0) : 1.0;
                target.Background = new SolidColorBrush(
                    Color.FromArgb((byte)Math.Round(safe * 255), tint.R, tint.G, tint.B));
                target.BorderBrush = PlainEdgeBrush;
            }
        }

        /// <summary>
        /// 尝试让 DWM 把窗口四角修圆（Windows 11 的 <c>DWMWA_WINDOW_CORNER_PREFERENCE</c>）。
        /// <para>
        /// ★ 这是<b>尽力而为</b>：官方文档未承诺对分层窗口（AllowsTransparency=True）生效，
        /// 部分系统版本会静默忽略。失败不影响任何功能 —— 亚克力本身照常工作，
        /// 只是四角仍是方角（分层窗口无法用 SetWindowRgn 裁剪，这是系统限制，见交付说明）。
        /// </para>
        /// </summary>
        internal static bool TryRoundCorners(IntPtr hwnd)
            => SetCornerPreference(hwnd, DwmCornerPreference.Round);

        /// <summary>写入 DWM 圆角偏好；失败静默返回 false（系统不支持该属性时属正常降级）。</summary>
        private static bool SetCornerPreference(IntPtr hwnd, DwmCornerPreference preference)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                int value = (int)preference;
                int hr = NativeMethods.DwmSetWindowAttribute(
                    hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref value, sizeof(int));
                return hr == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
