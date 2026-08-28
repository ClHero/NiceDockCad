using System.Windows.Input;
using NiceDockCad.Core.Helpers;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 热键字符串（持久化格式）与 Win32 注册参数之间的转换测试。
    /// 默认热键 Shift+` 相关行为一旦变化会直接影响所有用户的既有配置，故重点锁定。
    /// </summary>
    public class HotkeyHelperTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Parse_Empty_ReturnsNull(string? combo)
            => Assert.Null(HotkeyHelper.Parse(combo));

        [Fact]
        public void Parse_SingleKeyWithoutModifier_ReturnsNull()
            => Assert.Null(HotkeyHelper.Parse("Oem3"));

        [Fact]
        public void Parse_ModifierOnly_ReturnsNull()
            => Assert.Null(HotkeyHelper.Parse("Ctrl+Shift"));

        [Fact]
        public void Parse_DefaultCombo_ReturnsShiftAndOem3Vk()
        {
            var result = HotkeyHelper.Parse("Shift+Oem3");
            Assert.NotNull(result);
            Assert.Equal(HotkeyHelper.ModShift, result.Value.modifiers);
            Assert.Equal(KeyInterop.VirtualKeyFromKey(Key.Oem3), result.Value.vk);
        }

        [Theory]
        [InlineData("shift+oem3")]
        [InlineData("SHIFT+OEM3")]
        public void Parse_CaseInsensitive(string combo)
            => Assert.NotNull(HotkeyHelper.Parse(combo));

        [Fact]
        public void Parse_CtrlAndA_ReturnsControlModifier()
        {
            var result = HotkeyHelper.Parse("Ctrl+A");
            Assert.NotNull(result);
            Assert.Equal(HotkeyHelper.ModControl, result.Value.modifiers);
        }

        [Fact]
        public void Parse_UnknownKey_ReturnsNull()
            => Assert.Null(HotkeyHelper.Parse("Ctrl+NotAKey"));

        [Fact]
        public void Parse_MultipleModifiers_AreCombined()
        {
            var result = HotkeyHelper.Parse("Ctrl+Alt+Delete");
            Assert.NotNull(result);
            Assert.Equal(HotkeyHelper.ModControl | HotkeyHelper.ModAlt, result.Value.modifiers);
        }

        [Fact]
        public void BuildCombo_NoModifier_ReturnsNull()
            => Assert.Null(HotkeyHelper.BuildCombo(ModifierKeys.None, Key.A));

        [Fact]
        public void BuildCombo_NoneKey_ReturnsNull()
            => Assert.Null(HotkeyHelper.BuildCombo(ModifierKeys.Control, Key.None));

        [Fact]
        public void BuildCombo_CtrlAlt_ReturnsOrderedCombo()
        {
            // 修饰键固定按 Win→Ctrl→Alt→Shift 顺序输出
            Assert.Equal("Ctrl+Alt+A", HotkeyHelper.BuildCombo(ModifierKeys.Control | ModifierKeys.Alt, Key.A));
        }

        [Fact]
        public void BuildCombo_WinOem3_MatchesLegacyMigrationSource()
        {
            // 旧默认热键 Win+` 的持久化格式（迁移逻辑依赖该格式）
            Assert.Equal("Win+Oem3", HotkeyHelper.BuildCombo(ModifierKeys.Windows, Key.Oem3));
        }

        [Fact]
        public void ToDisplayString_Oem3_ShowsBacktick()
            => Assert.Equal("Shift + `", HotkeyHelper.ToDisplayString("Shift+Oem3"));

        [Fact]
        public void ToDisplayString_Empty_ShowsNotSet()
            => Assert.Equal("(未设置)", HotkeyHelper.ToDisplayString(null));

        [Fact]
        public void ToDisplayString_Letter_IsUppercased()
            => Assert.Equal("Ctrl + A", HotkeyHelper.ToDisplayString("Ctrl+A"));
    }
}
