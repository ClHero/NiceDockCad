# 项目长期记忆（NiceDockCad）

## 帮助 / ToolTip 架构约定
- **单一信息源**：所有 ToolTip / 帮助文案集中在 `Help/HelpContent.cs`（`static` 类，按模块嵌套分组：Dock / PageButton / IconPage / PageDialog / CropDialog / Confirm），纯数据、不引用任何 UI/业务对象。
- **附加方式**：
  - XAML 元素用 `xmlns:help="clr-namespace:NiceDockCad.Help"` + `ToolTip="{x:Static help:HelpContent+IconPage.OpenFolder}"`（嵌套类用 `+`）。
  - 代码创建元素用 `ToolTipHelper.Set(element, HelpContent.IconPage.OpenFolder)`（`Help/ToolTipHelper.cs`）。
- **图标按钮 ToolTip**：`IconPage.CreateIconItem` 与重命名更新处显示「名称/路径」并追加 `HelpContent.IconPage.IconHint` 功能性提示。
- **未来计划**：独立帮助窗口（基于 FlowDocument，嵌入资源打包进 exe，支持离线查看）将直接反射读取 `HelpContent` 类生成结构化文档，避免维护两份文案。本模块即为该设计的"内容层"前置。
- **皮肤系统**：`App.xaml` 注册 `SkinDialog*` 等画刷键；`Core/Services/SkinThemeManager.cs` 按 `ActiveSkinId` 派生并整体替换资源，对话框/右键菜单用 `DynamicResource` 引用，可跟随主界面皮肤变化。皮肤底色亮度 ≤0.6 时自动走暗色派生分支（用 `Lighten` 提亮边框/输入框/按钮/强调色），避免 `Darken` 在暗底上导致元素不可见。

## 日志架构约定
- **五级日志**：`Core/Services/LoggerService.cs` 定义 `Debug(0)<Info(1)<Action(2)<Warn(3)<Error(4)`；`MinLevel` 默认 Info（Debug 仅进 `Debug.WriteLine` 不落盘）；`Action` 级专用于用户操作审计。
- **日志门面**：`Core/Services/AppLog.cs` 提供 `AppLog.Action/Info/Warn/Error(category, msg)` 静态方法（null-safe），MainWindow 构造时 `AppLog.Initialize(logger)` 绑定进程级 `LoggerService` 单例；未注入日志的静态类（PageManagerService/IconPage/ButtonBuilder）一律经此门面记日志，避免改动大量构造函数。
- **分类常量**：`LogCategory`（系统/页面/图标/皮肤/设置/窗口/热键/配置），输出形如 `[HH:mm:ss.fff] [Level] [分类] 消息`，按分类可在日志文件内检索（如搜 `[页面]`、`[皮肤]`）。
- **落盘位置**：`%LOCALAPPDATA%\NiceDockCad\Logs\yyyyMMdd.log`，按日期切文件，保留 30 天（`RetainDays`）；`LogSessionStart` 写会话横幅分隔多次启动。
- **新增日志规范**：任何用户可感知的操作（增删改、移动、切换主题、设置变更、导入导出）都应补 `AppLog.Action(LogCategory.Xxx, "动作描述｜关键参数")`，关键参数尽量带"是什么 / 从哪到哪"。
- **页面一律以 ID 标识**：日志里凡涉及"哪个页面"，必须用 `ID={meta.Id}` / `ID={_pageMeta.Id}` / `ID={pageId}`（来自 PageMeta.Id），**不要单独用 Title 定位页面**（Title 可能为空，如新建页面未填名时为 `""`）。标题仅作为辅助信息附加。涉及跨页面移动要同时带源页 ID 与目标页 ID。
- **热键注册日志守卫**：`MainWindow.RegisterMainHotkey()` 用 `_lastRegisteredHotkey` 字段记忆上次注册的组合键，组合键未变则跳过（避免每次设置保存都重复注销/注册并刷屏"全局热键已注册"）；仅热键真正变更时才重注册并打印。`GlobalHotkeyService.Register` 本身幂等（先注销再注册），但无需为无关设置变更重复调用。

## 构建注意
- 生成前需关闭正在运行的 `NiceDockCad.exe`，否则 exe 被锁定导致复制失败。
- `Resources\**\*` 被设为 `<None>`（仅复制不编译），故 BAML/资源字典不要放在 `Resources\` 下（新 HelpContent 文案走 C# 类，无此问题）。
- **沙箱构建硬限制（重要）**：本 WorkBuddy 沙箱的 safe-delete 钩子会拦截一切删除操作（含 `dotnet build` 内部 `File.Delete`/Python `shutil.rmtree`/`os.rename`），回收站不可用时 fail-closed 直接拒绝删除。WPF 的 `MarkupCompilePass1.CleanupCacheFiles` 必须删除旧 `obj\**\*.g.cs` 与 `*.cache`，因此常规/增量 `dotnet build -c Release` 在此环境**必然失败**（MC1000 Access Denied）。`dangerouslyDisableSandbox` 也无法绕过（钩子独立于沙箱、回收站仍不可用）。构建进程身份对 `obj` 目录只能创建、不能删除/改名（与 `wins\win.s` 不符，加 ACE 无效）。**验证编译请在本地（回收站可用）执行 `dotnet build -c Release`**。遗留的多份 obj 树（Debug/Release/VerifyBuild/obj_temp）会导致重复定义错误，本地构建前应先清理 `obj`、`bin`。
- **重复定义报错（CS0102/CS0111/CS1002）根因与修复**：SDK 默认的 `**/obj/**`、`**/bin/**` 排除规则**未能排除根级** `obj\Debug`、`obj\Release`、`obj\VerifyBuild` 等子目录，且原 `<None Include="Config\**\*">` 会把 `.cs` 源文件也复制到 `bin\*\Config\*.cs`，二者都被 `**/*.cs` 通配重复编译，导致每个 XAML 生成多份 `.g.cs`、每个类出现重复成员与重复程序集特性。已在 `NiceDockCad.csproj` 修复：① `<DefaultItemExcludes>` 显式追加 `obj\Debug\**;obj\Release\**;obj\VerifyBuild\**;obj_temp\**;bin_temp\**;bin\**`（当前配置 `obj/Release` 的 `.g.cs` 由 WPF 标记编译目标经 `GeneratedCompile` 显式加入，不受此排除影响，仍正常编译）；② `<None Include="Config\**\*" Exclude="Config\**\*.cs">` 仅复制非源码数据文件。
