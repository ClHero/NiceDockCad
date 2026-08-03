using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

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

        /// <summary>
        /// 页面图标缓存文件路径（对应/config/pages/page_{id}_cache.bin，配置分层约定内容）
        /// </summary>
        public string CacheFilePath { get; set; } = string.Empty;
    }
}
