using NiceDockCad.Config;
using System.Diagnostics;
using System.IO;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 图标缓存清理服务。
    /// <para>
    /// 职责边界：只负责「清空全部图标缓存」，不含读写逻辑。
    /// 图标数据本身的读写由 <c>UI/IconPage</c> 经 <see cref="IConfigService"/>
    /// （<c>Cache/page_{pageId}_cache.bin</c>，JSON 格式）与 <see cref="IconCacheManager.IconData"/> 内存缓存完成。
    /// </para>
    /// </summary>
    public class IconCacheService
    {
        private readonly IConfigService _configService;

        public IconCacheService(IConfigService configService)
        {
            _configService = configService;
        }

        /// <summary>
        /// 清空所有图标缓存（设置面板一键清空 / 页面增删后自动调用）。
        /// 同时清理磁盘缓存文件与内存两层，并连带清空 IconCacheManager 的内存缓存
        /// （IconPage 实例 / 图标数据 / 位图缓存），保证重开页面时必然重新扫描。
        /// </summary>
        public void ClearAllCache()
        {
            var cacheDir = _configService.GetCacheFolderPath();
            if (Directory.Exists(cacheDir))
            {
                // 现行为 *.json（与内容一致）；*.bin 是历史命名，一并列清以免残留
                foreach (var pattern in new[] { "*.json", "*.bin" })
                {
                    foreach (var file in Directory.GetFiles(cacheDir, pattern))
                    {
                        try
                        {
                            File.Delete(file);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[IconCache] 删除缓存文件失败：{file}｜{ex.Message}");
                        }
                    }
                }
            }

            // 内存层：IconPage 打开时优先命中 IconCacheManager.IconData，必须一并清空
            IconCacheManager.ClearAll();
            Debug.WriteLine("[IconCache] 已清空全部图标缓存");
        }
    }
}
