using System;
using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// IconPage 弹窗的布局度量 —— 网格规格与弹窗尺寸公式的<b>唯一</b>来源。
    /// <para>
    /// 供 <c>UI/IconPage</c>（实际渲染）与 <see cref="LayoutCacheService"/>（后台预计算）共用。
    /// 此前两边各写一份常量与公式，且 <c>LayoutCacheService</c> 那份把行数写死、
    /// 忽略了 iconCount 参数，一旦任一侧调整网格规格就会静默分叉。
    /// </para>
    /// </summary>
    public static class IconPageMetrics
    {
        /// <summary>固定网格列数</summary>
        public const int GridColumns = 6;

        /// <summary>
        /// 固定网格行数。滚动区恒定容纳 6 行，图标超出 6×6 时在区内滚动，
        /// 因此<b>弹窗高度与图标总数无关</b>——不要试图按 iconCount 推算高度。
        /// </summary>
        public const int GridRows = 6;

        /// <summary>单个图标格子的基准边长（DIP，未缩放）</summary>
        public const int ItemBaseSize = 80;

        /// <summary>顶部标题区高度（DIP）</summary>
        public const int HeaderAreaHeight = 34;

        /// <summary>弹窗根容器四周内边距（DIP）</summary>
        public const int RootPadding = 20;

        #region 图标瓦片视觉度量（L1 留白 + L2 底板）
        /// <summary>图标源/绘制基准边长（DIP，未缩放）。与原 IconPage.DefaultIconSize 一致。</summary>
        public const int IconSourceSize = 32;

        /// <summary>
        /// 图标绘制尺寸占图标源尺寸的比例。图标在固定底板内居中绘制，
        /// 不再顶满边框 —— 让不同来源、不同留白习惯的 Shell 图标获得一致的外轮廓。
        /// </summary>
        public const double IconRenderRatio = 0.75;

        /// <summary>图标底板圆角（DIP，未缩放）</summary>
        public const double IconTileRadius = 8;

        /// <summary>图标底板内边距（DIP，未缩放）。与 IconRenderRatio 共同决定图标四周留白。</summary>
        public const double IconTilePadding = 2;

        /// <summary>
        /// 图标底板高度（DIP）= 图标显示尺寸 + 上下内边距 + 上下 1px 边框。
        /// 渲染与将来的预计算共用，避免两处各写一份。
        /// </summary>
        public static double IconTileHeight(double scale)
            => IconRenderSize(scale) + 2 * IconTilePadding * ResolveDouble(scale) + 2;

        /// <summary>图标绘制边长（DIP，已缩放）。</summary>
        public static double IconRenderSize(double scale)
            => IconSourceSize * ResolveDouble(scale) * IconRenderRatio;

        /// <summary>图标在按钮内的顶部留白（DIP），使图标+标签整体垂直居中。</summary>
        public static double IconTopMargin(double itemSize, double scale, double labelHeight)
            => Math.Max(0, (itemSize - 10 - IconTileHeight(scale) - 2 - labelHeight) / 2 - 1);

        #region 冷加载分批渲染
        /// <summary>
        /// 冷加载渲染时每批添加的图标数。每批之间同步泵一次 UI 消息，
        /// 让页面切换点击能即时处理，避免"等全部图标渲染完才能切换"的卡顿。
        /// 纯常量，供单测锁定批大小在合理区间。
        /// </summary>
        public const int ColdRenderBatchSize = GridColumns;
        #endregion

        #region 图标错峰入场动画
        /// <summary>
        /// 图标入场：单个图标淡入+上浮时长（秒）。
        /// <para>★ 2026-12 削峰：原 0.26 s 时，18 ms 错峰意味着任一时刻有 14~15 个图标同时变，
        /// 每帧几乎整页重绘，打开页面出现 1~2 秒的 CPU 尖峰。缩到 0.13 s 后并发峰值降到 6，
        /// 而"错峰总量"（最后一项的结束时间）仍是 0.77 s 左右，观感节奏不变。</para>
        /// </summary>
        public const double EntranceItemSeconds = 0.13;

        /// <summary>
        /// 图标入场：相邻网格序号之间的错峰间隔（秒）。
        /// <para>与 <see cref="EntranceItemSeconds"/> 的比值决定了并发峰值，见 <see cref="EntranceConcurrentPeak"/>。</para>
        /// </summary>
        public const double EntranceStaggerSeconds = 0.022;

        /// <summary>
        /// 允许同时在跑的入场动画数量上限。改上面两个常量时必须重新核对
        /// <see cref="EntranceConcurrentPeak"/>（单测会锁定）。
        /// </summary>
        public const int EntranceMaxConcurrent = 6;

        /// <summary>
        /// 任一时刻同时在跑的入场动画数量（峰值）= ⌊时长 / 错峰⌋ + 1。
        /// 纯派生值，供单测守住"打开页面不要全页同时重绘"这条性能红线。
        /// </summary>
        public static int EntranceConcurrentPeak
            => (int)Math.Floor(EntranceItemSeconds / EntranceStaggerSeconds) + 1;

        /// <summary>图标入场：上浮起点相对最终位置的偏移（DIP，从下方浮入）。</summary>
        public const double EntranceRiseDip = 10;

        /// <summary>
        /// 第 order 个图标的入场延迟（秒）。负序号按 0 处理。
        /// 纯函数，供单测锁定错峰规则。
        /// </summary>
        public static double EntranceDelay(int order)
            => (order > 0 ? order : 0) * EntranceStaggerSeconds;

        /// <summary>被剪切图标的常驻透明度（虚化，但仍可见）。</summary>
        public const double CutOpacity = 0.4;

        /// <summary>
        /// 入场动画结束后的目标透明度。纯函数：正常 1.0、剪切态 0.4。
        /// 入场前按钮本地值会被压到 0，所以目标值不能从当前 Opacity 读取。
        /// </summary>
        public static double EntranceTargetOpacity(bool cut) => cut ? CutOpacity : 1.0;
        #endregion

        #region 选中态按钮高度地板
        /// <summary>
        /// 图标按钮的固定高度（DIP）= 格子尺寸 - 10。悬停、普通、以及名称≤两行的选中态
        /// 都使用这一高度，保证各状态的外框尺寸一致。
        /// </summary>
        public static double IconButtonFloorHeight(double itemSize)
            => itemSize - 10;

        /// <summary>
        /// 选中态自适应高度：内容（图标 + 完整名称）高度不超过地板时取地板，
        /// 超过时才按内容增高。名称「太长」以<b>渲染高度</b>为准，与字符数无关。
        /// </summary>
        public static double SelectedButtonHeight(double contentHeight, double itemSize)
            => Math.Max(IconButtonFloorHeight(itemSize), contentHeight);
        #endregion

        private static double ResolveDouble(double scale)
            => scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale) ? 1.0 : scale;
        #endregion

        /// <summary>
        /// 解析有效的图标缩放比例：配置值非法（≤0 / NaN / Infinity）时回退 1.0。
        /// 渲染与预计算都必须经此取缩放，否则非法配置下两处会算出不同尺寸。
        /// </summary>
        public static double ResolveScale(AppConfig config)
            => config.IconScale <= 0 || double.IsNaN(config.IconScale) || double.IsInfinity(config.IconScale)
                ? 1.0
                : config.IconScale;

        /// <summary>
        /// 把「按钮经 ScaleTransform 之后的视觉左上角」还原为「未变形的布局左上角」（DIP）。
        /// <para>★ 页面按钮 hover 放大以底边为锚点（RenderTransformOrigin=(0.5, 1.0)），
        /// <c>PointToScreen(0,0)</c> 返回的左上角会随 scale 漂移：scale=1.0 时不动，
        /// scale=1.15 时顶边上移 <c>height×(s-1)</c>。弹窗若在动画前后各定位一次，
        /// 两次读到不同锚点，就会在显示后再跳一下。定位链路统一用本函数扣除该偏移，
        /// 使锚点恒等于布局位置 —— 放大只改变按钮视觉，不改变弹窗落点。</para>
        /// <para>纯几何，不碰 UI；所有参数均为 DIP / 无量纲比例，供单测覆盖。</para>
        /// </summary>
        /// <param name="transformedLeft">变换后左上角 X（已换算为 DIP）</param>
        /// <param name="transformedTop">变换后左上角 Y（已换算为 DIP）</param>
        /// <param name="width">按钮布局宽度（ActualWidth，不受 RenderTransform 影响）</param>
        /// <param name="height">按钮布局高度</param>
        /// <param name="scaleX">当前 X 缩放；非法值回退 1.0（等价于无缩放）</param>
        /// <param name="scaleY">当前 Y 缩放</param>
        /// <param name="originX">缩放锚点 X 比例（0..1）</param>
        /// <param name="originY">缩放锚点 Y 比例</param>
        public static (double Left, double Top) LayoutOriginFromTransformedTopLeft(
            double transformedLeft, double transformedTop,
            double width, double height,
            double scaleX, double scaleY,
            double originX, double originY)
        {
            // ScaleTransform 作用于本地点 p：p' = origin + (p - origin) × s。
            // 取 p=(0,0)：p' = origin × (1 - s)，即视觉左上角相对布局左上角的偏移。
            // 反解布局左上角：layout = visual - origin × (1 - s) = visual + origin × (s - 1)。
            double sx = ResolveDouble(scaleX);
            double sy = ResolveDouble(scaleY);
            double ox = Math.Clamp(originX, 0, 1);
            double oy = Math.Clamp(originY, 0, 1);
            return (
                transformedLeft + ox * width * (sx - 1.0),
                transformedTop + oy * height * (sy - 1.0)
            );
        }

        /// <summary>
        /// 物理像素 → DIP（WPF 逻辑像素）。
        /// <para>
        /// ★ 弹窗定位链路的<b>唯一</b>换算入口：<c>Visual.PointToScreen</c> 返回物理像素，
        /// 而按钮尺寸 / 弹窗尺寸 / 工作区 / Popup.Offset 全部是 DIP。
        /// 统一在这里换算，杜绝「物理 + DIP」混用（旧实现在 125%/150% 缩放下会偏移越界）。
        /// 缩放非法时退化为原值，保证定位仍可用。
        /// </para>
        /// </summary>
        public static double PhysicalToDip(double physical, double scale)
            => scale > 0 && !double.IsNaN(scale) && !double.IsInfinity(scale)
                ? physical / scale
                : physical;

        /// <summary>
        /// 判断屏幕坐标（均为 DIP）是否落在「弹窗 ↔ 页面按钮」之间的<b>真空带</b>内。
        /// <para>★ 只认两矩形之间那条 gap 窄带，不含弹窗本体、不含按钮本体，也不含整排按钮条：
        /// 弹窗与按钮本身已由 _popupHasMouse / _targetButton.IsMouseOver 覆盖。
        /// 若按完整包围盒判定，鼠标从按钮 A 横向划到按钮 B 时仍算「正在走向弹窗」，
        /// A 迟迟不关、B 又打开，就会叠出多层 IconPage。</para>
        /// <para>方向由两矩形相对位置自动推断，覆盖 Top / Bottom / Left / Right 四种摆放。
        /// 纯数值几何，不碰 UI / Win32，供单测覆盖；调用方负责把物理像素换算成 DIP。</para>
        /// </summary>
        /// <param name="margin">额外容差（DIP），吸收圆角与边界抖动</param>
        public static bool IsInTransitZone(
            double popupLeft, double popupTop, double popupRight, double popupBottom,
            double buttonLeft, double buttonTop, double buttonRight, double buttonBottom,
            double cursorX, double cursorY, double margin)
        {
            double minX = Math.Min(popupLeft, buttonLeft) - margin;
            double maxX = Math.Max(popupRight, buttonRight) + margin;
            double minY = Math.Min(popupTop, buttonTop) - margin;
            double maxY = Math.Max(popupBottom, buttonBottom) + margin;

            double gapLeft, gapTop, gapRight, gapBottom;
            if (buttonTop >= popupBottom)            // 弹窗在上、按钮在下（Top 摆放）
            {
                gapLeft = minX; gapRight = maxX;
                gapTop = popupBottom - margin; gapBottom = buttonTop + margin;
            }
            else if (popupTop >= buttonBottom)       // 按钮在上、弹窗在下（Bottom 摆放）
            {
                gapLeft = minX; gapRight = maxX;
                gapTop = buttonBottom - margin; gapBottom = popupTop + margin;
            }
            else if (buttonLeft >= popupRight)       // 弹窗在左、按钮在右（Left 摆放）
            {
                gapTop = minY; gapBottom = maxY;
                gapLeft = popupRight - margin; gapRight = buttonLeft + margin;
            }
            else if (popupLeft >= buttonRight)       // 按钮在左、弹窗在右（Right 摆放）
            {
                gapTop = minY; gapBottom = maxY;
                gapLeft = buttonRight - margin; gapRight = popupLeft + margin;
            }
            else
            {
                // 两矩形已贴住 / 重叠：没有真空带，不需要宽限。
                return false;
            }

            return cursorX >= gapLeft && cursorX <= gapRight
                && cursorY >= gapTop && cursorY <= gapBottom;
        }

        /// <summary>
        /// 选中按钮自适应加高后，ScrollViewer 需要的<b>视口高度</b>（DIP）。
        /// <para>★ buttonTop / buttonHeight 处于「内容绝对坐标」（Canvas.GetTop），
        /// 而视口顶部对应 verticalOffset。旧实现直接用 top+height 当视口高度，
        /// 行号越大算得越大：第 7 行图标会把 6 行视口撑到 7 行以上，
        /// ScrollViewer 随即把 VerticalOffset 夹到 0 —— 表现为点/右击靠后图标时弹回顶部。</para>
        /// <para>纯数值几何，供单测覆盖；所有参数均为 DIP。</para>
        /// </summary>
        public static double RequiredViewportHeight(
            double buttonTop, double buttonHeight, double verticalOffset, double margin)
            => Math.Max(0, buttonTop + buttonHeight - verticalOffset) + margin;

        /// <summary>
        /// ScrollViewer 在 ExtentHeight / ViewportHeight 变化后对 VerticalOffset 的夹取结果（DIP）。
        /// 视口被撑大时 maxOffset 变小，原有滚动位置会被强制丢弃；纯函数，用于回归验证。
        /// </summary>
        public static double ClampVerticalOffset(double offset, double extentHeight, double viewportHeight)
            => Math.Clamp(offset, 0, Math.Max(0, extentHeight - viewportHeight));

        /// <summary>
        /// 选中按钮加高后可安全采用的 <c>ScrollViewer.Height</c>（DIP）。
        /// <para>★ 缺陷根因：<see cref="RequiredViewportHeight"/> 只算「在当前 offset 下完整容纳按钮需要多高」，
        /// 但把这个值直接赋给 <c>ScrollViewer.Height</c> 会同时缩小可滚动范围
        /// <c>ScrollableHeight = ExtentHeight - ViewportHeight</c>。当所需高度超过
        /// <c>ExtentHeight - offset</c> 时，WPF 立即把 <c>VerticalOffset</c> 夹到更小的值 ——
        /// 表现为「&gt;36 个图标、向下滚动一行后，点显示首行 / 倒数第二行图标，页面跳回真实首行」，
        /// 被点击的图标凭空挪了一行。</para>
        /// <para>已滚动（<paramref name="verticalOffset"/> &gt; 0）时，视口高度上限锁在
        /// <c>ExtentHeight - verticalOffset</c>（且不低于原始视口高度），使夹取后的 offset 恒等于原值；
        /// 未滚动（offset=0）时沿用原有撑高行为，短页面 / 顶部图标的布局与长名显示不受影响。</para>
        /// <para>纯数值几何，供单测覆盖；所有参数均为 DIP。</para>
        /// </summary>
        public static double SafeViewportHeightForSelectedButton(
            double buttonTop, double buttonHeight, double verticalOffset,
            double baseViewportHeight, double extentHeight, double margin)
        {
            double needed = RequiredViewportHeight(buttonTop, buttonHeight, verticalOffset, margin);
            if (verticalOffset <= 0) return needed;
            double maxPreservingHeight = Math.Max(baseViewportHeight, extentHeight - verticalOffset);
            return Math.Min(needed, maxPreservingHeight);
        }

        /// <summary>
        /// 「整理」的槽位规则：按 columns 列从左到右、从上到下紧凑排列 count 个图标。
        /// 返回每个索引对应的 (Row, Column)；纯数值，供单测覆盖。
        /// </summary>
        public static (int Row, int Column)[] CompactLayout(int count, int columns)
        {
            if (count <= 0 || columns <= 0) return Array.Empty<(int, int)>();
            var slots = new (int Row, int Column)[count];
            for (int i = 0; i < count; i++)
                slots[i] = (i / columns, i % columns);
            return slots;
        }

        /// <summary>
        /// 由重命名编辑框的输入推导「提交给文件系统的完整文件名」与「按钮标签显示名」。
        /// <para>hideExtension（.lnk / .exe）：编辑框只改主名，提交时补回原后缀以保证文件类型不变；
        /// 用户若把后缀又敲了一遍，只保留一次。其它类型：输入即所得（带不带后缀由用户决定）。</para>
        /// <para>纯字符串规则，不碰磁盘 / COM，供单测覆盖。</para>
        /// </summary>
        /// <summary>
        /// 根据图标当前显示名判断「系统是否隐藏了扩展名」：.lnk/.url/.exe 等 Shell 显示名不含后缀，
        /// 重命名时必须只改主名并自动补回后缀；.txt/.webp 等显示名带后缀，用户可自行决定后缀。
        /// </summary>
        public static bool IsExtensionHidden(string? displayName, string? originalExtension)
        {
            if (string.IsNullOrEmpty(originalExtension)) return false;
            if (string.IsNullOrEmpty(displayName)) return true;
            return !displayName.EndsWith(originalExtension, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 重命名时是否隐藏并保护原后缀：Shell 标签已隐藏后缀的类型，以及 .lnk/.url/.exe 这三种
        /// 始终保护（避免用户全选输入时把快捷方式 / 网址文件变成无后缀普通文件）。
        /// </summary>
        public static bool ShouldHideRenameExtension(string? displayName, string? originalExtension)
        {
            if (string.IsNullOrEmpty(originalExtension)) return false;
            if (originalExtension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                || originalExtension.Equals(".url", StringComparison.OrdinalIgnoreCase)
                || originalExtension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                return true;
            return IsExtensionHidden(displayName, originalExtension);
        }

        public static (string FileName, string DisplayName) BuildRenameName(
            string rawInput, string originalExtension, bool hideExtension)
        {
            string input = (rawInput ?? string.Empty).Trim();
            string ext = originalExtension ?? string.Empty;
            if (hideExtension)
            {
                if (ext.Length > 0 && input.Length > ext.Length
                    && input.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                    input = input.Substring(0, input.Length - ext.Length);
                return (input + ext, input);
            }
            return (input, input);
        }

        /// <summary>
        /// 页面切换动画的降级判定：只有「同方向 + 同工作区 + 位移在合理范围内」才做滑动，
        /// 否则降级为淡入淡出。
        /// <para>★ 方向翻转（Top↔Bottom / Left↔Right）时滑动会横穿主界面，跨屏时更会出现
        /// 弹窗从另一块屏幕飞入的假象，这两种都必须降级。纯数值规则，供单测覆盖。</para>
        /// </summary>
        /// <param name="oldPlacement">旧页最终弹出方向（含智能翻转，按 PlacementMode 的 int 值）</param>
        /// <param name="newPlacement">新页最终弹出方向</param>
        /// <param name="sameWorkArea">两页是否位于同一屏幕工作区</param>
        /// <param name="distance">两页左上角之间的屏幕距离（DIP）</param>
        /// <param name="maxDistance">允许滑动的最大距离（DIP，≤0 视为禁用）</param>
        public static bool CanSlideBetween(
            int oldPlacement, int newPlacement, bool sameWorkArea,
            double distance, double maxDistance)
            => oldPlacement >= 0 && oldPlacement == newPlacement && sameWorkArea
               && maxDistance > 0 && distance > 0 && distance <= maxDistance
               && !double.IsNaN(distance);

        /// <summary>
        /// 滑动起点（DIP）：让新页从「旧页的中心」长出来。
        /// <para>两页可能因可用空间不同而尺寸不同（ApplySizeConstraints 会收缩视口），
        /// 直接沿用旧页左上角会让框架偏斜；按尺寸差居中对齐，观感才像同一个框架在移动。</para>
        /// </summary>
        public static (double Left, double Top) SlideStartOffset(
            double oldLeft, double oldTop, double oldWidth, double oldHeight,
            double newWidth, double newHeight)
            => (oldLeft + (oldWidth - newWidth) / 2,
                oldTop + (oldHeight - newHeight) / 2);

        /// <summary>
        /// 摘除过渡动画时应写回的 <c>RootBorder.Opacity</c> 本地值。
        /// <para>★ 旧页淡出收尾必须保持 0：动画值虽已是 0，但一旦摘除动画，DP 会回落到
        /// 本地值；若本地值是 1.0，淡完的旧页会在窗口隐藏前瞬间「点亮」一下再消失。
        /// 其余路径（新页收尾 / 中止 / 下次打开）恢复为 1.0。</para>
        /// </summary>
        /// <param name="keepTransparent">是否为「淡出结束、即将隐藏窗口」的收尾</param>
        public static double TransitionEndOpacity(bool keepTransparent)
            => keepTransparent ? 0.0 : 1.0;

        /// <summary>
        /// 新页过渡的起始不透明度（单框架方案）。
        /// <para>滑入路径恒为 <b>1.0</b>：旧页已在新页起滑的同一帧隐藏，任何半透明起点都会
        /// 透出桌面背景，看起来像「框架闪了一下」。降级路径（方向翻转 / 跨屏 / 超距）
        /// 没有位移可做，只能 0→1 纯淡入。</para>
        /// </summary>
        public static double TransitionStartOpacity(bool slide)
            => slide ? 1.0 : 0.0;

        /// <summary>
        /// 按当前缩放计算 IconPage 弹窗尺寸（DIP）。
        /// </summary>
        /// <param name="config">应用配置（仅取 <see cref="AppConfig.IconScale"/>）</param>
        /// <param name="scrollBarWidth">
        /// 垂直滚动条宽度。传 <c>SystemParameters.VerticalScrollBarWidth</c> 以与真实渲染一致；
        /// 不要在调用处另填近似常量，否则预计算与实际渲染会产生偏差。
        /// </param>
        public static (double Width, double Height) Calculate(AppConfig config, double scrollBarWidth)
        {
            double itemSize = ItemBaseSize * ResolveScale(config);

            double width = RootPadding * 2 + GridColumns * itemSize + scrollBarWidth;
            double height = RootPadding * 2 + HeaderAreaHeight + GridRows * itemSize;

            return (width, height);
        }
    }
}
