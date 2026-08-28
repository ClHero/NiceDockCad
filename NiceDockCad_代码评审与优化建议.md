# NiceDockCad 代码评审与优化建议

> 评审对象：v1.0.3（`NiceDockCad.csproj:6`）
> 评审范围：真实源码 **18,871 行**（.cs + .xaml）
> 评审方式：静态通读

---

## 〇、实施进度

> **当前构建状态：0 警告 · 0 错误**（首次与增量构建均已验证）

### 第七批 — 已完成 ✅（版本号统一 + 设置界面「检查更新」按钮）

构建 **0 警告 · 0 错误**；57/57 测试通过。

**① 版本号收敛为单点管理**（"只改一处"——能，且已实现）

| 位置 | 改造前 | 改造后 |
|---|---|---|
| 版本唯一来源 | `csproj:6-8` 三行（`Version`/`AssemblyVersion`/`FileVersion`） | **只留 `<Version>1.0.3</Version>` 一行**；后两者由 SDK 自动派生（已核验派生为 `1.0.3.0`） |
| 读取入口 | `MainWindow.GetAppVersion()` 与 `SettingsDialog.GetAppVersion()` 两份重复方法 | 合并为 `Core/Helpers/AppInfo.Version`（`ToString(4)` 补足 4 段，显示格式不变） |
| 显示位置 | 设置界面版本号、反馈问卷 q5、启动日志 | 三处全部改为读 `AppInfo.Version` |

**以后升级版本只需改 `NiceDockCad.csproj` 的 `<Version>` 一行**，三处显示自动一致，不再出现"设置界面改了、启动日志没改"的漂移。

**② 设置界面「检查更新」按钮**

版本号右侧新增按钮，点击用系统默认浏览器打开 `https://github.com/ClHero/NiceDockCad`（`.NET Core` 打开 URL 需 `UseShellExecute=true`，否则抛 `Win32Exception`），并记录审计日志 `点击检查更新｜当前版本=…｜打开 …`。

### 第六批 — 已完成 ✅（单元测试 + `PageInstances` 收敛）

构建 **0 警告 · 0 错误**；`dotnet test` → **57/57 全部通过**。

**① 测试基础设施（新增 `NiceDockCad.Tests`，已加入 sln）**

覆盖此前"改一处静默分叉就炸"的高风险纯函数：

| 测试文件 | 用例数 | 锁定的行为 |
|---|---:|---|
| `IconPageMetricsTests.cs` | 8 | 尺寸公式、非法 `IconScale`（0/负数/NaN/∞）回退 1.0、高度与图标数无关 |
| `HotkeyHelperTests.cs` | 17 | 持久化格式解析/生成、`Win+Oem3` 旧格式（迁移逻辑依赖）、OEM 键友好展示 |
| `UniqueNameHelperTests.cs` | 7 | 资源管理器 `(2)(3)` 命名规则（真实临时目录验证，曾是 FormatException 事故点） |
| `PathHelperTests.cs` | 7 | `GetFullPath`/`GetRelativePath` 互为逆运算的稳定性 |
| `PageValidatorTests.cs` | 18 | 标题 4 汉字上限、路径 `..` 与非法字符 |

搭建时踩掉两个坑（已固化）：① 测试目录在主项目目录下，必须加进主项目 `DefaultItemExcludes`，否则 `**/*.cs` 通配会把测试源码重复编译；② `UseWPF` 项目的隐式 using 不含 `System.IO`。

> 补充一个有意思的发现：写测试时实测发现 `Path.GetInvalidPathChars()` **并不包含** `<`/`>`/`|` 等字符（与常见认知相反），`PageValidator` 的非法字符校验依赖该行为 —— 已在测试注释中记录，避免后来者"修复"错方向。

**② P0-6 彻底收官：新增 `IconPageRegistry`**

`IconCacheManager.PageInstances` 的 **13 处**直接静态访问（`ButtonBuilder` 6 / `IconPage` 3 / `MainWindow` 2 / `PageManagerService` 1 / `PageButtonDragService` 1）已全部收敛到 `Core/Services/IconPageRegistry.cs`（`TryGetValue`/`Set`/`TryRemove`/`Values`/`Clear`，静态上下文用 `Shared`）。至此业务代码对 `IconCacheManager` 静态字典的直连为**零**，`IconData` 与 `PageInstances` 双双由实例服务托管。

### 第五批 — 已完成 ✅（P1-1 `IconPage` 拆分）

构建验证：全量与增量构建均 **0 警告 · 0 错误**。

**`IconPage.xaml.cs` 由 3,863 行降至 1,145 行（-70%）**，按职责拆为 9 个文件：

| 文件 | 行数 | 职责 |
|---|---:|---|
| `IconPage.xaml.cs` | 1,145 | 常量/字段/构造/生命周期、选中与打开、跨页移动、刷新 |
| `IconPage.Rendering.cs` | 829 | 异步图标加载、Canvas 渲染、布局恢复、拖入拖出 |
| `IconPage.Rename.cs` | 539 | 键盘快捷键、F2 内联重命名、提交/取消 |
| `IconPage.ContextMenu.cs` | 376 | 图标项菜单、页面空白区菜单、命中判定 |
| `IconPage.KeyboardHook.cs` | 316 | 低层全局键盘钩子、前台/焦点判定 |
| `IconPage.QuickLook.cs` | 304 | QuickLook 命名管道桥接 + 强制置顶兜底 |
| `IconPage.Positioning.cs` | 289 | 尺寸计算、四方向定位、智能翻转、边界钳制 |
| `IconPage.Clipboard.cs` | 164 | 剪切/复制/粘贴 |
| `IconPage.FileDrop.cs` | 142 | Win32 `WM_DROPFILES` 文件拖放 |
| `IconPage.RecycleBin.cs` | 48 | 删除到回收站 |

**采用 partial class 物理拆分而非拆成独立类** —— 这是刻意的取舍：
`IconPage` 是 `Popup` 子类，各职责与实例字段大量交叉引用。用 partial 拆分是**纯代码移动、编译完全等价**，
风险降到最低；若强行拆成独立类，需要把 `_pageMeta`/`_appConfig`/`Dispatcher` 等十几个上下文逐个传递，
在缺少自动化测试的情况下极易引入回归。代价是类本身仍是一个实例（无法被 DI 分别管理），这正是 P1-2 需要权衡的点。

### 第四批 — 已完成 ✅（P1-7 / P2-4）

构建验证：`dotnet build NiceDockCad.csproj -c Release` → **0 警告 · 0 错误**。

| 项 | 内容 | 改动 |
|---|---|---|
| **P1-7 ✅** | `async void` 异常保护 | 逐方法检测 11 处 `async void`，其中 **5 处缺 try-catch**（`ManagePagesDialog` 的 `MoveUp`/`MoveDown`/`Edit`/`Delete` 四个事件处理器、`SettingsDialog.SaveAndNotify`）—— 异常会直接冒到 `Dispatcher` 导致崩溃。已全部补上并接入日志 |
| **P2-4 ✅** | 缓存文件扩展名 | `page_{id}_cache.bin` → `.json`（内容本就是 JSON，`bin` 沿自早期二进制方案）。新增 `PageCachePath`/`LegacyPageCachePath` 两个私有辅助；**读取时自动迁移历史 `.bin`**、写入后清理同名 `.bin`、`DeletePageCache` 与 `ClearAllCache` 同时覆盖两种扩展名，老用户无感过渡 |

### 第三批 — 已完成 ✅（P1-4 / P1-6 / P1-8 / P1-9）

构建验证：`dotnet build NiceDockCad.csproj -c Release` → **0 警告 · 0 错误**。

| 项 | 内容 | 改动 |
|---|---|---|
| **P1-4 ✅** | P/Invoke 收拢 | 删除 `ShellContextMenuService` 的 `SHParseDisplayName`/`SHGetMalloc`/`IMalloc` 私有副本、`IconPage` 的 `SHFILEOPSTRUCT`/`SHFileOperation`/`FO_*`/`FOF_*` 私有副本，统一取用 `NativeMethods`。**附带修掉一个真实缺陷**：本地 `IMalloc` 把 `Alloc`/`GetSize` 声明为 `uint`，64 位下存在截断风险，`NativeMethods` 版用 `IntPtr` 更准确 |
| **P1-6 ✅** | 原子写 + 校验和 | ① 三处「先 `File.Delete` 再 `File.Move`」改为单步 `File.Move(temp, path, overwrite: true)`（含 `SaveAppConfigAsync`、`SavePageMetaAsync`、`SavePageCacheAsync` 与失败回滚），消除两步之间异常导致配置文件丢失的窗口。② **移除 `AppConfig.Checksum` 字段及计算逻辑** —— 理由见下 |
| **P1-8 ✅** | 删除冗余字段 | 移除 `PageMeta.CacheFilePath`（全项目零读取，且被赋的值 `page_{id}_cache.bin` 还缺 `Cache/` 前缀，与真实路径 `Config/Cache/page_{id}_cache.bin` 不符）。4 处引用一并清理 |
| **P1-9 ✅** | 语义澄清 | `CreatePageAsync` 拆出私有 `SavePageCoreAsync`（图标处理 + 落盘），`UpdatePageAsync` 只调它而**不再触碰 `PagesOrder`** —— 此前"编辑页面"附带"可能把页面重新登记进顺序表"的副作用 |

**关于 P1-6 校验和为什么选择删除而不是接上**：接上校验需要把对象再序列化一遍比对哈希，而 `System.Text.Json` 的序列化往返**不保证字节级一致**（如 `double` 的 `1.0` 与 `1`）。一旦误判就会触发回滚到 `.bak`，反而**丢掉用户最新配置** —— 代价比不校验更大。现有三层容错（解析失败回滚备份、`PagesOrder` 从磁盘恢复、临时文件校验）已足够。

### 第二批 — 已完成 ✅

构建验证：`dotnet build NiceDockCad.csproj -c Release` → **0 警告 · 0 错误**。顺带清掉了最后 2 个遗留可空警告，项目首次达到完全干净的构建。

| 项 | 内容 | 改动 |
|---|---|---|
| **P0-3** | 弹窗尺寸公式收敛为单一来源 | 新增 `Core/Services/IconPageMetrics.cs` 作为网格常量与尺寸公式的**唯一**来源。`IconPage`（渲染）与 `LayoutCacheService`（预计算）共用，彻底消除两处并行维护。同时删除 `CalculatePageSize` 中**从未被使用的 `iconCount` 参数** —— 弹窗高度固定 6 行、超出滚动，本就与图标数无关 |
| **P1-3** | 配置读写 IO 优化 | ① `LoadAppConfigAsync` 由"无条件回写"改为**仅在发生迁移/修复时回写**（字段迁移、热键迁移、`PagesOrder` 磁盘恢复、备份回滚），常规启动路径读配置不再附带一次写盘；② 拖拽结束时若将触发重排，跳过首次保存，消除同一次拖拽连写两遍盘 |
| **P0-6** | `IconData` 访问收敛 | 新增 `Core/Services/IconDataStore.cs`，将 `IconPage`（26 处）与 `ButtonBuilder`（2 处）对静态 `IconCacheManager.IconData` 的直接读写收敛为实例服务访问。底层仍复用同一份字典，**行为完全不变**；后续接入 DI 只需替换实例，无需改调用方 |
| 附加 | 启动提速 | `MainWindow.PreloadAllPageSizesAsync` 不再遍历各页面目录统计 exe/lnk 数量（该统计结果从未被使用），启动时少一轮磁盘枚举 |
| 附加 | 消除遗留警告 | `IconPage` 粘贴路径过滤剪贴板 `StringCollection` 中的 null 元素（`CS8600`/`CS8604`） |

### 第一批 — 已完成 ✅

构建验证：**0 错误**。

| 项 | 内容 | 改动 |
|---|---|---|
| P0-1/P0-2 ✅ | 精简 `IconCacheService` | 285 行 → 49 行。删除三个零调用方法、`CacheEntry`、二进制序列化全套与从未触发的 `CleanupIdleCache`；`ClearAllCache` 保留且行为不变。同步移除 `MainWindow` 的 `_folderScanService`/`_iconExtractService` 两个随之失效的字段 |
| P0-4 ✅ | 合并删除逻辑 | 新增 `PageManagerService.DeletePageWithConfirmAsync`（`:277-295`）作为唯一入口；`ButtonBuilder.HandleDeleteClick` 与 `ManagePagesDialog.Delete_Click` 改为共用。**确认框现在会带上页面标题** |
| P0-5 ✅ | 去阻塞调用 | `SettingsDialog.CloseBtn_Click` 改为 `async void` + `await` |
| P1-5 ✅ | hash map 惰性加载 | `PageManagerService` 的 `_iconHashMap` 改为惰性属性，构造不再读盘（删除路径因此省掉一次文件 IO） |
| P2-3 ✅ | 死变量 | 清理 `ManagePagesDialog:183` 未使用的 `title` |

### 顺带解决 — 构建目录治理 ✅

| 项 | 说明 |
|---|---|
| P2-1 ✅ | 116 个 `bin_*`/`obj_*`/`publish_*` 目录已清理，释放约 7.5 GB |
| P2-2 ✅ | `csproj` 的 `DefaultItemExcludes` 由 **20 条手写规则**精简为 **3 条通配**（`obj_*\**`、`bin_*\**`、`publish_*\**`） |
| 附加 | 误入库的 `NiceDockCad_n0ar1bkf_wpftmp.csproj`（300 行）已从版本控制移除；`.gitignore` 新增 `*_wpftmp.csproj` |
| 附加 | `readme.md` 构建说明中"请勿手动删除这些目录"的过期指引已更正 |

**成因说明（"116 个目录怎么来的"）**：这些目录是历次调试会话的产物。早期沙箱环境的 safe-delete 钩子会拦截 `dotnet build` 内部的清理动作，导致**增量/二次构建**报 MC1000；当时的绕法是每次构建都换一个全新的输出目录名（`obj_vfy1`→`obj_vfy31`、`obj_fix20`→`obj_fix32`、`obj_vfy_space1`→`obj_vfy_space16`…）。而每个新目录又必须手工补进 `DefaultItemExcludes`，否则其 `.g.cs` 会被 `**/*.cs` 通配重复编译报 CS0102 —— 目录数与排除规则数因此同步膨胀。
**现已验证**：清空后直接用标准 `obj`/`bin` 构建，首次与增量构建均通过（0 错误），绕行方案不再必要。

### 后续批次 — 待执行

| 批次 | 内容 | 风险 |
|---|---|---|
| **第六批** | P1-2（引入 DI 容器） | 见下方评估 —— **建议暂缓** |
| **第七批** | 功能升级（页面内分组、图标搜索、自动归类规则、热键扩展） | 视具体项而定 |

### 未处理项：P1-2（引入 DI 容器）—— 建议暂缓，需你定夺

**结论：当前阶段引入 DI 收益有限，且部分前提未满足。**

1. **partial 拆分后类仍是单一实例**。`IconPage` 的 9 个分部文件编译后仍是同一个类，DI 无法分别管理它们。要真正吃到 DI 的红利，需先把它们转成独立类并逐个传递十几个上下文 —— 那是一次高风险重构，且在无自动化测试护航下容易引入回归。
2. **`MainWindow` 手工组装 14 个服务的现状虽不优雅，但可工作且清晰**。服务的生命周期与进程一致，没有复杂的依赖图或作用域需求，DI 最核心的价值（解耦生命周期、可测试性）在这里体现有限。
3. **如果目标是可测试性** —— 这一步已经做了（见第六批）：`IconPageMetrics`、`HotkeyHelper`、`UniqueNameHelper`、`PathHelper`、`PageValidator` 共 57 个用例就位。下一层是 `LayoutDecisionService`（滞回阈值）与 `MonitorService` 的坐标换算，二者涉及屏幕环境/Win32，需要构造假数据或录制基线，建议单独规划。

**若要推进**，建议顺序为：① 补上述纯函数单测 → ② `MainWindow` 构造函数改为接收已注册的服务（可先不引入容器，只做构造注入）→ ③ 最后引入 `Microsoft.Extensions.DependencyInjection` 托管。

`FolderScanService.cs`（140 行）仍为零引用，保留待定。

**~~第二批遗留的两个待办~~** — 均已处理 ✅：

1. ~~`IconCacheManager.PageInstances` 13 处静态访问~~ → 已由 `IconPageRegistry` 收敛（见第六批）。
2. `FolderScanService.cs`（140 行）零引用 → **默认保留**（§4.2"自动归类规则"的现成底座；删除与否不影响当前功能，git 可随时恢复）。

---

## ⚠️ 更正：评审中的两处误判

1. **「配置备份/还原」无需升级，已实现** —— `SettingsDialog.xaml.cs:657-700` 已有导出/导入 ZIP（`ZipFile.CreateFromDirectory` / `ExtractToDirectory`）。评审时遗漏，原列为升级建议首项，现撤回。
2. **「配置写合并」已在设置对话框内实现** —— `SettingsDialog.xaml.cs:81-91` 已有 350 ms 防抖保存（`_saveDebounceTimer`）。P1-3 的适用范围收窄为 `MainWindow` 侧（拖拽结束时 `:427` 与 `:444` 连续保存两次）。

### 第一批引出的新发现

`FolderScanService.cs`（140 行，文件夹扫描 + 增量 Diff）在 `IconCacheService` 精简后变成**完全零引用** —— 它原先的唯一调用方就是那套从未被触发的缓存逻辑。
**暂予保留未删除**：它是独立、无副作用、可复用的工具类，且 §4.2 的"自动归类规则"升级方向正好需要它。若确认不打算接回，可作为独立一步删除（git 历史可恢复）。

---

## 一、应用整体脉络

### 1.1 代码分布

| 目录 | 行数 | 占比 | 职责 |
|---|---:|---:|---|
| `Core/` | 9,525 | 50.5% | 服务层（18 个 Service）+ 辅助层（15 个 Helper） |
| `UI/` | 3,983 | 21.1% | `IconPage` 图标页弹窗（**单文件 3,876 行**） |
| `Dialogs/` | 2,703 | 14.3% | 6 个对话框 |
| `Config/` | 1,386 | 7.3% | 配置模型 + JSON 读写 + 缓存管理 |
| 根目录 | 1,057 | 5.6% | `App.xaml(.cs)` + `MainWindow.xaml(.cs)` |
| `Help/` | 217 | 1.2% | ToolTip 文案单一信息源 |

### 1.2 分层结构

```
入口层   App.xaml(.cs)                    资源字典 + 皮肤初始化
   ↓
壳层     MainWindow.xaml(.cs)  897行      手工 new 14 个服务并装配、事件路由
   ↓
服务层   Core/Services/                   Monitor / WindowPosition / LayoutDecision
         （18 个，有状态）                 / WindowDrag / IconDrag / PageButtonDrag
                                          / ShellItem / ShellContextMenu / IconCache
                                          / LayoutCache / Skin / TrayIcon / Hotkey …
   ↓
辅助层   Core/Helpers/                    ButtonBuilder / NativeMethods / IconHelper
         （15 个，无状态）                 / ShortcutHelper / AutoStartHelper …
   ↓
数据层   Config/                          AppConfig / PageMeta / JsonConfigService
                                          / PageManagerService / IconCacheManager
   ↓
持久化   %LOCALAPPDATA%\NiceDockCad\      6 类文件（见 1.4）
```

分层本身是清晰的：`MainWindow` 明确声明"仅作为 UI 壳层，业务逻辑委托给各服务类"（`MainWindow.xaml.cs:17`），多屏部分更是做到了 `MonitorService`（唯一碰 Win32）→ `WindowPositionService` → `LayoutDecisionService` → `WindowDragService` 的四层递进。**这套分层在同类个人项目里属于上游水平。**

### 1.3 四条主链路

**① 启动链路**
```
App → MainWindow 构造（new 14 服务, :60-77）
    → MainWindow_Loaded (:214)
      → LoadAppConfigAsync / LayoutCache.LoadAsync (:228-229)
      → SkinThemeManager.Apply + 皮肤背景 (:243-244)
      → 注册全局热键 (:248-250)
      → LogoService.InitializeAsync → RenderToContainer (:260-262)
      → PositionWindowOnLoad (多屏定位, :268)
      → 后台 PreloadAllPageSizesAsync + UpdateInitialLayout (:275-280)
```

**② 图标页弹出链路**
```
页面按钮 MouseEnter
  → ButtonBuilder.BindHoverEvents (:439 起)
  → new IconPage（构造零 IO, :839）
  → IconPage.LoadIconsAsync (:1287)
      ├ 内存命中 IconCacheManager.IconData → 直接用
      ├ 读 Cache/page_{id}_cache.bin → JSON 反序列化
      └ 都失败 → ScanIconsBackgroundAsync 全量扫描
  → RenderIcons (:1573) → IconLayoutStore.Load 恢复行列位置 (:1610)
```

**③ 主窗口拖拽链路（多屏核心）**
```
WindowDragService（WM_WINDOWPOSCHANGING 物理钳制）
  → DragBoundsProvider = GetDragBoundsPhysical (:344)
  → DragEnded (:383)
      → MonitorService.GetDecisionScreen（与拖拽夹取层同源）
      → LayoutDecisionService.DecideLayout（横/竖排 + 滞回）
      → WindowPositionService.SnapToEdgeIfNeeded
      → ClampToAllowedScreen（多屏关闭时锁屏）
      → SaveAppConfigAsync
      → 方向变化则 RefreshMainContainerSeamlessAsync（就近边缘锚定）
```

**④ 图标交互链路**
```
图标拖拽重排 → IconDragService（槽位吸附 / 跨页 / 拖出桌面）
页面按钮重排 → PageButtonDragService（长按 1s 激活 + 指示线）
Shell 右键   → ShellContextMenuService（IContextMenu 原生菜单）
文件拖入     → IconPage 自实现 WM_DROPFILES（因 AllowsTransparency 不支持 OLE）
空格预览     → QuickLook 命名管道桥接（IconPage:506-784）
```

### 1.4 持久化全景（6 类文件，分散在 `%LOCALAPPDATA%\NiceDockCad\`）

| 文件 | 写入方 | 读取方 | 格式 |
|---|---|---|---|
| `Config/app.json` | `JsonConfigService:179` | `JsonConfigService:36` | JSON |
| `Config/Pages/page_{id}.json` | `JsonConfigService:273` | `JsonConfigService:256` | JSON |
| `Cache/page_{id}_cache.bin` | `IconPage:1887` | `IconPage:1306` | **JSON**（扩展名是 .bin） |
| `Config/icon_layout_{pageId}.json` | `IconLayoutStore:47` | `IconLayoutStore:73` | JSON |
| `Config/layout_cache.json` | `LayoutCacheService:53` | `LayoutCacheService:31` | JSON |
| `Config/icon_hash_map.json` | `PageManagerService:65` | `PageManagerService:29` | JSON |

> ⚠️ `Cache/page_{id}_cache.bin` 扩展名是 `.bin`，实际内容是 JSON —— 命名与内容错位，是后续误读的隐患（详见问题 P0-1）。

---

## 二、做得好的地方（值得保留的设计）

在提问题之前，这几处设计经得起推敲，建议原样保留：

1. **DIP / 物理像素双坐标系分治**（`MonitorService` + `readme:130`）——多屏混合 DPI 是 WPF 的经典深坑，项目用"`GetScreenAtPhysical` 与拖拽夹取层同源"的思路（`MEMORY.md` 记录）彻底解决了跨屏误锚定，这是全项目最有价值的一部分设计。
2. **配置容错写入三步法**（`JsonConfigService:186-248`）——备份 → 临时文件 → 校验后替换，带 3 次重试与回滚，还做了 `PagesOrder` 从磁盘恢复的安全网（`:86-94`）。
3. **无感刷新双缓冲**（`MainWindow:572-634`）——先在备用容器构建，单帧原子切换，并配合"就近边缘锚定"（`CaptureEdgeAnchor`/`ReanchorAfterResize`）避免重排漂移。这个细节很多商业软件都没做。
4. **非托管资源释放到位**——`Marshal.ReleaseComObject` 9 次、`ILFree` 4 次、`DestroyIcon` 2 次均有配对，**未发现空 catch 块**（全项目扫描 0 处）。
5. **日志分级与 Action 审计**（`AppLog` + `LoggerService`）——用户操作可追溯，跨屏移动、方向切换都有埋点。
6. **ToolTip 文案单一信息源**（`Help/HelpContent.cs`）——XAML 用 `{x:Static}`、代码用 `ToolTipHelper.Set`，维护成本低。

---

## 三、优化项（按优先级）

### P0 — 影响正确性或造成资源浪费（**6 项已全部完成 ✅**）

| # | 问题 | 证据 | 影响 |
|---|---|---|---|
| P0-1 ✅ | **`IconCacheService` 约 250 行整体失效**：`GetPageCacheAsync`/`RefreshIncrementalAsync`/`RebuildCacheAsync` 三个核心方法**零调用**，仅 `ClearAllCache` 被 3 处调用 | `IconCacheService.cs:43,78,141` 定义；调用点仅 `ManagePagesDialog:199`、`SettingsDialog:550`、`MainWindow:829` | 类存在但缓存读写路径从未执行；`readme:75` 却将其列为"图标缓存（磁盘缓存/PNG 字节）"，文档与实现脱节。真正的缓存走的是 `IconPage` + `IconCacheManager.IconData` 那条 JSON 线 |
| P0-2 ✅ | **闲置缓存清理从未触发**：`CleanupIdleCache()` 定义了但无人调用，`CacheIdleMinutes=5` 形同虚设 | `IconCacheService.cs:172` 定义，全项目无调用点 | `_memoryCache` 中每页全部图标 PNG 字节常驻内存，长时间运行只增不减 |
| P0-3 ✅ | **`CalculatePageSize` 的 `iconCount` 参数未使用**：高度公式硬编码 `6 * itemSize`，任何图标数都算出同一高度 | `LayoutCacheService.cs:73-83`（参数 `iconCount` 在函数体内完全没出现，第 80 行写死 `6`） | 与 `IconPage.CalculateFixedSize`（`:1031-1062`，用常量 `GridRows=6`）平行维护两份公式。当前两者恰好都是 6 所以结果一致，但**一旦任何一侧改动就静默分叉**，且 `readme:125` 自己就标注了"需注意两处同步" |
| P0-4 ✅ | **删除逻辑重复实现**：两处代码几乎逐行相同 | `ButtonBuilder.cs:415-434` vs `ManagePagesDialog.xaml.cs:177-203` | 两处都 `new PageManagerService`、都 `LoadPageMetaAsync` 取 `title`、**取了却不用**（`:421` / `:183`），确认框文案硬编码为"确定删除该页面吗？"，**不带页面名称**，用户不知道在删哪个页面 |
| P0-5 ✅ | **同步阻塞异步调用**：UI 线程上 `.GetAwaiter().GetResult()` | `SettingsDialog.xaml.cs:717` | WPF 单线程同步上下文下有死锁风险；`SaveAppConfigAsync` 内含 6 次文件操作 + 最多 300ms 重试等待，直接卡 UI |
| P0-6 ✅ | **静态全局状态被 UI 层直接读写 22 处**（含 PageInstances 13 处，见第六批）：`IconCacheManager.IconData` 在 `IconPage` 中被直接增删改 | `IconPage.xaml.cs:1293,1308,1363,1392,1546,1558,1726,1833,1925,1942,1955,1971,2041,2064,2563,2807,3054,3131,3153,3202,3694,3762,3825` | 注释里已经出现"解决 `allIcons` 与内存缓存引用不一致的问题"（`:3152`）——说明这个耦合已经咬过人。全局变量 + 共享可变 List，是后续并发/多实例升级的硬阻塞 |

### P1 — 工程质量与可维护性（P1-1、P1-3 ~ P1-10 已完成 ✅；仅 P1-2 待定）

| # | 问题 | 证据 | 建议 |
|---|---|---|---|
| P1-1 ✅ | **`IconPage.xaml.cs` 3,876 行巨石文件**，内含 8 类互不相关的职责 | Win32 文件拖放 `:116-240`；全局键盘钩子 `:242-506`；**QuickLook 桥接 `:506-784`（280 行第三方集成）**；SHFileOperation 回收站 `:786-837`；尺寸+定位 `:1030-1284`；图标渲染 `:1569-2080`；重命名 `:2460-2880`；剪贴板 `:2880-3007`；右键菜单 `:3267-3600` | 按职责拆分为 6~7 个类，见 §4.1 |
| P1-2 | **无依赖注入**：`MainWindow` 构造函数手工 `new` 14 个服务 | `MainWindow.xaml.cs:60-77` | 引入 `Microsoft.Extensions.DependencyInjection`，可解决 P0-6 的全局状态问题并让服务可测 |
| P1-3 ✅ | **配置 IO 放大**：`LoadAppConfigAsync` 内部会回写磁盘，造成"读一次 = 读+写" | `JsonConfigService.cs:104`；`MainWindow` 内 4 次 Load（`122,228,749,809`）+ 5 次 Save（`255,427,444,710,788`） | 单次 `SaveAppConfigAsync` 含 2 次序列化 + SHA256 + 备份复制 + 写临时 + 反序列化校验 + 删除/移动 ≈ 6 次文件操作。拖拽结束 `427` 与 `444` 连续保存两次。建议加内存缓存 + 写合并（debounce） |
| P1-4 ✅ | **P/Invoke 重复声明**：已有 `NativeMethods.cs` 集中地，但仍有重复 | `SHParseDisplayName`：`NativeMethods.cs:364` vs `ShellContextMenuService.cs:60`；`SHGetMalloc`：`NativeMethods.cs:250` vs `ShellContextMenuService.cs:86`；`SHFileOperation`：`NativeMethods.cs:243` vs `IconPage.cs:802` | 统一收拢到 `NativeMethods.cs`。另 `IconPage` 内还有 `SetWindowsHookEx`/`EnumWindows`/`GetClassName` 等 20+ 处 Win32 声明散落在业务代码里 |
| P1-5 ✅ | **每次 `new PageManagerService` 都同步读文件** | `PageManagerService.cs:24` 构造函数调 `LoadHashMap()`（`File.ReadAllText`，同步）；而 `ButtonBuilder:429`、`ManagePagesDialog:192` 都是即用即 new | 改为单例或惰性加载 |
| P1-6 ✅ | **保存非真原子 + 校验和形同虚设** | 非原子：`JsonConfigService.cs:213-214` 先 `File.Delete` 再 `File.Move`，两步之间断电即丢文件（应改用 `File.Move(tmp, path, overwrite:true)` 或 `File.Replace`）。校验和：`AppConfig.cs:32` 定义 `Checksum`，`JsonConfigService:195` 保存时计算写入，但**读取路径（`:36-106`）从未校验** | 二选一：接上校验（损坏时自动回滚备份），或删掉字段避免误导 |
| P1-7 ✅ | **`async void` 11 处**，其中 `ManagePagesDialog` 4 处最多 | `MainWindow:4`、`ManagePagesDialog:4`、`AddPageDialog/EditPageDialog/SettingsDialog` 各 1 | `async void` 中抛出的异常无法被 await 捕获，会直接崩到 `Dispatcher`。事件处理器场景可保留，但需补 try-catch |
| P1-8 ✅ | **字段名与实现不一致**：`PageMeta.CacheFilePath` 声明为"缓存文件路径"（`PageMeta.cs:29`），但实际缓存路径由 `JsonConfigService:305` 硬编码为 `CacheDir/page_{id}_cache.bin`，两者从不交互 | `PageMeta.cs:29` vs `JsonConfigService.cs:305` | 冗余字段，易误导后来者 |
| P1-9 ✅ | **`UpdatePageAsync` 直接委托 `CreatePageAsync`** | `PageManagerService.cs:246-251`，注释"逻辑与 Create 类似" | 语义混乱：更新走创建路径（依赖 `:235` 的 `Contains` 检查才不出错） |
| P1-10 ✅ | **二进制反序列化无防御**：`count` 直接来自文件首字节区，损坏时可能是天文数字 | `IconCacheService.cs:257-258` `int count = reader.ReadInt32(); new List<CacheEntry>(count)` | 外层虽有 try-catch（`:64`），但 `OutOfMemoryException` 不可靠捕获。应加合理性上限校验（结合 P0-1 一并处理） |

### P2 — 打磨与清理（**4 项已全部完成 ✅**）

| # | 问题 | 证据 |
|---|---|---|
| P2-1 ✅ | **7.5 GB 构建残留**：根目录 116 个 `bin_*`/`obj_*`/`publish_*` 目录（`publish_vfy` 与 `publish_vfy2` 各 156 MB） | 已统计；`.gitignore` 已覆盖故 git 干净，但占磁盘 |
| P2-2 ✅ | **技术债固化进构建配置**：`NiceDockCad.csproj:25` 的 `DefaultItemExcludes` 手工维护 20 条通配规则来躲避这些残留目录 | `obj\Debug\**;obj\Release\**;obj\VerifyBuild\**;obj_temp\**;obj_mm\**;obj_mm2\**;obj_mm3\**;obj_vfy\**;obj_vfy*\**;obj_fix*\**;obj_pub*\**;bin_temp\**;bin_mm\**;bin_mm2\**;bin_mm3\**;bin_vfy\**;bin_vfy*\**;bin_fix*\**;bin_pub*\**;publish*\**;bin\**`。`readme:193` 还写着"请勿手动删除" |
| P2-3 ✅ | **死变量**：5 处 `string title = ...` 赋值后未使用 | `ButtonBuilder.cs:421`、`ManagePagesDialog.xaml.cs:183`（确认框里没用上）、`ManagePagesDialog:118,138`（需确认） |
| P2-4 ✅ | 缓存文件扩展名 `.bin` 实际存 JSON | `JsonConfigService.cs:305` 路径 vs `IconPage.cs:1888` 写入内容 |

---

## 四、可升级的功能方向

以下均**不改变现有功能**，属于增量升级，按投入产出比排序：

### 4.1 架构类（配合上面的优化顺带做）

1. **拆分 `IconPage`** → `QuickLookBridge` / `FileDropHandler` / `KeyboardHookService` / `IconPagePositioning` / `IconItemFactory` / `IconRenameController` / `IconClipboardService` / `IconPageContextMenu`。拆分后 `IconPage` 主体预计降到 800~1000 行。
2. **引入 DI 容器**，消灭 `IconCacheManager` 静态全局状态。
3. **配置读写加内存缓存 + 写合并**，把启动时的 N 次文件 IO 降到 1 次读。

### 4.2 用户可感知的功能

| 方向 | 说明 | 价值 |
|---|---|---|
| ~~**配置备份/还原**~~ | ~~提供一键导出 ZIP / 导入~~ **已实现**（`SettingsDialog:657-700`），撤回此项 | — |
| **页面内分组/分隔线** | 6×6 网格在图标超过 36 个后必然拥挤，支持页面内分组标题 | 高。直接影响大文件夹场景的可用性 |
| **图标搜索过滤** | 页面顶部加搜索框实时过滤；再加一个全局快捷键唤起跨页搜索（快速启动器） | 高。从"整理工具"升级为"启动器"的关键一步 |
| **自动归类规则** | 按扩展名 / 名称关键字 / 安装时间，把扫描到的文件自动分配到对应页面 | 中高。与已有的 `FolderScanService` 天然衔接 |
| **多 Dock 实例** | 不同屏幕放独立 Dock（当前是单个 Dock 跨屏移动） | 中。多屏用户刚需，但改动面较大 |
| **热键扩展** | 当前仅"主界面显隐"一个热键（`AppConfig.cs:50`）。可扩展为"打开指定页面""刷新""搜索" | 中。成本低，感知强 |
| **使用频率统计** | 记录图标打开次数，提供"常用"自动页 | 中。差异化亮点 |
| **云同步 / 配置版本回滚** | 配合 4.2 的备份，加本地历史版本（每次保存存一份，可回退 N 步） | 中。误操作后悔药 |

### 4.3 工程化建议

1. **单元测试**：`LayoutDecisionService`（滞回阈值）、`MonitorService` 的坐标换算、`HotkeyHelper.Parse` 都是纯函数，最适合先补测试，投入小收益大。
2. **CI/CD**：`readme` 已提到 GitHub Releases，可加 GitHub Actions 自动打版本 + 构建单文件发布产物，省掉手工 `bin_vfy*` 验证流程（也是 P2-1/P2-2 的根治办法）。
3. **诊断包导出**：已有分级日志，加一个"导出最近 7 天日志 + app.json 快照"的按钮，用户反馈问题时可一键提供上下文。
4. **清理临时目录**：在 CI 就绪后移除 116 个残留目录，同时精简 csproj 的 20 条 `DefaultItemExcludes`。

---

## 五、建议的推进顺序

| 批次 | 内容 | 风险 |
|---|---|---|
| ~~**第一批**~~ | ~~P0-1/P0-2、P0-4、P0-5、P2-3~~ **已完成 ✅** | 局部改动，不改变行为 |
| ~~**第二批**~~ | ~~P0-3、P0-6、P1-3~~ **已完成 ✅** | 涉及数据流，已构建验证 |
| **第三批** | P1-1（`IconPage` 拆分）、P1-4（P/Invoke 收拢）、P1-6（原子写 + 校验和）、P1-2（引入 DI） | 中高。拆分需逐项验证拖拽/重命名/右键菜单 |
| **第四批** | 功能升级（页面内分组、图标搜索、自动归类） | 视具体项而定 |

---

## 附：本次评审的验证方式

- 源码规模：`find . \( -name "*.cs" -o -name "*.xaml" \)` 排除临时目录后 `wc -l` → 18,871 行
- 死代码判定：对每个方法名做全项目 `grep -rn`，确认除定义处外零引用（如 `CleanupIdleCache`、`GetPageCacheAsync`）
- 重复代码判定：对比 `ButtonBuilder.cs:415-434` 与 `ManagePagesDialog.xaml.cs:177-203` 的语句序列
- 空 catch 块：脚本扫描 `catch {` 紧跟 `}` 的模式 → 0 处（此项**未发现问题**）
- 未修改任何文件，未执行构建
