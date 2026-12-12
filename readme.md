# NiceDockCad

> 当前版本 **v1.2.0** ｜ .NET 8 / WPF ｜ Windows 10 1803+ 或 Windows 11（x64）
> 下载：[Releases 页面](https://github.com/ClHero/NiceDockCad/releases/latest) ｜ 个人开源项目，未做代码签名，SmartScreen 提示时选「仍要运行」。

一款 Windows 桌面停靠栏：屏幕四边吸附、按「页面」组织图标、文件夹扫描成页、拖拽重排、**系统原生右键菜单**、多屏吸附、皮肤/主题/亚克力、全局热键与系统托盘。图标页定位为「桌面/文件夹的切片」，图标的菜单与文件操作全部交给 Windows Shell。配置与日志写在 `%LOCALAPPDATA%\NiceDockCad\`。

---

## 一、v1.2.0 更新

- **设置界面重构**：右侧内容统一为「行式卡片」语言（`ND.SettingCard` / `ND.SettingRow` / `ND.SettingDivider`），左侧导航固定栏；新增「动画」分页；下方新增「运行模式」（精简 / 全开 / 自定义）。
- **皮肤对比度自适应**：选中项的前景与背景同色时自动反色，修复默认皮肤下左侧导航「白底白字」看不见的问题。
- **动画与性能**：动画帧率三档（30 / 60 / 144）统一控制全部动画；基本动画设总闸，其余逐项可关；入场动画并发上限 14 → 6 且分批启动，削掉打开页面的 CPU 峰值；背景动画空闲停帧、按 `Background` 优先级调度，低配机不再被动画拖住。
- **软件渲染兜底**：检测到 `RenderCapability.Tier == 0` 自动进精简模式（关动画、关亚克力），低端机/远程桌面下不卡。
- **停帧闪烁根治**：背景动画暂停从「Pause 时钟」改为「保留相位 + 移除动画层」，修掉 dock 上偶发闪一帧、「鼠标离开按钮 5 秒就停」的错乱。
- **图标页加载**：加载提示改为真实进度卡（`正在加载 x / y` + 进度条，总数未知走马灯），删除与图标几何不一致的骨架空方块。
- **图标性能**：常驻 STA 提取线程池（替代每批新建线程）、按显示尺寸解码、增量渲染（新建 / 删除页面不再让其它页面重载图标）、修复 `.url` 图标首次显示变白。
- **背景特效重做**：「星尘」三层径向渐变 + 随机直径 + 光晕模糊；「渐变流动」改为整幅彩色渐变自上而下连续流动。
- **对话框与菜单**：新建 / 修改页面 / 管理页面统一为设置页的行式卡片布局（620 宽、分段卡片、固定底栏），空标题自动折叠；主界面与托盘右键菜单统一为 WPF 设计系统菜单（Segoe MDL2 字形），主菜单新增「隐藏界面」。
- **测试**：412 个 xunit 用例，0 失败。
- **修复**：框架依赖版单文件 exe 双击闪退（`0xC0000602`）—— 该形态下禁用 R2R。

---

## 二、安装与运行

发布包提供两个单文件 exe，功能完全一致，区别只在运行时依赖：

| 文件 | 体积 | 运行条件 |
| --- | --- | --- |
| `NiceDockCad_v1.2.0_win-x64-self-contained.exe` | 约 160 MB | 自带 .NET 8 运行时，**无需安装任何框架**，拷到任意目录双击即用 |
| `NiceDockCad_v1.2.0_win-x64-framework-dependent.exe` | 约 3.5 MB | 需系统已装 [.NET 8 桌面运行时 x64](https://dotnet.microsoft.com/download/dotnet/8.0)（Windows Desktop Runtime） |

- **系统要求**：Windows 10 1803（build ≥ 17134，亚克力模糊所需）/ Windows 11，x64，普通用户权限即可。
- **首次启动**：在 `%LOCALAPPDATA%\NiceDockCad\` 生成配置与日志；停靠栏出现在屏幕一边，托盘图标双击显隐、右键出菜单。
- **卸载**：托盘 → 退出，删除 exe 与上述数据目录即可；若开过开机自启，先到「设置 → 常规」关掉。
- **安全提示**：未做商业代码签名，SmartScreen / 杀软提示「未知发布者」属正常，源码公开可自行编译核验。

---

## 三、快速上手

| 场景 | 操作 |
| --- | --- |
| 显隐 / 停靠 | 双击托盘图标或按默认热键 `Shift + 反引号`；把主条拖到屏幕任意一边吸附 |
| 建页 | 右键停靠栏 → 新建页面（指定文件夹，扫描其中的 exe / lnk 成图标） |
| 加图标 | 把 exe / lnk / 文件夹直接拖进图标页；或右键页内空白处 → 添加 |
| 图标操作 | 右键图标 = Windows 经典系统菜单（**左键**点选执行）；`F2` 内联重命名；空格调 QuickLook 预览 |
| 图标重排 | 页内拖动按中线槽位吸附，拖到别的页面按钮 = 跨页移动，拖到桌面 = 生成快捷方式；`ESC` 取消回弹 |
| 页面按钮排序 | 长按约 1 秒进入拖拽态，邻居按钮实时补位让槽（页面数 > 3 且主界面未锁定时） |
| 外观 | 「设置 → 皮肤」4 套皮肤（默认 / 奶油蜜糖 / 薄荷黑巧 / 薰衣草日出）；浅色 / 深色 / 跟随系统与皮肤互斥单选；亚克力毛玻璃 |
| 多显示器 | 设置里开启后跨屏拖拽吸附；关闭时用下拉框选定单一显示器 |
| 其它 | 设置 → 热键（改键即时重注册）/ 常规（开机自启）/ 关于（检查更新、反馈） |

---

## 四、架构速览

```
NiceDockCad/
├─ App.xaml(.cs) / MainWindow.xaml(.cs)   # 入口、皮肤初始化、主窗口装配与事件路由
├─ NiceDockCad.csproj                      # <Version> 唯一来源、PublishSingleFile / win-x64
├─ Config/                                 # AppConfig、PageMeta、LayoutCache、SkinDefinition、
│                                          #   JsonConfigService、PageManagerService、IconLayoutStore…
├─ Core/
│  ├─ Helpers/       # 无状态工具；NativeMethods.cs 是全项目唯一 P/Invoke 声明地，AppInfo.cs 读版本
│  └─ Services/      # 有状态服务：Monitor→WindowPosition→LayoutDecision→WindowDrag（多屏分层）、
│                    #   IconPageMetrics（网格与尺寸公式）、ShellContextMenuService（原生菜单）、
│                    #   ShellItemService / ShellFolderWatcher、IconPageTransitionService（切换动画）、
│                    #   SkinThemeManager、AppLog / LoggerService…
├─ UI/IconPage.xaml(.cs) + 15 个分部文件   # Rendering / Rename / ContextMenu / KeyboardHook /
│                                            #   Positioning / Visuals / Hover / Transition / QuickLook…
├─ Dialogs/          # 新建·编辑·管理页面、设置、图片裁剪、确认框（xaml + xaml.cs 成对）
├─ Help/             # HelpContent.cs（ToolTip 文案单一源）+ ToolTipHelper.cs
├─ Resources/        # logo.ico、皮肤 Logo、页面按钮图标、打赏二维码（全部 EmbeddedResource）
├─ NiceDockCad.Tests/# xunit 412 例
└─ tools/            # Logo / 图标生成脚本
```

**关键分层**：`MonitorService`（唯一碰 Win32）→ `WindowPositionService` → `LayoutDecisionService` → `WindowDragService`（仅 MainWindow 挂载）；配置驱动 UI，全部由 `AppConfig` + JSON 持久化。

---

## 五、硬约束（改代码前必读）

1. **P/Invoke 只在 `Core/Helpers/NativeMethods.cs` 声明**；业务文件不得重复声明。
2. **坐标分治**：DIP 族（WPF 坐标 / `Screen.AllScreens`）与物理族（Win32 像素）各自自洽，**绝不交叉比较**；拖拽决策屏与夹取层必须同源。
3. **写盘**：经 `JsonConfigService` 的 static `SemaphoreSlim` 写锁 + 独立临时文件名；替换一律单步 `File.Move(tmp, path, overwrite: true)`，禁止「先删后移」。`async void` 事件处理器必须自带 try-catch。
4. **设计系统 NDDS**：令牌三层 `DesignTokens.xaml` → `Theme.Light/Dark.xaml` → `Controls.xaml`；组件只引用语义令牌，皮肤色派生集中在 `SkinThemeManager.ApplyShellPalette`；`ND.IconTile` 悬停只改 `HoverOverlay`，禁止 Setter 改 `Root.Background`。
5. **尺寸单点**：`IconPageMetrics` 是网格常量与尺寸公式唯一来源（6×6、弹窗高度固定 6 行，超出滚动），渲染与预计算共用。
6. **切换动画**：位移必须作用在 `Popup.HorizontalOffset/VerticalOffset`（移动原生 HWND），不能用 `RootBorder.RenderTransform`；起点布置与动画启动在 `IsOpen=true` 后同步完成；摘除动画前先把本地值写成终点，否则 HWND 会跳回旧位置。
7. **版本号只改 csproj 的 `<Version>` 一处**，`AssemblyVersion` / `FileVersion` 由 SDK 派生，运行期统一经 `AppInfo.Version` 读取（设置界面 / 反馈问卷 / 启动日志三处一致）。

---

## 六、构建 / 测试 / 发布

```bash
dotnet build NiceDockCad.csproj -c Release -p:NuGetAudit=false
dotnet test NiceDockCad.Tests/NiceDockCad.Tests.csproj -c Release -p:NuGetAudit=false

# 两个单文件 exe（输出到不同目录，勿互相覆盖）
dotnet publish NiceDockCad.csproj -c Release -r win-x64 -p:NuGetAudit=false \
  -p:SelfContained=true  -p:PublishSingleFile=true -o <self-contained 目录>
dotnet publish NiceDockCad.csproj -c Release -r win-x64 -p:NuGetAudit=false \
  -p:SelfContained=false -p:PublishSingleFile=true -o <framework-dependent 目录>
```

- `csproj` 已预置 `PublishSingleFile=true` / `RuntimeIdentifier=win-x64` / `IncludeNativeLibrariesForSelfExtract=true`，命令行 `-p:SelfContained=` 覆盖项目里的默认值即可切换两种形态。
- **`SelfContained=false` 时 `PublishReadyToRun` 会自动关掉**：框架依赖 + 单文件 + R2R 的组合会让进程在 `coreclr` 里 fail-fast（退出码 `0xC0000602`，秒退、无日志）。csproj 里已按 `SelfContained` 条件禁用，自包含单文件仍保留 R2R。
- `Resources/**/*.png` 以 `EmbeddedResource` 嵌入程序集；`Config/` 下的数据文件只是开发期种子，运行时数据全部在 `%LOCALAPPDATA%\NiceDockCad\`，**单文件 exe 无外部文件依赖**。
- `DefaultItemExcludes` 已排除 `obj_*` / `bin_*` / `publish_*` / `NiceDockCad.Tests`，临时输出目录用这些前缀即可，标准 `dotnet build` 不需要新建目录。
- 生成 / 覆盖产物前先关闭正在运行的 `NiceDockCad.exe`；`dotnet test` 冷启动约 4.5 分钟，超时需 ≥ 300s。
- 回归标准：build **0 警告 / 0 错误**，test **412 通过 / 0 失败**。改 `IconPageMetrics` / `HotkeyHelper` / `UniqueNameHelper` / `PathHelper` / `PageValidator` 等纯函数前先跑测试。

---

## 七、版本记录

| 版本 | 要点 |
| --- | --- |
| **v1.2.0** | 设置界面重构、皮肤对比度自适应、动画帧率/总闸/运行模式与软件渲染兜底、入场削峰、图标增量渲染与常驻提取池、背景特效重做、对话框与菜单统一、412 用例 |
| v1.1.0 | 经典 Shell 原生右键菜单、重命名/外部文件实时同步、单框架页面切换动画、交互与稳定性修复、183 用例 |
| v1.0.5 | 页面按钮拖拽改为邻居实时补位（1 秒长按、无插入线、原地重排） |
| v1.0.4 | IconPage 拆分为 10 个 partial、静态全局状态收敛、IconPageMetrics 尺寸单点、P/Invoke 收拢、配置 IO 原子化、新增测试项目与版本单点管理 |
| v1.0.3 / v1.0.2 | 页面按钮长按排序；图标选中/长文件名重命名视觉、打赏选项卡隐藏 |
| 更早 | 多屏吸附与定位分层重构（DIP / 物理分治）、图标槽位重排、文件夹扫描成页、皮肤、热键、托盘 |

提交信息用中文语义化前缀：`vX.Y.Z`（版本）、`feat:` / `fix:` / `docs:` / `chore:`。

---

## 八、反馈

Issue 请附：**系统版本 + 设置 → 关于里的版本号 + 复现步骤 + 日志**（`%LOCALAPPDATA%\NiceDockCad\Logs\yyyyMMdd.log`）；功能建议请描述使用场景与痛点。
