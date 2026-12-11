using NiceDockCad.Config;

namespace NiceDockCad.Core.Helpers
{
    /// <summary>
    /// 页面结构差分刷新的<b>纯判定逻辑</b>（不碰 WPF 视觉树，便于单测）。
    ///
    /// <para>主界面在「新增 / 删除 / 改属性 / 上移下移页面」时只重建真正变化的页面按钮，
    /// 其余按钮与它们挂着的 IconPage 实例原样保留 —— 否则每加删一个页面，
    /// 所有页面都要重建网格、重新提取图标（用户看到的"其它页面在重载图标"）。</para>
    ///
    /// <para>本类只回答四个问题：元数据在视觉上是否等价、文件夹路径怎么规范化、
    /// 新按钮该插在第几个"已存在的页面按钮"之前、现有顺序是否已经对齐。</para>
    /// </summary>
    public static class PageStructureDiff
    {
        /// <summary>规范化文件夹路径（去空白 + 去末尾分隔符），用于"有没有换文件夹"的判断。</summary>
        public static string NormalizeFolder(string? folderPath)
            => (folderPath ?? string.Empty).Trim().TrimEnd('\\', '/');

        /// <summary>
        /// 旧元数据与新元数据在<b>视觉 / 行为</b>上是否等价。
        /// 等价就复用原按钮（连带它的 IconPage 实例），不等价才重建。
        /// <para>比较三项：标题、按钮图标、关联文件夹 —— 正好是按钮外观与 IconPage 内容的全部输入。</para>
        /// </summary>
        public static bool VisualEquals(PageMeta? oldMeta, PageMeta newMeta)
        {
            if (oldMeta == null || newMeta == null) return false;
            return string.Equals(oldMeta.Title ?? string.Empty, newMeta.Title ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(oldMeta.ButtonIconPath ?? string.Empty, newMeta.ButtonIconPath ?? string.Empty,
                                  StringComparison.OrdinalIgnoreCase)
                && string.Equals(NormalizeFolder(oldMeta.FolderPath), NormalizeFolder(newMeta.FolderPath),
                                  StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 新页面按钮在「当前已存在的页面按钮序列」中的插入下标（0..presentIds.Count）。
        /// <para>规则：插到页面顺序表里"排在它之后、且已经在面板上"的第一个按钮之前；
        /// 后面没有已存在的页面，就追加到末尾（返回 <c>presentIds.Count</c>）。</para>
        /// </summary>
        public static int InsertIndex(IReadOnlyList<string> desiredIds, IReadOnlyList<string> presentIds, string pageId)
        {
            int pos = -1;
            for (int i = 0; i < desiredIds.Count; i++)
            {
                if (string.Equals(desiredIds[i], pageId, StringComparison.Ordinal)) { pos = i; break; }
            }

            if (pos >= 0)
            {
                for (int i = pos + 1; i < desiredIds.Count; i++)
                {
                    int index = IndexOf(presentIds, desiredIds[i]);
                    if (index >= 0) return index;
                }
            }

            return presentIds.Count;
        }

        /// <summary>
        /// 现有页面按钮顺序是否已经符合页面顺序表。
        /// <para>把 desiredIds 过滤成"实际存在于面板上"的子序列后逐一比较：
        /// 顺序一致就完全不动视觉树（避免无谓的 remove/insert 造成 Loaded 重入与闪动）。</para>
        /// </summary>
        public static bool IsOrderAligned(IReadOnlyList<string> presentIds, IReadOnlyList<string> desiredIds)
        {
            if (presentIds.Count == 0) return true;

            var wanted = new List<string>(presentIds.Count);
            foreach (var id in desiredIds)
            {
                if (IndexOf(presentIds, id) >= 0) wanted.Add(id);
            }

            if (wanted.Count != presentIds.Count) return false;   // 有按钮不在顺序表里（异常态），按未对齐处理

            for (int i = 0; i < wanted.Count; i++)
            {
                if (!string.Equals(wanted[i], presentIds[i], StringComparison.Ordinal)) return false;
            }
            return true;
        }

        /// <summary>期望的页面按钮顺序（desiredIds 里实际存在的部分）。</summary>
        public static List<string> ExpectedOrder(IReadOnlyList<string> presentIds, IReadOnlyList<string> desiredIds)
        {
            var wanted = new List<string>(presentIds.Count);
            foreach (var id in desiredIds)
            {
                if (IndexOf(presentIds, id) >= 0) wanted.Add(id);
            }
            return wanted;
        }

        private static int IndexOf(IReadOnlyList<string> ids, string id)
        {
            for (int i = 0; i < ids.Count; i++)
            {
                if (string.Equals(ids[i], id, StringComparison.Ordinal)) return i;
            }
            return -1;
        }
    }
}
