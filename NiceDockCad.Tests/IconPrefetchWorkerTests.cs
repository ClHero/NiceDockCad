using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace NiceDockCad.Tests
{
    /// <summary>
    /// 图标预提取的线程模型回归。
    ///
    /// <para>★ 背景：`.url`（Steam / Epic 的游戏捷径）图标只在 <b>STA</b> 单元解析正常，
    /// MTA 线程会取到通用空白网页图标 —— 这是"图标页首次打开变白、点刷新又正常"的根因。
    /// 因此预提取必须永远在 STA 上跑。</para>
    ///
    /// <para>★ 2026-12 优化：工作线程从"每批 new 4 个 Thread 再 Join"改为<b>常驻队列</b>。
    /// 判据有两条：一是仍然全 STA；二是多次调用后线程数不再增长（复用而非重建）。</para>
    /// </summary>
    public class IconPrefetchWorkerTests
    {
        /// <summary>1×1 的冻结位图，模拟"已提取好的图标"。</summary>
        private static BitmapSource FrozenPixel()
        {
            var bmp = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
            bmp.Freeze();
            return bmp;
        }

        private static CachedIcon MakeIcon(string path) => new() { Name = path, FilePath = path, ExePath = path };

        [Fact]
        public async Task Prefetch_RunsOnStaThreads()
        {
            var icons = Enumerable.Range(0, 12).Select(i => MakeIcon($@"C:\fake\icon{i}.lnk")).ToList();
            var apartments = new List<ApartmentState>();
            var gate = new object();

            int done = await IconBitmapPrefetchService.PrefetchAsync(
                icons, 48,
                (path, size) =>
                {
                    lock (gate) apartments.Add(Thread.CurrentThread.GetApartmentState());
                    return FrozenPixel();
                },
                CancellationToken.None);

            Assert.Equal(12, done);
            Assert.All(icons, icon => Assert.NotNull(icon.IconBitmap));
            Assert.NotEmpty(apartments);
            // 一条都不能是 MTA，否则 .url 图标会退回空白白页
            Assert.All(apartments, state => Assert.Equal(ApartmentState.STA, state));
        }

        [Fact]
        public async Task Prefetch_ReusesWorkerThreads()
        {
            var threads = new HashSet<int>();
            var gate = new object();

            for (int round = 0; round < 3; round++)
            {
                var icons = Enumerable.Range(0, 8).Select(i => MakeIcon($@"C:\fake\r{round}_{i}.lnk")).ToList();
                await IconBitmapPrefetchService.PrefetchAsync(
                    icons, 48,
                    (path, size) =>
                    {
                        lock (gate) threads.Add(Environment.CurrentManagedThreadId);
                        // 稍作停留，让并发真的落到多个工作线程上
                        Thread.Sleep(5);
                        return FrozenPixel();
                    },
                    CancellationToken.None);
            }

            // 三轮共 24 个作业，线程复用后实际用到的线程数不应超过并发上限
            Assert.InRange(threads.Count, 1, IconBitmapPrefetchService.MaxConcurrency);
        }

        [Fact]
        public async Task Prefetch_SkipsIconsThatAlreadyHaveBitmap()
        {
            var cached = FrozenPixel();
            var icons = new List<CachedIcon>
            {
                new() { Name = "a", FilePath = @"C:\fake\a.lnk", IconBitmap = cached },
                MakeIcon(@"C:\fake\b.lnk")
            };

            int extracted = 0;
            int done = await IconBitmapPrefetchService.PrefetchAsync(
                icons, 48,
                (path, size) => { Interlocked.Increment(ref extracted); return FrozenPixel(); },
                CancellationToken.None);

            Assert.Equal(1, done);
            Assert.Equal(1, extracted);
            Assert.Same(cached, icons[0].IconBitmap);
        }

        [Fact]
        public async Task Prefetch_Cancelled_DoesNotExtract()
        {
            var icons = Enumerable.Range(0, 5).Select(i => MakeIcon($@"C:\fake\c{i}.lnk")).ToList();
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            int extracted = 0;
            int done = await IconBitmapPrefetchService.PrefetchAsync(
                icons, 48,
                (path, size) => { Interlocked.Increment(ref extracted); return FrozenPixel(); },
                cts.Token);

            Assert.Equal(0, done);
            Assert.Equal(0, extracted);
            Assert.All(icons, icon => Assert.Null(icon.IconBitmap));
        }

        [Fact]
        public async Task Prefetch_EmptyInput_IsNoOp()
        {
            Assert.Equal(0, await IconBitmapPrefetchService.PrefetchAsync(
                Array.Empty<CachedIcon>(), 48, (p, s) => FrozenPixel(), CancellationToken.None));
        }

        [Fact]
        public async Task Prefetch_ExtractThrows_DoesNotHangOrThrow()
        {
            var icons = new List<CachedIcon> { MakeIcon(@"C:\fake\x.lnk"), MakeIcon(@"C:\fake\y.lnk") };

            int done = await IconBitmapPrefetchService.PrefetchAsync(
                icons, 48,
                (path, size) =>
                {
                    if (path.EndsWith("x.lnk", StringComparison.Ordinal)) throw new InvalidOperationException("模拟 Shell 失败");
                    return FrozenPixel();
                },
                CancellationToken.None);

            // 单个图标失败不能拖垮整批：成功的照常写入，失败的留空由渲染阶段兜底
            Assert.Equal(1, done);
        }
    }

    /// <summary>页面按钮图标的解码尺寸策略（纯函数）。</summary>
    public class IconDecodeWidthTests
    {
        [Theory]
        [InlineData(43, 129)]    // 60px 按钮 → 图标 ≈43 DIP → 3 倍
        [InlineData(29, 87)]     // 40px 档
        [InlineData(10, 48)]     // 下限夹到 48，避免小图标被解糊
        [InlineData(200, 384)]   // 上限夹到 384，避免异常参数把内存放大
        [InlineData(0, 48)]
        [InlineData(-5, 48)]
        [InlineData(double.NaN, 48)]
        public void GetButtonIconDecodeWidth_ClampsAndScales(double renderSize, int expected)
            => Assert.Equal(expected, IconHelper.GetButtonIconDecodeWidth(renderSize));
    }
}
