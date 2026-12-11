using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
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
        /// 根据配置中的激活皮肤，重新计算并应用所有皮肤画刷到 Application 资源字典。
        /// 应在配置加载完成后、以及皮肤设置变化时调用。
        /// <para>
        /// ★ 原 <c>SkinChanged</c> 事件全项目零订阅者，是只写不读的死逻辑，已移除。
        /// 皮肤切换的统一入口是 MainWindow.ApplyAppearance()：它先换 UI 主题字典、
        /// 再调用本方法整体替换画刷（DynamicResource 自动重算），
        /// 最后重建代码创建的右键菜单并重绘已打开的 IconPage，无需额外事件广播。
        /// </para>
        /// </summary>
        public static void Apply(AppConfig config)
        {
            if (config == null) return;

            // ★ 先应用 UI 主题（浅/深），再派生皮肤画刷。
            //   顺序不能反：主题切换会整体替换 Application 的「主题字典」，
            //   而下面这批 SetBrush 是写在 Application.Resources 直属层的（优先级高于合并字典），
            //   若先写画刷再换主题字典，虽然最终结果一致，但会多一次无谓的资源失效广播。
            //   更重要的是二者职责必须分开：皮肤色只管 dock 栏装饰，
            //   UI 外壳的可读性由 ThemeManager 从设计系统令牌保证，不再从皮肤色派生。
            ThemeManager.ApplyFromConfig(config);

            // 全局自定义主题色优先：取色器设置的颜色覆盖皮肤内置背景色。
            // ★ 跟随系统与皮肤是【同级互斥】：跟随系统时整套界面改用系统中性色，
            //   皮肤与自定义色都不参与（见 ResolveDockBase）。
            var baseColor = ResolveDockBase(config);

            // ① dock 栏本身（用户可任意取色的装饰色）
            SetBrush("Skin.Base", baseColor);
            SetBrush("Skin.Text", TextOn(baseColor));

            // ② UI 外壳（对话框 / 菜单 / 弹窗 / 输入框 / 按钮）整套配色
            //    ★ 集中派生：所有界面组件只引用语义令牌，不各自从皮肤色计算。
            //      这样"换皮肤 → 整个 UI 一致跟随"，且配色规则只有这一处。
            ApplyShellPalette(baseColor);
        }

        /// <summary>
        /// 解析当前应使用的皮肤装饰底色（dock / 弹窗 / 亚克力着色共用的取色入口）。
        /// <para>
        /// ★ <b>皮肤与主题模式是同级互斥的一组单选</b>（2026-08-30 与用户确认的模型）：
        /// <list type="bullet">
        /// <item><see cref="AppConfig.SkinThemeEnabled"/> == true → 返回 自定义色 ?? 皮肤原色，
        ///       四款皮肤（或自定义取色）各自是独立外观；</item>
        /// <item>== false → 皮肤不参与，整套界面使用<b>系统中性色</b>：
        ///       深色 → <see cref="SystemDarkBase"/>；跟随系统 → 按系统当前值取浅/深；
        ///       浅色（默认）→ <see cref="SystemLightBase"/>。</item>
        /// </list>
        /// 不读 <see cref="ThemeManager.Current"/>，而是用 <see cref="ThemeManager.ResolveTheme"/>
        /// 独立判定 —— 因为 SkinService 的表面应用排在 SkinThemeManager.Apply 之前，
        /// 此时 Current 可能还是上一次的值，依赖副作用顺序必然翻车。
        /// </para>
        /// </summary>
        public static Color ResolveDockBase(AppConfig config)
        {
            if (config == null) return SystemLightBase;

            // 主题模式激活：中性色，皮肤 / 自定义色都不参与
            if (!config.SkinThemeEnabled)
            {
                return config.CurrentTheme switch
                {
                    AppTheme.Dark => SystemDarkBase,
                    AppTheme.System => ThemeManager.IsSystemLightTheme() ? SystemLightBase : SystemDarkBase,
                    _ => SystemLightBase
                };
            }

            if (TryParseCustomColor(config.CustomBackgroundColor) is { } custom)
                return custom;
            return SkinCatalog.FindById(config.ActiveSkinId).BackgroundColor;
        }

        /// <summary>
        /// 从皮肤底色派生整套 UI 外壳配色，并覆盖写入 Application 资源字典。
        /// <para>
        /// 这是皮肤配色的<b>唯一集中派生点</b>。覆盖范围：
        /// <c>Surface.*</c>（底色/浮层/凹陷/悬停/按下）、<c>Text.*</c>（主/次/三级/禁用文字）、
        /// <c>Border.*</c>（三级描边）。
        /// </para>
        /// <para>
        /// <b>刻意不覆盖</b> <c>Accent.*</c> / <c>Danger.*</c> / <c>Success.*</c> / <c>Warning.*</c>：
        /// 强调色与语义色需要独立于皮肤的可辨识度（若皮肤是米色，强调色也变米色就失去"强调"的意义），
        /// 继续由 Theme.Light / Theme.Dark 提供。
        /// </para>
        /// </summary>
        /// <remarks>
        /// <b>与历史实现的关键差异</b>（避免重蹈"深色皮肤下边框按钮看不见"的覆辙）：
        /// 历史做法是对皮肤色无脑乘系数（Darken / Lighten），深色皮肤派生的边框比底色更深 → 不可见。
        /// 本实现的<b>所有派生色一律"朝对比增强的方向"混合</b>——
        /// 文字朝远离底色的方向取色，描边/悬停朝文字色方向按比例混合。
        /// 因此无论底色明暗，派生色与底色的对比只会增强、不会消失。
        /// </remarks>
        private static void ApplyShellPalette(Color skin)
        {
            foreach (var (key, color) in ComputeShellPalette(skin, AccentColor()))
                SetBrush(key, color);
        }

        /// <summary>
        /// 外壳配色的<b>纯计算</b>版本：输入皮肤底色与强调色，输出「令牌键 → 颜色」。
        /// 拆出来是为了可测试 —— 调色板一旦写错（深浅主题 × 皮肤 × 自定义色 的组合很多），
        /// 只能靠单测穷举，不能靠人肉点界面。
        ///
        /// <para>★ 2026-12 修复：旧实现漏了 <c>Surface.Selected</c> 与 <c>Accent.Subtle</c>，
        /// 于是深色皮肤 + 浅色主题时，导航选中项拿到浅色主题的近白填充、
        /// 文字却是按深色皮肤派生出的近白 —— 白底白字，文字直接消失。
        /// 现在所有"会被文字压住"的填充都在这里派生，并且统一过
        /// <see cref="ContrastHelper"/> 做撞色反色。</para>
        /// </summary>
        public static IReadOnlyDictionary<string, Color> ComputeShellPalette(Color skin, Color accent)
        {
            // 外壳底色：明显保留皮肤色相（浅色皮肤直接用，深色皮肤适度提亮）
            Color surface = ShellSurfaceFrom(skin);
            // 主文字：按底色亮度自动取深或浅，保证对比度
            Color text = TextOn(surface);
            // 亮/暗模式判定：文字是深色 → 亮底；文字是浅色 → 暗底
            bool lightSurface = Luminance(text) < 0.5;

            var map = new Dictionary<string, Color>(StringComparer.Ordinal);

            // ---- 表面层次 ----
            // 浮层朝"更亮"方向，凹陷朝"更暗"方向 —— 两种模式下层次关系一致
            Color raised = Mix(surface, lightSurface ? Colors.White : text, 0.05);
            map["Surface.Dialog"] = surface;
            map["Surface.Base"] = surface;
            map["Surface.Raised"] = raised;
            map["Surface.Sunken"] = Mix(surface, Colors.Black, lightSurface ? 0.04 : 0.12);
            map["Surface.Disabled"] = Mix(surface, Colors.Black, lightSurface ? 0.06 : 0.16);

            // 选中底：强调色轻染，但只在底色同侧微调明度。
            // 不能直接用主题里的值（浅色主题是近白）—— 那一支只在浅色外壳上成立。
            // 系数 0.16 是上下夹出来的：低于 0.12 近白底上看不出选中态；
            // 高于 0.20 会把中间灰皮肤(#808080)的选中面推到"近黑近白都读不清"的死区。
            Color selected = Mix(surface, accent, 0.16);
            map["Surface.Selected"] = selected;

            // ---- 文字层级 ----
            // ★ 反色守卫：主文字必须同时压得住「卡片底 / 浮层 / 选中底」三种面。
            //   只要有一个面跌破 4.5:1 就整体反色（近黑 ↔ 近白），不再逐支微调。
            text = ContrastHelper.PickTextForBackgrounds(new[] { surface, raised, selected }, text);

            map["Text.Primary"] = text;
            map["Text.Secondary"] = Mix(surface, text, 0.80);
            // 三级文字（Caption 等辅助信息）：0.68 是实测下限 —— 再低在浅色皮肤上会跌破 4.5:1
            map["Text.Tertiary"] = Mix(surface, text, 0.68);
            map["Text.Disabled"] = Mix(surface, text, 0.40);
            map["Text.Inverse"] = surface;

            // ---- 描边 ----
            // 朝文字色方向混合 → 底色越深描边越亮，底色越浅描边越深，恒可辨。
            // 比例经实测校准（见 tools/verify_skin_palette.py）：
            //   Subtle 0.16 ≈ 1.4:1（柔和分隔，用于列表项之间）
            //   Default 0.30 ≈ 1.9:1（常规边框，兼顾美观与可辨）
            //   Strong  0.55 ≈ 3.4:1（满足 WCAG 1.4.11 对 UI 组件边界的 3:1 要求，用于输入框/焦点态）
            map["Border.Subtle"] = Mix(surface, text, 0.16);
            map["Border.Default"] = Mix(surface, text, 0.30);
            map["Border.Strong"] = Mix(surface, text, 0.55);
            map["Border.Disabled"] = Mix(surface, text, 0.18);

            // ---- 悬停 / 按下叠加态 ----
            // 保持半透明（要叠加在按钮等已有底色之上），取文字色的低透明度版本：
            // 亮底 → 深色半透明叠加（变暗）；暗底 → 浅色半透明叠加（变亮）。
            map["Surface.Hover"] = Color.FromArgb(0x14, text.R, text.G, text.B);
            map["Surface.Pressed"] = Color.FromArgb(0x22, text.R, text.G, text.B);

            // ---- 强调弱底色（Accent.Subtle）----
            // 用途：下拉框选中项底、按钮悬停底、滑块拇指悬停填充。
            // ★ 同样不能沿用主题值：浅色主题是 Accent.50（近白），在深色皮肤上会白得刺眼，
            //   且它上面的 Accent.Text 是按浅色主题挑的深蓝，一旦底色不变、文字变浅就撞色。
            Color accentSubtle = Mix(surface, accent, lightSurface ? 0.12 : 0.24);
            Color accentSubtleHover = Mix(surface, accent, lightSurface ? 0.20 : 0.34);
            map["Accent.Subtle"] = accentSubtle;
            map["Accent.SubtleHover"] = accentSubtleHover;
            // 压在上面的强调文字（下拉框选中项）：优先保留强调色，读不清就反色
            map["Accent.Text"] = ContrastHelper.PickTextForBackgrounds(new[] { accentSubtle }, accent);

            // Sweep.Brush 保留为换肤派生键以兼容旧主题资源；扫描光线运行时改用
            // DockAmbientPalette 生成的彩色渐变（见 DockSweepAnimationService.Attach），
            // 这里只是 XAML 布局前的兜底色，不再决定动画最终颜色。
            map["Sweep.Brush"] = Color.FromArgb(0x40, text.R, text.G, text.B);

            // 图标瓦片底板（IconPage L2）：同样取文字色的低透明度版本，
            // 亮底变暗 / 暗底变亮，恒与当前皮肤形成对比；半透明保证选中高亮可见。
            map["Icon.Tile.Background"] = Color.FromArgb(0x12, text.R, text.G, text.B);
            map["Icon.Tile.Border"] = Color.FromArgb(0x2E, text.R, text.G, text.B);

            // ---- 玻璃层交互态（dock 栏 / IconPage / 「+」按钮）----
            // 这些表面直接压在壁纸上，必须是半透明叠加层；用强调色的不同 alpha 表达
            // 悬停 / 选中 / 选中+悬停 / 选中边框四级，取代原先散落在代码里的硬编码 #0078D7。
            map["Glass.Hover"] = Color.FromArgb(0x30, accent.R, accent.G, accent.B);
            map["Glass.Selected"] = Color.FromArgb(0x30, accent.R, accent.G, accent.B);
            map["Glass.SelectedHover"] = Color.FromArgb(0x45, accent.R, accent.G, accent.B);
            map["Glass.SelectedBorder"] = Color.FromArgb(0x99, accent.R, accent.G, accent.B);

            // 提示文字底板：与外壳同色系、高不透明。用户把「弹出页面不透明度」拉到 0 时，
            // 弹窗会整块透明，此时加载中/空状态提示仍需要一块底才能读清（见 #17）。
            map["Tip.Backplate"] = Color.FromArgb(0xB0, surface.R, surface.G, surface.B);

            return map;
        }

        /// <summary>
        /// 取当前主题强调色（<c>Accent.Default</c>）；字典未加载时退回浅色下的 600 级蓝。
        /// 玻璃交互色统一以它为基准，避免各控件各写一支蓝导致全应用强调色不统一。
        /// </summary>
        private static Color AccentColor()
        {
            if (Application.Current?.TryFindResource("Accent.Default") is SolidColorBrush brush)
                return brush.Color;
            return Color.FromRgb(0x25, 0x63, 0xEB);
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
        /// 将设计系统的菜单样式应用到右键菜单（代码创建的菜单用不上 XAML 里的隐式样式，必须手动套）。
        /// </summary>
        /// <remarks>
        /// <para>原实现只是把 <c>SkinDialogBackground / Border / Foreground</c> 三个画刷引用挂到菜单上，
        /// 那样只能换颜色，拿不到圆角、投影和悬停态，而且颜色仍是从皮肤色派生。</para>
        ///
        /// <para>现在改为套用 <c>ND.ContextMenu</c> / <c>ND.MenuItem</c> / <c>ND.MenuSeparator</c> 样式：
        /// 菜单与菜单项因此获得圆角、Elevation.E2 投影、悬停高亮与主题感知配色。
        /// 这些样式内部一律用 <c>DynamicResource</c> 引用语义令牌，所以主题切换时
        /// 已打开的菜单会自动变色，无需重建。</para>
        ///
        /// <para>资源查找失败（字典未加载）时静默跳过，菜单保持系统默认外观，不抛异常。</para>
        /// </remarks>
        public static void ApplyToContextMenu(ContextMenu menu)
        {
            if (menu == null) return;

            var app = Application.Current;
            if (app == null) return;

            if (app.TryFindResource("ND.ContextMenu") is Style menuStyle)
                menu.Style = menuStyle;

            var itemStyle = app.TryFindResource("ND.MenuItem") as Style;
            var separatorStyle = app.TryFindResource("ND.MenuSeparator") as Style;
            ApplyMenuItemStyles(menu.Items, itemStyle, separatorStyle);
        }

        /// <summary>
        /// 递归为菜单项套用样式。必须递归 —— 否则二级子菜单仍是系统默认外观，
        /// 与一级菜单混在一起会非常割裂。
        /// </summary>
        private static void ApplyMenuItemStyles(ItemCollection items, Style? itemStyle, Style? separatorStyle)
        {
            if (items == null) return;

            foreach (var item in items)
            {
                switch (item)
                {
                    case MenuItem mi:
                        if (itemStyle != null) mi.Style = itemStyle;
                        ApplyMenuItemStyles(mi.Items, itemStyle, separatorStyle);
                        break;
                    case Separator sep when separatorStyle != null:
                        sep.Style = separatorStyle;
                        break;
                }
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
        /// 根据背景亮度决定文字颜色：亮底用深色文字，暗底用浅色文字。
        /// 阈值取 0.55（而非 0.5）：在中间灰区域略偏向使用浅色文字，
        /// 因为人眼对"浅字压深底"的边界更敏感，对比度冗余更大。
        /// </summary>
        public static Color TextOn(Color bg)
        {
            return Luminance(bg) > 0.55
                ? Color.FromRgb(0x16, 0x1A, 0x20)   // 近黑，非纯黑（纯黑在浅底上过于生硬）
                : Color.FromRgb(0xF2, 0xF5, 0xF9);  // 近白，非纯白
        }

        /// <summary>深色收敛基准色：深色主题下自定义色 / 外壳底色朝它混合，保留皮肤色相的同时压到深底。</summary>
        private static readonly Color DarkSkinBase = Color.FromRgb(0x1A, 0x1F, 0x26);

        /// <summary>
        /// 「跟随系统」模式的中性配色（与四款皮肤互斥，独立成一套外观）。
        /// <para>
        /// 刻意<b>不带皮肤色相</b>：跟随系统的语义就是"和 Windows 长得一样"，
        /// 中性灰底在任何壁纸上都不突兀，深浅切换时对比关系也最稳定。
        /// 亮度分别落在 0.94 / 0.14，保证 TextOn 派生出的文字对比度充裕。
        /// </para>
        /// </summary>
        public static readonly Color SystemLightBase = Color.FromRgb(0xF1, 0xF2, 0xF4);
        public static readonly Color SystemDarkBase = Color.FromRgb(0x1F, 0x22, 0x27);

        /// <summary>
        /// 从皮肤底色派生 UI 外壳底色。
        /// <para>
        /// 设计目标：让对话框<b>明显呈现皮肤色调</b>（用户能一眼看出"这是我的皮肤"），
        /// 同时保证 <see cref="TextOn"/> 派生的文字在其上有足够对比度。
        /// </para>
        /// <list type="bullet">
        ///   <item><b>浅色皮肤</b>（luminance ≥ 0.55，如自定义取色 / 跟随系统的中性浅底）：
        ///     直接以皮肤色为基调、仅向白提亮 12%（保留浮层感）。
        ///     深色文字在其上对比度 12:1 以上，完全可读。</item>
        ///   <item><b>深色皮肤</b>（luminance &lt; 0.55，<b>内置 4 款烟熏皮肤均在此列</b>，
        ///     2026-12 起；用户自定义深色亦走此路）：
        ///     向深灰收敛但<b>保留 78% 皮肤色相</b>，结果仍是明显偏色的深底，
        ///     浅色文字对比度 ≥ 7:1。</item>
        /// </list>
        /// </summary>
        /// <remarks>
        /// 历史教训：上一版曾把底色强制收敛到近白（luminance 0.94），
        /// 结果所有皮肤下对话框都长得一样 —— "变跟没变一样"。
        /// 可读性问题应该由<b>文字色跟随派生</b>来解决，而不是把底色锁死。
        /// </remarks>
        private static Color ShellSurfaceFrom(Color skin)
        {
            if (Luminance(skin) >= 0.55)
            {
                // 浅色皮肤：以皮肤色为主（88%），向白提亮 12% 制造浮层感
                return Mix(skin, Colors.White, 0.12);
            }
            else
            {
                // 深色皮肤：保留 78% 皮肤色相、仅向深灰微调 22%。
                // 深色皮肤（内置深色变体 / 用户自定义压暗后）本身已是合适的深底，
                // 之前的 0.55 比例会把过半色相冲掉，四款皮肤的深色变体几乎看不出差别。
                return Mix(skin, Mix(DarkSkinBase, Colors.White, 0.10), 0.22);
            }
        }

        /// <summary>
        /// 感知亮度（Rec. 601），返回 0.0（黑）～ 1.0（白）。
        /// </summary>
        public static double Luminance(Color c)
        {
            return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        }

        /// <summary>
        /// 线性混合两色。<paramref name="t"/> 为 <paramref name="b"/> 的占比
        /// （0 = 完全 a，1 = 完全 b）。用于所有派生计算，取代历史实现的乘法系数，
        /// 因为混合天然有边界（不会溢出也不会褪成纯黑/纯白）。
        /// </summary>
        public static Color Mix(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return Color.FromRgb(
                (byte)(a.R + (b.R - a.R) * t),
                (byte)(a.G + (b.G - a.G) * t),
                (byte)(a.B + (b.B - a.B) * t));
        }

        // ★ Darken / Lighten / IsDarkColor 已删除。
        //   它们对皮肤色无脑乘系数，深色皮肤派生的边框比底色更深 → 不可见，
        //   正是历史上"换深色皮肤后 UI 看不见"的根因。
        //   现统一改用 Mix() 朝"对比增强方向"混合 —— 派生色与底色的差异只会增大、不会消失。
    }
}
