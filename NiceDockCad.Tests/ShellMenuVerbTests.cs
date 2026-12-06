using NiceDockCad.Core.Services;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// Shell 菜单「重命名」识别规则的纯逻辑回归。
    /// <para>背景：旧实现只认 GCS_VERBA 返回的英文 "rename"。中文系统或新版 Shell
    /// 要么不实现 GetCommandString、要么返回本地化名称，动词识别失败后命令落到
    /// InvokeCommand，宿主缺少 IShellView → E_NOINTERFACE(0x80004002)，
    /// 表现为「右键菜单里点重命名没反应」，而 F2 走自己的编辑框所以正常。</para>
    /// </summary>
    public class ShellMenuVerbTests
    {
        [Theory]
        [InlineData("rename")]
        [InlineData("Rename")]
        [InlineData("  Rename  ")]
        [InlineData("rename\0\0garbage")]       // COM 缓冲常带 NUL 尾随与后续残留
        [InlineData("&Rename")]
        [InlineData("Rename...")]
        [InlineData("Rename…")]
        [InlineData("重命名")]
        [InlineData("重命名(&M)")]
        [InlineData("重命名(&M)\tF2")]          // 菜单文本常带快捷键列
        [InlineData("  重命名…  ")]
        [InlineData("重新命名")]
        [InlineData("改名")]
        [InlineData("更名")]
        [InlineData("变更名称")]
        [InlineData("名称变更")]
        public void RenameVerbs_AreRecognized(string text)
        {
            Assert.True(ShellMenuVerbResolver.IsRenameText(text), $"应识别为重命名：{text}");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("open")]
        [InlineData("properties")]
        [InlineData("打开")]
        [InlineData("属性(&R)")]
        [InlineData("批量重命名工具")]          // 精确匹配，不误伤扩展项
        [InlineData("Rename All Items")]
        [InlineData("delete")]
        public void OtherVerbs_AreNotRecognized(string? text)
        {
            Assert.False(ShellMenuVerbResolver.IsRenameText(text), $"不应识别为重命名：{text ?? "<null>"}");
        }

        [Fact]
        public void Normalize_RemovesMnemonicAndShortcut()
        {
            Assert.Equal("重命名", ShellMenuVerbResolver.NormalizeMenuText("重命名(&M)\tF2"));
            Assert.Equal("Rename", ShellMenuVerbResolver.NormalizeMenuText("&Rename\tF2"));
            Assert.Equal("重命名", ShellMenuVerbResolver.NormalizeMenuText("重命名..."));
        }

        [Fact]
        public void Normalize_TruncatesAtNul()
        {
            Assert.Equal("rename", ShellMenuVerbResolver.NormalizeMenuText("rename\0XXXX"));
            Assert.Equal(string.Empty, ShellMenuVerbResolver.NormalizeMenuText("\0"));
        }

        [Fact]
        public void Normalize_IsIdempotent()
        {
            const string raw = "重命名(&M)\tF2";
            string once = ShellMenuVerbResolver.NormalizeMenuText(raw);
            Assert.Equal(once, ShellMenuVerbResolver.NormalizeMenuText(once));
        }
    }
}
