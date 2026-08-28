using NiceDockCad.Config;
using NiceDockCad.UI;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// IconPage 弹窗实例的注册表（按 pageId 索引存活的 <see cref="IconPage"/>）。
    /// <para>
    /// 与 <see cref="IconDataStore"/>（图标<b>数据</b>）相互独立：这里管理的是弹窗<b>实例生命周期</b>。
    /// 收敛目的同 IconDataStore —— UI/业务层不再直接读写静态
    /// <c>IconCacheManager.PageInstances</c>，后续接 DI 只需替换本类实例。
    /// </para>
    /// <para>当前底层仍复用 <see cref="IconCacheManager.PageInstances"/>，单一数据源、行为不变。</para>
    /// </summary>
    public class IconPageRegistry
    {
        /// <summary>过渡期共享实例：供静态上下文（如 <c>ButtonBuilder</c>）使用</summary>
        public static IconPageRegistry Shared { get; } = new();

        private readonly ConcurrentDictionary<string, IconPage> _pages = IconCacheManager.PageInstances;

        /// <summary>尝试获取指定页面的弹窗实例</summary>
        public bool TryGetValue(string pageId, [MaybeNullWhen(false)] out IconPage page)
            => _pages.TryGetValue(pageId, out page);

        /// <summary>写入（登记/替换）指定页面的弹窗实例</summary>
        public void Set(string pageId, IconPage page) => _pages[pageId] = page;

        /// <summary>移除指定页面的弹窗实例（不移除自身生命周期，请调用方先 Dispose）</summary>
        public bool TryRemove(string pageId, [MaybeNullWhen(false)] out IconPage page)
            => _pages.TryRemove(pageId, out page);

        /// <summary>当前登记的全部弹窗实例（快照语义请自行 ToList）</summary>
        public IEnumerable<IconPage> Values => _pages.Values;

        /// <summary>清空全部登记（退出/全量刷新前由主窗口调用，调用方负责先 Dispose 实例）</summary>
        public void Clear() => _pages.Clear();
    }
}
