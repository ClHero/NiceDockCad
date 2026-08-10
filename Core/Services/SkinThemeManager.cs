using NiceDockCad.Config;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 皮肤主题管理器：根据当前激活的皮肤（<see cref="AppConfig.ActiveSkinId"/>）计算对话框 / 右键菜单的
    /// 配色画刷，并写入 <see cref="Application.Current.Resources"/>，供 XAML 通过 DynamicResource 引用。
    /// 由于资源对象被整体替换，所有已打开 / 新打开的弹出窗口都会自动跟随皮肤颜色变化。
    /// </summary>
    public static class SkinThemeManager
    {
        /// <summary>
        /// 皮肤配色变化后触发（参数：当前皮肤 Id）。
        /// </summary>
        public static event EventHandler<string>? SkinChanged;

        /// <summary>
        /// 根据配置中的激活皮肤，重新计算并应用所有皮肤画刷到 Application 资源字典。
        /// 应在配置加载完成后、以及皮肤设置变化时调用。
        /// </summary>
        public static void Apply(AppConfig config)
        {
            if (config == null) return;

            var skin = SkinCatalog.FindById(config.ActiveSkinId);
            // 全局自定义主题色优先：取色器设置的颜色覆盖皮肤内置背景色，整组画刷仍按同一套派生逻辑生成
            var baseColor = TryParseCustomColor(config.CustomBackgroundColor) ?? skin.BackgroundColor;

            // 根据背景亮度自动区分亮/暗两套配色策略：
            // 暗色皮肤下若继续使用 Darken，派生色会比底色更深，导致边框、按钮、强调色几乎不可见。
            bool isDark = IsDarkColor(baseColor);

            if (isDark)
            {
                // 暗色模式：以底色为基准，向亮色方向派生，保证对比度。
                SetBrush("SkinDialogBackground", baseColor);                         // 弹窗面板：皮肤原色
                SetBrush("SkinDialogBorder", Lighten(baseColor, 0.35));              // 边框：适度提亮，可见但不刺眼
                SetBrush("SkinDialogForeground", Colors.White);                      // 主文字：白色
                SetBrush("SkinDialogMutedForeground", Color.FromRgb(0xAD, 0xB5, 0xC2)); // 次级文字：浅灰蓝

                SetBrush("SkinInputBackground", Lighten(baseColor, 0.18));           // 输入框背景：比底色稍亮
                SetBrush("SkinInputForeground", Colors.White);                       // 输入框文字：白色
                SetBrush("SkinInputBorder", Lighten(baseColor, 0.45));               // 输入框边框：较明显

                SetBrush("SkinButtonBackground", Lighten(baseColor, 0.12));          // 普通按钮：略亮于底色
                SetBrush("SkinButtonForeground", Colors.White);                      // 普通按钮文字：白色
                SetBrush("SkinButtonBorder", Lighten(baseColor, 0.25));              // 普通按钮边框：比按钮稍亮，可见但不突兀

                var accent = Lighten(baseColor, 0.70);                               // 强调色：大幅提亮，形成焦点
                SetBrush("SkinAccent", accent);
                SetBrush("SkinAccentForeground", TextOn(accent));                    // 强调色文字自动适配
                SetBrush("SkinAccentBorder", Lighten(baseColor, 0.80));
            }
            else
            {
                // 前景文字：皮肤足够亮时用深色文字，否则用白色（保证对比度）
                var textColor = TextOn(baseColor);

                // 由皮肤派生的同色系画刷（越往后越深）
                SetBrush("SkinDialogBackground", baseColor);                 // 弹窗面板：皮肤原色（不透明）
                SetBrush("SkinDialogBorder", Darken(baseColor, 0.62));       // 边框：较深
                SetBrush("SkinDialogForeground", textColor);                 // 主文字
                SetBrush("SkinDialogMutedForeground", Color.FromRgb(0x55, 0x55, 0x55)); // 次级文字（标签）

                SetBrush("SkinInputBackground", Colors.White);              // 输入框背景：白
                SetBrush("SkinInputForeground", textColor);                  // 输入框文字
                SetBrush("SkinInputBorder", Darken(baseColor, 0.70));        // 输入框边框

                SetBrush("SkinButtonBackground", Darken(baseColor, 0.82));   // 普通按钮：略深
                SetBrush("SkinButtonForeground", textColor);                 // 普通按钮文字
                SetBrush("SkinButtonBorder", Darken(baseColor, 0.60));       // 普通按钮边框

                SetBrush("SkinAccent", Darken(baseColor, 0.50));             // 强调色：明显更深（同色系）
                SetBrush("SkinAccentForeground", TextOn(Darken(baseColor, 0.50))); // 强调色文字
                SetBrush("SkinAccentBorder", Darken(baseColor, 0.40));       // 强调色边框
            }

            // 语义色（与皮肤无关，保持协调；危险色在暗色模式下保持醒目）
            SetBrush("SkinDanger", Color.FromRgb(0xD9, 0x30, 0x25));
            SetBrush("SkinDangerButton", Color.FromRgb(0xC0, 0x39, 0x2B));
            SetBrush("SkinDangerButtonForeground", Colors.White);
            SetBrush("SkinDisabledForeground", isDark ? Color.FromRgb(0x70, 0x78, 0x88) : Color.FromRgb(0x99, 0x99, 0x99));
            SetBrush("SkinDisabledBackground", isDark ? Lighten(baseColor, 0.10) : Color.FromRgb(0xE8, 0xE8, 0xE8));
            SetBrush("SkinDisabledBorder", isDark ? Lighten(baseColor, 0.25) : Color.FromRgb(0xD5, 0xD5, 0xD5));
            SetBrush("SkinDangerButtonDisabledBackground", isDark ? Color.FromRgb(0x5A, 0x2A, 0x2A) : Color.FromRgb(0xE6, 0xB0, 0xA8));
            SetBrush("SkinDangerButtonDisabledForeground", isDark ? Color.FromRgb(0x99, 0x88, 0x88) : Color.FromRgb(0x88, 0x88, 0x88));

            SkinChanged?.Invoke(null, skin.Id);
        }

        /// <summary>
        /// 获取皮肤画刷资源（供代码创建的右键菜单等使用）。找不到返回 null。
        /// </summary>
        public static SolidColorBrush? GetBrush(string key)
        {
            if (Application.Current == null) return null;
            return Application.Current.TryFindResource(key) as SolidColorBrush;
        }

        /// <summary>
        /// 将皮肤画刷应用到右键菜单：面板背景/边框与对话框一致，文字颜色随皮肤深浅自动取深/浅。
        /// 采用<b>资源引用</b>（DynamicResource 语义，SetResourceReference）而非画刷快照赋值：
        /// <see cref="Apply"/> 会整体替换 Application.Resources 中的画刷对象，若此处把快照赋给菜单，
        /// 已创建的菜单会持有旧画刷实例而不跟随皮肤/全局颜色变化；改为引用资源键后，
        /// 资源被替换时菜单自动重新解析，主界面 / IconPage / 按钮右键菜单无需重建即可实时跟随。
        /// </summary>
        public static void ApplyToContextMenu(ContextMenu menu)
        {
            if (menu == null) return;

            menu.SetResourceReference(Control.BackgroundProperty, "SkinDialogBackground");
            menu.SetResourceReference(Control.BorderBrushProperty, "SkinDialogBorder");
            menu.SetResourceReference(Control.ForegroundProperty, "SkinDialogForeground");

            // ★ 显式给每个菜单项设置文字颜色资源引用，覆盖系统默认菜单文字画刷
            foreach (var item in menu.Items)
            {
                if (item is MenuItem mi)
                    mi.SetResourceReference(Control.ForegroundProperty, "SkinDialogForeground");
            }
        }

        /// <summary>
        /// 整体替换（而非就地修改）资源字典中的画刷对象，确保 DynamicResource 能重新求值。
        /// </summary>
        private static void SetBrush(string key, Color color)
        {
            if (Application.Current == null) return;
            Application.Current.Resources[key] = new SolidColorBrush(color)
            {
                // 标记为未冻结，便于后续整体替换
            };
        }

        /// <summary>
        /// 按系数变暗颜色（f 越小越暗，范围 0~1）。
        /// </summary>
        private static Color Darken(Color c, double f)
        {
            f = Math.Clamp(f, 0.0, 1.0);
            return Color.FromRgb(
                (byte)(c.R * f),
                (byte)(c.G * f),
                (byte)(c.B * f));
        }

        /// <summary>
        /// 解析全局自定义主题色（支持 "#RRGGBB" / "#AARRGGBB"，可带 # 或不带）。
        /// 解析失败（null / 空 / 非法格式）返回 null，调用方回退皮肤内置色。
        /// </summary>
        public static Color? TryParseCustomColor(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            try
            {
                string h = hex.Trim().TrimStart('#');
                if (h.Length == 6)
                    return Color.FromRgb(
                        (byte)Convert.ToByte(h.Substring(0, 2), 16),
                        (byte)Convert.ToByte(h.Substring(2, 2), 16),
                        (byte)Convert.ToByte(h.Substring(4, 2), 16));
                if (h.Length == 8)
                    return Color.FromArgb(
                        (byte)Convert.ToByte(h.Substring(0, 2), 16),
                        (byte)Convert.ToByte(h.Substring(2, 2), 16),
                        (byte)Convert.ToByte(h.Substring(4, 2), 16),
                        (byte)Convert.ToByte(h.Substring(6, 2), 16));
            }
            catch { /* 非法格式回退 null */ }
            return null;
        }

        /// <summary>
        /// 根据背景亮度决定文字颜色：亮底用深色文字，暗底用白色。
        /// </summary>
        private static Color TextOn(Color bg)
        {
            // 感知亮度（Rec. 601）
            double luminance = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
            return luminance > 0.6 ? Color.FromRgb(0x1F, 0x1F, 0x1F) : Colors.White;
        }

        /// <summary>
        /// 判断颜色是否属于暗色：亮度阈值与 TextOn 保持一致，≤0.6 视为暗底。
        /// </summary>
        private static bool IsDarkColor(Color c)
        {
            double luminance = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            return luminance <= 0.6;
        }

        /// <summary>
        /// 按系数提亮颜色（f 越大越接近白色，范围 0~1）。
        /// </summary>
        private static Color Lighten(Color c, double f)
        {
            f = Math.Clamp(f, 0.0, 1.0);
            return Color.FromRgb(
                (byte)(c.R + (255 - c.R) * f),
                (byte)(c.G + (255 - c.G) * f),
                (byte)(c.B + (255 - c.B) * f));
        }
    }
}
