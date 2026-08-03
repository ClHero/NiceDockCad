using System.Text.RegularExpressions;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 页面属性校验器（Add/Edit共用，无状态静态类）
    /// </summary>
    public static class PageValidator
    {
        // 复用AddPageDialog中已有的中文校验正则
        private static readonly Regex ChineseCharRegex = new(@"[\u4e00-\u9fa5]", RegexOptions.Compiled);

        /// <summary>
        /// 校验页面标题：最多4个汉字
        /// </summary>
        public static bool ValidateTitle(string title, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(title))
                return true;

            int chineseCount = ChineseCharRegex.Matches(title).Count;
            if (chineseCount > 4)
            {
                error = "标题最多支持4个汉字";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 校验文件夹路径：仅校验格式，不校验存在性（符合你的「仅处理已明确异常」规则）
        /// </summary>
        public static bool ValidateFolderPath(string? path, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(path))
                return true; // 文件夹允许为空

            if (path.Contains("..") || path.Any(c => PathHelper.GetInvalidPathChars().Contains(c)))
            {
                error = "文件夹路径包含非法字符";
                return false;
            }

            return true;
        }
    }
}