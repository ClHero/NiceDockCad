using System;
using NiceDockCad.Config;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 默认页面提供者（仅生成兜底页面，无多余逻辑）
    /// </summary>
    public static class DefaultPageProvider
    {
        /// <summary>默认图标路径（灰色，来自内置图标目录）</summary>
        private static string DefaultIconPath => BuiltInIconCatalog.Default.ImagePath;

        /// <summary>
        /// 创建默认空白页面（元数据加载失败时调用）
        /// </summary>
        public static PageMeta CreateBlankPage(string failedPageId)
        {
            return new PageMeta
            {
                Id = $"blank_{failedPageId}", // 保留原ID标识，便于日志排查
                Title = "加载失败",
                ButtonIconPath = DefaultIconPath, // 复用现有默认图标，不自行生成
                FolderPath = string.Empty,
                CacheFilePath = string.Empty
            };
        }
    }
}