# NG_bear

奶块（netcraft）纯视觉辅助工具：截帧 + OpenCV 模板匹配 / PaddleOCR 识别游戏界面，提供账号管理、地图标点、游戏内 HUD、钓鱼自动化与多开主控台。

原则：**主程序零注入**（不注入、不 Hook 游戏进程）。需要后台输入的用户自行安装可选插件
（`%AppData%\NG_bear\plugins`），插件缺失时相关入口自动隐藏。

官方启动器（NetcraftLauncher / `updater.exe`）由玩家自行打开；本工具只检测并挂载已经进入游戏的
`netcraft.exe` 主窗口（类名 `CIrrDeviceWin32`），不拉起启动器，也不识别启动器界面。

## 功能

| 页面 / 模块 | 说明 |
|---|---|
| 启动（主控台） | 多开实例列表与实时预览：`F9` 唤起主控台并按 5fps 预览所有游戏窗口 |
| 实时触发 | 半自动钓鱼：辅助运行时自动监测钓鱼画面 |
| 独立任务 | 全自动钓鱼：可设置钓鱼数量、上钩超时与收杆超时 |
| 地图标点 | 标点 / 文件夹 / 路径录制、坐标识别与轮询；顶部「编辑 / 删除」作用于选中项，拖动可排序，`Alt+V` 唤出标点 HUD |
| 账号管理 | 账号添加、行内编辑、批量启动与批量删除；点击行尾「编辑」修改账号 / 密码 / 备注 |
| 快捷键 | 全局热键可改；默认 `F9` 主控台、`F6` HUD 控制台、`Alt+V` 标点 HUD、`F12` 停止任务 |
| 插件 | 可选后台输入兼容插件（便携目录 `plugins/` 或 `%AppData%\NG_bear\plugins`），每个插件独立开关 |
| 设置 | 图像捕获方式等运行参数 |

导航顺序为：启动、实时触发、独立任务、地图标点、账号管理、快捷键；插件页仅在检测到插件目录时显示，
设置固定在导航栏底部。

HUD 统一挂在唯一的透明窗口上（账号 / 日志 / 地图），`F6` 打开游戏内 HUD 控制台，
可单独开关各区块；标点 HUD 是独立窗口，显隐跟随主 HUD。坐标、日志与状态只在
前台游戏实例上扫描，多开时自动跟随切窗。

## 界面规范

主窗口与全部正式页面共用一套设计语言：颜色、字体、间距、圆角、控件尺寸统一取自
`Views/Styles/App/DesignTokens.xaml`，基础控件与组合组件分别在 `Controls.xaml`、`Components.xaml`。
页面不再单独定义颜色、字号或圆角。

- 运行程序后按 `Ctrl+Shift+D` 打开组件参考库（颜色、字体、按钮、输入、表格、弹窗等）。
- 设计语言、BGI 参考映射、截图库与验收清单见 [docs/主窗口UI设计语言与组件规范.md](docs/主窗口UI设计语言与组件规范.md)。
- 实际渲染截图位于 `docs/ui-reference/`。

## 运行环境

- Windows 10 / 11 x64，.NET 8 桌面运行时（自包含发布版免装运行时）
- 默认以普通权限启动；只有插件 / 跨进程注入才需要管理员
- 游戏以管理员运行并处于前台时，UIPI 可能使普通权限进程读不到按键，此时可单独以管理员身份
  重启本程序；启动日志会记录本程序与游戏进程的完整性级别，便于排查

## 构建、测试与发布

```powershell
dotnet build NG_bear.csproj -p:Platform=x64
scripts/run-tests.ps1                  # 单元测试 + 报告（tests/reports/latest.md）
scripts/publish-release.ps1            # Release 构建 → 测试 → 自包含发布 → MicaSetup 安装包
```

- 版本唯一来源：`NG_bear.csproj` 的 `<Version>`，升级只改这一处
- 发布脚本支持 `-SkipTests`（会醒目警告）与 `-SkipInstaller`（只出发布目录）
- 安装包使用 MicaSetup 编译，需要 Visual Studio 2022+ 的 MSBuild
- 提交前要求：`dotnet build` 0 警告 + `run-tests.ps1` 全绿

## 代码地图

```
core/
 ├─ Platform/   NativeMethods（唯一 P/Invoke）  JsonFile / DataStore<T>（原子 JSON 持久化）
 │              HotkeyService（全局热键唯一轮询）  HotkeySettings（默认键 / 持久化）
 │              ProcessPermissionInfo（进程完整性级别诊断）  VirtualKeys（虚拟键码）
 ├─ Window/     WindowTarget / WindowManager（操作哪个窗口、多开扫描）、GameWindowSelector
 ├─ Capture/    IScreenCapture / BitBltScreenCapture、FrameHub 单帧总线（唯一截图处）、CaptureSettings
 ├─ Vision/     TemplateStore（一图一解码）  TemplateProbe（匹配 + ROI + 多尺度 + 去抖）
 │              RoiMatcher  ScaledTemplateCache  ViewportMetrics
 ├─ StateMachine/ GameStateMachine（状态 + 能力中心）+ StateConfirmation + IGameStateGate
 ├─ Recognition/ LoginScreenMonitor、ChatWindowMonitor、OpenCV 匹配器、PaddleOCR 引擎
 ├─ Automation/  ActionKit（原子动作） Verifier（回读断言） Recipe + StepRunner（配方执行）
 │              RealtimeTaskCoordinator / RealtimeTaskSettings（实时功能启用开关）
 ├─ Fishing/     FishingController、FishingModeRecognizer（半自动 / 全自动钓鱼）
 ├─ Account/     AccountStore（账号唯一数据入口）+ JsonAccountRepository + 后台切号
 ├─ Map/         标点 / 文件夹 / 路径、坐标识别与轮询、坐标变化去重
 ├─ MultiInstance/ 多开实例、统一输入出口
 ├─ Hud/         HUD 跟随、显隐策略、标点窗口协调、通知
 ├─ Logging/     按日期 × 分类落盘，界面仅保留最近 200 条
 ├─ Plugins/     可选插件宿主（主程序自身不注入）
 └─ HudManager.cs  HUD 生命周期编排（坐标轮询 / 控制台已抽出为协调器）
Views/       XAML 与 code-behind（Windows/Pages/Hud/Dialogs/Controls/Converters/Styles/Assets/Dev，见 Views/README.md）
ViewModels/  页面与 HUD 的数据管家
tests/       单元测试（不含实机验证）
```

## 扩展规则（新增功能必须遵守）

1. **大规模改动先留本地检查点**：跨模块重构、批量样式替换、批量文件迁移等大规模修改前，
   先在本地 `git commit` 保存一次可回退的检查点（不要求推送远端），确认 `git status`
   与构建基线后再开始改动。
2. **不新增 Win32 声明**：需要新 API 时加到 `core/Platform/NativeMethods.cs`，用
   `using static NG_bear.core.Platform.NativeMethods;` 调用。
3. **不新增截图循环**：识别判定统一走 `TemplateProbe`（ROI / 多尺度 / 连续帧确认 / 局部跟踪都在里面）；
   需要新识别服务时先复用现有 Monitor 模式，取帧一律从 `FrameHub` 借。
4. **不新增 JSON 读写**：持久化统一走 `JsonFile` / `DataStore<T>`（原子写 + 损坏文件隔离 + 热重载）。
5. **不新增"操作哪个游戏窗口"的判断**：一律用 `IWindowTarget`（跟踪窗口 → 前台实例 → 进程名兜底）。
6. **不新增手写流程**：动作走 `ActionKit`、断言走 `Verifier`、多步流程组合成 `Recipe` 交给 `StepRunner`；
   不要散落 `Thread.Sleep` 与"输入后轮询校验"。
7. **不新增热键轮询**：一律用 `HotkeyService.Register`（全程序只有一个轮询定时器）。
8. **模板图只从 `TemplateStore` 取**，使用方不得 `Dispose`（仓库统一释放）。
9. **正式页面不写死视觉值**：颜色、字号、圆角、控件尺寸优先用 `App*` 资源；新增组件样式放入
   `Views/Styles/App/`，并在组件参考库中补充展示。
10. **视图文件按 `Views/README.md` 分层放置**；一个 PR 只做一类事，提交时保持构建 0 警告 + 测试全绿。

## 本地数据（%AppData%\NG_bear）

由 `core/Platform/AppPaths.cs`（配置中心）统一定位，按用途分目录存放：

| 位置 | 内容 |
|---|---|
| `config\hotkeys.json` | 全局热键配置 |
| `config\capture_settings.json` | 图像捕获设置 |
| `config\overlay_layout.json` | HUD 面板布局比例 |
| `config\realtime_tasks.json` | 实时功能启用开关（不保存运行状态） |
| `config\semi_auto_fishing.json` | 半自动钓鱼时序参数（上钩 / 收杆超时，秒） |
| `config\notification_duration.txt` | 顶部提示显示秒数 |
| `config\plugin_states.json` | 每个插件独立的启用开关（键为 DLL 文件名） |
| `config\plugin_enabled.txt` | 旧版插件总开关（仅作为默认值迁移来源） |
| `data\accounts.json` | 账号列表（明文密码，仅本机） |
| `data\waypoint_paths.json` | 标点路径录制数据 |
| `icons\` | 用户上传的标点图标 |
| `plugins\` | 可选插件（DLL 直接放目录下） |
| `logs\` | 按日期 × 分类的日志，保留 7 天 |
| `debug\` | 识别失败 / 控制台截图 |

地图标点本体在安装目录 `Assets\waypoints.json` / `waypoint_folders.json`，随构建复制。
旧版直接放在 `%AppData%\NG_bear` 根目录的配置文件会在首次启动时自动迁移到对应子目录
（新位置已有文件时保留新文件，不覆盖、不删除）。

损坏的 JSON 会被隔离为 `*.corrupt-<时间戳>`，不会静默清空数据。

## 文档

- [docs/主窗口UI设计语言与组件规范.md](docs/主窗口UI设计语言与组件规范.md)：设计 Token、组件规范、BGI 参考映射、截图库与验收清单
- [docs/开发交接文档.md](docs/开发交接文档.md)：项目全貌、数据获取 / 处理 / 操作三条链路、开发历史与交接清单
- [docs/AI开发日志.md](docs/AI开发日志.md)：AI 协作上下文、可复用工具箱、常量速查与变更日志
- [docs/多分辨率与DPI适配方案.md](docs/多分辨率与DPI适配方案.md)：客户区尺度、模板匹配策略、ROI/OCR 像素阈值、DPI 与跨尺寸测试矩阵
- [Views/README.md](Views/README.md)：视图目录分层与样式字典规则

## 风险声明

自动化操作可能违反游戏用户协议，账号存在封禁风险；后台输入能力还依赖第三方插件。
请在了解风险的前提下自行决定是否使用，本项目不对账号损失负责。
