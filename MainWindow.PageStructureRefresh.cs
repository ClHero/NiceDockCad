using NiceDockCad.Config;
using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace NiceDockCad
{
    /// <summary>
    /// MainWindow 分部：页面<b>结构变化</b>（新增 / 删除 / 改属性 / 上移下移）后的<b>差分刷新</b>。
    ///
    /// <para><b>为什么需要单独一条路径</b>：旧实现一律走
    /// <c>RefreshMainContainerSeamlessAsync</c> —— 那是为「皮肤 / 字号 / 缩放 / 横竖排」这类
    /// 影响<b>全部</b>页面的设置准备的，做法是 <c>DisposeAllIconPages</c> + 整块面板重建。
    /// 用它来应付"多一个页面 / 少一个页面"，会让<b>所有</b>页面的 IconPage 实例被销毁：
    /// 下次悬停这些页面时实例已不存在，只能重新读缓存、重建网格、重新预提取图标位图，
    /// 用户看到的就是「明明没动这个页面，它却在重载图标」。</para>
    ///
    /// <para><b>现在的语义</b>：只重建"真正变了"的那一页 ——
    /// 被删除的页面 → 释放按钮与实例；
    /// 标题 / 图标 / 文件夹变了的页面 → 换掉它的按钮（该页重新加载属预期）；
    /// 新增页面 → 插一个按钮；
    /// 其余页面的按钮与 IconPage 实例<b>一个都不碰</b>，它们的图标缓存、滚动位置、已渲染网格全部保留。</para>
    ///
    /// <para><b>缓存不再"全清"</b>：删除页面时由 <c>PageManagerService.DeletePageAsync</c> 按页清理；
    /// 改文件夹时由 <see cref="IconCacheService.ClearPageCache"/> 按页作废。
    /// 只有"整库重置"（设置里的清空缓存）才走 <c>ClearAllCache</c>。</para>
    ///
    /// <para>纯判定逻辑（元数据是否等价、插入下标、顺序是否对齐）在
    /// <see cref="PageStructureDiff"/> 里，有单测覆盖；本分部只负责视觉树操作与收尾。</para>
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// 页面结构变化后的差分刷新。<b>要求 <c>_appConfig.PagesOrder</c> 已是变化后的顺序。</b>
        /// <para>无法差分时（正在全量刷新 / 主容器不是标准面板 / 发生异常）自动退回全量无感刷新，
        /// 保证不会留下半截界面。</para>
        /// </summary>
        private async Task RefreshPageStructureAsync()
        {
            if (_isRefreshing || CurrentContainer.Child is not StackPanel panel)
            {
                // 正在刷新：交给全量刷新排队补跑；容器形态不符：只能整体重建
                await RefreshMainContainerSeamlessAsync();
                return;
            }

            // 尺寸会随页面数变化：锚点必须在尺寸变化前取（与全量刷新同一套逻辑）
            var anchorScreen = _monitorService.GetDecisionScreen(_appConfig, this);
            var edgeAnchor = _positionService.CaptureEdgeAnchor(this, anchorScreen);

            bool fellBack = false;
            _isRefreshing = true;
            try
            {
                var desiredIds = _appConfig.PagesOrder.ToList();
                var desiredSet = new HashSet<string>(desiredIds, StringComparer.Ordinal);
                var itemMargin = MainUiBuilderService.GetItemMargin(_appConfig);

                // ── ① 删除：只释放被删那一页的按钮与 IconPage ──
                var snapshot = CollectPageButtons(panel);
                foreach (var (id, btn) in snapshot.Buttons.ToList())
                {
                    if (desiredSet.Contains(id)) continue;
                    PageButtonDropRegistry.Unregister(btn);
                    panel.Children.Remove(btn);
                    DisposeIconPageFor(id);
                }

                // ── ② 逐页对齐：没变的页面完全不动 ──
                foreach (var id in desiredIds)
                {
                    PageMeta? meta = null;
                    try
                    {
                        meta = await _configService.LoadPageMetaAsync(id);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[PageStructure] 读取页面元数据失败 {id}：{ex.Message}");
                    }
                    if (meta == null) continue;   // 读不到就保持现状，不凭空删按钮

                    snapshot = CollectPageButtons(panel);

                    if (!snapshot.Buttons.TryGetValue(id, out var existing))
                    {
                        // 新增页面：插一个按钮即可，其它页面不受影响
                        var added = await _uiBuilder.BuildPageButtonAsync(meta, _appConfig);
                        if (added == null) continue;
                        panel.Children.Insert(ResolveInsertChildIndex(panel, snapshot, desiredIds, id), added);
                        continue;
                    }

                    var oldMeta = ButtonBuilder.GetPageMeta(existing);
                    if (PageStructureDiff.VisualEquals(oldMeta, meta))
                    {
                        existing.Margin = itemMargin;   // 仅同步间距（横竖排切换时可能变）
                        continue;
                    }

                    // 改属性：只换这一页的按钮。IconPage 必须重建 —— 它在构造时就绑定了 meta（含文件夹）
                    int index = panel.Children.IndexOf(existing);
                    PageButtonDropRegistry.Unregister(existing);
                    panel.Children.RemoveAt(index);
                    DisposeIconPageFor(id);

                    // ★ 只有"文件夹变了"才需要作废这一页的图标数据；只改标题/图标时缓存照用
                    if (!string.Equals(PageStructureDiff.NormalizeFolder(oldMeta?.FolderPath),
                                       PageStructureDiff.NormalizeFolder(meta.FolderPath),
                                       StringComparison.OrdinalIgnoreCase))
                    {
                        _iconCacheService.ClearPageCache(id);
                    }

                    var replaced = await _uiBuilder.BuildPageButtonAsync(meta, _appConfig);
                    if (replaced == null) continue;
                    panel.Children.Insert(Math.Min(index, panel.Children.Count), replaced);
                }

                // ── ③ 顺序对齐（管理页面里的上移 / 下移）：顺序本就一致时不做任何挪动 ──
                SyncPageButtonOrder(panel, desiredIds, itemMargin);

                InvalidateMeasure();
                UpdateLayout();

                // 按就近边缘锚点重新定位，避免贴右 / 贴底的 dock 因尺寸变化向屏内漂移
                _positionService.ReanchorAfterResize(this, edgeAnchor, _appConfig, _monitorService);

                _ = UpdateButtonOffsetsFromUIAsync();
            }
            catch (Exception ex)
            {
                _loggerService.Error("页面结构差分刷新失败，回退全量刷新", ex);
                fellBack = true;
                _isRefreshing = false;      // 先放开锁，否则全量刷新只会记一个 pending
                await RefreshMainContainerSeamlessAsync();
            }
            finally
            {
                if (!fellBack) _isRefreshing = false;
            }
        }

        #region 差分刷新辅助
        /// <summary>面板当前构成：页面按钮（pageId → 按钮）、按视觉顺序的 pageId 列表、Logo、「+」按钮。</summary>
        private sealed record PageButtonSnapshot(
            Dictionary<string, Button> Buttons,
            List<string> OrderedIds,
            UIElement? Logo,
            Button? AddButton);

        /// <summary>扫描面板子元素，把页面按钮（挂了 PageMeta）、Logo（非 Button）与「+」按钮区分开。</summary>
        private static PageButtonSnapshot CollectPageButtons(StackPanel panel)
        {
            var buttons = new Dictionary<string, Button>(StringComparer.Ordinal);
            var ordered = new List<string>();
            UIElement? logo = null;
            Button? addButton = null;

            foreach (UIElement child in panel.Children)
            {
                if (child is not Button btn) { logo ??= child; continue; }

                var meta = ButtonBuilder.GetPageMeta(btn);
                if (meta != null && !string.IsNullOrEmpty(meta.Id))
                {
                    buttons[meta.Id] = btn;
                    ordered.Add(meta.Id);
                }
                else
                {
                    addButton ??= btn;   // 「+」按钮（Tag=AddButton，不挂 PageMeta）
                }
            }

            return new PageButtonSnapshot(buttons, ordered, logo, addButton);
        }

        /// <summary>
        /// 把"新页面按钮应插在第几个页面按钮之前"换算成 <c>panel.Children</c> 的下标。
        /// 插到末尾时落在最后一个页面按钮之后；面板里还没有页面按钮时，跳过 Logo 放到最前。
        /// </summary>
        private static int ResolveInsertChildIndex(
            StackPanel panel, PageButtonSnapshot snapshot, IReadOnlyList<string> desiredIds, string pageId)
        {
            int insertBefore = PageStructureDiff.InsertIndex(desiredIds, snapshot.OrderedIds, pageId);

            if (insertBefore < snapshot.OrderedIds.Count)
            {
                var anchorButton = snapshot.Buttons[snapshot.OrderedIds[insertBefore]];
                return panel.Children.IndexOf(anchorButton);
            }

            // 追加：放到最后一个页面按钮后面；没有页面按钮时放在 Logo 之后
            if (snapshot.OrderedIds.Count > 0)
            {
                var lastButton = snapshot.Buttons[snapshot.OrderedIds[^1]];
                int lastIndex = panel.Children.IndexOf(lastButton);
                if (lastIndex >= 0) return lastIndex + 1;
            }

            return snapshot.Logo != null ? 1 : 0;
        }

        /// <summary>
        /// 把面板子元素排列成「Logo + 按 PagesOrder 的页面按钮 +『+』按钮」。
        /// 顺序一致时直接返回，不做任何 remove/insert（避免无谓的视觉树重挂与 Loaded 重入）。
        /// </summary>
        private static void SyncPageButtonOrder(StackPanel panel, IReadOnlyList<string> desiredIds, Thickness itemMargin)
        {
            var snapshot = CollectPageButtons(panel);
            if (PageStructureDiff.IsOrderAligned(snapshot.OrderedIds, desiredIds)) return;

            var expected = new List<UIElement>();
            if (snapshot.Logo != null) expected.Add(snapshot.Logo);
            foreach (var id in PageStructureDiff.ExpectedOrder(snapshot.OrderedIds, desiredIds))
            {
                var btn = snapshot.Buttons[id];
                btn.Margin = itemMargin;
                expected.Add(btn);
            }
            if (snapshot.AddButton != null) expected.Add(snapshot.AddButton);

            for (int i = 0; i < expected.Count; i++)
            {
                int current = panel.Children.IndexOf(expected[i]);
                if (current < 0 || current == i) continue;
                panel.Children.RemoveAt(current);
                panel.Children.Insert(Math.Min(i, panel.Children.Count), expected[i]);
            }
        }

        /// <summary>释放并移除指定页面的 IconPage 实例（只影响这一页）。</summary>
        private void DisposeIconPageFor(string pageId)
        {
            if (!IconPageRegistry.Shared.TryRemove(pageId, out var page)) return;
            try
            {
                page.CancelCloseDelay();
                page.IsOpen = false;
                page.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PageStructure] 释放 IconPage 失败 {pageId}：{ex.Message}");
            }
        }

        /// <summary>
        /// 从磁盘同步「页面顺序表」到<b>现有</b> <c>_appConfig</c> 实例上。
        /// <para>为什么不直接 <c>_appConfig = await LoadAppConfigAsync()</c>：差分刷新会保留未受影响页面的
        /// IconPage 实例，而这些实例持有当初创建时的 <c>AppConfig</c> 引用；拖拽服务也持有同一引用。
        /// 整对象替换会让它们看住一份"页面表里没有新页面"的旧配置。
        /// 就地同步列表既保证一致性，也不破坏引用。</para>
        /// </summary>
        private async Task SyncPagesOrderFromDiskAsync()
        {
            try
            {
                var fresh = await _configService.LoadAppConfigAsync();
                var order = _appConfig.PagesOrder;
                order.Clear();
                order.AddRange(fresh.PagesOrder);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PageStructure] 同步页面顺序表失败：{ex.Message}");
                _loggerService.Error("同步页面顺序表失败", ex);
            }
        }
        #endregion
    }
}
