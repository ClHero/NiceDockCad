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
        /// 只清空<b>单个页面</b>的图标缓存（磁盘缓存文件 + 内存图标数据）。
        /// <para>
        /// ★ 用于「删除某个页面」「某个页面换了文件夹」这类<b>只影响一页</b>的场景。
        ///   旧实现在删除页面时调 <see cref="ClearAllCache"/>，把其它页面的缓存一并清掉，
        ///   于是"删掉一个页面，其它页面下次打开全部重新扫描文件夹、重新提取 Shell 图标"——
        ///   用户看到的就是「别的页面也在重载图标」。
        /// </para>
        /// <para>
        /// 不动位图缓存：位图按图标路径索引，可能与其它页面共用；它本身有 LRU 上限（256），
        /// 不会无界增长，留下也无害。
        /// </para>
        /// </summary>
        public void ClearPageCache(string pageId)
        {
            if (string.IsNullOrEmpty(pageId)) return;

            try
            {
                _configService.DeletePageCache(pageId);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[IconCache] 删除页面缓存文件失败：{pageId}｜{ex.Message}");
            }

            // 内存层：IconPage 打开时优先命中这份数据，必须一起清，否则换文件夹后仍显示旧图标
            IconCacheManager.IconData.TryRemove(pageId, out _);
            Debug.WriteLine($"[IconCache] 已清空单页缓存：{pageId}");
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
