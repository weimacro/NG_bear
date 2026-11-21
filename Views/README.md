# Views 目录结构

> 目标：**一眼能看出某个 XAML 属于哪一层**；新增视图按目录归类，不再往 Views 根目录丢文件。

| 目录 | 内容 | 说明 |
|---|---|---|
| `Windows/` | `MainWindow`、`UnifiedHudWindow`、`WaypointHudWindow`、`HudConsoleWindow` | 顶层窗口；窗口自身只做生命周期与布局，业务逻辑在 core / ViewModel |
| `Pages/` | `AccountManagerView`、`PluginManagerView`、`WaypointManagerView` | 主界面内容页，由 `MainWindow` 的导航承载 |
| `Hud/` | `AccountHudView`、`LogHudView`、`MapHudView`、`HudTransition` | 游戏内 HUD 用户控件与动画辅助 |
| `Dialogs/` | `WaypointEditWindow`、`WaypointFolderWindow`、`WaypointBatchEditWindow` | 模态对话框 |
| `Controls/` | `OverlayPanel`、`WaypointMapControl`、`WaypointIconPicker` | 可复用控件（不含业务页面） |
| `Converters/` | `InverseBoolToVisibilityConverter` | 仅视图层使用的值转换器 |
| `Styles/` | 见下方分层 | 所有 ResourceDictionary 统一放这里，不散落在根目录 |
| `Assets/` | `MapBackgrounds`、`WaypointIcons` | 视图层静态资源清单（地图背景图、标点图标名） |
| `Dev/` | `StyleCatalogView` | 仅开发诊断用（样式目录页），不属于产品功能页 |

## Styles 分层

| 目录 | 文件 | 加载方式 |
|---|---|---|
| `Styles/App/` | `DesignTokens.xaml`（只放值）→ `Controls.xaml` + `Components.xaml`（样式） | 由 `App.xaml` 全局合并 |
| `Styles/Hud/` | `HudTokens.xaml`（只放值）→ `HudTheme.xaml`（HUD 隐式/具名样式） | 由各 HUD 窗口/控件在自己的 `Resources` 里合并；**不要合并进 App.xaml**（隐式样式会污染主界面） |
| `Styles/Overlay/` | `OverlayPanelStyles.xaml` | 由 `App.xaml` 全局合并；内部自行合并 `HudTokens.xaml`，可脱离 App 单独加载 |

## 规则

1. 一个 XAML 与同名 `.xaml.cs` 必须在同一目录，`x:Class` 与 namespace 随目录保持一致（如 `Views/Windows/MainWindow.xaml` → `NG_bear.Views.Windows`）。
2. 新增样式字典只能放到 `Styles/{App,Hud,Overlay}` 对应层，并同步更新所有 `Source=` 合并引用。
3. **移动样式字典后必须跑测试**：`tests/NG_bear.Tests/StyleDictionaryTests.cs` 会按 pack URI 实际加载每个字典，防止「编译通过、运行期找不到资源」。
4. `Styles/Hud` 下的隐式样式只作用于 HUD 窗口；主界面控件样式放 `Styles/App`。
5. `Views/Dev` 只放开发诊断页面，产品功能页面放 `Views/Pages`。
