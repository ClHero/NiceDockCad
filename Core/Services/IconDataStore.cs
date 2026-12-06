using NiceDockCad.Config;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 页面图标数据的内存存储（按 pageId 索引 <see cref="CachedIcon"/> 列表）。
    /// <para>
    /// 收敛目的：此前 <c>UI/IconPage</c> 与 <c>ButtonBuilder</c> 共 24 处直接读写静态
    /// <see cref="IconCacheManager.IconData"/>，UI 层与全局可变状态紧耦合，
    /// 且已出现“取出的 list 与缓存中的引用不一致”的问题。现统一经本服务访问，
    /// 后续接入 DI 时只需替换本类实例，无需改动调用方。
    /// </para>
    /// <para>
    /// 当前底层仍复用 <see cref="IconCacheManager.IconData"/>，保持单一数据源、行为完全不变。
    /// </para>
    /// </summary>
    public class IconDataStore
    {
        /// <summary>
        /// 过渡期共享实例：供静态上下文（如 <c>ButtonBuilder</c>）使用。
        /// 底层容器是同一份静态字典，因此与任何实例互通，不会造成数据分裂。
        /// </summary>
        public static IconDataStore Shared { get; } = new();

        private readonly ConcurrentDictionary<string, List<CachedIcon>> _data = IconCacheManager.IconData;

        /// <summary>尝试取得指定页面的图标列表</summary>
        public bool TryGetValue(string pageId, [MaybeNullWhen(false)] out List<CachedIcon> icons)
            => _data.TryGetValue(pageId, out icons);

        /// <summary>
        /// 读写指定页面的图标列表。读取不存在的键时<b>自动登记</b>空列表：
        /// 旧实现返回一个临时 List，调用方 Add 之后数据会静默丢失。
        /// setter 写 null 等同于移除语义，请勿如此调用。
        /// </summary>
        public List<CachedIcon> this[string pageId]
        {
            get => _data.GetOrAdd(pageId, _ => new List<CachedIcon>());
            set => _data[pageId] = value;
        }

        /// <summary>移除指定页面的图标列表</summary>
        public bool TryRemove(string pageId, [MaybeNullWhen(false)] out List<CachedIcon> icons)
            => _data.TryRemove(pageId, out icons);
    }
}
