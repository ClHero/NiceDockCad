using Microsoft.Win32;
using NiceDockCad.Config;
using System.Diagnostics;
using System.Windows;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主题管理器（NDDS 第 2 层语义令牌的切换入口）。
    /// </summary>
    /// <remarks>
    /// <para><b>职责</b>：整体替换 Application 资源字典中的「主题字典」（Theme.Light / Theme.Dark），
    /// 从而让所有通过 <c>DynamicResource</c> 引用语义令牌的界面实时换色。
    /// 两个主题字典的键名严格一一对应，仅值不同——这是本方案能工作的前提。</para>
    ///
    /// <para><b>与 SkinThemeManager 的分工（重要）</b>：
    /// 二者是两套正交的体系，不要混用：
    /// <list type="bullet">
    /// <item><b>SkinThemeManager / SkinService（皮肤色）</b>：管的是 dock 栏本身的底色，
    ///       由用户在设置里选皮肤或取色器自定义，可以是任意颜色。属于"品牌装饰"。</item>
    /// <item><b>ThemeManager（UI 主题）</b>：管的是对话框、菜单、输入框等 UI 外壳的
    ///       浅色 / 深色。属于"可读性基础设施"，必须从设计系统令牌取值，
    ///       不能由任意皮肤色派生——否则用户选一个深色皮肤就会得到一堆看不清的文字。</item>
    /// </list>
    /// 历史代码把两者揉在一起（从皮肤底色乘系数派生所有 UI 颜色），正是视觉不稳定的根源。
    /// </para>
    ///
    /// <para><b>调用时机</b>：<see cref="SkinThemeManager.Apply(AppConfig)"/> 内部会先调用本类，
    /// 因此业务代码通常只需调用 SkinThemeManager.Apply 即可同时完成「皮肤 + 主题」的应用；
    /// 本类的 <see cref="Apply(AppTheme)"/> 供设置对话框做即时预览时单独使用。
    /// 注意本类<b>不会</b>反过来调用 SkinThemeManager，避免循环调用。</para>
    /// </remarks>
    public static class ThemeManager
    {
        private const string LightThemeSource = "pack://application:,,,/Resources/DesignSystem/Theme.Light.xaml";
        private const string DarkThemeSource = "pack://application:,,,/Resources/DesignSystem/Theme.Dark.xaml";

        /// <summary>
        /// 主题字典的识别标记：用于在一堆已合并的字典里找出当前主题字典。
        /// 新增主题文件时文件名必须包含此标记，否则切换时旧字典不会被替换（导致两套令牌并存）。
        /// </summary>
        private const string ThemeFileMarker = "/DesignSystem/Theme.";

        /// <summary>主题变化后触发（参数为解析后的实际主题，System 已被解析成 Light/Dark）。</summary>
        public static event EventHandler<AppTheme>? ThemeChanged;

        private static AppTheme _current = AppTheme.Light;

        /// <summary>
        /// 当前生效的主题。<see cref="AppTheme.System"/> 已被解析为具体的 Light / Dark。
        /// </summary>
        public static AppTheme Current => _current;

        /// <summary>
        /// 应用指定主题。传入 <see cref="AppTheme.System"/> 时按 Windows 系统主题解析。
        /// </summary>
        /// <param name="theme">目标主题。</param>
        public static void Apply(AppTheme theme)
        {
            var resolved = ResolveTheme(theme);

            // 幂等：主题未变则不重建字典，避免设置保存时反复触发全界面资源重算。
            if (resolved == _current && IsThemeDictionaryPresent())
                return;

            try
            {
                var source = resolved == AppTheme.Dark ? DarkThemeSource : LightThemeSource;
                var dictionary = new ResourceDictionary { Source = new Uri(source, UriKind.Absolute) };

                var app = Application.Current;
                if (app == null) return;

                int index = FindThemeDictionaryIndex(app);
                if (index >= 0)
                    app.Resources.MergedDictionaries[index] = dictionary;   // 替换 → 触发 DynamicResource 重新求值
                else
                    app.Resources.MergedDictionaries.Add(dictionary);

                _current = resolved;

                AppLog.Action(LogCategory.Skin, $"主题已应用｜{resolved}"
                    + (theme == AppTheme.System ? "（跟随系统）" : string.Empty));
                Debug.WriteLine($"[ThemeManager] 主题已应用：{resolved}");

                ThemeChanged?.Invoke(null, resolved);
            }
            catch (Exception ex)
            {
                // 主题加载失败不能影响主流程：保持现有配色继续运行。
                AppLog.Error(LogCategory.Skin, $"主题应用失败｜{resolved}｜{ex.Message}");
                Debug.WriteLine($"[ThemeManager] 主题应用失败：{ex}");
            }
        }

        /// <summary>
        /// 按配置中的 <see cref="AppConfig.CurrentTheme"/> 应用主题。
        /// 配置读取失败时回退浅色。
        /// </summary>
        public static void ApplyFromConfig(AppConfig? config)
        {
            Apply(config?.CurrentTheme ?? AppTheme.Light);
        }

        /// <summary>
        /// 将 <see cref="AppTheme.System"/> 解析为具体的浅色 / 深色；其余原样返回。
        /// </summary>
        /// <remarks>
        /// 公开而非私有：皮肤派生（<see cref="SkinThemeManager.ResolveDockBase"/>）与
        /// 系统主题监听（<see cref="SystemThemeWatcher"/>）都需要在「尚未写入 <see cref="Current"/>」
        /// 的时机独立判定当前该用浅色还是深色，不能依赖 Apply 的副作用顺序。
        /// </remarks>
        public static AppTheme ResolveTheme(AppTheme theme)
        {
            return theme == AppTheme.System
                ? (IsSystemLightTheme() ? AppTheme.Light : AppTheme.Dark)
                : theme;
        }

        /// <summary>
        /// 读取 Windows 系统主题偏好。
        /// 依据注册表 AppsUseLightTheme（1=浅色，0=深色）；读取失败一律回退浅色，
        /// 因为浅色是设计系统的基准主题，回退后视觉最可控。
        /// </summary>
        public static bool IsSystemLightTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("AppsUseLightTheme") is int value)
                    return value != 0;
            }
            catch
            {
                // 注册表不可访问（权限 / 精简系统）时静默回退
            }
            return true;
        }

        /// <summary>
        /// 在 Application 已合并的字典中查找主题字典的位置；未找到返回 -1。
        /// </summary>
        private static int FindThemeDictionaryIndex(Application app)
        {
            var dictionaries = app.Resources.MergedDictionaries;
            for (int i = 0; i < dictionaries.Count; i++)
            {
                var source = dictionaries[i].Source;
                if (source != null &&
                    source.OriginalString.Contains(ThemeFileMarker, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        /// <summary>
        /// 判断主题字典是否已加载（用于幂等判断：首次调用时字典尚不存在，必须放行）。
        /// </summary>
        private static bool IsThemeDictionaryPresent()
        {
            var app = Application.Current;
            return app != null && FindThemeDictionaryIndex(app) >= 0;
        }
    }
}
