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
    /// <para>★ 并发单元必须是 STA，不能用线程池的 MTA 线程：
    ///   .url（Internet 快捷方式，Steam / Epic 生成的游戏捷径就是这种）的图标由 Shell 的
    ///   URL 图标处理程序解析其 IconFile，该处理程序只在 STA 单元正常解析；在 MTA 线程上会
    ///   退化为「通用网页快捷方式」的空白白页图标，且被当作成功结果缓存进 IconBitmap——
    ///   表现为图标页首次打开时这些图标变白，点一次刷新（走 STA 的 UI 线程）又恢复正常。</para>
    /// <para>★ 线程模型（2026-12 优化）：<see cref="MaxConcurrency"/> 个 STA 工作线程<b>常驻</b>，
    ///   首次使用时懒启动，此后靠队列收发任务。
    ///   旧实现是「每批任务 new 最多 4 个 Thread 再 Join」：每打开一个页面就创建/销毁一批线程，
    ///   线程创建有内核对象与栈分配开销，频繁切页时线程数反复抖动，句柄与私有字节也跟着起伏。
    ///   现改为按<b>单个图标</b>粒度投递作业，谁空谁取，天然负载均衡，且不再有线程churn。</para>
    /// </summary>
    public static class IconBitmapPrefetchService
    {
        /// <summary>并行上限：Shell 图标调用偏 IO / 系统缓存，适度并发即可。同时也是常驻 STA 工作线程数。</summary>
        public const int MaxConcurrency = 4;

        /// <summary>作业队列的同步对象：队列本身 + 工作线程的等待/唤醒都用它。</summary>
        private static readonly object Gate = new();

        /// <summary>待执行作业（每个作业只处理一个图标）。</summary>
        private static readonly Queue<Action> Jobs = new();

        /// <summary>常驻工作线程（首次使用时创建，之后一直复用）。</summary>
        private static Thread[]? _workers;

        /// <summary>
        /// 为一批图标预提取位图。已带位图的项直接跳过（内存缓存命中 → 二次打开零成本）。
        /// </summary>
        /// <param name="icons">待提取的图标列表（会被并发写入 IconBitmap，各项互不重叠）。</param>
        /// <param name="iconSize">图标像素尺寸。</param>
        /// <param name="extract">提取委托；注入以便单测替换 Shell 调用，生产传 ShellItemService.GetIconForBackground。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <param name="onProgress">
        /// 进度回调（已完成数, 总数）：**在 STA 工作线程上调用**，调用方自己做线程切换与节流。
        /// 传 null 表示不关心进度（单测 / 后台静默刷新）。
        /// </param>
        /// <returns>实际新提取的位图数量。</returns>
        public static async Task<int> PrefetchAsync(
            IReadOnlyList<CachedIcon> icons,
            int iconSize,
            System.Func<string, int, BitmapSource?> extract,
            CancellationToken cancellationToken,
            Action<int, int>? onProgress = null)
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

            EnsureWorkers();

            int[] done = { 0 };
            // 剩余作业计数：归零即本批完成
            int[] remaining = { pending.Count };
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            foreach (var icon in pending)
            {
                // 注意：闭包捕获的是图标引用本身，不是循环变量，故无需为每个作业复制变量
                Jobs.Enqueue(() =>
                {
                    try
                    {
                        // 已被取消 / 已由别处填好位图：不必再做 Shell 调用（仍要走完计数）
                        if (!cancellationToken.IsCancellationRequested && icon.IconBitmap == null)
                        {
                            var bitmap = extract(icon.FilePath!, iconSize);
                            if (bitmap != null)
                            {
                                icon.IconBitmap = bitmap;
                                Interlocked.Increment(ref done[0]);
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[IconBitmapPrefetch] 提取失败：{icon.FilePath}，{ex.Message}");
                    }
                    finally
                    {
                        int left = Interlocked.Decrement(ref remaining[0]);
                        // 进度用「总数 - 剩余」算，取消/跳过也计入，进度条不会卡在半路
                        if (onProgress != null)
                        {
                            try { onProgress(pending.Count - left, pending.Count); }
                            catch (Exception ex) { Debug.WriteLine($"[IconBitmapPrefetch] 进度回调异常：{ex.Message}"); }
                        }
                        if (left == 0)
                            completion.TrySetResult(true);
                    }
                });
            }

            // 唤醒可能正在等待的工作线程
            lock (Gate) Monitor.PulseAll(Gate);

            await completion.Task.ConfigureAwait(false);
            return done[0];
        }

        /// <summary>
        /// 懒启动常驻 STA 工作线程。线程只创建一次，之后长期复用（进程退出时随进程结束）。
        /// </summary>
        private static void EnsureWorkers()
        {
            lock (Gate)
            {
                if (_workers != null) return;

                var workers = new Thread[MaxConcurrency];
                for (int i = 0; i < workers.Length; i++)
                {
                    var thread = new Thread(WorkerLoop)
                    {
                        IsBackground = true,
                        Name = $"IconPrefetchSTA{i}"
                    };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    workers[i] = thread;
                }
                _workers = workers;
            }
        }

        /// <summary>工作线程主循环：从队列取一个图标作业执行，队列空则等待。</summary>
        private static void WorkerLoop()
        {
            while (true)
            {
                Action job;
                lock (Gate)
                {
                    while (Jobs.Count == 0) Monitor.Wait(Gate);
                    job = Jobs.Dequeue();
                }

                try
                {
                    job();
                }
                catch (Exception ex)
                {
                    // 作业内部已各自兜住异常，这里只防极端情况把工作线程打死
                    Debug.WriteLine($"[IconBitmapPrefetch] 工作线程异常：{ex.Message}");
                }
            }
        }
    }
}
