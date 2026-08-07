using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 热键组合（字符串）与 Win32 修饰键/虚拟键码之间的转换与展示工具。
    ///
    /// 持久化格式示例："Win+Oem3"（修饰键 + WPF Key 枚举名，用 '+' 连接）。
    /// 展示格式示例："Win + `"。
    /// 虚拟键码通过 <see cref="KeyInterop.VirtualKeyFromKey"/> 获取，与 RegisterHotKey 对齐。
    /// </summary>
    public static class HotkeyHelper
    {
        // Win32 修饰键常量（fsModifiers）
        public const int ModAlt = 0x1;
        public const int ModControl = 0x2;
        public const int ModShift = 0x4;
        public const int ModWin = 0x8;

        // 部分 OEM 键的友好展示名（WPF Key 枚举 → 用户可见字符）
        // 注意：WPF Key 枚举中 Oem3/OemTilde、OemSemicolon/Oem1、OemQuestion/Oem2、
        // OemOpenBrackets/Oem4、OemBackslash/Oem5、OemCloseBrackets/Oem6、OemQuotes/Oem7
        // 互为别名（底层整数值相同），这里仅保留规范名，避免字典初始化时“同一键重复添加”抛异常。
        private static readonly Dictionary<Key, string> FriendlyKeyNames = new()
        {
            { Key.Oem3, "`" },
            { Key.OemMinus, "-" },
            { Key.OemPlus, "=" },
            { Key.OemOpenBrackets, "[" },
            { Key.OemCloseBrackets, "]" },
            { Key.OemBackslash, "\\" },
            { Key.OemComma, "," },
            { Key.OemPeriod, "." },
            { Key.OemQuestion, "/" },
            { Key.OemSemicolon, ";" },
            { Key.OemQuotes, "'" },
        };

        /// <summary>
        /// 将持久化组合字符串（如 "Win+Oem3"）解析为 (modifiers, vk)。
        /// 必须包含至少一个修饰键与一个主键，否则返回 null。
        /// </summary>
        public static (int modifiers, int vk)? Parse(string? combo)
        {
            if (string.IsNullOrWhiteSpace(combo)) return null;

            var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 2) return null;

            int mods = 0;
            string? keyToken = null;
            foreach (var p in parts)
            {
                switch (p.ToLowerInvariant())
                {
                    case "win": mods |= ModWin; break;
                    case "ctrl":
                    case "control": mods |= ModControl; break;
                    case "alt": mods |= ModAlt; break;
                    case "shift": mods |= ModShift; break;
                    default: keyToken = p; break;
                }
            }

            if (keyToken == null) return null;
            if (!Enum.TryParse<Key>(keyToken, ignoreCase: true, out var key)) return null;

            int vk = KeyInterop.VirtualKeyFromKey(key);
            return (mods, vk);
        }

        /// <summary>
        /// 由 WPF 按键事件构建持久化组合字符串（如 "Win+Oem3"）。
        /// 要求至少包含一个修饰键，否则返回 null（不允许无修饰键的全局单键热键）。
        /// </summary>
        public static string? BuildCombo(ModifierKeys modifiers, Key key)
        {
            var mods = new List<string>();
            if (modifiers.HasFlag(ModifierKeys.Windows)) mods.Add("Win");
            if (modifiers.HasFlag(ModifierKeys.Control)) mods.Add("Ctrl");
            if (modifiers.HasFlag(ModifierKeys.Alt)) mods.Add("Alt");
            if (modifiers.HasFlag(ModifierKeys.Shift)) mods.Add("Shift");

            if (mods.Count == 0) return null; // 必须含修饰键
            if (key == Key.None) return null;

            return string.Join("+", mods) + "+" + key;
        }

        /// <summary>
        /// 生成用户可见的展示字符串（如 "Win + `"）。
        /// </summary>
        public static string ToDisplayString(string? combo)
        {
            if (string.IsNullOrWhiteSpace(combo)) return "(未设置)";

            var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return string.Join(" + ", parts.Select(FriendlyToken));
        }

        private static string FriendlyToken(string token)
        {
            switch (token.ToLowerInvariant())
            {
                case "win": return "Win";
                case "ctrl":
                case "control": return "Ctrl";
                case "alt": return "Alt";
                case "shift": return "Shift";
            }

            if (Enum.TryParse<Key>(token, ignoreCase: true, out var key))
            {
                if (FriendlyKeyNames.TryGetValue(key, out var name)) return name;
                // 字母/数字直接大写展示，其余回退到枚举名
                if (token.Length <= 2 && token.All(char.IsLetterOrDigit))
                    return token.ToUpperInvariant();
            }
            return token;
        }
    }
}
