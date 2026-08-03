using System.Collections.Generic;

namespace NiceDockCad.Config
{
    /// <summary>
    /// 布局缓存：预计算尺寸与按钮相对偏移，规避WPF布局时序问题
    /// </summary>
    public class LayoutCache
    {
        public int Version { get; set; } = 1;

        /// <summary>
        /// Key: pageId
        /// </summary>
        public Dictionary<string, PageLayoutCache> Pages { get; set; } = new();
    }

    public class PageLayoutCache
    {
        /// <summary>
        /// IconPage 预计算宽度（DIP）
        /// </summary>
        public double Width { get; set; }

        /// <summary>
        /// IconPage 预计算高度（DIP）
        /// </summary>
        public double Height { get; set; }

        /// <summary>
        /// 页面按钮相对于主窗口内容区域左上角的 X 偏移（DIP）
        /// </summary>
        public double ButtonOffsetX { get; set; }

        /// <summary>
        /// 页面按钮相对于主窗口内容区域左上角的 Y 偏移（DIP）
        /// </summary>
        public double ButtonOffsetY { get; set; }

        /// <summary>
        /// 是否为运行时实际测量值（true=准确，false=估算值）
        /// </summary>
        public bool IsMeasured { get; set; }
    }
}
