using NiceDockCad.Config;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 图标位图后台预提取：在冷加载阶段并行提取 Shell 图标并冻结，
    /// 让 UI 渲染阶段直接贴现成的位图，不再逐个同步调 SHGetFileInfo 占满消息泵。
    /// <para>并发受限（Shell 图标 API 内部有系统缓存，过度并行反而争用），
    /// 且全程尊重取消令牌——弹窗关闭 / 页面切换后可立即中止，不做无用功。</para>
    /// </summary>
    public static class IconBitmapPrefetchService
    {
        /// <summary>并行上限：Shell 图标调用偏 IO / 系统缓存，适度并发即可。</summary>
        public const int MaxConcurrency = 4;

        /// <summary>
        /// 为一批图标预提取位图。已带位图的项直接跳过（内存缓存命中 → 二次打开零成本）。
        /// </summary>
        /// <param name="icons">待提取的图标列表（会被并发写入 IconBitmap，各项互不重叠）。</param>
        /// <param name="iconSize">图标像素尺寸。</param>
        /// <param name="extract">提取委托；注入以便单测替换 Shell 调用，生产传 ShellItemService.GetIconForBackground。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>实际新提取的位图数量。</returns>
        public static async Task<int> PrefetchAsync(
            IReadOnlyList<CachedIcon> icons,
            int iconSize,
            System.Func<string, int, BitmapSource?> extract,
            CancellationToken cancellationToken)
        {
            if (icons == null || icons.Count == 0) return 0;

            // 只挑需要提取的项，避免对已缓存项重复调用 Shell
            var pending = new List<CachedIcon>();
            foreach (var icon in icons)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (icon.IconBitmap != null) continue;
                if (string.IsNullOrEmpty(icon.FilePath)) continue;
                pending.Add(icon);
            }
            if (pending.Count == 0) return 0;

            int done = 0;
            try
            {
                await Task.Run(() =>
                {
                    Parallel.ForEach(pending,
                        new ParallelOptions
                        {
                            MaxDegreeOfParallelism = MaxConcurrency,
                            CancellationToken = cancellationToken
                        },
                        icon =>
                        {
                            if (cancellationToken.IsCancellationRequested) return;
                            try
                            {
                                var bitmap = extract(icon.FilePath!, iconSize);
                                if (bitmap != null) icon.IconBitmap = bitmap;
                                Interlocked.Increment(ref done);
                            }
                            catch (OperationCanceledException) { }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"[IconBitmapPrefetch] 提取失败：{icon.FilePath}，{ex.Message}");
                            }
                        });
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 页面切换 / 弹窗关闭导致的取消是正常路径
            }
            return done;
        }
    }
}
