using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 页面按钮拖放目标注册表（静态全局）。
    ///
    /// 职责：
    /// 1. 注册/注销页面按钮及其屏幕矩形和拖放回调
    /// 2. 根据屏幕坐标命中检测：鼠标是否在某页面按钮上
    /// 3. 管理拖拽悬停高亮状态
    ///
    /// 使用场景：
    /// - 用户从桌面/资源管理器拖文件到页面按钮 → Drop 事件添加图标到该页面
    /// - 用户从 IconPage 内拖拽图标到其他页面按钮 → 跨页面移动图标
    /// </summary>
    public static class PageButtonDropRegistry
    {
        private sealed class Entry
        {
            public Button Button = null!;
            public string PageId = null!;
            /// <summary>文件拖入回调：收到文件路径列表</summary>
            public Action<string[]>? OnFilesDropped;
            /// <summary>原始背景画刷（用于高亮恢复）</summary>
            public Brush? OriginalBg;
            /// <summary>原始边框画刷</summary>
            public Brush? OriginalBorder;
            /// <summary>原始边框厚度</summary>
            public Thickness OriginalBorderThickness;
            /// <summary>原始 RenderTransform（用于缩放恢复）</summary>
            public Transform? OriginalRenderTransform;
            /// <summary>原始 RenderTransformOrigin</summary>
            public Point OriginalRenderTransformOrigin;
        }

        private static readonly List<Entry> _entries = new();
        private static readonly object _lock = new object();

        /// <summary>拖拽悬停时的高亮画刷</summary>
        private static readonly SolidColorBrush HighlightBg =
            new SolidColorBrush(Color.FromArgb(0x50, 0x40, 0xA0, 0xFF));
        /// <summary>拖拽悬停时的边框画刷</summary>
        private static readonly SolidColorBrush HighlightBorder =
            new SolidColorBrush(Color.FromArgb(0xCC, 0x40, 0xA0, 0xFF));

        /// <summary>
        /// 注册一个页面按钮为拖放目标。
        /// </summary>
        /// <param name="btn">页面按钮控件</param>
        /// <param name="pageId">页面唯一标识</param>
        /// <param name="onFilesDropped">收到拖入文件时的回调（文件路径列表）</param>
        public static void Register(Button btn, string pageId, Action<string[]>? onFilesDropped = null)
        {
            if (btn == null || string.IsNullOrEmpty(pageId)) return;

            lock (_lock)
            {
                // 防止重复注册
                if (_entries.Exists(e => e.Button == btn)) return;

                var entry = new Entry
                {
                    Button = btn,
                    PageId = pageId,
                    OnFilesDropped = onFilesDropped,
                };

                // 记录原始外观（用于高亮恢复）
                // 注意：Button 的 Background 可能在模板内部，这里记录 Button 自身的属性
                entry.OriginalBg = btn.Background;
                entry.OriginalBorder = btn.BorderBrush;
                entry.OriginalBorderThickness = btn.BorderThickness;
                entry.OriginalRenderTransform = btn.RenderTransform;
                entry.OriginalRenderTransformOrigin = btn.RenderTransformOrigin;

                _entries.Add(entry);
                Debug.WriteLine($"[PageButtonDrop] 注册页面按钮：{pageId}");
            }
        }

        /// <summary>
        /// 注销页面按钮。
        /// </summary>
        public static void Unregister(Button btn)
        {
            if (btn == null) return;

            lock (_lock)
            {
                _entries.RemoveAll(e => e.Button == btn);
            }
        }

        /// <summary>
        /// 根据屏幕坐标命中检测：是否在某个页面按钮上。
        /// </summary>
        /// <param name="screenPoint">屏幕坐标</param>
        /// <param name="pageId">输出命中的页面ID</param>
        /// <param name="onFilesDropped">输出该页面的文件拖入回调</param>
        /// <returns>是否命中</returns>
        public static bool HitTest(Point screenPoint, out string pageId, out Action<string[]>? onFilesDropped)
        {
            pageId = string.Empty;
            onFilesDropped = null;

            lock (_lock)
            {
                foreach (var entry in _entries)
                {
                    try
                    {
                        if (!entry.Button.IsVisible) continue;

                        // 获取按钮的屏幕矩形
                        var btnScreenPos = entry.Button.PointToScreen(new Point(0, 0));
                        var btnRect = new Rect(
                            btnScreenPos.X,
                            btnScreenPos.Y,
                            entry.Button.ActualWidth,
                            entry.Button.ActualHeight);

                        // 扩展一点碰撞区域，更容易命中
                        btnRect.Inflate(8, 8);

                        if (btnRect.Contains(screenPoint))
                        {
                            pageId = entry.PageId;
                            onFilesDropped = entry.OnFilesDropped;
                            return true;
                        }
                    }
                    catch
                    {
                        // 按钮可能已从视觉树移除
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 根据页面ID查找对应的按钮控件。
        /// </summary>
        public static Button? FindButton(string pageId)
        {
            lock (_lock)
            {
                var entry = _entries.Find(e => e.PageId == pageId);
                return entry?.Button;
            }
        }

        /// <summary>
        /// 对指定页面按钮设置高亮状态（背景变色 + 放大10%）。
        /// </summary>
        public static void SetHighlight(string pageId, bool highlight)
        {
            lock (_lock)
            {
                var entry = _entries.Find(e => e.PageId == pageId);
                if (entry == null) return;

                try
                {
                    if (highlight)
                    {
                        entry.Button.Background = HighlightBg;
                        entry.Button.BorderBrush = HighlightBorder;
                        entry.Button.BorderThickness = new Thickness(2.5);

                        // 放大10%，以按钮中心为原点
                        entry.Button.RenderTransformOrigin = new Point(0.5, 0.5);
                        entry.Button.RenderTransform = new ScaleTransform(1.1, 1.1);
                    }
                    else
                    {
                        entry.Button.Background = entry.OriginalBg;
                        entry.Button.BorderBrush = entry.OriginalBorder;
                        entry.Button.BorderThickness = entry.OriginalBorderThickness;

                        // 恢复原始变换
                        entry.Button.RenderTransform = entry.OriginalRenderTransform;
                        entry.Button.RenderTransformOrigin = entry.OriginalRenderTransformOrigin;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PageButtonDrop] 高亮设置失败：{ex.Message}");
                }
            }
        }

        /// <summary>
        /// 清除所有页面按钮的高亮状态。
        /// </summary>
        public static void ClearAllHighlight()
        {
            lock (_lock)
            {
                foreach (var entry in _entries)
                {
                    try
                    {
                        entry.Button.Background = entry.OriginalBg;
                        entry.Button.BorderBrush = entry.OriginalBorder;
                        entry.Button.BorderThickness = entry.OriginalBorderThickness;
                        entry.Button.RenderTransform = entry.OriginalRenderTransform;
                        entry.Button.RenderTransformOrigin = entry.OriginalRenderTransformOrigin;
                    }
                    catch { }
                }
            }
        }
    }
}
