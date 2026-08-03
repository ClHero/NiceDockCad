using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using NiceDockCad.Config;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 页面管理服务接口
    /// </summary>
    public interface IPageManagerService
    {
        /// <summary>
        /// 创建新页面
        /// </summary>
        /// <param name="meta">页面元数据</param>
        /// <param name="sourceIconPath">源图标路径（内置图标用）</param>
        /// <param name="isBuiltin">是否内置图标</param>
        /// <param name="croppedIcon">裁剪后的外部图标（优先于 sourceIconPath）</param>
        /// <returns>创建成功的页面ID</returns>
        Task<string> CreatePageAsync(PageMeta meta, string? sourceIconPath = null, bool isBuiltin = false, BitmapSource? croppedIcon = null);

        /// <summary>
        /// 更新页面属性
        /// </summary>
        /// <param name="meta">页面元数据</param>
        /// <param name="sourceIconPath">新的源图标路径（如果更换了图标）</param>
        /// <param name="isBuiltin">是否内置图标</param>
        /// <param name="croppedIcon">裁剪后的外部图标（优先于 sourceIconPath）</param>
        /// <returns>是否更新成功</returns>
        Task<bool> UpdatePageAsync(PageMeta meta, string? sourceIconPath = null, bool isBuiltin = false, BitmapSource? croppedIcon = null);

        /// <summary>
        /// 删除页面
        /// </summary>
        /// <param name="pageId">页面ID</param>
        /// <returns>是否删除成功</returns>
        Task<bool> DeletePageAsync(string pageId);

        /// <summary>
        /// 从图标哈希映射表中移除指定路径的条目。
        /// 当外部图标文件被删除时调用，确保哈希表与实际文件保持一致。
        /// </summary>
        /// <param name="iconPath">要移除的图标路径（绝对路径或相对路径均可匹配）</param>
        void RemoveIconHashMapping(string iconPath);
    }
}