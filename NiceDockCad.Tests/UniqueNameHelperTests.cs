using System.IO;
using NiceDockCad.Core.Helpers;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 唯一命名规则测试（临时目录真实文件系统，随用随删）。
    /// 历史上这里曾因复合格式字符串写错而抛 FormatException，导致复制粘贴无法生成新图标——
    /// 这些用例即该缺陷的回归保护。
    /// </summary>
    public class UniqueNameHelperTests : IDisposable
    {
        private readonly string _dir;

        public UniqueNameHelperTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "NiceDockCadTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch { /* 清理失败不影响结果 */ }
        }

        [Fact]
        public void NoConflict_ReturnsOriginalPath()
        {
            var expected = Path.Combine(_dir, "app.exe");
            Assert.Equal(expected, UniqueNameHelper.GetUniquePath(_dir, "app.exe", isDirectory: false));
        }

        [Fact]
        public void FileConflict_IncrementsLikeExplorer()
        {
            File.Create(Path.Combine(_dir, "app.exe")).Dispose();
            var result = UniqueNameHelper.GetUniquePath(_dir, "app.exe", isDirectory: false);
            Assert.Equal(Path.Combine(_dir, "app (2).exe"), result);
        }

        [Fact]
        public void FileConflict_Multiple_Increments()
        {
            File.Create(Path.Combine(_dir, "a.txt")).Dispose();
            File.Create(Path.Combine(_dir, "a (2).txt")).Dispose();
            var result = UniqueNameHelper.GetUniquePath(_dir, "a.txt", isDirectory: false);
            Assert.Equal(Path.Combine(_dir, "a (3).txt"), result);
        }

        [Fact]
        public void DirectoryConflict_NoExtension()
        {
            Directory.CreateDirectory(Path.Combine(_dir, "tools"));
            var result = UniqueNameHelper.GetUniquePath(_dir, "tools", isDirectory: true);
            Assert.Equal(Path.Combine(_dir, "tools (2)"), result);
        }

        [Fact]
        public void DirectoryConflict_Multiple_Increments()
        {
            Directory.CreateDirectory(Path.Combine(_dir, "tools"));
            Directory.CreateDirectory(Path.Combine(_dir, "tools (2)"));
            var result = UniqueNameHelper.GetUniquePath(_dir, "tools", isDirectory: true);
            Assert.Equal(Path.Combine(_dir, "tools (3)"), result);
        }

        [Fact]
        public void FileWithNoExtension_IncrementsBeforeName()
        {
            File.Create(Path.Combine(_dir, "README")).Dispose();
            var result = UniqueNameHelper.GetUniquePath(_dir, "README", isDirectory: false);
            Assert.Equal(Path.Combine(_dir, "README (2)"), result);
        }

        [Fact]
        public void EmptyDirectoryArg_DoesNotThrow()
        {
            // 空目录参数走兜底路径，不应抛异常
            var result = UniqueNameHelper.GetUniquePath("", "x.txt", isDirectory: false);
            Assert.NotNull(result);
        }
    }
}
