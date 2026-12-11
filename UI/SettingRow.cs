using System.Windows;

namespace NiceDockCad.UI
{
    /// <summary>
    /// 「设置行」附加属性（配合 Controls.xaml 里的 ND.SettingRow 模板使用）。
    ///
    /// 目的：让设置界面的一行写成声明式的一小段，而不必每行都手搓
    /// 「图标列 + 标题 + 说明 + 右侧控件」的 Grid：
    /// <code>
    /// &lt;ContentControl Style="{StaticResource ND.SettingRow}"
    ///                 nd:SettingRow.Icon="&#xE71E;"
    ///                 nd:SettingRow.Title="图标缩放"
    ///                 nd:SettingRow.Description="图标瓦片边长，重启后生效。"
    ///                 Content="右侧控件"/&gt;
    /// </code>
    ///
    /// ★ 为什么用附加属性而不是继承 ContentControl 做自定义控件：
    ///   本项目的设计系统是"纯 XAML 样式库 + 显式 x:Key"策略，不引入新的类型层次；
    ///   附加属性只是三个 string 槽位，零状态、零生命周期，模板里用 Binding 取即可。
    /// </summary>
    public static class SettingRow
    {
        /// <summary>行首图标（Segoe MDL2 Assets 字形，如 "&#xE71E;"）。留空则不占位。</summary>
        public static readonly DependencyProperty IconProperty =
            DependencyProperty.RegisterAttached(
                "Icon", typeof(string), typeof(SettingRow),
                new FrameworkPropertyMetadata(string.Empty));

        /// <summary>行标题（13px 主文字）。</summary>
        public static readonly DependencyProperty TitleProperty =
            DependencyProperty.RegisterAttached(
                "Title", typeof(string), typeof(SettingRow),
                new FrameworkPropertyMetadata(string.Empty));

        /// <summary>行说明（12px 三级灰）。留空则说明行自动折叠，适用于"标题已足够自解释"的行。</summary>
        public static readonly DependencyProperty DescriptionProperty =
            DependencyProperty.RegisterAttached(
                "Description", typeof(string), typeof(SettingRow),
                new FrameworkPropertyMetadata(string.Empty));

        public static string GetIcon(DependencyObject element) => (string)element.GetValue(IconProperty);
        public static void SetIcon(DependencyObject element, string value) => element.SetValue(IconProperty, value);

        public static string GetTitle(DependencyObject element) => (string)element.GetValue(TitleProperty);
        public static void SetTitle(DependencyObject element, string value) => element.SetValue(TitleProperty, value);

        public static string GetDescription(DependencyObject element) => (string)element.GetValue(DescriptionProperty);
        public static void SetDescription(DependencyObject element, string value) => element.SetValue(DescriptionProperty, value);
    }
}
