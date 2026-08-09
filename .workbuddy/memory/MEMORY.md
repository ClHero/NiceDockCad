# 项目长期记忆（NiceDockCad）

## 帮助 / ToolTip 架构
- ToolTip 文案单一信息源：`Help/HelpContent.cs`（static 嵌套类按模块分组，纯数据，不引用 UI/业务）。XAML 用 `ToolTip="{x:Static help:HelpContent+模块.键}"`（嵌套类用 `+`）；代码用 `ToolTipHelper.Set(el, HelpContent.模块.键)`。
- 图标按钮 ToolTip = 名称/路径 + `HelpContent.IconPage.IconHint` 功能提示。
- 皮肤：`App.xaml` 注册 `SkinDialog*` 画刷键；`SkinThemeManager` 按 `ActiveSkinId` 派生并整体替换资源，对话框/菜单用 `DynamicResource` 跟随。底色亮度 ≤0.6 走暗色分支（`Lighten` 提亮），避免 `Darken` 在暗底不可见。

## 日志架构
- 五级：`Debug(0)<Info(1)<Action(2)<Warn(3)<Error(4)`；`MinLevel=Info`（Debug 仅 `Debug.WriteLine`）。`Action` 级专用于用户操作审计。
- 门面 `AppLog.Action/Info/Warn/Error(category,msg)`（null-safe），MainWindow 构造时 `AppLog.Initialize(logger)` 绑定进程级单例；静态类（PageManagerService/IconPage/ButtonBuilder）经门面记日志。
- 分类常量 `LogCategory`（系统/页面/图标/皮肤/设置/窗口/热键/配置）；输出 `[HH:mm:ss.fff] [Level] [分类] msg`。落盘 `%LOCALAPPDATA%\NiceDockCad\Logs\yyyyMMdd.log`，保留 30 天。
- 页面一律用 ID（`PageMeta.Id`）标识，**不单独用 Title**；跨页移动日志带源/目标页 ID。
- 热键注册用 `_lastRegisteredHotkey` 守卫：组合键未变跳过重注册（避免设置保存时刷屏）。

## 构建注意
- 生成前关闭运行中的 `NiceDockCad.exe`。
- **沙箱构建**：safe-delete 钩子拦截一切删除/改名（含 `dotnet build` 内部 `CleanupCacheFiles`）→ 增量/二次构建报 MC1000。只要每次输出到**从未存在过的新目录**即可编译通过：
  `dotnet build -c Release -p:BaseIntermediateOutputPath=obj_xxx/ -p:BaseOutputPath=bin_xxx/`
- **新临时构建目录必须同步加入 csproj `<DefaultItemExcludes>`**（防残留 `.g.cs` 被 `**/*.cs` 通配重复编译，报 CS0102/CS0111/CS8646）。另 `<None Include="Config\**\*" Exclude="Config\**\*.cs">` 只复制数据文件。
- 本地构建：先删干净 `obj`/`bin`/`obj_*`/`bin_*` 再 `dotnet build -c Release`。

## 多显示器 / 窗口定位（核心）
- 分层：`MonitorService`（唯一碰 Win32）→ `WindowPositionService`（定位/贴边）→ `LayoutDecisionService`（吸附决策）→ `WindowDragService`（拖拽，仅 MainWindow 挂载）；`MainWindow` 组装注入。
- **坐标铁律**：WPF `window.Left/Top/ActualWidth` 是 **DIP**；WinForms `Screen.AllScreens` 与 `MonitorFromPoint/Rect/GetMonitorInfo`/`WM_WINDOWPOSCHANGING.wp` 是**物理像素**。两族各自内部自洽，**绝不交叉比较**。
  - DIP 族：`GetScreens()`（物理矩形经 `ToDipRect` 按各屏自身有效 DPI 换算）、`DecideLayout`、`SnapToEdgeIfNeeded`、`ClampToBounds`、`GetTotalWorkArea`。
  - 物理族：`IsOuterEdge`（`FindPhysicalRectByDevice` + `MonitorFromRect` 屏外 1px 探针）、`GetPhysicalWorkArea(AtPoint)`、拖拽钳制。
- **拖拽结束决策屏必须与拖拽夹取层同源（2026-08-09 修复跨屏误判）**：拖拽钳制用物理 Win32（`GetPhysicalWorkAreaAtPoint`），而布局决策原用 DIP `GetScreenAt`（`GetScreens`+`ToDipRect`），混合 DPI / 边界舍入下两套可能选出不同屏 → 拖到副屏却被重定位/吸附到主屏。修复：新增 `GetScreenAtPhysical(物理点)` 与 `GetScreenForWindow(window)`（窗口中心 DIP × 窗口 DPI 缩放 → 物理点 → `MonitorFromPoint`），`GetDecisionScreen`/`GetWorkAreaForWindow`/`PositionWindowOnLoad` 一律经它，与拖拽夹取层完全同源。
- **中间区域方向保持（2026-08-09）**：`DecideLayout` 未命中任何边缘时，排列/弹出方向按当前停靠模式推断（左/右→竖排，上/下/中→横排），不再无条件返回 `(Center,Horizontal)`——竖排停靠在屏幕右侧但未达吸附阈值（或该边为 seam 被忽略）时不再被强行切回横排。
- seam 忽略吸附仅"开启多屏"时生效：`!multiMonitorEnabled || monitor.IsOuterEdge(screen, edge)`。
- 多屏开：`SnapToEdgeIfNeeded` 夹 `GetTotalWorkArea()`（虚拟桌面工作区并集，可跨屏/跨 seam）；拖拽钳制按"拟移动矩形中心所在屏"分别夹（防副屏拖进任务栏）。多屏关且多屏：`GetDecisionScreen`=被锁定屏（`ResolvePreferred`），该屏四条边皆可吸附，`ClampToAllowedScreen` 锁定不跨屏。
- 重排后定位一律"就近边缘锚定"：`RefreshMainContainerSeamlessAsync` 开头 `CaptureEdgeAnchor`、末尾 `ReanchorAfterResize`（哪侧离屏边近锚哪侧、保留间距，再 clamp）。禁止左上角锚定。
- 弹窗跟随主界面所在屏：`CenterOwner` + `DialogOwnerHelper.ApplyOwner`；工作区查询用 `MonitorService.GetWorkAreaAt/GetWorkAreaForWindow`（勿用 `SystemParameters.WorkArea`，恒为主屏）。
- 跨屏移动埋点：`AppLog.Action(LogCategory.Window, "主界面跨屏移动｜从 … 到 …")`。
