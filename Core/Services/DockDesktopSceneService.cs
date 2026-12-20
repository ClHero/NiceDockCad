using NiceDockCad.Config;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 主停靠栏的伪 3D 桌面：一块位于图标下方的透视桌面（梯形台面 + 前沿厚度 + 图标接触阴影）。
    /// <para>
    /// 窗口其余区域保持完全透明，不再铺任何背景板；是否激活由 <see cref="MainSurfacePlan.Is3DDesktop"/>
    /// 决定（由 <see cref="MainSurfaceResolver"/> 统一解析，本服务不再自己读 <see cref="AppConfig"/>）。
    /// 本服务只负责场景层自身的几何 / 投影 / 按钮底板，不碰外壳背景与内边距（那归 MainSurfaceApplier）。
    /// </para>
    /// </summary>
    public sealed class DockDesktopSceneService
    {
        // 桌面远边落在图标高度 56% 处（与参考图一致：略低于图标中线），
        // 图标底部正好落在桌面透视区域的垂直中线上。
        private const double FarEdgeRatio = 0.56;
        private const double FrontHeight = 5;
        private const double BottomGap = 6;
        private const double FarEdgeInset = 14;   // 远边相对图标行左右外扩
        private const double NearEdgeExtra = 24;  // 近边相对远边再外扩，形成近宽远窄的透视

        // 桌面圆角：远边两角、侧面拐角、前沿底边两角的切角量（沿边向内收的距离）。
        private const double FarCornerTrim = 5;
        private const double BendCornerTrim = 3;
        private const double BottomCornerTrim = 6;
        private const double NearHighlightInset = 4;   // 近边高光线两端避让圆角的收进量

        private readonly FrameworkElement _iconHost;
        private readonly Canvas _sceneHost;
        private readonly Path _frontPath;
        private readonly Path _surfacePath;
        private readonly Path _farEdgePath;
        private readonly Path _nearHighlightPath;

        private readonly Dictionary<FrameworkElement, Ellipse> _shadows = new();
        private readonly Dictionary<FrameworkElement, Rect> _shadowBounds = new();
        private readonly Dictionary<FrameworkElement, ButtonChromeState> _chromeStates = new();
        private readonly Brush _shadowBrush;

        // 由 MainSurfacePlan.Desktop 派生的场景画刷（深浅模式 / 皮肤 / 自定义色统一来源）
        private DesktopSurfacePalette _palette;
        private Brush _frontBrush = Brushes.Transparent;
        private Brush _surfaceBrush = Brushes.Transparent;
        private SolidColorBrush _farEdgeBrush = Brushes.Transparent;
        private SolidColorBrush _nearHighlightBrush = Brushes.Transparent;
        private SolidColorBrush _tileBackgroundBrush = Brushes.Transparent;
        private SolidColorBrush _tileBorderBrush = Brushes.Transparent;
        private double _shadowOpacity = 0.78;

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

        /// <summary>
        /// 3D 桌面整体外轮廓（台面 + 前沿的圆角多边形，场景坐标系）。
        /// 供背景光效层裁剪用：光效只落在桌面台面上，不飘到窗口其余透明区域。
        /// 2D 或尚未完成首次布局时为 null。
        /// </summary>
        public Geometry? DesktopClipGeometry { get; private set; }

        /// <summary>桌面轮廓几何发生变化（首次计算 / 尺寸变化 / 退出 3D 清空）时触发，UI 线程。</summary>
        public event Action<Geometry?>? DesktopClipGeometryChanged;

        public DockDesktopSceneService(
            FrameworkElement iconHost,
            Canvas sceneHost,
            Path frontPath,
            Path surfacePath,
            Path farEdgePath,
            Path nearHighlightPath)
        {
            _iconHost = iconHost ?? throw new ArgumentNullException(nameof(iconHost));
            _sceneHost = sceneHost ?? throw new ArgumentNullException(nameof(sceneHost));
            _frontPath = frontPath ?? throw new ArgumentNullException(nameof(frontPath));
            _surfacePath = surfacePath ?? throw new ArgumentNullException(nameof(surfacePath));
            _farEdgePath = farEdgePath ?? throw new ArgumentNullException(nameof(farEdgePath));
            _nearHighlightPath = nearHighlightPath ?? throw new ArgumentNullException(nameof(nearHighlightPath));

            _shadowBrush = CreateShadowBrush();
            ApplyPalette(DesktopSurfacePalette.Resolve(SkinThemeManager.SystemDarkBase), force: true);
        }

        /// <summary>
        /// 把配色落到桌面路径与瓦片画刷上。幂等：同一份配色重复调用不重建画刷，
        /// 避免 LayoutUpdated 高频触发时反复失效渲染。
        /// </summary>
        private void ApplyPalette(DesktopSurfacePalette palette, bool force = false)
        {
            if (!force && _palette.Equals(palette)) return;
            _palette = palette;

            var front = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            front.GradientStops.Add(new GradientStop(palette.FrontTop, 0));
            front.GradientStops.Add(new GradientStop(palette.FrontBottom, 1));
            _frontBrush = Freeze(front);
            var surface = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            surface.GradientStops.Add(new GradientStop(palette.SurfaceTop, 0));
            surface.GradientStops.Add(new GradientStop(palette.SurfaceMid, 0.58));
            surface.GradientStops.Add(new GradientStop(palette.SurfaceBottom, 1));
            _surfaceBrush = Freeze(surface);

            _farEdgeBrush = FreezeSolid(palette.FarEdge);
            _nearHighlightBrush = FreezeSolid(palette.NearHighlight);
            _tileBackgroundBrush = FreezeSolid(palette.TileBackground);
            _tileBorderBrush = FreezeSolid(palette.TileBorder);
            _shadowOpacity = palette.ShadowOpacity;

            _frontPath.Fill = _frontBrush;
            _surfacePath.Fill = _surfaceBrush;
            _farEdgePath.Stroke = _farEdgeBrush;
            _nearHighlightPath.Stroke = _nearHighlightBrush;

            foreach (var shadow in _shadows.Values)
                shadow.Opacity = _shadowOpacity;
        }

        private static Brush Freeze(Brush brush)
        {
            brush.Freeze();
            return brush;
        }

        private static SolidColorBrush FreezeSolid(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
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

        /// <summary>
        /// 按解析好的外观方案切换桌面层：只切场景层可见性 / 留白与按钮底板，
        /// 外壳背景、内边距与 DWM 合成由 <see cref="MainSurfaceApplier"/> 统一落盘。
        /// </summary>
        public void Update(MainSurfacePlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            _horizontalEnabled = plan.Is3DDesktop;

            // 配色始终来自 plan（深浅模式 / 皮肤 / 自定义色），3D 激活时立即落到桌面与瓦片
            ApplyPalette(plan.Desktop);

            // 场景层铺满整个外壳（抵消外壳 Padding），3D / 2D 的留白都由 plan 给出
            Thickness inset = plan.DockPadding;
            _sceneHost.Margin = new Thickness(-inset.Left, -inset.Top, -inset.Right, -inset.Bottom);

            if (_horizontalEnabled)
            {
                _sceneHost.Clip = null;
                _sceneHost.Visibility = Visibility.Visible;
                AlignPanelChildrenToBottom();
                QueueRender();
            }
            else
            {
                _sceneHost.Visibility = Visibility.Collapsed;
                RestoreButtonChrome();
                ClearShadows();
                ResetGeometryCache();
                if (DesktopClipGeometry != null)
                {
                    DesktopClipGeometry = null;
                    DesktopClipGeometryChanged?.Invoke(null);
                }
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
                // 无感刷新换面板后，先还原旧面板按钮底板再释放记录；新面板按钮保持自身 2D 底板。
                RestoreButtonChrome();
                ClearShadows();
                ResetGeometryCache();
                _renderedPanel = panel;
            }

            AlignPanelChildrenToBottom();

            if (!TryGetContentBounds(panel, out var icons))
                return;

            double width = _sceneHost.ActualWidth;
            double height = _sceneHost.ActualHeight;

            double farY = icons.Top + icons.Height * FarEdgeRatio;
            double bottomY = height - BottomGap;
            double nearY = bottomY - FrontHeight;

            double farLeft = Math.Max(2, icons.Left - FarEdgeInset);
            double farRight = Math.Min(width - 2, icons.Right + FarEdgeInset);
            double nearLeft = Math.Max(1, farLeft - NearEdgeExtra);
            double nearRight = Math.Min(width - 1, farRight + NearEdgeExtra);

            if (farRight <= farLeft || nearRight <= nearLeft || nearY <= farY + 8)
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

            // LayoutUpdated 会因悬停/动画等布局外因素频繁触发；几何未变时绝不重新赋 Data，
            // 否则 Shape 持续失效并反过来唤醒布局，形成高占用 / 卡顿。
            if (geometryChanged)
            {
                // 台面：远边两角 + 近边两角带圆弧的梯形
                _surfacePath.Data = CreateRoundedPolygonGeometry(
                    new[]
                    {
                        new Point(farLeft, farY),
                        new Point(farRight, farY),
                        new Point(nearRight, nearY),
                        new Point(nearLeft, nearY)
                    },
                    new[] { FarCornerTrim, FarCornerTrim, BendCornerTrim, BendCornerTrim });

                // 整块桌面的外轮廓（远边两角 → 侧面拐角 → 前沿底边两角）：
                // 先铺一层完整圆角轮廓作前沿 / 侧边底色，台面再叠在上方。
                // 这样圆角处不会露出背景缝，前沿与台面共用同一条外轮廓。
                _frontPath.Data = CreateRoundedPolygonGeometry(
                    new[]
                    {
                        new Point(farLeft, farY),
                        new Point(farRight, farY),
                        new Point(nearRight, nearY),
                        new Point(nearRight, bottomY),
                        new Point(nearLeft, bottomY),
                        new Point(nearLeft, nearY)
                    },
                    new[]
                    {
                        FarCornerTrim, FarCornerTrim,
                        BendCornerTrim, BottomCornerTrim, BottomCornerTrim, BendCornerTrim
                    });

                // 高光线两端各收进一点，贴着圆角内侧收尾，不戳出弧线
                _farEdgePath.Data = CreateLineGeometry(
                    farLeft + FarCornerTrim, farY, farRight - FarCornerTrim, farY);
                _nearHighlightPath.Data = CreateLineGeometry(
                    nearLeft + NearHighlightInset, nearY + 0.5,
                    nearRight - NearHighlightInset, nearY + 0.5);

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

                // 桌面外轮廓同步给背景光效层做裁剪（与 _frontPath 共用同一份冻结几何）
                DesktopClipGeometry = _frontPath.Data;
                DesktopClipGeometryChanged?.Invoke(DesktopClipGeometry);
            }

            RenderShadows(panel);
            ApplyButtonChrome(panel);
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

        /// <summary>
        /// 取单个图标在场景坐标系里的布局矩形。只取布局偏移与 RenderSize，
        /// 不含悬停放大等 RenderTransform，避免悬停时桌面几何来回抖动。
        /// </summary>
        private bool TryGetLayoutBounds(FrameworkElement element, out Rect bounds)
        {
            bounds = Rect.Empty;
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return false;

            try
            {
                // 父级面板的坐标换算 + 布局偏移：不含元素自身的 RenderTransform（悬停缩放）。
                Vector offset = VisualTreeHelper.GetOffset(element);
                Visual? parent = VisualTreeHelper.GetParent(element) as Visual;
                Point origin = parent != null
                    ? parent.TransformToVisual(_sceneHost).Transform(new Point(offset.X, offset.Y))
                    : element.TransformToVisual(_sceneHost).Transform(new Point(0, 0));

                bounds = new Rect(origin.X, origin.Y, element.RenderSize.Width, element.RenderSize.Height);
                return bounds.Width > 0 && bounds.Height > 0;
            }
            catch (InvalidOperationException)
            {
                // 视觉树正在切换时 TransformToVisual 可能暂时不可用，下一帧 LayoutUpdated 会重试。
                return false;
            }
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
                        !TryGetLayoutBounds(element, out var childBounds))
                        continue;

                    bounds = bounds.IsEmpty ? childBounds : Rect.Union(bounds, childBounds);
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
                    !TryGetLayoutBounds(element, out var itemBounds))
                    continue;

                alive.Add(element);

                if (!_shadows.TryGetValue(element, out var shadow))
                {
                    shadow = new Ellipse
                    {
                        Fill = _shadowBrush,
                        IsHitTestVisible = false,
                        Opacity = _shadowOpacity
                    };
                    _sceneHost.Children.Add(shadow);
                    _shadows[element] = shadow;
                }

                if (_shadowBounds.TryGetValue(element, out var lastBounds) &&
                    NearlyEqual(lastBounds.Left, itemBounds.Left) &&
                    NearlyEqual(lastBounds.Top, itemBounds.Top) &&
                    NearlyEqual(lastBounds.Width, itemBounds.Width) &&
                    NearlyEqual(lastBounds.Height, itemBounds.Height))
                {
                    continue;
                }

                double shadowWidth = Math.Max(18, itemBounds.Width * 0.90);
                double shadowHeight = Clamp(itemBounds.Width * 0.24, 10, 18);

                shadow.Width = shadowWidth;
                shadow.Height = shadowHeight;
                Canvas.SetLeft(shadow, itemBounds.Left + itemBounds.Width / 2 - shadowWidth / 2);
                Canvas.SetTop(shadow, itemBounds.Bottom - shadowHeight * 0.42);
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
        /// 3D 桌面模式下让图标延续 2D 的圆角半透明底板（圆角来自按钮模板，这里只换配色）：
        /// 瓦片底色 / 描边取自 <see cref="DesktopSurfacePalette"/>，随深浅模式与皮肤自适应
        /// （深色底为白色半透明，浅色底为深色半透明），保证两种桌面上底板都清晰可见。
        /// 悬停层和选中环属于交互反馈，保留不动。
        /// </summary>
        private void ApplyButtonChrome(Panel? panel)
        {
            if (panel == null) return;

            foreach (var child in panel.Children)
            {
                if (child is not FrameworkElement element)
                    continue;

                if (!_chromeStates.ContainsKey(element))
                {
                    if (element is Control existingControl)
                    {
                        _chromeStates[element] = new ButtonChromeState(
                            existingControl.Background, existingControl.BorderBrush, existingControl.BorderThickness, true);
                    }
                    else if (element is Border existingBorder)
                    {
                        _chromeStates[element] = new ButtonChromeState(
                            existingBorder.Background, existingBorder.BorderBrush, existingBorder.BorderThickness, false);
                    }
                    else
                    {
                        continue;
                    }
                }

                if (element is Control control)
                {
                    if (!ReferenceEquals(control.Background, _tileBackgroundBrush))
                        control.Background = _tileBackgroundBrush;
                    if (!ReferenceEquals(control.BorderBrush, _tileBorderBrush))
                        control.BorderBrush = _tileBorderBrush;
                    if (control.BorderThickness != new Thickness(1))
                        control.BorderThickness = new Thickness(1);
                }
                else if (element is Border border)
                {
                    if (!ReferenceEquals(border.Background, _tileBackgroundBrush))
                        border.Background = _tileBackgroundBrush;
                    if (!ReferenceEquals(border.BorderBrush, _tileBorderBrush))
                        border.BorderBrush = _tileBorderBrush;
                    if (border.BorderThickness != new Thickness(1))
                        border.BorderThickness = new Thickness(1);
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

        private void ResetGeometryCache() => _hasGeometryCache = false;

        private static bool NearlyEqual(double a, double b) => Math.Abs(a - b) < 0.25;

        /// <summary>
        /// 生成带圆角的闭合多边形：每个顶点按 <paramref name="trims"/> 沿两条邻边向内收，
        /// 用二次贝塞尔在切点之间做圆滑过渡。切角量会自动钳制到邻边长度的一半，避免短边自交。
        /// </summary>
        private static Geometry CreateRoundedPolygonGeometry(IReadOnlyList<Point> vertices, IReadOnlyList<double> trims)
        {
            int count = vertices.Count;
            var entry = new Point[count];
            var exit = new Point[count];

            for (int i = 0; i < count; i++)
            {
                Point v = vertices[i];
                Vector toPrev = vertices[(i - 1 + count) % count] - v;
                Vector toNext = vertices[(i + 1) % count] - v;
                double lenPrev = toPrev.Length;
                double lenNext = toNext.Length;
                double trim = Math.Min(Math.Max(0, trims[i]), Math.Min(lenPrev, lenNext) / 2);

                if (trim <= 0.01 || lenPrev < 1e-6 || lenNext < 1e-6)
                {
                    entry[i] = v;
                    exit[i] = v;
                    continue;
                }

                toPrev.Normalize();
                toNext.Normalize();
                entry[i] = v + toPrev * trim;
                exit[i] = v + toNext * trim;
            }

            var figure = new PathFigure
            {
                StartPoint = entry[0],
                IsClosed = true
            };

            for (int i = 0; i < count; i++)
            {
                if (entry[i] != exit[i])
                    figure.Segments.Add(new QuadraticBezierSegment(vertices[i], exit[i], true));
                if (i < count - 1)
                    figure.Segments.Add(new LineSegment(entry[i + 1], true));
            }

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
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xC0, 0x00, 0x00, 0x00), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x5A, 0x00, 0x00, 0x00), 0.58));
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