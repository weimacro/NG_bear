# NG_bear AI 开发日志

> 用途：后续 AI 对话的项目上下文入口。**开工前只读本文件**；需要细节时按第 10 节索引定点读取，禁止重新全量扫代码。
> 最后更新：2026-11-27
> 代码基线：`5cc6bf5`（2026-11-21 13:06）+ 11-22 功能补全（已提交）
> 最近验证：`dotnet build` 通过；`scripts/run-tests.ps1` 116 / 116 通过（2026-11-27）

---

## 0. 工作方式（必须遵守）

- 每次新对话 / 新任务：先读本文件，再决定读哪些源码；不要重复调研整个项目。
- 新功能先查第 4 节「可复用工具箱」；有就复用，没有先询问用户，不重复造底层。
- 重要修改 / 底层能力变化：更新第 9 节「变更日志」（最新在上），记录日期、动机、文件/API、行为变化、验证结果、回滚方式。
- 用户提示目标不明确，或信息过短不足以判断目标/范围/验收条件：**停止执行**，请用户补充或休息，不靠猜测开工。
- 不主动接细枝末节体验优化；主线优先（先补齐现有功能 → 钓鱼 → 找怪 → 脚本编辑器）。
- 只做用户要求的事；不顺手重构稳定、时序敏感的代码。

---

## 1. 项目定位

奶块（netcraft）Windows 桌面辅助，WPF / .NET 8 / x64。

- **纯视觉**：窗口截图 + OpenCV 模板匹配 + PaddleOCR；不读内存、不抓包、不改游戏文件。
- **主程序零注入**：输入走窗口消息；需要后台按键真正驱动角色时，由用户安装可选 Hook 插件。
- **识别与业务解耦**：状态机只管能力门控；HUD 显隐由登录 / 聊天 / 坐标识别器实时驱动。

| 能力 | 状态 |
| --- | --- |
| 账号管理、HUD 一键填账号密码 | 已完成；只填表，不点登录 |
| 登录 / 世界内状态识别 | 已完成 |
| 坐标 OCR、圆形雷达、轨迹 | 已完成 |
| 标点、文件夹、路径录制、指引 / 到达提醒 | 已完成 |
| 日志悬浮层、HUD 控制台、多开预览 | 已完成 |
| 设置页、顶部提示、游戏退出自动停止 | 已完成 |
| 自动登录 / 自动行走 / 自动导航 | 明确不做 |
| 钓鱼 / 找怪 / 脚本编辑器 | 未开发，V1 后续顺序 |

---

## 2. 构建、测试、运行

```powershell
# 构建前关闭正在运行的 NG_bear.exe，否则文件占用
dotnet build NG_bear.csproj -c Debug
powershell -ExecutionPolicy Bypass -File scripts/run-tests.ps1
```

- 主工程：`net8.0-windows`、x64、WPF、可空开启；DI 用 `Microsoft.Extensions.Hosting`。
- 关键包：WPF-UI、CommunityToolkit.Mvvm、OpenCvSharp4、Sdcb.PaddleOCR（CPU + MKL）。
- 测试：`tests/NG_bear.Tests`（xUnit，116 例）；报告 `tests/reports/latest.md`。
- 本地数据：`%AppData%\NG_bear\`（见第 7 节）；不写程序目录。

---

## 3. 架构地图

| 层 | 关键文件 | 职责 |
| --- | --- | --- |
| 启动 / DI | `App.xaml.cs`、`Views/Windows/MainWindow.xaml.cs` | 注册单例、模板、主窗口、启动/停止辅助 |
| 生命周期总编排 | `core/HudManager.cs` | HUD 创建、显隐、跟随、布局编辑、看门狗、识别器启停 |
| 取帧 | `core/Platform/FrameHub.cs`、`core/Capture/BitBltScreenCapture.cs` | 唯一产帧点 + PrintWindow / 区域直采 / 缓存 |
| 模板 | `core/Vision/TemplateStore.cs`、`TemplateProbe.cs`、`RoiMatcher.cs` | 模板只解码一次、ROI / 多尺度 / 确认帧 / 局部跟踪 |
| OCR | `core/Recognition/PaddleOcrEngine.cs`、`PaddleLineRecognizer.cs` | 延迟加载、锁串行、整图 / 单行识别 |
| 状态 | `core/StateMachine/GameStateMachine.cs`、`GameStates.cs`、`IGameStateGate` | 长短线调度、2 帧确认、能力门控 |
| 界面识别 | `core/Recognition/LoginScreenMonitor.cs`、`ChatWindowMonitor.cs` | 登录 3/4 帧、聊天 6 次未知 |
| 坐标 | `core/Map/CoordinateRecognizer.cs`、`CoordinateTextParser.cs`、`CoordinatePollingService.cs`、`CoordinateChangeTracker.cs` | OCR → 解析 → 去重/传送 → 事件 |
| 地图/标点 | `ViewModels/MapViewModel.cs`、`core/Map/WaypointService.cs`、`WaypointDistance.cs`、`MapWorlds.cs` | 雷达坐标换算、标点/文件夹/路径、距离方位 |
| 账号 | `core/Account/AccountStore.cs`、`AccountSwitcher.cs` | 单一数据源 + 切号配方 |
| 自动化 | `core/Automation/` | ActionKit、Verifier、Recipe/StepRunner、FillInputBoxStep |
| 输入 | `core/MultiInstance/GameInputService.cs` | 后台 PostMessage 键鼠/文本 |
| 多开 | `core/MultiInstance/GameInstanceManager.cs`、`GameInstance.cs` | 2s 扫描、每实例独立地图、5fps 预览 |
| HUD | `core/Hud/`、`Views/Windows/UnifiedHudWindow`、`HudConsoleWindow`、`WaypointHudWindow`、`Views/Hud/` | 显隐策略、跟随、控制台、标点 HUD、顶部提示 |
| 持久化 | `core/Platform/JsonFile.cs`、`DataStore.cs`、`core/Overlay/OverlayLayout.cs` | 原子写、损坏隔离、热重载、布局比例 |
| 日志 | `core/Logging/LogService.cs` | 200 条内存 + 异步写盘 + 7 天清理 |
| 插件 | `core/Plugins/PluginHost.cs`、`InputCompatService.cs` | 可选 Hook 插件目录/注入，主程序零注入 |

---

## 4. 可复用工具箱（新功能先看这里）

| 能力 | 入口 | 关键行为 / 参数 |
| --- | --- | --- |
| 取帧 | `FrameHub.Acquire(maxAgeMs)` | 50ms 产帧；仅窗口存在/未最小化/前台；返回 `FrameLease` 引用计数 |
| 截图 | `BitBltScreenCapture.Capture/CaptureRegion` | PrintWindow `PW_RENDERFULLCONTENT`；100ms 整帧缓存；区域优先屏幕直采 |
| 模板 | `TemplateStore` + `TemplateProbe` + `RoiMatcher` | 比例 ROI；多尺度；连续命中/未命中确认；命中后局部跟踪，失效重置 |
| OCR | `PaddleOcrEngine.Run/RecognizeLine` | 本地中文 V5；懒加载 + 预热；`lock` 串行；行识别不做整图检测 |
| 主状态 | `GameStateMachine` + `IGameStateGate` | 长线 300ms / 短线 50ms；2 轮确认；最大帧龄 200ms |
| 登录识别 | `LoginScreenMonitor` | 50ms；仅 Login 状态；3 次显示 / 4 次隐藏；输出锚点给账号 HUD |
| 聊天识别 | `ChatWindowMonitor` | 50ms；关闭时不扫 chat_open；3 次局部失败回全图；6 次未知 |
| 坐标 | `CoordinatePollingService` | 150ms；仅世界内；登录重试 1000ms；`CoordinateUpdated` 事件 |
| 后台输入 | `GameInputService` | PostMessage 键/文本/鼠标；按键带 scancode；文本失败可改 WM_CHAR |
| 原子动作 | `ActionKit` | Click 120ms；ClearText 20 次退格；TypeText 45ms/字符；HoldKey |
| 校验 | `Verifier` | 区域截图、OCR 文本比对、像素变化、`WaitUntilVerified` |
| 配方 | `Recipe` + `StepRunner` + `IAutomationStep` | 顺序执行、失败即停、步骤内重试 |
| 填输入框 | `FillInputBoxStep` | 点击 → 清空 → 输入 → 回读；2.5s / 100ms；失败 WM_CHAR 重试一次 |
| 切号 | `AccountSwitcher.SwitchTo` | 15s 超时；防重入；模板定位输入框；只填表不登录 |
| 持久化 | `DataStore<T>` / `JsonFile` | 原子保存；损坏 JSON 隔离 `.corrupt-*`；300ms 热重载 |
| 布局 | `OverlayLayoutStore` + `OverlayPanel` | key → 比例；拖动/右下角缩放；地图 1:1；提交即保存 |
| HUD 显隐 | `HudVisibilityPolicy` | 纯函数：地图需 InWorld + 坐标 1s 新鲜；日志需聊天关闭；账号看登录 |
| 热键 | `HotkeyService.Register` | 100ms 单轮询；组合键；`canHandle`；`SuppressUntilRelease` |
| 日志 | `LogService` | Info/Detail/Action/Warning/Error；异步写盘 |
| 顶部提示 | `NotificationService.Show` | 默认 3s，1~30s，持久化；顶部 14% |
| 多开 | `GameInstanceManager` | 2s 扫描；实例独立 `MapViewModel`；F9 控制台 5fps |

---

## 5. 三条数据链路

### 5.1 数据获取

```
游戏窗口 → FrameHub 50ms（仅前台）→ 状态机 / 登录 / 聊天 / 坐标
         → TemplateProbe / PaddleOCR → 识别结果事件 → HUD / ViewModel
```

- 状态机：长线稳定主状态（登录/角色/世界），短线界面开关；切换需 2 轮一致。
- 登录：多模板按优先级；3 次命中显示、4 次未命中隐藏；直接驱动账号 HUD。
- 聊天：先判关闭；打开后全图首扫 → 局部 ROI；1.5s 多尺度兜底；6 次未知。
- 坐标：右下角 ROI（左 77%、高 5%/最少 64px）→ 亮/暗掩码 → 单行 OCR → 置信度 < 0.5 丢弃。

### 5.2 数据处理

- 坐标文本 `世界名·编号 (X, Z, Y)`；解析器修复丢逗号/粘连数字；X/Y 0~9999，|Z| ≤ 999。
- 三维距离 > 50 视为传送：清轨迹；大跳变需下一帧确认。
- 雷达：400×400，圆心 200，半径 174，范围 1000；轨迹最多 500 点；方向窗口 600ms、平滑 0.35。
- 世界尺寸：天空之城 1000、无界之地 2500、默认 10000；主世界编号 1~60，其他 1~5（0=不限）。
- 标点：`Id / Name / WorldName / WorldNumber / X/Y/Z / Icon / FolderId / Order`；路径按标点 Guid 存，少于 2 点清除。
- 账号：`accounts.json` + `AccountStore` 单一数据源；明文密码；主界面与 HUD 共享。
- 布局：`overlay_layout.json`；`LogPanel` 默认 (0.006, 0.70, 0.20, 0.19)，`MapPanel` (0.77, 0.10, 0.13, 0.13)。
- 日志：日期 × 分类（`state_hud` / `main`），保留 7 天。

### 5.3 操作处理

- 输入：纯后台 PostMessage；不激活、不抢焦点、不动真实鼠标；后台驱动角色依赖可选 Hook 插件。
- 自动化：ActionKit 原子动作 + Verifier 回读 + StepRunner 配方；长流程放 `Task.Run`。
- 切号：模板定位账号/密码框 → Recipe 填表 → OCR/像素校验；成功后提示用户点登录。
- 热键：F6 控制台、F9 主窗口+预览、Alt+V 标点 HUD、Ctrl+Shift+D 样式目录、Esc 关控制台。
- HUD：统一透明容器 + Win32 跟随；账号看登录、日志看聊天、地图看 InWorld+坐标新鲜；标点 HUD 独立窗。
- 游戏退出：每秒查进程，连续 5s 缺失才自动 Stop，避免重启误判。

---

## 6. 常量速查

| 项 | 值 |
| --- | --- |
| 截图产帧 / 整帧缓存 | 50ms / 100ms |
| 状态机长线 / 短线 / 确认 | 300ms / 50ms / 2 轮 |
| 状态机最大帧龄 | 200ms |
| 登录 / 聊天轮询 | 50ms / 50ms |
| 登录显示 / 隐藏确认 | 3 次 / 4 次 |
| 聊天未知阈值 | 6 次未命中 |
| 坐标轮询 / 登录重试 | 150ms / 1000ms |
| 坐标置信度下限 | 0.5 |
| 传送判定 | 三维距离 > 50 |
| 雷达画布 / 半径 / 范围 | 400 / 174 / 1000 |
| 轨迹点数 / 方向窗口 / 平滑 | 500 / 600ms / 0.35 |
| 地图 HUD 坐标过期 | 1000ms（检查 250ms） |
| 标点到达 / 重新武装 | 5 / 10 单位 |
| 顶部提示默认 / 范围 | 3s / 1~30s |
| 多开扫描 / 预览 | 2s / 5fps |
| 热键轮询 | 100ms |
| 切号超时 | 15s |
| 输入回读 | 2500ms / 100ms |
| 游戏退出宽限 | 连续 5s |

---

## 7. 本地数据文件（`%AppData%\NG_bear\`）

| 文件 | 内容 |
| --- | --- |
| `accounts.json` | 账号（明文密码） |
| `waypoints.json` / `waypoint_folders.json` | 标点 / 文件夹 |
| `waypoint_paths.json` | 标点 Guid → 路径点 |
| `overlay_layout.json` | HUD 比例布局 |
| `notification_duration.txt` | 顶部提示秒数 |
| `game_path.txt` | 游戏 exe 路径 |
| `plugins\` | 可选 Hook 插件 |
| `logs\` | 运行日志，7 天 |
| `*.corrupt-*` | 损坏 JSON 隔离备份 |

---

## 8. 开发准则

1. 新功能先复用第 4 节工具箱；缺口先问用户，不造相似底层。
2. 重要修改 / 底层能力变化写入本文件第 9 节，不新建重复变更文档。
3. 目标不明确 / 多种互斥方案：拒绝直接执行，先确认。
4. 信息过短：立即停止本轮，提示用户补充或休息。
5. 主线优先，不主动接零散体验优化；先补齐现有功能 → 钓鱼 → 找怪 → 脚本编辑器。

---

## 9. 变更日志（最新在上）

### 2026-11-27 清理与上传准备

- 删除缓存/生成物：`bin/`、`obj/`、`.vs/`、`tests/reports/`、`.trae-html-share-packages/`。
- 删除过期文档：`docs/测试清单.md`、`docs/重构修改文档.md`、`.trae/documents/` 下三个旧设计稿/计划。
- 删除 HUD 控制台“设置”占位页与“任务”占位区；删除 `NativeMethods.SendInput` 及未使用的输入结构体/常量。
- 删除本地分支 `test/background-input`、`pending/account-manager`；保留 `feature/client-preupdate`。
- `docs/AI开发日志.md`、`docs/开发交接文档.md` 上传 GitHub；README 同步 116 个测试与新文档入口。

### 2026-11-27

- 新建本文件，作为后续 AI 对话的唯一上下文入口；重写项目理解、工具箱、三条链路、常量速查、文件约定与开发准则。
- 项目实测：构建通过，116 / 116 单元测试通过。
- 11-21 晚 ~ 11-22 的功能补全已随 2026-11-27 提交入库：设置页、顶部提示 HUD、状态模板扩充 + 2 帧确认、地图 HUD 仅 InWorld、游戏退出自动停止、账号/标点/插件体验修正等。
- 详细架构与历史见 `docs/开发交接文档.md`；历史重构记录已清理，可从 git 历史 `5cc6bf5` 查看。

### 2026-11-22（历史，已提交）

- 地图 HUD 增加半透明圆形底盘；顶部提示 HUD 下移到 14%。
- 状态识别纳入 `world_hud` 等稳定模板，主状态 2 帧确认。
- 修复账号 HUD 展开时地图 HUD 误显示：地图显隐必须 InWorld。
- 设置页提示时长改为文字输入；设置导航移到底部。
- 新增游戏退出自动停止辅助（1s 检查 / 5s 宽限）。

---

## 10. 当前状态、待办、深挖索引

### 当前状态

- 基线：`5cc6bf5`（2026-11-21 13:06）；11-21 晚 ~ 11-22 的功能改动与本次文档清理一并提交推送。
- 测试：116 / 116 通过；构建通过（清理后验证）。
- 新增功能文件：`Views/Pages/SettingsView`、`Views/Hud/NotificationHudView`、`core/Hud/NotificationService`（随本次提交入库）。
- HudManager 约 1060 行；原拆分计划已清理，当前没有执行中的拆分计划。

### 已知问题

| 问题 | 影响 | 处理 |
| --- | --- | --- |
| `chat_open_template.png` 可能过期 | 聊天识别失败 → 日志 HUD 常显 | 重新截模板并验证 |
| 仅前台识别 | 切走程序识别暂停 | 设计取舍 |
| 游戏更新改模板/窗口类名 | 识别失效 | 更新 `Assets/Templates` |
| 后台输入依赖 Hook 插件 | 不装插件按键可能不驱动角色 | UI 已提示，不恢复主程序注入 |
| 账号密码明文 | 本机泄露风险 | 交接说明；加密需迁移 |
| HudManager 过大 | 修改易回归 | 按计划拆分，避免同时改时序 |
| 历史工作区未提交 | 丢失风险 | 已随 2026-11-27 提交解决 |

### V1 顺序

1. 先补齐现有功能（含实机验收 11-22 改动）。
2. 钓鱼。
3. 找怪（日常任务）。
4. 脚本编辑器。

不做：自动登录、自动行走/导航、纯视觉寻路。

### 深挖索引（按需读取，不要全量扫）

| 需要什么 | 读哪里 |
| --- | --- |
| 完整架构、三条链路细节、历史、交接清单 | `docs/开发交接文档.md` |
| 11-21 重构细节、行为变化、回滚 | 已清理，可用 `git show 5cc6bf5:docs/重构修改文档.md` 查看 |
| 实机验收项 | 已清理，可用 `git show 5cc6bf5:docs/测试清单.md` 查看 |
| HudManager 拆分 | 暂无计划文件，按需重新规划 |
| 状态机设计意图 | 以 `core/StateMachine/` 与交接文档为准 |
| 取帧/模板/OCR | `core/Platform/FrameHub.cs`、`core/Vision/`、`core/Recognition/PaddleOcrEngine.cs` |
| 坐标/地图/标点 | `core/Map/`、`ViewModels/MapViewModel.cs` |
| 输入/自动化/切号 | `core/MultiInstance/GameInputService.cs`、`core/Automation/`、`core/Account/AccountSwitcher.cs` |
| HUD 显隐/生命周期 | `core/HudManager.cs`、`core/Hud/HudVisibilityPolicy.cs` |
| 构建/测试入口 | `NG_bear.csproj`、`scripts/run-tests.ps1` |
