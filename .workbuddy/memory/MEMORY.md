# 项目长期记忆（NiceDockCad）

## 帮助 / ToolTip 架构约定
- **单一信息源**：所有 ToolTip / 帮助文案集中在 `Help/HelpContent.cs`（`static` 类，按模块嵌套分组：Dock / PageButton / IconPage / PageDialog / CropDialog / Confirm），纯数据、不引用任何 UI/业务对象。
- **附加方式**：
  - XAML 元素用 `xmlns:help="clr-namespace:NiceDockCad.Help"` + `ToolTip="{x:Static help:HelpContent+IconPage.OpenFolder}"`（嵌套类用 `+`）。
  - 代码创建元素用 `ToolTipHelper.Set(element, HelpContent.IconPage.OpenFolder)`（`Help/ToolTipHelper.cs`）。
- **图标按钮 ToolTip**：`IconPage.CreateIconItem` 与重命名更新处显示「名称/路径」并追加 `HelpContent.IconPage.IconHint` 功能性提示。
- **未来计划**：独立帮助窗口（基于 FlowDocument，嵌入资源打包进 exe，支持离线查看）将直接反射读取 `HelpContent` 类生成结构化文档，避免维护两份文案。本模块即为该设计的"内容层"前置。
- **皮肤系统**：`App.xaml` 注册 `SkinDialog*` 等画刷键；`Core/Services/SkinThemeManager.cs` 按 `ActiveSkinId` 派生并整体替换资源，对话框/右键菜单用 `DynamicResource` 引用，可跟随主界面皮肤变化。皮肤底色亮度 ≤0.6 时自动走暗色派生分支（用 `Lighten` 提亮边框/输入框/按钮/强调色），避免 `Darken` 在暗底上导致元素不可见。

## 构建注意
- 生成前需关闭正在运行的 `NiceDockCad.exe`，否则 exe 被锁定导致复制失败。
- `Resources\**\*` 被设为 `<None>`（仅复制不编译），故 BAML/资源字典不要放在 `Resources\` 下（新 HelpContent 文案走 C# 类，无此问题）。
