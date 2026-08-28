# NiceDockCad 说明

> 当前版本：**v1.0.4**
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
├─ NiceDockCad.csproj / .sln         # 工程与解决方案（版本唯一来源：<Version>，当前 1.0.4）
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
- **`IconPage.xaml(.cs)`（v1.0.4 起按职责拆分为 10 个 partial 文件，主文件约 1,100 行）**：图标页面弹窗（`Popup`）；主文件负责常量/字段/构造/生命周期、选中与打开、跨页移动、刷新；`Rendering`（图标渲染）/`Rename`（F2 重命名）/`ContextMenu`/`KeyboardHook`/`QuickLook`/`Positioning`（尺寸与定位）/`Clipboard`/`FileDrop`/`RecycleBin` 各司其职。尺寸计算、相对按钮定位、智能翻转与按屏边界钳制见 `Positioning.cs`。
  - **图标选中/重命名视觉（v1.0.2 强化）**：图标 `Button` 使用自定义 `ControlTemplate`，边框完全由代码控制（hover 与 selected 视觉连续，不再出现「选中后边框缩小」）；选中/未选中/编辑三态图标位置固定；重命名（`F2`）时编辑框随文件名行数增高、向下遮挡下方图标，整个弹窗边框不增长；编辑框内双击仅选中文本，不会误触发打开应用。
- **`IconDragService.cs`**：图标拖拽 + 槽位吸附重排（腾讯桌面整理同款），含跨页面移动与拖出到桌面（`DoDragDrop` + `CFSTR_SHELLIDLIST`）；`RenderTransform` 位移、动画过渡、ESC 取消回弹、异常紧急回滚；编辑态经 `suppressDrag` 谓词跳过拖拽，使鼠标可在编辑框内选择文本。
- **`PageButtonDropRegistry.cs`**：页面按钮拖放目标注册表，供 `IconDragService` 做跨页命中检测与高亮。

### 5. 图标与 Shell 集成
- **`IconExtractService.cs`**：从 exe/lnk/文件夹提取系统图标 → PNG 字节；失败回退占位图标（`.lnk` 解析目标路径）。
- **`IconCacheService.cs`**：图标缓存清理服务——只负责「清空全部图标缓存」（磁盘 + 内存两层）；缓存的实际读写走 `IConfigService`（`Cache/page_{id}_cache.json`，内容为 JSON）+ `IconDataStore` 内存层。
- **`ShellItemService.cs`**：封装 `IShellItem`——获取带覆盖层的图标、显示名称/路径、打开（`ShellExecuteEx`）、属性、移动/复制（`SHFileOperation`）、构建 Shell 拖拽数据。
- **`ShellContextMenuService.cs`**：在图标上弹出系统右键菜单（打开/属性/删除等）。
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

## 五、构建说明

- 工程为 `WinExe` + `net8.0-windows`，需 Windows 环境；**版本号唯一来源是 `NiceDockCad.csproj` 的 `<Version>`（当前 `1.0.4`）**，`AssemblyVersion`/`FileVersion` 由 SDK 自动派生，运行时统一经 `Core/Helpers/AppInfo.Version` 读取（设置界面 / 反馈问卷 / 启动日志三处显示一致）。
- 直接用标准目录构建即可：`dotnet build NiceDockCad.csproj -c Release`（产物 `bin\Release\net8.0-windows\win-x64\`），首次与增量构建均已验证通过。
- **单元测试**：`dotnet test NiceDockCad.Tests/NiceDockCad.Tests.csproj -c Release`（57 个用例，覆盖尺寸公式 / 热键 / 唯一命名 / 路径 / 页面校验）。改上述纯函数前先跑测试。
- `NiceDockCad.csproj` 的 `<DefaultItemExcludes>` 为 4 条通配 `obj_*\**`、`bin_*\**`、`publish_*\**`、`NiceDockCad.Tests\**`（末条用于排除同目录下的测试项目源码）。标准的 `obj\`/`bin\` 由 SDK 依 `BaseIntermediateOutputPath`/`BaseOutputPath` 自行排除。**无需新建临时构建目录**。
- `Resources/**/*.png` 以 `EmbeddedResource` 嵌入程序集（单文件发布兼容），经 `Assembly.GetManifestResourceStream("NiceDockCad.Resources....")` 读取。
- 调试期可开启 `Debug.WriteLine`（`[MainWindow]`/`[Drag]`/`[WindowPosition]`/`[Monitor]` 等标签）观察多屏决策屏/命中边/钳制边界。
- 本地部署前请先关闭正在运行的 `NiceDockCad.exe` 再复制产物。

---

## 六、版本与更新记录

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
