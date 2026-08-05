using System.Windows;
using System.Windows.Controls;

namespace NiceDockCad.Help
{
    /// <summary>
    /// 工具提示辅助类：将 <see cref="HelpContent"/> 中的文案统一附加到 UI 元素。
    /// <para>
    /// 集中在此处设置 ToolTip，便于后续统一控制提示样式（如统一字体、最大宽度、是否显示禁用态等），
    /// 业务代码只需关心"要显示哪条文案"，无需重复设置。
    /// </para>
    /// </summary>
    public static class ToolTipHelper
    {
        /// <summary>
        /// 为 FrameworkElement（按钮、文本框、图片等）设置工具提示。
        /// 文案为空时不做任何操作，保持元素原有状态。
        /// </summary>
        /// <param name="element">目标元素</param>
        /// <param name="text">来自 HelpContent 的提示文案</param>
        public static void Set(FrameworkElement? element, string? text)
        {
            if (element == null || string.IsNullOrEmpty(text)) return;
            element.ToolTip = text;
        }

        /// <summary>
        /// 为菜单项（MenuItem）设置工具提示。
        /// 文案为空时不做任何操作。
        /// </summary>
        /// <param name="item">目标菜单项</param>
        /// <param name="text">来自 HelpContent 的提示文案</param>
        public static void Set(MenuItem? item, string? text)
        {
            if (item == null || string.IsNullOrEmpty(text)) return;
            item.ToolTip = text;
        }
    }
}
