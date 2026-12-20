using NiceDockCad.Core.Services;
using System.IO;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 重命名的纯逻辑回归：命名规则（IconPageMetrics.BuildRenameName）与
    /// Shell 改写后的实际路径探测（ShellContextMenuService.ProbeRenamedPath）。
    /// <para>背景：旧实现用「自拼 newPath 是否存在」判断 Shell 重命名成功与否，
    /// 而 SetNameOf 的显示名语义会改写文件名，导致带/不带后缀输入都被误判失败，
    /// 进而在已改名的文件上再执行一次 File.Move →「找不到原文件」。</para>
    /// </summary>
    public class RenameNameTests
    {
        private const string Dir = @"C:\Icons";

        // ── 命名规则 ──────────────────────────────────────────────

        [Fact]
        public void PlainFile_ExtensionInput_IsUsedVerbatim()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("新版.txt", ".txt", false);
            Assert.Equal("新版.txt", fileName);
            Assert.Equal("新版.txt", displayName);
        }

        [Fact]
        public void PlainFile_NoExtension_StaysWithoutExtension()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("新版", ".txt", false);
            Assert.Equal("新版", fileName);
            Assert.Equal("新版", displayName);
        }

        [Fact]
        public void Lnk_AppendsOriginalExtension()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("快捷", ".lnk", true);
            Assert.Equal("快捷.lnk", fileName);
            Assert.Equal("快捷", displayName);
        }

        [Fact]
        public void Lnk_DuplicateExtension_IsRemoved()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("快捷.lnk", ".lnk", true);
            Assert.Equal("快捷.lnk", fileName);
            Assert.Equal("快捷", displayName);
        }

        [Fact]
        public void Lnk_DuplicateExtension_CaseInsensitive()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("快捷.LNK", ".lnk", true);
            Assert.Equal("快捷.lnk", fileName);
            Assert.Equal("快捷", displayName);
        }

        [Fact]
        public void Exe_AppendsOriginalExtension()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("工具", ".exe", true);
            Assert.Equal("工具.exe", fileName);
            Assert.Equal("工具", displayName);
        }

        [Fact]
        public void Folder_EmptyExtension_UsesInputVerbatim()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("新文件夹", "", false);
            Assert.Equal("新文件夹", fileName);
            Assert.Equal("新文件夹", displayName);
        }

        [Fact]
        public void HiddenExtension_ButNoExtension_DoesNotProduceEmptyName()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("工具", "", true);
            Assert.Equal("工具", fileName);
            Assert.Equal("工具", displayName);
        }

        [Fact]
        public void Input_IsTrimmed()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("  新版  ", ".txt", false);
            Assert.Equal("新版", fileName);
            Assert.Equal("新版", displayName);
        }

        [Fact]
        public void NullInput_DoesNotThrow()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName(null!, ".txt", false);
            Assert.Equal(string.Empty, fileName);
            Assert.Equal(string.Empty, displayName);
        }

        [Theory]
        [InlineData("围攻", ".url", true)]
        [InlineData("围攻.url", ".url", true)]
        [InlineData("快捷方式", ".lnk", true)]
        [InlineData("工具", ".exe", true)]
        [InlineData("说明.txt", ".txt", false)]
        [InlineData("图片.webp", ".webp", false)]
        [InlineData("文件夹", "", false)]
        public void HiddenExtensionRule_CoversUrlAndShellHiddenTypes(
            string displayName, string ext, bool expected)
        {
            Assert.Equal(expected, IconPageMetrics.ShouldHideRenameExtension(displayName, ext));
        }

        [Fact]
        public void Url_SelectAllInput_KeepsOriginalExtension()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("新名字", ".url", true);
            Assert.Equal("新名字.url", fileName);
            Assert.Equal("新名字", displayName);
        }

        [Fact]
        public void Url_DuplicateExtension_IsRemoved()
        {
            var (fileName, displayName) = IconPageMetrics.BuildRenameName("新名字.URL", ".url", true);
            Assert.Equal("新名字.url", fileName);
            Assert.Equal("新名字", displayName);
        }

        // ── 实际路径探测（exists 注入，纯逻辑） ─────────────────────

        [Fact]
        public void Probe_LiteralNameWins()
        {
            string target = Path.Combine(Dir, "新.txt");
            string? actual = ShellContextMenuService.ProbeRenamedPath(
                Dir, "新.txt", ".txt", p => p == target);
            Assert.Equal(target, actual);
        }

        [Fact]
        public void Probe_ShellAppendedExtension_IsFound()
        {
            // 用户输入不带后缀，Shell 自动补回 .txt
            string target = Path.Combine(Dir, "新.txt");
            string? actual = ShellContextMenuService.ProbeRenamedPath(
                Dir, "新", ".txt", p => p == target);
            Assert.Equal(target, actual);
        }

        [Fact]
        public void Probe_DoubleExtension_IsFound()
        {
            // 用户输入带后缀，显示名语义下 Shell 又补了一次
            string target = Path.Combine(Dir, "新.txt.txt");
            string? actual = ShellContextMenuService.ProbeRenamedPath(
                Dir, "新.txt", ".txt", p => p == target);
            Assert.Equal(target, actual);
        }

        [Fact]
        public void Probe_LiteralCheckedBeforeCandidates()
        {
            string literal = Path.Combine(Dir, "新");
            string? actual = ShellContextMenuService.ProbeRenamedPath(
                Dir, "新", ".txt", p => true);
            Assert.Equal(literal, actual);
        }

        [Fact]
        public void Probe_NoCandidateExists_ReturnsNull()
        {
            Assert.Null(ShellContextMenuService.ProbeRenamedPath(
                Dir, "新.txt", ".txt", _ => false));
        }

        [Fact]
        public void Probe_InvalidFileNameChars_AreSkipped()
        {
            Assert.Null(ShellContextMenuService.ProbeRenamedPath(
                Dir, "a|b", ".txt", _ => true));
        }

        [Fact]
        public void Probe_EmptyArguments_ReturnNull()
        {
            Assert.Null(ShellContextMenuService.ProbeRenamedPath("", "新.txt", ".txt", _ => true));
            Assert.Null(ShellContextMenuService.ProbeRenamedPath(Dir, "", ".txt", _ => true));
        }
    }
}
