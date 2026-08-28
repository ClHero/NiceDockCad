using System.IO;
using NiceDockCad.Core.Helpers;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 路径助手测试：GetFullPath / GetRelativePath 互为逆运算的稳定性是配置持久化的基础。
    /// </summary>
    public class PathHelperTests
    {
        [Fact]
        public void GetFullPath_Empty_ReturnsEmpty()
            => Assert.Equal(string.Empty, PathHelper.GetFullPath(""));

        [Fact]
        public void GetFullPath_Absolute_ReturnsUnchanged()
            => Assert.Equal(@"C:\x\y.png", PathHelper.GetFullPath(@"C:\x\y.png"));

        [Fact]
        public void GetFullPath_Relative_JoinsBaseDirectory()
        {
            var result = PathHelper.GetFullPath(@"Resources\Main\logo.png");
            Assert.Equal(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"Resources\Main\logo.png"), result);
        }

        [Fact]
        public void GetFullPath_TrimsLeadingSlashes()
        {
            // 实际行为：只裁剪开头斜杠，段内分隔符保持原样（混合 / 与 \）——Windows 可正常解析
            var result = PathHelper.GetFullPath("/Resources/logo.png");
            Assert.Equal(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources/logo.png"), result);
        }

        [Fact]
        public void GetRelativePath_UnderBase_ReturnsRelative()
        {
            var full = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "logo.png");
            Assert.Equal(Path.Combine("Resources", "logo.png"), PathHelper.GetRelativePath(full));
        }

        [Fact]
        public void GetRelativePath_OutsideBase_ReturnsOriginal()
            => Assert.Equal(@"D:\elsewhere\icon.png", PathHelper.GetRelativePath(@"D:\elsewhere\icon.png"));

        [Fact]
        public void RoundTrip_RelativeToFullToRelative_IsStable()
        {
            const string rel = @"Resources\Main\logo.png";
            var full = PathHelper.GetFullPath(rel);
            Assert.Equal(rel, PathHelper.GetRelativePath(full));
        }
    }
}
