using NiceDockCad.Core.Helpers;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 页面属性校验器测试（新建/编辑页面共用）。
    /// </summary>
    public class PageValidatorTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("设置")]
        [InlineData("工具箱")]
        [InlineData("abcd")]
        public void ValidateTitle_Valid_ReturnsTrue(string? title)
        {
            Assert.True(PageValidator.ValidateTitle(title!, out var error));
            Assert.Equal(string.Empty, error);
        }

        [Theory]
        [InlineData("五个汉字啦")]
        [InlineData("六个汉字真多")]
        public void ValidateTitle_TooManyChineseChars_ReturnsFalse(string title)
        {
            Assert.False(PageValidator.ValidateTitle(title, out var error));
            Assert.Equal("标题最多支持4个汉字", error);
        }

        [Fact]
        public void ValidateFolderPath_NullOrEmpty_Passes()
        {
            Assert.True(PageValidator.ValidateFolderPath(null, out _));
            Assert.True(PageValidator.ValidateFolderPath("", out _));
        }

        [Fact]
        public void ValidateFolderPath_ParentReference_Fails()
        {
            Assert.False(PageValidator.ValidateFolderPath(@"C:\a\..\b", out var error));
            Assert.Equal("文件夹路径包含非法字符", error);
        }

        [Fact]
        public void ValidateFolderPath_InvalidChar_Fails()
        {
            // 注意：< > 等并不在 Path.GetInvalidPathChars() 中（实测），控制字符一定在
            Assert.False(PageValidator.ValidateFolderPath("C:\\bad\u001Fname", out _));
        }

        [Fact]
        public void ValidateFolderPath_Normal_Passes()
            => Assert.True(PageValidator.ValidateFolderPath(@"C:\Program Files\Tools", out _));
    }
}
