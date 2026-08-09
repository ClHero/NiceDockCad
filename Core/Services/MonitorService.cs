using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using NiceDockCad.Config;

namespace NiceDockCad.Core.Services
{
    /// <summary>
    /// 屏幕边缘方向（相对某块屏幕而言）
    /// </summary>
    public enum ScreenEdge
    {
        Left,
        Right,
        Top,
        Bottom
    }

    /// <summary>
    /// 单块屏幕的抽象信息（坐标系已转为 WPF 设备无关像素 DIP，与 Window.Left/Top 一致）
    /// </summary>
    public sealed class ScreenInfo
    {
        public ScreenInfo(string deviceName, Rect bounds, Rect workingArea, bool isPrimary)
        {
            DeviceName = deviceName;
            Bounds = bounds;
            WorkingArea = workingArea;
            IsPrimary = isPrimary;
        }

        /// <summary>设备名（稳定标识，重连/重排后比索引可靠）</summary>
        public string DeviceName { get; }

        /// <summary>整块屏幕范围（含任务栏区域），DIP</summary>
        public Rect Bounds { get; }

        /// <summary>工作区（排除任务栏），DIP</summary>
        public Rect WorkingArea { get; }

        /// <summary>是否主显示器</summary>
        public bool IsPrimary { get; }
    }

    /// <summary>
    /// 屏幕拓扑服务（唯一接触 Win32/WinForms 的层）
    /// 负责枚举所有显示器、将其物理像素坐标转换为 WPF 设备无关像素(DIP)，
    /// 并提供“窗口当前在哪块屏”“主副屏相接的 seam 是否应忽略吸附”等纯计算能力。
    /// 定位/吸附逻辑只依赖本抽象，不再直接使用 SystemParameters.WorkArea（仅主屏）。
    /// </summary>
    public class MonitorService
    {
        #region Win32（Per-Monitor DPI 查询 / 显示器拓扑）
        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(System.Drawing.Point pt, int dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref RECT lprc, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        /// <summary>显示器枚举回调（Win32 物理像素矩形）</summary>
        private delegate bool MonitorEnumProc(IntPtr hmonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

        private const int MDT_EFFECTIVE_DPI = 0;
        private const int MONITOR_DEFAULTTONEAREST = 2;

        /// <summary>Win32 RECT（left/top/right/bottom，物理像素）</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left, top, right, bottom;
        }

        /// <summary>Win32 MONITORINFOEX（含设备名，用于比较“最近屏是否为自身”）</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }
        #endregion

        /// <summary>
        /// 进程级共享实例。本服务无可变状态（每次调用实时枚举屏幕），
        /// 供 CoordinateHelper 等静态工具类复用，避免各处重复 new。
        /// </summary>
        public static MonitorService Default { get; } = new MonitorService();

        /// <summary>
        /// 枚举当前所有屏幕，返回 <b>DIP（设备无关像素）</b> 坐标系的屏幕信息。
        /// <para>
        /// 坐标模型（关键）：.NET 8 的 WPF 默认启用 <b>Per-Monitor DPI Awareness V2</b>，
        /// 因此 <see cref="Window.Left"/> / <see cref="Window.Top"/> 与 ActualWidth/Height 都是 <b>DIP</b>；
        /// 而 WinForms 的 <see cref="Screen.AllScreens"/> 返回的是 <b>物理像素</b>。
        /// 二者在缩放屏（如 125%）上并不相等。所有“把窗口位置与屏幕矩形比较”的逻辑
        /// （DecideLayout / SnapToEdgeIfNeeded / ClampToBounds / GetScreenAt）都基于 WPF 的 DIP 坐标，
        /// 所以本方法必须把物理矩形按 <b>各屏自身有效 DPI</b> 换算成 DIP（<see cref="ToDipRect"/>），
        /// 使 ScreenInfo 与 WPF 坐标同处 DIP 空间、可正确比较。
        /// </para>
        /// <para>
        /// 另有一族 <b>物理像素</b> 方法（IsOuterEdge / GetPhysicalWorkArea / GetPhysicalWorkAreaAtPoint /
        /// GetPhysicalTotalWorkArea）专供 Win32 消息层（WM_WINDOWPOSCHANGING 的 wp 等），与 DIP 族互不混用，
        /// 避免跨坐标系比较在缩放屏上算错——这正是“开启多屏时吸附到 seam 竖排”与
        /// “副屏能拖到任务栏以下”两类 Bug 的根因。
        /// </para>
        /// </summary>
        public IReadOnlyList<ScreenInfo> GetScreens()
        {
            var list = new List<ScreenInfo>();
            foreach (var s in Screen.AllScreens)
            {
                // 物理像素 → DIP（按各屏自身有效 DPI 换算），使 ScreenInfo 与 WPF 坐标同处 DIP 空间
                list.Add(new ScreenInfo(s.DeviceName, ToDipRect(s.Bounds), ToDipRect(s.WorkingArea), s.Primary));
            }
            // 主屏排第一，便于调用方取 [0]
            list.Sort((a, b) => (b.IsPrimary ? 1 : 0) - (a.IsPrimary ? 1 : 0));
            return list;
        }

        /// <summary>
        /// 主显示器。本属性是所有定位/弹窗逻辑的兜底返回值，因此必须保证永不抛异常：
        /// 无任何屏幕上报 Primary 时取第一块；连屏幕都枚举不到时退回 WPF 主屏参数。
        /// </summary>
        public ScreenInfo Primary
        {
            get
            {
                var screens = GetScreens();
                if (screens.Count == 0)
                {
                    var work = SystemParameters.WorkArea;
                    var full = new Rect(0, 0,
                        SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
                    return new ScreenInfo("(unknown)", full, work, true);
                }
                return screens.FirstOrDefault(s => s.IsPrimary) ?? screens[0];
            }
        }

        /// <summary>是否存在多块屏幕</summary>
        public bool IsMultiMonitor => GetScreens().Count > 1;

        /// <summary>根据窗口中心点在哪块屏，返回该屏幕（DIP 判定，供无窗口上下文的历史调用使用）</summary>
        public ScreenInfo GetScreenAt(Point center)
        {
            foreach (var s in GetScreens())
                if (s.Bounds.Contains(center)) return s;
            return Primary;
        }

        /// <summary>
        /// 取“指定物理像素点所在屏幕”的 ScreenInfo（返回 DIP 描述）。
        /// 与拖拽夹取层 <see cref="GetPhysicalWorkAreaAtPoint"/> 完全同源（均经 Win32 <see cref="MonitorFromPoint"/> 判定），
        /// 确保“拖拽结束时布局决策基于的屏幕”与“拖拽过程中窗口被夹取的屏幕”一致，
        /// 消除跨屏拖动时 DIP 屏幕枚举（GetScreens/ToDipRect）与物理判定在混合 DPI / 边界舍入下不一致
        /// 而把窗口误判到其它屏的问题（表现为“拖到副屏却被重定位/吸附到主屏”）。
        /// </summary>
        public ScreenInfo GetScreenAtPhysical(System.Drawing.Point physicalPoint)
        {
            try
            {
                IntPtr hmon = MonitorFromPoint(physicalPoint, MONITOR_DEFAULTTONEAREST);
                if (hmon != IntPtr.Zero)
                {
                    var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                    if (GetMonitorInfo(hmon, ref mi))
                    {
                        string dev = (mi.szDevice ?? string.Empty).TrimEnd('\0');
                        var match = GetScreens().FirstOrDefault(s => string.Equals(s.DeviceName, dev, StringComparison.OrdinalIgnoreCase));
                        if (match != null) return match;
                    }
                }
            }
            catch { /* 枚举失败时回退主屏 */ }
            return Primary;
        }

        /// <summary>
        /// 按窗口实时位置判定所在屏幕：窗口中心（DIP）按窗口当前 DPI 缩放换算为物理像素后，
        /// 经 Win32 <see cref="MonitorFromPoint"/> 判定，与拖拽夹取层（<see cref="GetPhysicalWorkAreaAtPoint"/>）完全一致，
        /// 避免 DIP 屏幕枚举在混合 DPI / 边界舍入下与物理判定不一致而把窗口误判到其它屏。
        /// 窗口尺寸未就绪 / 坐标无效时退化为按左上角判定或主屏。
        /// </summary>
        public ScreenInfo GetScreenForWindow(Window? window)
        {
            if (window == null) return Primary;
            if (double.IsNaN(window.Left) || double.IsNaN(window.Top)) return Primary;
            var dpi = GetWindowDpiScale(window);
            double w = window.ActualWidth, h = window.ActualHeight;
            int cx = (int)((window.Left + (w > 0 ? w / 2 : 0)) * dpi.X);
            int cy = (int)((window.Top + (h > 0 ? h / 2 : 0)) * dpi.Y);
            return GetScreenAtPhysical(new System.Drawing.Point(cx, cy));
        }

        /// <summary>取窗口当前 DPI 缩放（DpiScaleX/Y = dpi/96），用于 DIP→物理像素换算；失败退化为 1。</summary>
        private static (double X, double Y) GetWindowDpiScale(Window? window)
        {
            try
            {
                if (window != null)
                {
                    var dpi = VisualTreeHelper.GetDpi(window);
                    if (dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0)
                        return (dpi.DpiScaleX, dpi.DpiScaleY);
                }
            }
            catch { /* 取不到 DPI 时退化为 scale=1 */ }
            return (1.0, 1.0);
        }

        /// <summary>
        /// 取指定点所在屏幕的工作区（DIP）。用于替代 <c>SystemParameters.WorkArea</c>——
        /// 后者恒为主屏，主界面移到副屏后会把弹窗/对话框错误地拽回主屏。
        /// 点不落在任何屏幕时回退主屏，行为与改动前一致。
        /// </summary>
        public Rect GetWorkAreaAt(Point point) => GetScreenAt(point).WorkingArea;

        /// <summary>
        /// 取某窗口当前所在屏幕的工作区（DIP），按窗口实时位置经物理 Win32 判定（与拖拽夹取层同源）。
        /// 窗口尺寸尚未就绪时退化为按左上角判定。
        /// </summary>
        public Rect GetWorkAreaForWindow(Window? window)
        {
            if (window == null) return Primary.WorkingArea;
            return GetScreenForWindow(window).WorkingArea;
        }

        /// <summary>
        /// 解析用户偏好的屏幕：传入已保存的 DeviceName，存在则返回；否则回退主屏。
        /// 用于“多屏支持关闭”时锁定到用户选定/默认屏幕，屏断开或重排后也能安全回退。
        /// </summary>
        public ScreenInfo ResolvePreferred(string? preferredDeviceName)
        {
            if (!string.IsNullOrEmpty(preferredDeviceName))
            {
                var found = GetScreens().FirstOrDefault(s => s.DeviceName == preferredDeviceName);
                if (found != null) return found;
            }
            return Primary;
        }

        /// <summary>
        /// 根据设置与窗口位置，返回“布局决策应基于哪块屏幕”：
        ///  - 多屏支持关闭 且 系统多屏 → 返回用户选定（或主）屏幕（窗口被锁定其上，决策基准恒定，避免拖到邻屏时错位）；
        ///  - 其余（开启多屏 / 单屏）→ 返回窗口实时所在屏幕（经物理 Win32 判定，与拖拽夹取层一致，可自由跨屏且不误判）。
        /// 集中此规则，消除 MainWindow 多处重复判断。
        /// </summary>
        public ScreenInfo GetDecisionScreen(AppConfig config, Window? window)
        {
            if (!config.MultiMonitorEnabled && IsMultiMonitor)
                return ResolvePreferred(config.PreferredScreenDeviceName);
            if (window != null)
                return GetScreenForWindow(window);
            return Primary;
        }

        /// <summary>
        /// 整个虚拟桌面（所有屏幕并集）的边界（DIP）。用于多屏开启时把窗口夹回“不脱离所有屏幕”，
        /// 同时允许窗口跨屏、跨主副屏相接的 seam 自由停留（不夹到单屏，从而 seam 不被当成吸附边界）。
        /// </summary>
        public Rect GetTotalBounds()
        {
            var screens = GetScreens();
            if (screens.Count == 0) return Primary.Bounds;
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            foreach (var s in screens)
            {
                left = Math.Min(left, s.Bounds.Left);
                top = Math.Min(top, s.Bounds.Top);
                right = Math.Max(right, s.Bounds.Right);
                bottom = Math.Max(bottom, s.Bounds.Bottom);
            }
            return new Rect(left, top, right - left, bottom - top);
        }

        /// <summary>
        /// 整个虚拟桌面（所有屏幕工作区并集，<b>排除任务栏</b>）的边界（DIP）。
        /// 用于多屏开启时把窗口夹回“不脱离任何屏幕的工作区”，同时允许窗口跨屏、跨 seam 自由停留；
        /// 与 <see cref="GetTotalBounds"/> 不同，这里用的是工作区（WorkArea），因此窗口不会被夹进任务栏区域。
        /// </summary>
        public Rect GetTotalWorkArea()
        {
            var screens = GetScreens();
            if (screens.Count == 0) return Primary.WorkingArea;
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            foreach (var s in screens)
            {
                left = Math.Min(left, s.WorkingArea.Left);
                top = Math.Min(top, s.WorkingArea.Top);
                right = Math.Max(right, s.WorkingArea.Right);
                bottom = Math.Max(bottom, s.WorkingArea.Bottom);
            }
            return new Rect(left, top, right - left, bottom - top);
        }

        /// <summary>
        /// 取指定屏幕的工作区（<b>物理像素</b>，不做 DPI 换算）。
        /// 专供 Win32 消息层（如 WM_WINDOWPOSCHANGING 里的 WINDOWPOS.x/y/cx/cy）使用——
        /// 那里的坐标都是物理像素，直接和 DIP 比较会在缩放屏上算错。
        /// 设备名为空或已断开时回退主屏，保证调用方永远拿得到一个可用边界。
        /// </summary>
        /// <summary>
        /// 取指定屏幕的物理像素工作区（排除任务栏），专供 Win32 拖拽层夹取。
        /// 通过屏幕中心 <see cref="MonitorFromPoint"/> + <see cref="GetMonitorInfo"/> 取得，
        /// 与 WM_WINDOWPOSCHANGING 的 wp 处于同一物理像素坐标系，避免与 DPI 换算不一致。
        /// </summary>
        public Rect GetPhysicalWorkArea(string? deviceName)
        {
            try
            {
                if (!string.IsNullOrEmpty(deviceName))
                {
                    // 必须用物理像素矩形中心定位显示器，不得再用 Screen.AllScreens.Bounds
                    // （DPI 缩放后其坐标与 MonitorFromPoint 不在同一坐标系，副屏中心会被误判到主屏）。
                    var phys = FindPhysicalRectByDevice(deviceName);
                    if (phys.HasValue)
                    {
                        var center = new System.Drawing.Point(
                            (phys.Value.left + phys.Value.right) / 2,
                            (phys.Value.top + phys.Value.bottom) / 2);
                        IntPtr hmon = MonitorFromPoint(center, MONITOR_DEFAULTTONEAREST);
                        if (hmon != IntPtr.Zero)
                        {
                            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                            if (GetMonitorInfo(hmon, ref mi))
                                return ToRect(mi.rcWork);
                        }
                        return ToRect(phys.Value); // 回退：直接取整屏物理矩形
                    }
                }
                var primary = Screen.PrimaryScreen;
                if (primary != null) return ToRect(primary.WorkingArea);
            }
            catch
            {
                // 枚举失败时退回 WPF 主屏参数
            }
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        }

        /// <summary>
        /// 取“指定物理像素点所在屏幕”的物理像素工作区（排除任务栏），专供开启多屏时按窗口中心分别钳制。
        /// 与 WM_WINDOWPOSCHANGING 的 wp 处于同一物理像素坐标系，因此不同分辨率/高度的屏幕
        /// 各自独立夹回其工作区，主界面在副屏向下拖时会被副屏任务栏挡住，不会拖到任务栏之下。
        /// </summary>
        public Rect GetPhysicalWorkAreaAtPoint(System.Drawing.Point physicalPoint)
        {
            try
            {
                IntPtr hmon = MonitorFromPoint(physicalPoint, MONITOR_DEFAULTTONEAREST);
                if (hmon != IntPtr.Zero)
                {
                    var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                    if (GetMonitorInfo(hmon, ref mi))
                        return ToRect(mi.rcWork);
                }
            }
            catch
            {
                // 失败时回退
            }
            var primary = Screen.PrimaryScreen;
            if (primary != null) return ToRect(primary.WorkingArea);
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        }

        /// <summary>
        /// 判断某屏的某条边是否为“外侧边”（不与其他屏幕共享）。
        /// 仅外侧边参与边缘吸附；主副屏相接的 seam 返回 false，从而被忽略吸附。
        ///
        /// 实现采用 Win32 <see cref="MonitorFromRect"/> 直接探测屏幕边缘外侧 1px 的探针矩形：
        /// 若该探针落在“另一块屏幕”上（设备名不同）→ 此边与邻屏相接（seam），返回 false；
        /// 若探针落在屏外且最近屏仍是自身 → 真正的屏幕外边缘，返回 true。
        /// 该方法不依赖任何 DPI 坐标换算与邻接容差，因此在混合 DPI / 混合分辨率的显示器下也稳健，
        /// 不会再因 DIP 不连续而把 seam 误判为“外侧边”（表现为开启多屏时窗口被吸附到 seam 竖排）。
        /// </summary>
        public bool IsOuterEdge(ScreenInfo screen, ScreenEdge edge)
        {
            try
            {
                var raw = FindPhysicalRectByDevice(screen.DeviceName);
                if (raw == null) return true; // 取不到原始矩形时保守当作外侧边（可吸附），避免误把 seam 当硬边界
                RECT probe = ProbeRectOutside(raw.Value, edge);
                IntPtr hAdj = MonitorFromRect(ref probe, MONITOR_DEFAULTTONEAREST);
                if (hAdj == IntPtr.Zero) return true;
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (!GetMonitorInfo(hAdj, ref mi)) return true;
                string adjDevice = (mi.szDevice ?? string.Empty).TrimEnd('\0');
                // 探针最近屏 == 自身 → 外侧边（可吸附）；== 其它屏 → seam（忽略吸附）
                return string.Equals(adjDevice, screen.DeviceName, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// 取整个虚拟桌面（所有屏幕并集）的边界（<b>物理像素</b>，不做 DPI 换算）。
        /// 专供 Win32 拖拽层在“开启多屏”时把窗口钳制在“不脱离任何屏幕”的范围内，
        /// 同时允许窗口跨屏、跨 seam 自由停留（seam 是并集内部的线，不是边界）。
        /// </summary>
        public Rect GetPhysicalTotalBounds()
        {
            try
            {
                var screens = Screen.AllScreens;
                if (screens.Length == 0)
                    return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
                double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
                foreach (var s in screens)
                {
                    left = Math.Min(left, s.Bounds.Left);
                    top = Math.Min(top, s.Bounds.Top);
                    right = Math.Max(right, s.Bounds.Right);
                    bottom = Math.Max(bottom, s.Bounds.Bottom);
                }
                return new Rect(left, top, right - left, bottom - top);
            }
            catch
            {
                return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            }
        }

        /// <summary>
        /// 取整个虚拟桌面（所有屏幕工作区并集，<b>排除任务栏</b>）的边界（<b>物理像素</b>，不做 DPI 换算）。
        /// 专供 Win32 拖拽层在“开启多屏”时把窗口钳制在“不脱离任何屏幕工作区”的范围内，
        /// 同时允许窗口跨屏、跨 seam 自由停留；与 <see cref="GetPhysicalTotalBounds"/> 不同，这里用的是
        /// 工作区（WorkingArea），窗口因此不会被钳进任务栏区域（拖到底部不会再被任务栏盖住导致无法拖动）。
        /// </summary>
        public Rect GetPhysicalTotalWorkArea()
        {
            try
            {
                var screens = Screen.AllScreens;
                if (screens.Length == 0)
                    return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
                double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
                foreach (var s in screens)
                {
                    var wa = s.WorkingArea;
                    left = Math.Min(left, wa.Left);
                    top = Math.Min(top, wa.Top);
                    right = Math.Max(right, wa.Right);
                    bottom = Math.Max(bottom, wa.Bottom);
                }
                return new Rect(left, top, right - left, bottom - top);
            }
            catch
            {
                return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            }
        }

        #region 内部：坐标转换与邻接判定
        /// <summary>物理像素矩形直转 Rect（不做任何 DPI 换算）</summary>
        private static Rect ToRect(System.Drawing.Rectangle r) => new Rect(r.X, r.Y, r.Width, r.Height);

        /// <summary>
        /// 物理像素矩形 → DIP（按该屏幕自身有效 DPI 换算），与 WPF 的 window.Left/Top 同坐标系。
        /// 用屏幕中心反查所属显示器并取有效 DPI（含系统整体缩放）；DPI 无关模式下
        /// GetDpiForMonitor 返回 96，scale 退化为 1，物理与 DIP 等价，逻辑同样成立。
        /// </summary>
        private static Rect ToDipRect(System.Drawing.Rectangle phys)
        {
            double scaleX = 1.0, scaleY = 1.0;
            try
            {
                var center = new System.Drawing.Point(phys.Left + phys.Width / 2, phys.Top + phys.Height / 2);
                IntPtr hmon = MonitorFromPoint(center, MONITOR_DEFAULTTONEAREST);
                if (hmon != IntPtr.Zero)
                {
                    uint dpiX = 96, dpiY = 96;
                    if (GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, out dpiX, out dpiY) == 0 && dpiX > 0 && dpiY > 0)
                    {
                        scaleX = 96.0 / dpiX;
                        scaleY = 96.0 / dpiY;
                    }
                }
            }
            catch
            {
                // 取不到 DPI 时退化为 scale=1，避免 NaN
            }
            return new Rect(phys.X * scaleX, phys.Y * scaleY, phys.Width * scaleX, phys.Height * scaleY);
        }

        /// <summary>
        /// 取指定设备名屏幕的<b>物理像素</b>整屏矩形（rcMonitor），通过 Win32 枚举直接取得，
        /// 不依赖 <see cref="Screen.AllScreens"/>（后者在 DPI 虚拟化 / 混合 DPI 下可能返回已缩放坐标，
        /// 与 MonitorFromRect / GetMonitorInfo 的物理坐标不在同一坐标系，会造成 seam 误判）。
        /// 取不到返回 null。
        /// </summary>
        private static RECT? FindPhysicalRectByDevice(string? deviceName)
        {
            if (string.IsNullOrEmpty(deviceName)) return null;
            RECT? found = null;
            MonitorEnumProc proc = (IntPtr hmon, IntPtr hdc, ref RECT rc, IntPtr data) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hmon, ref mi))
                {
                    string dev = (mi.szDevice ?? string.Empty).TrimEnd('\0');
                    if (string.Equals(dev, deviceName, StringComparison.OrdinalIgnoreCase))
                        found = mi.rcMonitor;
                }
                return true;
            };
            try { EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero); }
            catch { /* 枚举失败则回退 null */ }
            return found;
        }

        /// <summary>Win32 RECT（物理像素）直转 WPF Rect（无 DPI 换算）</summary>
        private static Rect ToRect(RECT r) => new Rect(r.left, r.top, r.right - r.left, r.bottom - r.top);

        /// <summary>
        /// 构造一条位于屏幕 a 的 edge 边<b>外侧 1px</b>的探针矩形（物理像素），供 MonitorFromRect 判定相邻屏。
        /// 探针严格在屏外，若相邻有其它屏则落入该屏，否则落入屏外（最近屏即自身）。
        /// </summary>
        private static RECT ProbeRectOutside(RECT a, ScreenEdge edge)
        {
            int x = a.left, y = a.top, r = a.right, b = a.bottom;
            switch (edge)
            {
                case ScreenEdge.Left:   return new RECT { left = x - 1, top = y, right = x,     bottom = b };
                case ScreenEdge.Right:  return new RECT { left = r,     top = y, right = r + 1, bottom = b };
                case ScreenEdge.Top:    return new RECT { left = x, top = y - 1, right = r,     bottom = y };
                case ScreenEdge.Bottom: return new RECT { left = x, top = b,     right = r,     bottom = b + 1 };
                default:                return new RECT { left = x, top = y,     right = r,     bottom = b };
            }
        }
        #endregion
    }
}
