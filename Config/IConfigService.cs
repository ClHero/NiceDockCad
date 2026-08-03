namespace NiceDockCad.Config
{
    /// <summary>
    /// 配置读写服务统一接口 - 业务层只依赖此接口
    /// </summary>
    public interface IConfigService
    {
        // 全局配置
        Task<AppConfig> LoadAppConfigAsync();
        Task SaveAppConfigAsync(AppConfig config);

        // 页面元数据
        Task<PageMeta?> LoadPageMetaAsync(string pageId);
        Task SavePageMetaAsync(PageMeta pageMeta);
        Task DeletePageMetaAsync(string pageId);

        // 图标二进制缓存
        Task<byte[]> LoadPageCacheAsync(string pageId);
        Task SavePageCacheAsync(string pageId, byte[] cacheData);
        void DeletePageCache(string pageId);

        // 路径获取（业务层不硬编码路径）
        string GetConfigFolderPath();
        string GetCacheFolderPath();
        string GetLogFolderPath();
    }
}
