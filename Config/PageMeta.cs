namespace NiceDockCad.Config
{
    /// <summary>
    /// 单页面元数据模型，对应/config/pages/page_{id}.json
    /// </summary>
    public class PageMeta
    {
        /// <summary>
        /// 页面唯一ID（自动生成，用于关联配置和缓存）
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>
        /// 页面标题（新增页面约定内容）
        /// </summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>
        /// 页面按钮自定义图标路径（对应/Resources/PageButtons/下的图片，新增页面约定内容）
        /// </summary>
        public string ButtonIconPath { get; set; } = string.Empty;

        /// <summary>
        /// 页面对应的图标文件夹路径（新增页面约定内容）
        /// </summary>
        public string FolderPath { get; set; } = string.Empty;

        // 原 CacheFilePath 字段已移除：全项目零读取，实际缓存路径由
        // JsonConfigService 统一解析为 %LOCALAPPDATA%\NiceDockCad\Config\Cache\page_{id}_cache.bin，
        // 而该字段被赋的值是 "page_{id}_cache.bin"（缺 Cache 子目录），保留只会误导。
    }
}
