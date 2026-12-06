# NiceDockCad 说明

> 当前版本：**v1.0.5**
> 前往 [Releases 页面](https://github.com/ClHero/NiceDockCad/releases/latest) 下载最新版本。
> 本程序为个人开源项目，未做商业代码签名，Windows 可能提示安全警告，点击'仍要运行'即可，源码完全公开透明。
> 一款基于 .NET 8 的 Windows 桌面停靠栏（Dock）应用：可在屏幕四边停靠，按页面（Page）组织图标，
> 支持图标拖拽重排、文件夹扫描成页、多屏吸附、皮肤切换、全局热键与系统托盘。
> 本文档基于源码整理（构建产物与临时目录不在此列）。

---

## 一、技术栈

- **框架**：.NET 8 / `net8.0-windows`，WPF（`UseWPF`）+ WinForms（`UseWindowsForms`）混合
- **DPI 模式**：Per-Monitor DPI Awareness V2 —— WPF 坐标为 **DIP（逻辑像素）**，`Screen.AllScreens`/Win32 消息为**物理像素**，两套坐标系必须各自内部自洽
- **原生互操作**：`user32` / `shell32` / `shcore` P/Invoke（多屏、全局热键、Shell 图标、拖拽数据）
- **配置持久化**：JSON 文件（`o_app.json`、各页面 JSON、`layout_cache.json`）
- **日志**：进程级单例门面，落盘 `%LOCALAPPDATA%\NiceDockCad\Logs\yyyyMMdd.log`

---

## 二、目录结构树

```
NiceDockCad/
├─ App.xaml / App.xaml.cs            # 应用入口：资源字典、皮肤初始化、启动
├─ MainWindow.xaml / MainWindow.xaml.cs  # 主窗口（停靠栏容器）：组装所有服务、事件路由、多屏定位入口
├─ AssemblyInfo.cs                   # WPF 主题资源定位程序集特性
├─ NiceDockCad.csproj / .sln         # 工程与解决方案（版本唯一来源：<Version>，当前 1.0.5）
│
├─ Config/                           # 配置模型与数据访问
│  ├─ AppConfig.cs                   # 应用配置模型（皮肤/缩放/多屏/热键/布局等）
│  ├─ PageMeta.cs                    # 页面元数据（Id/Name/Path/Icon…）
│  ├─ LayoutCache.cs                 # 页面布局缓存模型（宽高/按钮偏移/是否已测量）
│  ├─ SkinDefinition.cs              # 皮肤定义 + 内置皮肤库 SkinCatalog
│  ├─ BuiltInIconDefinition.cs       # 内置图标定义
│  ├─ IConfigService.cs / JsonConfigService.cs   # 配置读写接口与 JSON 实现
│  ├─ IPageManagerService.cs / PageManagerService.cs  # 页面管理接口与实现（CRUD/排序）
│  ├─ IconCacheManager.cs            # 图标数据（IconData）与弹窗实例（PageInstances）的底层存储，
│  │                                 #   业务代码统一经 IconDataStore / IconPageRegistry 访问
│  ├─ IconLayoutStore.cs             # 图标布局存储
│  ├─ DefaultPageProvider.cs         # 首次启动默认页面初始化
│  ├─ Runtime/                       # 运行时配置占位目录（实际数据存 %LOCALAPPDATA%）
│  ├─ app.json                       # 应用配置实际文件（%LOCALAPPDATA%\NiceDockCad\Config\app.json）
│  └─ Pages/page_test001.json        # 页面示例数据
│
├─ Core/
│  ├─ ErrorHandling/
│  │  ├─ ErrorCollector.cs           # 错误收集（汇总校验/导入错误）
│  │  └─ ErrorPresenter.cs           # 错误呈现（弹窗展示收集到的错误）
│  ├─ Helpers/                       # 通用辅助工具（无业务状态）
│  │  ├─ NativeMethods.cs            # Win32 P/Invoke 声明集中地（全项目唯一，勿在业务文件重复声明）
│  │  ├─ AppInfo.cs                  # 程序版本唯一读取入口（csproj <Version> → 统一显示）
│  │  ├─ PathHelper.cs               # 路径解析（GetFullPath 基于程序基目录）
│  │  ├─ ButtonBuilder.cs            # 创建页面按钮/添加按钮/Logo 元素（毛玻璃圆角）
│  │  ├─ UIRenderHelper.cs           # UI 渲染辅助（毛玻璃/模糊/圆角）
│  │  ├─ HotkeyHelper.cs             # 热键 MOD_*/VK_* 常量与辅助
│  │  ├─ ShortcutHelper.cs           # .lnk 快捷方式创建/解析
│  │  ├─ IconHelper.cs / IconDialogHelper.cs / ImageImportHelper.cs  # 图标/图片导入辅助
│  │  ├─ AutoStartHelper.cs          # 开机自启注册
│  │  ├─ DialogOwnerHelper.cs        # 弹窗 Owner + 屏幕跟随
│  │  ├─ PageValidator.cs            # 页面元数据校验
│  │  ├─ UniqueNameHelper.cs         # 唯一命名（防冲突）
│  │  └─ JsonOptionsCache.cs         # JSON 序列化选项/缓存
│  └─ Services/                      # 有状态业务服务
│     ├─ MonitorService.cs           # 多屏拓扑与坐标（DIP 族 + 物理族，Win32 多屏感知）
│     ├─ WindowPositionService.cs    # 窗口定位/吸附/钳制（SnapToEdgeIfNeeded, ClampToBounds）
│     ├─ WindowDragService.cs        # 主窗口拖拽（WM_WINDOWPOSCHANGING 物理钳制）
│     ├─ LayoutDecisionService.cs    # 停靠布局决策（横/竖排方向、滞回阈值）
│     ├─ LayoutCacheService.cs       # 页面尺寸预计算/缓存（layout_cache.json，尺寸公式见 IconPageMetrics）
│     ├─ IconPageMetrics.cs          # 弹窗网格常量与尺寸公式唯一来源（渲染与预计算共用）
│     ├─ MainUiBuilderService.cs     # 主界面 StackPanel 构建（Logo+页面按钮+添加按钮）
│     ├─ DockContextMenuService.cs   # 停靠栏右键菜单构建
│     ├─ TrayIconService.cs          # 系统托盘（NotifyIcon，双击显隐/右键菜单）
│     ├─ GlobalHotkeyService.cs      # 全局热键（RegisterHotKey + WndProc WM_HOTKEY）
│     ├─ LogoService.cs              # Logo 元素创建（跟随皮肤）
│     ├─ SkinService.cs / SkinThemeManager.cs  # 皮肤加载与主题配色画刷下发
│     ├─ IconCacheService.cs         # 图标缓存清理（只负责清空磁盘+内存缓存；读写走 IConfigService + IconDataStore）
│     ├─ IconDataStore.cs            # 页面图标数据的内存存储（取代直接操作 IconCacheManager.IconData）
│     ├─ IconPageRegistry.cs         # 弹窗实例注册表（取代直接操作 IconCacheManager.PageInstances）
│     ├─ IconPageTransitionService.cs# 页面切换动画编排（双实例交叉过渡、降级判定）
│     ├─ IconExtractService.cs       # 图标提取（exe/lnk→PNG 字节）+ 占位图标
│     ├─ IconDragService.cs          # 图标拖拽 + 槽位吸附重排（含跨页移动/拖出桌面）
│     ├─ PageButtonDropRegistry.cs   # 页面按钮拖放目标注册表（跨页移动命中检测/高亮）
│     ├─ ShellItemService.cs         # IShellItem 封装（图标含覆盖层、打开、属性、移动复制、Shell 拖拽数据）
│     ├─ ShellContextMenuService.cs  # 图标上的系统右键菜单
│     ├─ FolderScanService.cs        # 文件夹扫描（exe/lnk）+ 增量对比（当前保留，自动归类方向会用）
│     ├─ CoordinateHelper.cs         # 坐标转换（DIP↔物理、屏幕点换算）
│     ├─ AppLog.cs                   # 日志门面（分级、null-safe）
│     └─ LoggerService.cs            # 日志底层实现（落盘）
│
├─ Dialogs/                          # 模态对话框（xaml + xaml.cs 成对）
│  ├─ AddPageDialog                  # 新建页面
│  ├─ EditPageDialog                 # 编辑页面（名称/路径/图标等）
│  ├─ ManagePagesDialog              # 管理页面（列表/排序/删除）
│  ├─ SettingsDialog                 # 设置（皮肤/缩放/多屏/热键/自启…；「打赏」选项卡默认隐藏，仅代码可打开）
│  ├─ CropImageDialog                # 图片裁剪（导入图标时裁剪）
│  └─ ConfirmDialog                  # 通用确认
│
├─ Help/                             # 帮助与提示
│  ├─ HelpContent.cs                 # ToolTip 文案单一信息源（static 嵌套类按模块分组）
│  └─ ToolTipHelper.cs               # ToolTip 设置辅助（Set 扩展方法）
│
├─ UI/
│  ├─ IconPage.xaml(.cs)             # 图标页面弹窗主文件（Popup）：常量/字段/构造/生命周期、选中与打开、跨页移动、刷新
│  └─ IconPage.*.cs                  # 按职责拆分的 partial class 分部：
│     ├─ Rendering.cs                # 异步图标加载、Canvas 渲染、布局恢复、拖入拖出
│     ├─ Rename.cs                   # 键盘快捷键、F2 内联重命名
│     ├─ ContextMenu.cs              # 图标项/页面空白区右键菜单
│     ├─ KeyboardHook.cs             # 低层全局键盘钩子、前台/焦点判定
│     ├─ QuickLook.cs                # QuickLook 空格预览桥接（命名管道 + 置顶兜底）
│     ├─ Positioning.cs              # 尺寸计算、四方向定位、智能翻转、边界钳制
│     ├─ Visuals.cs                  # 图标瓦片视觉、悬停/选中态
│     ├─ FolderWatch.cs              # 文件夹变更的增量同步接线
│     ├─ Hover.cs                    # 过渡黑区光标走廊判定、关闭复查代数
│     ├─ Transition.cs               # 页面切换动画实例侧（起点布置/滑入/淡出/收尾）
│     ├─ Clipboard.cs                # 剪切/复制/粘贴
│     ├─ FileDrop.cs                 # Win32 WM_DROPFILES 文件拖放
│     └─ RecycleBin.cs               # 删除到回收站
│
├─ NiceDockCad.Tests/                # 单元测试（xunit，已加入 sln）
│  ├─ IconPageMetricsTests.cs        # 弹窗尺寸公式/缩放回退
│  ├─ HotkeyHelperTests.cs           # 热键解析/生成/展示
│  ├─ UniqueNameHelperTests.cs       # 唯一命名（真实临时目录）
│  ├─ PathHelperTests.cs             # 路径正逆运算
│  └─ PageValidatorTests.cs          # 页面校验规则
│
├─ Resources/
│  ├─ Main/                          # 主 Logo 与各皮肤 Logo 图片、logo.ico
│  ├─ PageButtons/                   # 内置页面按钮图标（*.png，新增即自动打包）
│  └─ PayImg/                        # 打赏二维码图片（微信/支付宝 6.6/8.8/66 元），对应「打赏」选项卡
│
└─ tools/
   ├─ gen_logo_midnight.py           # 生成「深夜模式」Logo
   └─ generate-icon.py               # 图标生成脚本
```

---

## 三、核心模块功能说明

### 1. 应用骨架
| 文件                   | 功能                                                                                                                                            |
| ---------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------- |
| `App.xaml(.cs)`        | 应用入口；合并资源字典、初始化皮肤（`SkinThemeManager.Apply`）、构建主窗口                                                                      |
| `MainWindow.xaml(.cs)` | 停靠栏主窗口；组装 Monitor/WindowPosition/WindowDrag/LayoutDecision 等分层服务，路由托盘、菜单、热键、页面按钮事件；多屏「决策屏/钳制」的装配点 |
| `AssemblyInfo.cs`      | WPF/WinForms 主题资源定位特性                                                                                                                                                   |

### 2. 配置与数据（`Config/`）
- **`AppConfig.cs`**：唯一的应用配置模型——`ActiveSkinId`、`IconScale`、`PageButtonSize`、`MultiMonitorEnabled`、`IconPagePlacement`、`IconPageMaxHeightRatio`、热键、自启开关等，全部由 `JsonConfigService` 读写到 `o_app.json`。
- **`PageMeta.cs` / `PageManagerService.cs`**：页面=一组图标的容器；模型含 Id/名称/目标路径/图标；服务负责 CRUD 与顺序（`PagesOrder`）。
- **`LayoutCache.cs` / `LayoutCacheService.cs`**：页面宽高、按钮偏移的缓存模型与后台预计算；**尺寸公式与常量统一来自 `IconPageMetrics`**（渲染与预计算共用一份，改网格规格只改一处，不再有"两处同步"问题）。
- **`SkinDefinition.cs`**：皮肤定义 + `SkinCatalog` 内置皮肤库（默认 + 6 套换色皮肤，共 7 套 Logo：`logo.png`/`logo_cream.png`/`logo_cyan.png`/`logo_blue.png`/`logo_lavender.png`/`logo_strawberry.png`/`logo_midnight.png`），新增皮肤只需在此追加。
- **`IconCacheManager.cs`**：图标数据（`IconData`）与弹窗实例（`PageInstances`）的底层存储；业务代码不直接碰，统一经 `IconDataStore` / `IconPageRegistry` 访问。

### 3. 多屏与窗口定位（`Core/Services`）
> 设计铁律：**DIP 族**（`Screen.AllScreens` + WPF 坐标）与**物理族**（Win32 `MonitorFromRect`/`GetMonitorInfo`/`WM_WINDOWPOSCHANGING.wp`）各自内部自洽，不在比较中交叉。
- **`MonitorService.cs`**：唯一封装屏幕拓扑。DIP 族（`GetScreens`/`GetScreenAt`/`DecideLayout`/`GetTotalWorkArea`，经 `ToDipRect` 按各屏有效 DPI 换算）；物理族（`IsOuterEdge` 物理探针判定 seam、`GetPhysicalWorkArea`/`GetPhysicalWorkAreaAtPoint` 按屏取物理工作区）——这是修复「右下角误吸附 seam」「副屏越过任务栏」两套 Bug 的核心。
- **`WindowPositionService.cs`**：`SnapToEdgeIfNeeded`（seam 忽略仅在开启多屏时生效）、`ClampToBounds`、`GetTotalWorkArea` 并集钳制。
- **`WindowDragService.cs`**：主窗口拖拽，仅 `MainWindow` 挂载；`WM_WINDOWPOSCHANGING` 中经 `DragBoundsProvider`（物理像素）按「拟移动矩形中心所在屏」钳制。
- **`LayoutDecisionService.cs`**：`DecideLayout` 按主窗口停靠边缘返回弹窗方向（左→右弹、右→左弹、上→下弹、下→上弹，含 50/80px 滞回）；中间区域保持当前排列方向不强制切。

### 4. 主界面与图标互动
- **`MainUiBuilderService.cs`**：异步构建主 `StackPanel`（Logo + 各页面按钮 + 添加按钮），方向随 `IconOrientation`。
- **`ButtonBuilder.cs`**：创建毛玻璃圆角页面按钮 / 添加按钮 / Logo 元素，并挂 `IconPage` 与拖拽行为。
- **`IconPage.xaml(.cs)`（v1.0.4 起按职责拆分为 10 个 partial 文件，主文件约 1,100 行）**：图标页面弹窗（`Popup`）；主文件负责常量/字段/构造/生命周期、选中与打开、跨页移动、刷新；`Rendering`（图标渲染）/`Rename`（F2 重命名）/`ContextMenu`/`KeyboardHook`/`QuickLook`/`Positioning`（尺寸与定位）/`Clipboard`/`FileDrop`/`RecycleBin`/`Visuals`（瓦片视觉）/`FolderWatch`（文件夹变更增量同步）各司其职。尺寸计算、相对按钮定位、智能翻转与按屏边界钳制见 `Positioning.cs`。
  - **图标选中/重命名视觉（v1.0.2 强化）**：图标 `Button` 使用自定义 `ControlTemplate`，边框完全由代码控制（hover 与 selected 视觉连续，不再出现「选中后边框缩小」）；选中/未选中/编辑三态图标位置固定；重命名（`F2`）时编辑框随文件名行数增高、向下遮挡下方图标，整个弹窗边框不增长；编辑框内双击仅选中文本，不会误触发打开应用。
- **`IconDragService.cs`**：图标拖拽 + 槽位吸附重排（腾讯桌面整理同款），含跨页面移动与拖出到桌面（`DoDragDrop` + `CFSTR_SHELLIDLIST`）；`RenderTransform` 位移、动画过渡、ESC 取消回弹、异常紧急回滚；编辑态经 `suppressDrag` 谓词跳过拖拽，使鼠标可在编辑框内选择文本。
- **`PageButtonDropRegistry.cs`**：页面按钮拖放目标注册表，供 `IconDragService` 做跨页命中检测与高亮。
- **`IconPageTransitionService.cs` / `UI/IconPage.Transition.cs`（页面切换动画 · 方案 B 双实例交叉过渡）**：切换页面时旧页 160ms 淡出、新页 200ms `CubicEase EaseOut` 从旧页位置滑入并轻微淡入，观感近似「同一个框架移动到新按钮」，但**每页仍保留独立缓存 Popup 实例**（滚动位置、选中态、watcher、键盘钩子都不需要快照/恢复）。位移作用在 `Popup.HorizontalOffset/VerticalOffset` 上（移动原生 HWND），不能用 `RootBorder.RenderTransform`——后者会被 Popup 窗口边界裁切。起点在 `IsOpen=true` 后**同步**布置、动画延后一帧启动，避免「先在新位置闪一帧再跳回旧位置」；动画期间 `_transitionHold` 抑制自动关闭与 hover 互斥，旧页由 `PrepareFadeOut` 打标记避免被立刻关掉。方向翻转、跨工作区、位移超过 1400 DIP 时自动降级为淡入淡出（规则见 `IconPageMetrics.CanSlideBetween` / `SlideStartOffset`）。设置里可用「页面切换使用滑动过渡动画」开关关闭，关闭后退化为原来的隐藏→显示。

### 5. 图标与 Shell 集成
- **`IconExtractService.cs`**：从 exe/lnk/文件夹提取系统图标 → PNG 字节；失败回退占位图标（`.lnk` 解析目标路径）。
- **`IconCacheService.cs`**：图标缓存清理服务——只负责「清空全部图标缓存」（磁盘 + 内存两层）；缓存的实际读写走 `IConfigService`（`Cache/page_{id}_cache.json`，内容为 JSON）+ `IconDataStore` 内存层。
- **`ShellItemService.cs`**：封装 `IShellItem`——获取带覆盖层的图标、显示名称/路径、打开（`ShellExecuteEx`）、属性、移动/复制（`SHFileOperation`）、构建 Shell 拖拽数据。
- **`ShellContextMenuService.cs`**：Windows 经典 Shell 右键菜单。支持单图标、多选（`GetUIObjectOf` 传多个相对 PIDL）、文件夹背景菜单（`IShellView::GetItemObject(SVGIO_BACKGROUND)`）、`IntPtr hwnd` 重载（IconPage 是 Popup 而非 Window）、`InvokeVerb`（delete/properties）与 `RenameViaShell`（`IShellFolder.SetNameOf` + `SHGDN_FORPARSING`，返回由 `ILCombine`/`SHGetPathFromIDListW` 解析出的**磁盘实际新路径**，避免按自拼文件名误判成功）。菜单里的 `rename` 动词在第三方宿主无法启动就地编辑（Shell 索取 `IShellBrowser` 失败，返回 `E_NOINTERFACE`/`E_NOTIMPL`），由服务拦截后回调宿主的内联编辑框；识别走双通道 —— `GetCommandString` 的 ANSI/Unicode 动词名 + `QueryContextMenu` 生成的菜单项显示文本/命令 ID（`NativeMethods.GetMenuItemInfoW`，规则见 `ShellMenuVerbResolver`，兼容中英文与助记符），`E_NOINTERFACE`/`E_NOTIMPL` 再作最终兜底；`TrackPopupMenuEx` 只用 `TPM_LEFTBUTTON`，右键点选项不会执行。菜单消息经 `HwndSource.AddHook` 转发 `IContextMenu2/3`，并挂最小 `IServiceProvider` 站点；任何失败返回 false，由调用方回退到内置 WPF 菜单。
- **`ShellFolderWatcher.cs`**：`FileSystemWatcher` 驱动文件夹变更监听。删除 / 改名在 IconPage 里增量改单个 `CachedIcon`（零扫描），新增 / 内容变化走 250ms 节流的静默刷新；Popup 关闭停监听，Dispose 释放。替代零引用的 `FolderScanService` 轮询方向，使图标页与外部 Explorer 实时一致。
- **`FolderScanService.cs`**：扫描目录下的 exe/lnk，支持增量对比（新增/删除/修改）；当前零引用保留，供"自动归类"功能方向复用。

### 6. 皮肤与外观
- **`SkinThemeManager.cs`**：据 `ActiveSkinId` 计算对话框/右键菜单/输入控件的配色画刷，按背景亮度自动区分亮/暗策略，整体替换 `Application.Resources`，`DynamicResource` 自动跟随。
- **`SkinService.cs`**：皮肤加载/应用封装。
- **`LogoService.cs`**：创建 Logo 元素，按当前皮肤加载对应 Logo 图片。

### 7. 系统整合
- **`TrayIconService.cs`**：WinForms `NotifyIcon`；双击显隐 Dock、右键菜单（新建/管理页面/设置/退出）。
- **`GlobalHotkeyService.cs`**：Win32 全局热键，挂接主窗口 `WndProc(WM_HOTKEY)`，支持改键重注册。
- **`DockContextMenuService.cs`**：停靠栏右键菜单（锁定/解锁、新建、管理、设置、退出），统一套用皮肤画刷。
- **辅助**（`Helpers/`）：`AutoStartHelper`（开机自启）、`HotkeyHelper`（热键常量）、`ShortcutHelper`（lnk）、`DialogOwnerHelper`（弹窗屏幕跟随）、`CoordinateHelper`（坐标换算，位于 `Core/Services`）、`PathHelper`（路径）、`UIRenderHelper`（毛玻璃效果）、`PageValidator`/`UniqueNameHelper`/`JsonOptionsCache` 等。

### 8. 对话框（`Dialogs/`）
新建/编辑/管理页面、设置（皮肤/缩放/多屏/热键/自启）、图片裁剪、通用确认——均为 xaml + xaml.cs 成对。
- **`SettingsDialog`（打赏选项卡，v1.0.2）**：「打赏」`TabItem` 命名为 `RewardTab` 并在构造函数中默认 `Visibility=Collapsed`——普通打开设置时不可见，Tab 自动跳过。提供代码打开入口：
  - `MainWindow.OpenSettings(bool openRewardTab = false)`：统一入口；`openRewardTab:true` 时打开并定位到打赏选项卡。
  - `SettingsDialog.ShowRewardTab()`：在已打开的实例上即时显示并选中打赏选项卡。

### 9. 帮助与日志
- **`Help/HelpContent.cs` + `ToolTipHelper.cs`**：ToolTip 文案单一信息源，XAML 用 `{x:Static}`、代码用 `ToolTipHelper.Set`。
- **`Core/Services/AppLog.cs` + `LoggerService.cs`**：分级日志门面（Debug/Info/Action/Warn/Error），`Action` 级用于用户操作审计，落盘 `Logs/yyyyMMdd.log`，保留 30 天。
- **`Core/ErrorHandling/`**：`ErrorCollector` 收集、`ErrorPresenter` 弹窗展示校验/导入错误。

### 10. 资源与工具
- **`Resources/Main/`**：`logo.ico` 及 7 套皮肤 Logo（`logo.png`/`logo_*.png`）。
- **`Resources/PageButtons/`**：内置页面按钮图标（新增 PNG 即自动打包）。
- **`Resources/PayImg/`**：打赏二维码图片（微信 `wx_*`、支付宝 `zp_*`，面额 6.6/8.8/66 元），供「打赏」选项卡展示。
- **`tools/`**：`gen_logo_midnight.py`（生成深夜模式 Logo）、`generate-icon.py`（图标生成）。

---

## 四、关键架构要点

1. **分层定位**：`MonitorService`（唯一碰 Win32）→ `WindowPositionService`（定位/吸附）→ `LayoutDecisionService`（方向）→ `WindowDragService`（拖拽钳制）→ `MainWindow`（装配）。
2. **两坐标系分治**：DIP 族与物理族各自自洽，混合 DPI 多屏下不再错位（详见 `MonitorService.cs` 顶部注释与 `MEMORY.md`）。
3. **图标拖拽**：仅用 `RenderTransform` 位移、`Mouse.Capture` + try-finally 释放、ESC 回弹、跨页移动经 `PageButtonDropRegistry` 命中 + `MoveToOtherPageHandlers` 回调；编辑态由 `suppressDrag` 谓词豁免，保证编辑框内可正常选择文本。
4. **配置驱动 UI**：皮肤/缩放/多屏/热键/布局均由 `AppConfig` 驱动，JSON 持久化；对话框改动即时写回并触发 UI 刷新。

---

## 五、安装（面向最终用户）

> 不想从源码编译？直接下载绿色单文件即可运行，无需安装向导、无需单独安装 .NET 运行时。

### 1. 系统要求
- **操作系统**：Windows 10 1803 及以上（build ≥ 17134，亚克力模糊所需）或 Windows 11。
- **运行时**：程序以 **单文件自包含（Self-Contained）** 方式发布（`win-x64`），.NET 8 运行时已内嵌，**无需**在系统中单独安装 .NET Runtime。
- **权限**：普通用户权限即可运行，配置写入当前用户目录 `%LOCALAPPDATA%\NiceDockCad`，不写注册表系统区（开机自启仅写入当前用户 `Run` 键）。

### 2. 获取程序
前往 [Releases 页面](https://github.com/ClHero/NiceDockCad/releases/latest) 下载最新版 `NiceDockCad.exe`（单文件发布，约数十 MB）。

### 3. 运行
- **直接双击 `NiceDockCad.exe`** 即可启动，无安装过程，可放在任意目录（U 盘也能带走）。
- 首次启动会在 `%LOCALAPPDATA%\NiceDockCad\` 下生成配置文件与日志目录。
- 启动后停靠栏默认出现在屏幕某一边；同时系统托盘出现图标，双击显隐、右键出菜单。

### 4. 关于安全警告
本程序为**个人开源项目，未做商业代码签名**。Windows SmartScreen / 杀毒软件可能提示「未知发布者」警告——这是正常的，点击「仍要运行 / 允许」即可。**全部源码公开透明**，可自行审查或编译验证。

### 5. 卸载
- 退出程序（托盘右键 → 退出）。
- 删除 `NiceDockCad.exe` 及数据目录 `%LOCALAPPDATA%\NiceDockCad\` 即可，不残留系统设置。
- 若曾开启开机自启，可在「设置 → 常规」中关闭，或手动清理注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的对应项。

### 6. 开机自启
「设置」对话框 → 常规选项卡 → 勾选「开机自启」，`AutoStartHelper` 会写入当前用户 `Run` 键；取消勾选即移除。

---

## 六、从源码构建

- 工程为 `WinExe` + `net8.0-windows`，需 Windows 环境；**版本号唯一来源是 `NiceDockCad.csproj` 的 `<Version>`（当前 `1.0.5`）**，`AssemblyVersion`/`FileVersion` 由 SDK 自动派生，运行时统一经 `Core/Helpers/AppInfo.Version` 读取（设置界面 / 反馈问卷 / 启动日志三处显示一致）。
- 直接用标准目录构建即可：`dotnet build NiceDockCad.csproj -c Release`（产物 `bin\Release\net8.0-windows\win-x64\`），首次与增量构建均已验证通过。
- **单元测试**：`dotnet test NiceDockCad.Tests/NiceDockCad.Tests.csproj -c Release`（57 个用例，覆盖尺寸公式 / 热键 / 唯一命名 / 路径 / 页面校验）。改上述纯函数前先跑测试。
- `NiceDockCad.csproj` 的 `<DefaultItemExcludes>` 为 4 条通配 `obj_*\**`、`bin_*\**`、`publish_*\**`、`NiceDockCad.Tests\**`（末条用于排除同目录下的测试项目源码）。标准的 `obj\`/`bin\` 由 SDK 依 `BaseIntermediateOutputPath`/`BaseOutputPath` 自行排除。**无需新建临时构建目录**。
- `Resources/**/*.png` 以 `EmbeddedResource` 嵌入程序集（单文件发布兼容），经 `Assembly.GetManifestResourceStream("NiceDockCad.Resources....")` 读取。
- 调试期可开启 `Debug.WriteLine`（`[MainWindow]`/`[Drag]`/`[WindowPosition]`/`[Monitor]` 等标签）观察多屏决策屏/命中边/钳制边界。
- 本地部署前请先关闭正在运行的 `NiceDockCad.exe` 再复制产物。

---

## 七、快速上手与使用示例

### 示例 1：首次启动与基本形态
启动后会出现一条**屏幕边缘停靠栏**（Dock），以及系统托盘图标：
- **双击托盘图标** 或按默认全局热键 **`Shift + `` `（反引号）** 显隐主界面。
- 停靠栏可**拖到屏幕任意一边**吸附停靠；在屏幕中间区域松手则保持当前排列方向。

### 示例 2：新建与管理页面
- 右键停靠栏 → **新建页面**，按向导指定「页面名称 + 目标文件夹路径」，该文件夹下的 `exe`/`lnk` 会扫描成图标。
- 右键停靠栏 → **管理页面**，可重命名、排序、删除页面（删除走统一确认框，带页面标题）。

### 示例 3：往页面里添加图标
- 点击页面按钮打开图标弹窗，将 `exe` / `lnk` / 文件夹**直接拖入**弹窗（Win32 层 `WM_DROPFILES` 实现）。
- 或右键弹窗空白处 → **添加**，从文件选择器选取。

### 示例 4：页面按钮拖拽排序（v1.0.5 体验升级）
- 在停靠栏上**长按某个页面按钮约 1 秒**（图标内进度条充满）即进入可拖拽态；
- 拖动时**相邻按钮以动画实时让位**（手机桌面式补位），被拖按钮浮在顶层，**不再显示插入线**；
- 松手即在面板内原地完成重排，顺序实时写入 `AppConfig.PagesOrder` 并刷新（仅页面数 > 3 且未锁定主界面时启用）。

### 示例 5：图标拖拽重排 / 跨页移动 / 拖出桌面
- 在图标弹窗内**拖动图标**，经过相邻图标中线时槽位吸附重排（`ESC` 取消回弹）；
- 拖到**另一个页面按钮**上松手 → 移动到该页面（腾讯桌面整理同款跨页移动）；
- 直接拖出弹窗到**桌面空白处** → 生成对应快捷方式。

### 示例 6：重命名与空格预览
- 选中图标按 **`F2`** 进入内联重命名，编辑框随文件名行数增高、向下遮挡，弹窗边框不增长。
- 选中图标按 **空格** 调起 **QuickLook** 预览（命名管道 + 置顶兜底）。

### 示例 7：修改全局热键
「设置 → 热键」中点击热键输入框，按下新组合（需含至少一个修饰键 `Win/Ctrl/Alt/Shift`），保存后立即重注册；默认 `Shift + `` ` 是为规避与 Windows PowerShell 的 `Win + `` ` 冲突。

### 示例 8：皮肤、主题与亚克力
- 「设置 → 皮肤」提供 **7 套**皮肤（默认 / 奶油 / 青 / 蓝 / 薰衣草 / 草莓 / 深夜），切换后对话框、菜单、托盘配色统一跟随派生。
- 「设置 → 主题」可选 **浅色 / 深色 / 跟随系统**；与皮肤为互斥单选。
- 主窗口与图标弹窗支持 **亚克力模糊**（Windows 10 1803+），不支持时自动降级为实色 + 透明度。

### 示例 9：多显示器
- 「设置 → 多显示器」开启后，停靠栏可拖到不同屏幕并各自吸附；
- 拖拽结束按「拟移动矩形中心所在屏」决策，避免跨屏误锚定主屏、布局方向误翻转。
- 关闭多显示器但存在多块屏时，可用下拉框选定单一显示器，跨屏拖拽默认关闭。

### 示例 10：检查更新与反馈
「设置 → 关于」提供**检查更新**按钮（打开 GitHub 项目主页比对最新 Release），以及反馈问卷入口。

---

## 八、贡献指南

欢迎以 Issue、PR 或文档修订参与本项目。NiceDockCad 是个人开源项目，代码风格偏中文注释、务实优先。

### 1. 开发环境
- **系统**：Windows 10/11（需构建亚克力相关 Win32 调用）。
- **SDK**：[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。
- **IDE**：Visual Studio 2022（勾选「.NET 桌面开发」）或 VS Code + C# Dev Kit。

### 2. 获取与构建
```bash
git clone https://github.com/ClHero/NiceDockCad.git
cd NiceDockCad
dotnet build NiceDockCad.csproj -c Release
# 产物：bin/Release/net8.0-windows/win-x64/NiceDockCad.exe
```
> 发布单文件：`dotnet publish NiceDockCad.csproj -c Release -r win-x64 --self-contained true`（已在 `csproj` 预置 `PublishSingleFile`/`SelfContained`/`RuntimeIdentifier`）。

### 3. 运行测试
```bash
dotnet test NiceDockCad.Tests/NiceDockCad.Tests.csproj -c Release
```
- 当前 **178 个 xunit 用例**，覆盖 `IconPageMetrics`（尺寸公式/缩放回退、走廊几何、滚动夹取、紧凑排列、切换动画降级与起点）、`HotkeyHelper`、`UniqueNameHelper`、`PathHelper`、`PageValidator`，以及原生菜单配置、悬停走廊、滚动位置、重命名命名规则、Shell 动词识别、紧凑布局等回归。
- **修改上述纯函数前先跑测试**；扩展行为请先补用例。CI 理念：文档与测试随功能在同一 PR 落地。

### 4. 编码约定（务必遵守）
- **分层**：业务状态放 `Core/Services`，无状态工具/P-Invoke 放 `Core/Helpers`（P/Invoke **唯一**声明地 `NativeMethods.cs`，业务文件不得重复声明）。
- **配置驱动**：皮肤/缩放/多屏/热键/布局等走 `AppConfig`，JSON 持久化；写盘须经 `JsonConfigService` 的 **static `SemaphoreSlim` 写锁** + 独立临时文件名。
- **文件替换**：一律单步 `File.Move(tmp, path, overwrite: true)`，**禁止「先删后移」**。
- **异步安全**：`async void` 事件处理器必须自带 `try-catch`（异常冒到 Dispatcher 会崩）。
- **多屏坐标铁律**：WPF 坐标（DIP）与 Win32 物理像素**各自自洽，绝不交叉比较**；拖拽决策屏与夹取层必须同源。
- **设计系统 NDDS**：UI 组件只引用语义令牌（`Surface.*`/`Text.*`/`Border.*`/`Accent.*`）；颜色派生集中在 `SkinThemeManager.ApplyShellPalette`，禁止各控件自行从皮肤色计算。
- **图标瓦片**：`ND.IconTile` 模板禁止用 Setter 改 `Root.Background`（会替换图标），悬停只改 `HoverOverlay`。
- **版本号**：升级只需改 `NiceDockCad.csproj` 的 `<Version>` 一处，运行期统一经 `AppInfo.Version` 读取。

### 5. 提交信息规范
参考历史提交，使用中文、语义化前缀：
- `Vx.y.z` / `vx.y.z`：版本发布与里程碑（如 `v1.0.4`）。
- `feat:` / `fix:` / `docs:` / `chore:`：功能 / 修复 / 文档 / 杂项（如 `docs 完善readme说明`、`fix:修复资源图片加载失败`）。
- 单 PR 聚焦一件事；大重构请在描述中说明「编译等价 / 行为不变」等验证结论。

### 6. 反馈与 issue
- Bug 反馈请附：**系统版本 + 构建版本（设置 → 关于）+ 复现步骤 + 日志**（`%LOCALAPPDATA%\NiceDockCad\Logs\yyyyMMdd.log`）。
- 功能建议请在 Issue 中描述使用场景与痛点，而非仅列功能点。

---

## 九、版本与更新记录

### v1.0.5
- **页面按钮拖拽重排体验升级**：由「插入指示线」方案改为**邻居实时补位（手机桌面式动画）**——按住页面按钮满 **1 秒**（原 3 秒）进入可拖拽态；拖拽时邻居按钮以约 120ms 缓动动画实时让出一个槽位，被拖按钮浮于顶层（`ZIndex=9999`），**不再显示插入线**。视觉更跟手、更像原生桌面。
- **修复向后拖拽视觉错位**：旧版「`i >= slot` 全部右移」在向后拖时会让中段邻居也整体右移一格，造成被拖按钮与邻居间出现 **2 个空位**的错位；新逻辑按**原列表索引区间**判定「谁该让位」，槽位判定基于邻居的**目标位置**（而非原始位置），避免补位动画进行中的抖动与误判。
- **消除重排卡顿**：拖拽结束改为在面板内**原地完成排序**（仅调用 `UpdateButtonOffsetsFromUIAsync` 更新按钮偏移缓存供 `IconPage` 定位），不再触发整界面无感重建，消除此前多秒卡顿；`PageButtonDragService` 在拖拽态抑制 `PageButtonDropRegistry.SetHighlight`，避免覆盖补位变换。
- **版本标记**：`NiceDockCad.csproj` 的 `<Version>` 由 `1.0.4` 提升至 `1.0.5`。

### v1.0.4
- **架构与代码卫生（核心重构批次）**：
  - **`IconPage` 3,863 行巨石文件拆分为 10 个 partial 文件**（主文件约 1,100 行）：`Rendering` / `Rename` / `ContextMenu` / `KeyboardHook` / `QuickLook` / `Positioning` / `Clipboard` / `FileDrop` / `RecycleBin`，按职责各司其职，纯物理移动、编译等价。
  - **`IconCacheService` 285 → 49 行**：删除从未被调用的读写/增量/重建/闲置清理路径（二进制序列化全套），只保留"清空缓存"职责；真实读写链路本就经 `IConfigService`（JSON）+ 内存缓存。
  - **静态全局状态收敛**：`IconCacheManager.IconData` 24 处、`PageInstances` 13 处直接访问全部收敛到 `IconDataStore` / `IconPageRegistry` 实例服务（底层同一数据源，行为不变）。
  - **弹窗尺寸公式收敛**：新增 `IconPageMetrics` 作为网格常量与尺寸公式唯一来源，渲染与预计算共用；删除预计算中从未使用的 `iconCount` 参数（高度固定 6 行、超出滚动）。
  - **P/Invoke 收拢**：`SHParseDisplayName`/`SHGetMalloc`/`IMalloc`/`SHFileOperation`/`SHFILEOPSTRUCT` 等重复声明全部并入 `NativeMethods.cs`（顺带修掉本地 `IMalloc` 用 `uint` 声明在 64 位下的截断隐患）。
  - **配置 IO 优化**：`LoadAppConfigAsync` 改为仅在发生迁移/修复时回写（常规读 = 纯读）；拖拽结束时若将重排则跳过首次保存；三处「先删后移」改单步 `File.Move(..., overwrite: true)` 原子替换；移除从未校验的 `Checksum` 字段。
  - **冗余清理**：删除 `PageMeta.CacheFilePath`（零读取且赋值缺 `Cache/` 前缀）；`UpdatePageAsync` 不再触碰 `PagesOrder`；缓存文件扩展名 `.bin` → `.json`（读取时自动迁移历史文件）；5 处 `async void` 补 try-catch。
  - **删除逻辑统一**：新增 `PageManagerService.DeletePageWithConfirmAsync`，主界面右键与管理页面共用，确认框带页面标题。
- **单元测试**：新增 `NiceDockCad.Tests`（xunit，已入 sln），57 个用例覆盖尺寸公式 / 热键 / 唯一命名 / 路径 / 页面校验。
- **构建目录治理**：清理历史遗留 116 个 `bin_*`/`obj_*`/`publish_*` 临时目录（约 7.5 GB），`DefaultItemExcludes` 由 20 条手写规则精简为 4 条通配；标准 `dotnet build` 首次 + 增量构建均回归通过（0 警告 0 错误）。
- **版本号单点管理**：`AssemblyVersion`/`FileVersion` 改为由 `<Version>` 自动派生；新增 `AppInfo.Version` 统一读取入口；设置界面新增「检查更新」按钮（打开 GitHub 项目主页）。

### v1.0.3
- **页面按钮拖拽排序**：主界面页面按钮支持长按（按住约 1 秒，图标内从下往上蓝色进度条充满即「可拖拽」）后拖拽重排，拖拽时按钮图标直接跟随鼠标、半透明显示，并显示蓝色停放指示线；松手后重排 `AppConfig.PagesOrder` 并实时持久化、无感刷新主界面（仅页面数 > 3 且未锁定主界面时启用）。
  - 悬停高亮与拖拽选中态改用模板内专用 `SelectionRing` Border（画在按钮外围、不被裁切，且作为按钮子元素天然跟随变换、不参与命中测试），避免早期 Adorner 方案引发的窗口误拖拽与闪烁。
  - 修复重排落点偏移（向后移动时整体错后一格）与拖拽过程中指示线插拔导致的界面抖动。
- **版本标记**：`NiceDockCad.csproj` 的 `<Version>` 由 `1.0.2` 提升至 `1.0.3`。

### v1.0.2
- **图标选中视觉**：图标 `Button` 改用自定义 `ControlTemplate`，边框完全由代码控制；消除未选中 hover 有边框、选中后边框缩小的观感差异。
- **重命名长文件名（F2）**：选中/未选中/编辑三态图标位置固定一致；编辑框随文件名行数增高、向下遮挡下方图标，整个弹窗边框不增长；超长名第三行及以上完整显示。
- **重命名退出与交互**：点击外部正确退出编辑，TextBox 白底不再残留；编辑框内双击仅选中文本，不再误触发打开对应应用。
- **打赏选项卡隐藏**：设置对话框「打赏」选项卡默认 `Collapsed`（普通打开不可见），仅可由代码经 `OpenSettings(openRewardTab:true)` 或 `SettingsDialog.ShowRewardTab()` 打开；新增 `Resources/PayImg/` 打赏二维码资源目录。
- **版本标记**：`NiceDockCad.csproj` 添加 `<Version>1.0.2</Version>`（及 `AssemblyVersion`/`FileVersion`）。

### 更早版本
- 多屏吸附与窗口定位分层重构（DIP 族 / 物理族分治），修复跨屏拖拽误锚定主屏、布局方向误翻转等 Bug。
- 图标拖拽槽位吸附重排、文件夹扫描成页、皮肤切换、全局热键、系统托盘等核心功能落地。
