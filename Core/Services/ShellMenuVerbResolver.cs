using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 识别 Shell 经典右键菜单里的「重命名」项。
    ///
    /// ★ 不能只依赖 IContextMenu::GetCommandString(GCS_VERB)：
    ///   - 部分系统 / 第三方扩展不实现该调用（返回 E_NOTIMPL），动词名为空；
    ///   - 部分实现返回的是本地化名称（中文「重命名」、繁体「重新命名」）而非规范英文 "rename"。
    ///   识别失败时命令会落到 InvokeCommand，而本宿主没有真实 IShellView，
    ///   Shell 请求 IShellBrowser 服务得到 E_NOINTERFACE → 表现为「点重命名没反应」。
    ///
    /// 因此动词名与菜单项显示文本共用同一套规范化 + 别名表，形成双通道识别：
    /// GetCommandString 通道 + QueryContextMenu 生成的菜单项文本/ID 通道。
    /// </summary>
    public static class ShellMenuVerbResolver
    {
        /// <summary>规范动词与各常见本地化菜单文本。精确匹配，避免误伤「批量重命名」等扩展项。</summary>
        private static readonly HashSet<string> RenameNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "rename",
                "重命名",
                "重新命名",
                "改名",
                "更名",
                "变更名称",
                "名称变更",
            };

        /// <summary>菜单助记符，如「重命名(&amp;M)」。去掉整个括号，避免留下「(M)」。</summary>
        private static readonly Regex MnemonicSuffix =
            new Regex(@"\(&.\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// 规范化动词名或菜单项文本：截掉 NUL 尾随、去掉快捷键列、去助记符、
        /// 去尾随省略号。结果可直接与别名表比较。
        /// </summary>
        public static string NormalizeMenuText(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            int nul = text.IndexOf('\0');
            string s = nul >= 0 ? text.Substring(0, nul) : text;
            s = s.Trim();

            // 菜单文本常形如「重命名(&M)\tF2」，制表符后是快捷键列
            int tab = s.IndexOf('\t');
            if (tab >= 0) s = s.Substring(0, tab);

            s = MnemonicSuffix.Replace(s, string.Empty);
            s = s.Replace("&", string.Empty);
            return s.Trim().TrimEnd('.', '…').Trim();
        }

        /// <summary>该动词名 / 菜单项文本是否表示「重命名」。</summary>
        public static bool IsRenameText(string? text)
        {
            string normalized = NormalizeMenuText(text);
            return normalized.Length > 0 && RenameNames.Contains(normalized);
        }
    }
}
