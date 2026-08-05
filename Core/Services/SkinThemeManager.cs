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
            var baseColor = skin.BackgroundColor;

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

            // 语义色（与皮肤无关，保持协调）
            SetBrush("SkinDanger", Color.FromRgb(0xD9, 0x30, 0x25));
            SetBrush("SkinDangerButton", Color.FromRgb(0xC0, 0x39, 0x2B));
            SetBrush("SkinDangerButtonForeground", Colors.White);
            SetBrush("SkinDisabledForeground", Color.FromRgb(0x99, 0x99, 0x99));
            SetBrush("SkinDisabledBackground", Color.FromRgb(0xE8, 0xE8, 0xE8));
            SetBrush("SkinDisabledBorder", Color.FromRgb(0xD5, 0xD5, 0xD5));
            SetBrush("SkinDangerButtonDisabledBackground", Color.FromRgb(0xE6, 0xB0, 0xA8));
            SetBrush("SkinDangerButtonDisabledForeground", Color.FromRgb(0x88, 0x88, 0x88));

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
        /// 供 IconPage 与停靠栏右键菜单共用。
        /// </summary>
        public static void ApplyToContextMenu(ContextMenu menu)
        {
            if (menu == null) return;

            var bg = GetBrush("SkinDialogBackground");
            var border = GetBrush("SkinDialogBorder");
            var fg = GetBrush("SkinDialogForeground");

            if (bg != null) menu.Background = bg;
            if (border != null) menu.BorderBrush = border;
            if (fg != null) menu.Foreground = fg;

            // ★ 显式设置每个菜单项的文字颜色，确保覆盖系统默认菜单文字画刷
            foreach (var item in menu.Items)
            {
                if (item is MenuItem mi && fg != null)
                    mi.Foreground = fg;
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
        /// 根据背景亮度决定文字颜色：亮底用深色文字，暗底用白色。
        /// </summary>
        private static Color TextOn(Color bg)
        {
            // 感知亮度（Rec. 601）
            double luminance = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
            return luminance > 0.6 ? Color.FromRgb(0x1F, 0x1F, 0x1F) : Colors.White;
        }
    }
}
