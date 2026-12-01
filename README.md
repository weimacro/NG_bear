# NG_bear

奶块（netcraft）纯视觉辅助工具：截图 + OpenCv 模板匹配 / PaddleOCR 识别游戏界面，提供
账号管理、登录界面识别、游戏内 HUD（日志 / 地图雷达 / 标点）、坐标识别与多开预览。

原则：**主程序零注入**。需要后台消息输入的用户自行安装可选插件（`%AppData%\NG_bear\plugins`）。

官方启动器（NetcraftLauncher / `updater.exe`）由玩家自行打开；本工具只检测并挂载已经进入游戏的
`netcraft.exe` 主窗口，不拉起启动器，也不对启动器界面做识别。

## 构建与测试

```powershell
dotnet build NG_bear.csproj -c Debug
scripts/run-tests.ps1            # 单元测试 + 报告（tests/reports/latest.md）
```

## 代码地图

```
core/
 ├─ Platform/   NativeMethods（唯一 P/Invoke）  JsonFile / DataStore<T>（原子 JSON 持久化）
 │              WindowTarget（操作哪个窗口）  FrameHub / IFrameProvider（单帧总线，唯一截图处）
 │              HotkeyService（全局热键唯一轮询）  VirtualKeys（虚拟键码）
 ├─ Vision/     TemplateStore（一图一解码）  TemplateProbe（匹配+ROI+多尺度+去抖）  RoiMatcher（比例 ROI 裁剪匹配）
 ├─ StateMachine/ GameStateMachine（状态+能力中心）+ StateConfirmation（状态去抖/迟滞）+ IGameStateGate
 ├─ Automation/  ActionKit（原子动作） Verifier（回读/像素断言） Recipe + StepRunner（配方执行）
 │              Steps/FillInputBoxStep（填输入框并校验，账号切换是第一个 Recipe）
 ├─ Recognition/ LoginScreenMonitor、ChatWindowMonitor、OCR 引擎、模板匹配
 ├─ Account/    JsonAccountRepository + AccountStore（账号唯一数据入口，HUD/管理页共享）+ 后台切号
 ├─ Map/        标点 / 路径 / 坐标识别 + CoordinatePollingService（坐标轮询）+ CoordinateChangeTracker（去重/传送）
 ├─ MultiInstance/ 多开实例、统一输入出口
 ├─ Hud/        HUD 跟随、显隐策略、标点窗口协调
 └─ HudManager.cs  HUD 生命周期编排（坐标轮询 / 控制台已抽出；后续再拆 HudSessionHost / HudPresenter）
Views/       XAML 与 code-behind（Windows/Pages/Hud/Dialogs/Controls/Converters/Styles/Assets/Dev，见 Views/README.md）
ViewModels/  页面与 HUD 的数据管家
tests/       单元测试（不含实机验证）
```

## 扩展规则（新增功能必须遵守）

1. **不新增 Win32 声明**：需要新 API 时加到 `core/Platform/NativeMethods.cs`，用
   `using static NG_bear.core.Platform.NativeMethods;` 调用。
2. **不新增截图循环**：识别判定统一走 `TemplateProbe`（ROI / 多尺度 / 连续帧确认 / 局部跟踪都在里面）；
   需要新识别服务时先复用现有 Monitor 模式。
3. **不新增 JSON 读写**：持久化统一走 `JsonFile` / `DataStore<T>`（原子写 + 损坏文件隔离 + 热重载）。
4. **不新增"操作哪个游戏窗口"的判断**：一律用 `IWindowTarget`（跟踪窗口 → 前台实例 → 进程名兜底）。
5. **不新增手写流程**：动作走 `ActionKit`、断言走 `Verifier`、多步流程组合成 `Recipe` 交给 `StepRunner`；
   不要在新功能里直接调 `IGameInputService`、不要散落 `Thread.Sleep` 与"输入后轮询校验"。
6. **不新增热键轮询**：一律用 `HotkeyService.Register`（全程序只有一个轮询定时器）。
7. **模板图只从 `TemplateStore` 取**，使用方不得 `Dispose`（仓库统一释放）。
8. 一个 PR 只做一类事（搬移 / 替换 / 删除分开提交），每次提交保持 `dotnet build` 0 警告 + 测试全绿。

## 本地数据（%AppData%\NG_bear）

| 文件 | 内容 |
|---|---|
| `accounts.json` | 账号列表（明文密码，仅本机） |
| `waypoints.json` / `waypoint_folders.json` | 地图标点与文件夹 |
| `waypoint_paths.json` | 标点路径录制数据 |
| `overlay_layout.json` | HUD 面板布局比例 |
| `plugin_enabled.txt` | 插件开关 |
| `logs\` | 按日期 × 分类的日志，保留 7 天 |

损坏的 JSON 会被隔离为 `*.corrupt-<时间戳>`，不会静默清空数据。

## 文档

- [docs/开发交接文档.md](docs/开发交接文档.md)：项目全貌、数据获取 / 处理 / 操作三条链路、开发历史与交接清单
- [docs/AI开发日志.md](docs/AI开发日志.md)：AI 协作上下文、可复用工具箱、常量速查与变更日志
- [docs/多分辨率与DPI适配方案.md](docs/多分辨率与DPI适配方案.md)：v1.1 基准方案：客户区尺度、两种模板匹配策略、ROI/OCR 像素阈值、DPI、阶段 0~4 与跨尺寸测试矩阵

## 重构记录（2026-11）

按「先立模块 → 再把功能迁移到模块上 → 最后删旧」完成 5 批次：

| 批次 | 内容 |
|---|---|
| A 基础模块 | `NativeMethods`（唯一 P/Invoke）、`JsonFile`/`DataStore<T>`（原子写+损坏隔离）、`WindowTarget`、`FrameHub`（单帧总线）、`HotkeyService`、日志改后台队列落盘 |
| B 视觉 | `TemplateStore`（一图一解码）、`TemplateProbe`（ROI/多尺度/连续帧确认）、`RoiMatcher`；4 条识别循环收敛为从单帧总线借帧 |
| C 状态 | `StateConfirmation`（状态去抖/迟滞，修单帧抖动）、`IGameStateGate` 解耦状态机与识别器 |
| D 自动化 | `ActionKit`、`Verifier`、`Recipe`/`StepRunner`、`FillInputBoxStep`；账号切换改为第一个配方 |
| E 清理 | `AccountStore` 统一两套账号读写、坐标轮询/控制台抽成协调器、删除死代码（前台输入链路等）、首页横幅 3MB→79KB、BOM 归一 |

结果：生产代码净删重复实现约 2,050 行（模块化新增约 3,200 行，含注释与契约），
单元测试 25 → 116 个（当前），构建 0 警告；`scripts/run-tests.ps1` 全绿。

## 风险声明

自动化操作可能违反游戏用户协议，账号存在封禁风险；后台输入能力还依赖第三方插件。
请在了解风险的前提下自行决定是否使用，本项目不对账号损失负责。
