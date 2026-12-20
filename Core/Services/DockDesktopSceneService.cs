using NiceDockCad.Config;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ConfigOrientation = NiceDockCad.Config.Orientation;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主停靠栏的伪 3D 桌面装饰层。
    /// <para>
    /// 只负责绘制透视桌面、前沿厚度和图标接触阴影；不接管按钮布局、命中测试、拖拽或菜单。
    /// 桌面几何根据主面板实际尺寸生成，避免固定图片在图标数量变化时拉伸失真。
    /// </para>
    /// </summary>
    public sealed class DockDesktopSceneService
    {
        private const double DefaultPadding = 8;
        private const double DefaultBorderThickness = 1;
        private const double HorizontalPaddingX = 24;
        // 上下留白近似相等：透视桌面的远边/近边分别贴近上下留白，
        // 这样图标行中心会落在桌面区域的水平中线上，而不是挂在远边。
        private const double TopPadding = 44;
        private const double BottomPadding = 46;
        private const double FarEdgeTopInset = 12;
        private const double SideOverhang = 20;
        private const double FarEdgeInset = 13;
        private const double FrontHeight = 10;
        private const double CornerRadius = 16;

        private readonly Border _surfaceBorder;
        private readonly FrameworkElement _iconHost;
        private readonly Canvas _sceneHost;
        private readonly Path _backdropPath;
        private readonly Path _frontPath;
        private readonly Path _surfacePath;
        private readonly Path _farEdgePath;
        private readonly Path _nearHighlightPath;

        private readonly Dictionary<FrameworkElement, Ellipse> _shadows = new();
        private readonly Dictionary<FrameworkElement, Rect> _shadowBounds = new();
        private readonly Dictionary<FrameworkElement, ButtonChromeState> _chromeStates = new();
        private readonly Brush _shadowBrush;

        private AppConfig? _config;
        private Panel? _panel;
        private Panel? _renderedPanel;
        private bool _horizontalEnabled;
        private bool _renderQueued;
        private bool _hasGeometryCache;
        private double _lastWidth;
        private double _lastHeight;
        private double _lastFarY;
        private double _lastNearY;
        private double _lastBottomY;
        private double _lastFarLeft;
        private double _lastFarRight;
        private double _lastNearLeft;
        private double _lastNearRight;

        /// <summary>当前是否真正显示 3D 桌面（开关开启且为横排）。</summary>
        public bool IsActive => _horizontalEnabled && _sceneHost.Visibility == Visibility.Visible;

        public DockDesktopSceneService(
            Border surfaceBorder,
            FrameworkElement iconHost,
            Canvas sceneHost,
            Path backdropPath,
            Path frontPath,
            Path surfacePath,
            Path farEdgePath,
            Path nearHighlightPath)
        {
            _surfaceBorder = surfaceBorder ?? throw new ArgumentNullException(nameof(surfaceBorder));
            _iconHost = iconHost ?? throw new ArgumentNullException(nameof(iconHost));
            _sceneHost = sceneHost ?? throw new ArgumentNullException(nameof(sceneHost));
            _backdropPath = backdropPath ?? throw new ArgumentNullException(nameof(backdropPath));
            _frontPath = frontPath ?? throw new ArgumentNullException(nameof(frontPath));
            _surfacePath = surfacePath ?? throw new ArgumentNullException(nameof(surfacePath));
            _farEdgePath = farEdgePath ?? throw new ArgumentNullException(nameof(farEdgePath));
            _nearHighlightPath = nearHighlightPath ?? throw new ArgumentNullException(nameof(nearHighlightPath));

            _shadowBrush = CreateShadowBrush();
        }

        /// <summary>挂载尺寸与布局监听。事件只做重绘调度，不订阅按钮业务事件。</summary>
        public void Attach()
        {
            _sceneHost.SizeChanged += (_, _) => QueueRender();
            _iconHost.SizeChanged += (_, _) => QueueRender();
            _sceneHost.LayoutUpdated += (_, _) =>
            {
                if (_horizontalEnabled) QueueRender();
            };
        }

        /// <summary>按最新配置切换桌面层，并立即把窗口内边距切换到对应状态。</summary>
        public void Update(AppConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _horizontalEnabled = config.Enable3DDesktop &&
                                 config.IconOrientation == ConfigOrientation.Horizontal;

            if (_horizontalEnabled)
            {
                _surfaceBorder.BorderThickness = new Thickness(0);
                _surfaceBorder.Padding = new Thickness(
                    HorizontalPaddingX, TopPadding, HorizontalPaddingX, BottomPadding);
                _sceneHost.Margin = new Thickness(
                    -HorizontalPaddingX, -TopPadding, -HorizontalPaddingX, -BottomPadding);
                _sceneHost.Visibility = Visibility.Visible;
                AlignPanelChildrenToBottom();
                QueueRender();
            }
            else
            {
                _surfaceBorder.BorderThickness = new Thickness(DefaultBorderThickness);
                _surfaceBorder.Padding = new Thickness(DefaultPadding);
                _sceneHost.Margin = new Thickness(-DefaultPadding);
                _sceneHost.Visibility = Visibility.Collapsed;
                RestoreButtonChrome();
                ClearShadows();
                ResetGeometryCache();
            }
        }

        /// <summary>请求一次渲染；合并同一帧内的多次布局事件。</summary>
        public void QueueRender()
        {
            if (!_horizontalEnabled || _renderQueued) return;

            _renderQueued = true;
            _sceneHost.Dispatcher.BeginInvoke(new Action(() =>
            {
                _renderQueued = false;
                Render();
            }), System.Windows.Threading.DispatcherPriority.Render);
        }

        private void Render()
        {
            if (!_horizontalEnabled || _sceneHost.ActualWidth <= 1 || _sceneHost.ActualHeight <= 1)
                return;

            var panel = FindPanel();
            _panel = panel;

            if (!ReferenceEquals(_renderedPanel, panel))
            {
                // 无感刷新换面板后，旧按钮和旧投影都已离屏；不要尝试恢复旧可视化树。
                ClearShadows();
                ClearChromeState();
                ResetGeometryCache();
                _renderedPanel = panel;
            }

            AlignPanelChildrenToBottom();

            if (!TryGetContentBounds(panel, out var icons))
                return;

            double width = _sceneHost.ActualWidth;
            double height = _sceneHost.ActualHeight;

            double farY = Math.Max(FarEdgeTopInset, icons.Top - (TopPadding - FarEdgeTopInset));
            double nearY = Math.Max(icons.Bottom + 24, height - FrontHeight - 3);
            double bottomY = Math.Min(height - 2, nearY + FrontHeight);

            double farLeft = Clamp(icons.Left - FarEdgeInset, 2, width - 3);
            double farRight = Clamp(icons.Right + FarEdgeInset, 3, width - 2);
            double nearLeft = Clamp(icons.Left - SideOverhang, 1, width - 4);
            double nearRight = Clamp(icons.Right + SideOverhang, 4, width - 1);

            if (farRight <= farLeft || nearRight <= nearLeft || nearY <= farY)
                return;

            bool geometryChanged = !_hasGeometryCache ||
                !NearlyEqual(_lastWidth, width) ||
                !NearlyEqual(_lastHeight, height) ||
                !NearlyEqual(_lastFarY, farY) ||
                !NearlyEqual(_lastNearY, nearY) ||
                !NearlyEqual(_lastBottomY, bottomY) ||
                !NearlyEqual(_lastFarLeft, farLeft) ||
                !NearlyEqual(_lastFarRight, farRight) ||
                !NearlyEqual(_lastNearLeft, nearLeft) ||
                !NearlyEqual(_lastNearRight, nearRight);

            // LayoutUpdated 会因悬停/动画等布局外因素频繁触发；几何未变时绝不能重新赋 Data，
            // 否则 Shape 持续失效并反过来唤醒布局，形成开启 3D 后高占用/卡顿。
            if (geometryChanged)
            {
                _backdropPath.Data = CreateRectangleGeometry(0, 0, width, height);

                _surfacePath.Data = CreatePolygonGeometry(
                    new Point(farLeft, farY),
                    new Point(farRight, farY),
                    new Point(nearRight, nearY),
                    new Point(nearLeft, nearY));

                _frontPath.Data = CreatePolygonGeometry(
                    new Point(nearLeft, nearY),
                    new Point(nearRight, nearY),
                    new Point(nearRight, bottomY),
                    new Point(nearLeft, bottomY));

                _farEdgePath.Data = CreateLineGeometry(farLeft, farY, farRight, farY);
                _nearHighlightPath.Data = CreateLineGeometry(nearLeft, nearY + 0.5, nearRight, nearY + 0.5);

                _sceneHost.Clip = new RectangleGeometry(
                    new Rect(0, 0, width, height), CornerRadius, CornerRadius);

                _lastWidth = width;
                _lastHeight = height;
                _lastFarY = farY;
                _lastNearY = nearY;
                _lastBottomY = bottomY;
                _lastFarLeft = farLeft;
                _lastFarRight = farRight;
                _lastNearLeft = nearLeft;
                _lastNearRight = nearRight;
                _hasGeometryCache = true;
            }

            RenderShadows(panel);
            HideButtonChrome(panel);
        }

        private Panel? FindPanel()
        {
            // 无感刷新会交换 CurrentContainer / BackupContainer 两个字段引用，
            // 因此不能缓存某个 Decorator；始终从稳定的 MainContainer 视觉树中找当前可见面板。
            if (_iconHost is Decorator singleDecorator)
                return singleDecorator.Child as Panel;

            if (_iconHost is Panel parentPanel)
            {
                Panel? fallback = null;
                foreach (var child in parentPanel.Children)
                {
                    if (child is not Decorator decorator || decorator.Child is not Panel panel)
                        continue;

                    fallback ??= panel;
                    if (decorator.Visibility == Visibility.Visible)
                        return panel;
                }

                return fallback;
            }

            return _iconHost as Panel;
        }

        private bool TryGetContentBounds(Panel? panel, out Rect bounds)
        {
            bounds = Rect.Empty;

            if (panel != null)
            {
                foreach (var child in panel.Children)
                {
                    if (child is not FrameworkElement element ||
                        element.Visibility != Visibility.Visible ||
                        element.ActualWidth <= 0 ||
                        element.ActualHeight <= 0)
                        continue;

                    try
                    {
                        var childBounds = element.TransformToVisual(_sceneHost)
                            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                        bounds = bounds.IsEmpty ? childBounds : Rect.Union(bounds, childBounds);
                    }
                    catch (InvalidOperationException)
                    {
                        // 视觉树正在切换时 TransformToVisual 可能暂时不可用，下一帧 LayoutUpdated 会重试。
                    }
                }

                if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0)
                    return true;
            }

            if (_iconHost.ActualWidth <= 0 || _iconHost.ActualHeight <= 0)
                return false;

            try
            {
                var transform = _iconHost.TransformToVisual(_sceneHost);
                bounds = transform.TransformBounds(new Rect(
                    0, 0, _iconHost.ActualWidth, _iconHost.ActualHeight));
                return bounds.Width > 0 && bounds.Height > 0;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private void AlignPanelChildrenToBottom()
        {
            var panel = _panel ?? FindPanel();
            if (panel == null) return;

            bool changed = false;
            foreach (var child in panel.Children)
            {
                if (child is FrameworkElement element &&
                    element.VerticalAlignment != VerticalAlignment.Bottom)
                {
                    element.VerticalAlignment = VerticalAlignment.Bottom;
                    changed = true;
                }
            }

            // 首次把不同尺寸的按钮改为底对齐后，立即拿到新的排列坐标，避免桌面线仍按旧布局绘制。
            if (changed)
                _iconHost.UpdateLayout();
        }

        private void RenderShadows(Panel? panel)
        {
            if (panel == null)
            {
                ClearShadows();
                return;
            }

            var alive = new HashSet<FrameworkElement>();

            foreach (var child in panel.Children)
            {
                if (child is not FrameworkElement element ||
                    element.Visibility != Visibility.Visible ||
                    element.ActualWidth <= 0 ||
                    element.ActualHeight <= 0)
                    continue;

                alive.Add(element);

                if (!_shadows.TryGetValue(element, out var shadow))
                {
                    shadow = new Ellipse
                    {
                        Fill = _shadowBrush,
                        IsHitTestVisible = false,
                        Opacity = 0.82
                    };
                    _sceneHost.Children.Add(shadow);
                    _shadows[element] = shadow;
                }

                Rect itemBounds;
                try
                {
                    itemBounds = element.TransformToVisual(_sceneHost)
                        .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                }
                catch (InvalidOperationException)
                {
                    continue;
                }

                if (_shadowBounds.TryGetValue(element, out var lastBounds) &&
                    NearlyEqual(lastBounds.Left, itemBounds.Left) &&
                    NearlyEqual(lastBounds.Top, itemBounds.Top) &&
                    NearlyEqual(lastBounds.Width, itemBounds.Width) &&
                    NearlyEqual(lastBounds.Height, itemBounds.Height))
                {
                    continue;
                }

                double shadowWidth = Math.Max(16, itemBounds.Width * 0.88);
                double shadowHeight = Clamp(itemBounds.Width * 0.24, 10, 18);

                shadow.Width = shadowWidth;
                shadow.Height = shadowHeight;
                Canvas.SetLeft(shadow, itemBounds.Left + itemBounds.Width / 2 - shadowWidth / 2);
                Canvas.SetTop(shadow, itemBounds.Bottom - shadowHeight * 0.35);
                _shadowBounds[element] = itemBounds;
            }

            if (_shadows.Count == alive.Count) return;

            var removed = _shadows.Keys.Where(key => !alive.Contains(key)).ToList();
            foreach (var key in removed)
            {
                if (_shadows.TryGetValue(key, out var shadow))
                    _sceneHost.Children.Remove(shadow);
                _shadows.Remove(key);
                _shadowBounds.Remove(key);
            }
        }

        private void ClearShadows()
        {
            foreach (var shadow in _shadows.Values)
                _sceneHost.Children.Remove(shadow);
            _shadows.Clear();
            _shadowBounds.Clear();
        }

        /// <summary>
        /// 3D 桌面模式下去掉按钮自带的玻璃底板和描边，避免“原 2D 图标卡片”继续叠在桌面上。
        /// 悬停层和选中环属于交互反馈，保留不动。
        /// </summary>
        private void HideButtonChrome(Panel? panel)
        {
            if (panel == null) return;

            foreach (var child in panel.Children)
            {
                if (child is not FrameworkElement element || _chromeStates.ContainsKey(element))
                    continue;

                if (element is Control control)
                {
                    _chromeStates[element] = new ButtonChromeState(
                        control.Background, control.BorderBrush, control.BorderThickness, true);
                    control.Background = Brushes.Transparent;
                    control.BorderBrush = Brushes.Transparent;
                    control.BorderThickness = new Thickness(0);
                }
                else if (element is Border border)
                {
                    _chromeStates[element] = new ButtonChromeState(
                        border.Background, border.BorderBrush, border.BorderThickness, false);
                    border.Background = Brushes.Transparent;
                    border.BorderBrush = Brushes.Transparent;
                    border.BorderThickness = new Thickness(0);
                }
            }
        }

        private void RestoreButtonChrome()
        {
            foreach (var pair in _chromeStates)
            {
                var element = pair.Key;
                var state = pair.Value;

                if (state.IsControl && element is Control control)
                {
                    control.Background = state.Background as Brush;
                    control.BorderBrush = state.BorderBrush as Brush;
                    control.BorderThickness = state.BorderThickness;
                }
                else if (!state.IsControl && element is Border border)
                {
                    border.Background = state.Background as Brush;
                    border.BorderBrush = state.BorderBrush as Brush;
                    border.BorderThickness = state.BorderThickness;
                }
            }

            _chromeStates.Clear();
        }

        private void ClearChromeState() => _chromeStates.Clear();

        private void ResetGeometryCache() => _hasGeometryCache = false;

        private static bool NearlyEqual(double a, double b) => Math.Abs(a - b) < 0.25;

        private static Geometry CreatePolygonGeometry(params Point[] points)
        {
            var figure = new PathFigure
            {
                StartPoint = points[0],
                IsClosed = true
            };

            for (int i = 1; i < points.Length; i++)
                figure.Segments.Add(new LineSegment(points[i], true));

            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            geometry.Freeze();
            return geometry;
        }

        private static Geometry CreateLineGeometry(double x1, double y1, double x2, double y2)
        {
            var geometry = new LineGeometry(new Point(x1, y1), new Point(x2, y2));
            geometry.Freeze();
            return geometry;
        }

        private static Geometry CreateRectangleGeometry(double x, double y, double width, double height)
        {
            var geometry = new RectangleGeometry(new Rect(x, y, width, height));
            geometry.Freeze();
            return geometry;
        }

        private static double Clamp(double value, double min, double max)
            => Math.Max(min, Math.Min(max, value));

        private static Brush CreateShadowBrush()
        {
            var brush = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, 0x00, 0x00, 0x00), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x5C, 0x00, 0x00, 0x00), 0.58));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 1));
            brush.Freeze();
            return brush;
        }

        private sealed record ButtonChromeState(
            Brush? Background,
            Brush? BorderBrush,
            Thickness BorderThickness,
            bool IsControl);
    }
}
