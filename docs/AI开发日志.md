# NG_bear AI 开发日志

> 用途：后续 AI 对话的项目上下文入口。**开工前只读本文件**；需要细节时按第 10 节索引定点读取，禁止重新全量扫代码。
> 最后更新：2027-01-02
> 代码基线：`2832ef3`（2027-01-01 物品识别 / 储物箱视觉身份）；2027-01-02 修复与 UI 变更见第 9 节
> 最近验证：Release 构建 0 警告 0 错误；测试 228 / 228 通过（2027-01-02；本机 `scripts/run-tests.ps1` 的 x86 testhost 受权限限制，改用等价的 x64 Release `dotnet vstest` 执行）

---

## 0. 工作方式（必须遵守）

- 每次新对话 / 新任务：先读本文件，再决定读哪些源码；不要重复调研整个项目。
- 新功能先查第 4 节「可复用工具箱」；有就复用，没有先询问用户，不重复造底层。
- 重要修改 / 底层能力变化：更新第 9 节「变更日志」（最新在上），记录日期、动机、文件/API、行为变化、验证结果、回滚方式。
- 用户提示目标不明确，或信息过短不足以判断目标/范围/验收条件：**停止执行**，请用户补充或休息，不靠猜测开工。
- 不主动接细枝末节体验优化；主线优先（先补齐现有功能 → 钓鱼 → 找怪 → 脚本编辑器）。
- 只做用户要求的事；不顺手重构稳定、时序敏感的代码。

### 0.1 硬性交付规则（不得遗漏）

1. **改代码必须记日志**：任何代码修改（功能、修复、测试、配置、重构）完成后，必须同步更新第 9 节「变更日志」，写清日期、动机、改动文件/API、行为变化、验证结果、回滚方式。没有变更日志视为任务未完成。
2. **严格按批准范围执行**：只改用户明确允许的文件与阶段，不提前进入下一阶段；禁止清单内的文件不得改动。若必须越界，先停止并说明原因，等用户确认，不得擅自扩大范围。
3. **完成即验证**：修改后必须 `dotnet build` 0 警告，并运行全量测试；交付报告给出真实测试数量与结果。
4. **数据必须真实**：日志与报告不得伪造分数、状态或测试结果；未执行的匹配明确写「未执行」，不能写 0 分。
5. **测试验证行为**：新增/修改测试要断言实际行为（模板尺寸、匹配分数、状态、日志内容等），不能只断言方法被调用。
6. **日志可观察但不刷屏**：正常运行时只在状态变化时记录关键分数/尺度；需要逐帧诊断时使用显式开关，开关打开后必须能看到每轮匹配结果。
7. **阶段结束即停**：用户要求“完成后停止/等待审核”时，不得自动进入下一阶段；先交付报告并等待确认。
8. **连续对话提醒休息**：连续对话十几轮或用户长时间连续开发时，必须主动提醒休息，并建议先保存当前进度、提交本地回退点。
9. **状态异常立即叫停**：用户表达疲劳、状态不对，或对话出现思维逻辑混乱、目标不明确、反复改口时，必须立即停止开发，不再自动推进或扩展任务；只做收尾、记录，等待用户恢复后再继续。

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
- 测试：`tests/NG_bear.Tests`（xUnit，195 例）；报告 `tests/reports/latest.md`。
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
| 钓鱼 | `core/Fishing/FishingController.cs` | 单轮托管状态机；借帧判上钩/变色/完成，输入走 ActionKit |
| 输入 | `core/MultiInstance/GameInputService.cs` | 后台 PostMessage 键鼠/文本；鼠标支持单击与按下/抬起分离 |
| 多开 | `core/MultiInstance/GameInstanceManager.cs`、`GameInstance.cs` | 2s 扫描、每实例独立地图、5fps 预览 |
| HUD | `core/Hud/`、`Views/Windows/UnifiedHudWindow`、`HudConsoleWindow`、`WaypointHudWindow`、`Views/Hud/` | 显隐策略、跟随、控制台、标点 HUD、顶部提示 |
| 持久化 | `core/Platform/JsonFile.cs`、`DataStore.cs`、`core/Overlay/OverlayLayout.cs` | 原子写、损坏隔离、热重载、布局比例 |
| 日志 | `core/Logging/LogService.cs` | 200 条内存 + 异步写盘 + 7 天清理 |
| 插件 | `core/Plugins/PluginHost.cs`、`InputCompatService.cs` | 可选 Hook 插件目录/注入，主程序零注入 |
| 发布 / 安装 | `scripts/publish-release.ps1`、`installer/mica/micasetup.template.json` | 版本唯一来源是 csproj `<Version>`；Release + 测试 + win-x64 Self-contained 发布 + 资源/原生 DLL/x64 校验 + MicaSetup（7z + makemica）当前用户安装包 |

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
| 后台输入 | `GameInputService` | PostMessage 键/文本/鼠标；游戏世界长按用 SendInput 系统级按下/抬起（仅前台）；按键带 scancode；文本失败可改 WM_CHAR |
| 原子动作 | `ActionKit` | Click 120ms；ClearText 20 次退格；TypeText 45ms/字符；HoldKey；MouseDown/MouseUp（消息级）；SystemMouseDown/Up（真实按键） |
| 钓鱼托管 | `FishingController` | 自动：按设定次数（默认 1）循环，右键抛竿 1400~2000ms → 上钩（强爆发 1 帧 / 边缘抬升连续 2 帧）按左键收杆，右侧强红出现当帧松手 → 左上角基准恢复判完成，每轮完成/失败后先连续 500ms 确认退出、再随机等 1000~3000ms 抛下一竿，次数到达或连续失败 3 次停止；半自动开关：常驻等待，右下 world_hud 连续 3 帧消失即进入钓鱼状态，成功/失败仍用左上角实时截图，每轮完成后继续等待；上钩 / 收杆超时收进 `FishingOptions`（默认 30s / 20s，夹取 3~300s），半自动用实时触发页保存的参数，运行中 `ApplyOptions` 即时生效 |
| 校验 | `Verifier` | 区域截图、OCR 文本比对、像素变化、`WaitUntilVerified` |
| 配方 | `Recipe` + `StepRunner` + `IAutomationStep` | 顺序执行、失败即停、步骤内重试 |
| 填输入框 | `FillInputBoxStep` | 点击 → 清空 → 输入 → 回读；2.5s / 100ms；失败 WM_CHAR 重试一次 |
| 切号 | `AccountSwitcher.SwitchTo` | 15s 超时；防重入；模板定位输入框；只填表不登录 |
| 持久化 | `DataStore<T>` / `JsonFile` | 原子保存；损坏 JSON 隔离 `.corrupt-*`；300ms 热重载 |
| 布局 | `OverlayLayoutStore` + `OverlayPanel` | key → 比例；拖动/右下角缩放；地图 1:1；提交即保存 |
| HUD 显隐 | `HudVisibilityPolicy` | 纯函数：地图需 InWorld + 坐标 1s 新鲜；日志需聊天关闭（钓鱼运行中识别为 Unknown 时仍显示，聊天真打开则隐藏）；账号看登录 |
| 热键 | `HotkeyService.Register` | 40ms 单轮询；组合键；`canHandle`；`SuppressUntilRelease`；`GetAsyncKeyState` 低位锁存捕获短按；每轮每键只采样一次；F6 控制台、F9 主窗口+预览、Alt+V 标点 HUD、Ctrl+Shift+D 样式目录、F12 停止任务 |
| 日志 | `LogService` | Info/Detail/Action/Warning/Error；异步写盘 |
| 顶部提示 | `NotificationService.Show` | 默认 3s，1~30s，持久化；顶部 14% |
| 多开 | `GameInstanceManager` | 2s 扫描；实例独立 `MapViewModel`；控制台默认隐藏，≥2 个游戏窗口才显示并自动 5fps 预览（F9 再切换） |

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
| 状态机长线 / 短线 / 确认 | 300ms / 50ms / 进入 3 轮、退出 5 轮 |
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
| 热键轮询 | 40ms（低位锁存捕获短按） |
| 切号超时 | 15s |
| 输入回读 | 2500ms / 100ms |
| 游戏退出宽限 | 连续 5s |
| 钓鱼抛竿长按 | 1400~2000ms 随机 |
| 钓鱼等待上钩 / 收杆超时 | 30s / 60s |
| 钓鱼失败重抛 | 1500ms 后；连续 3 次停止 |
| 钓鱼节奏缓冲 | 抛竿后 1.5s / 上钩后 150ms / 松手后 ≥250ms |
| 钓鱼长按输入 | SendInput 系统级按下/抬起，仅前台；无画面立即释放 |
| 钓鱼干扰界面检测 | 地图 / 背包 / 聊天 / 容器 / 熔炉，2 帧确认 |
| 钓鱼上钩阈值 | 中心 20%×22% 白+浅蓝占比：强档 > max(3s 中位基线×1.6, 基线+1.5%) 1 帧直接收杆；普通档 > max(基线×1.2, 基线+0.6%, 0.5%) 连续 2 个不同帧；窗口每次抛竿清空重算 |
| 钓鱼变色阈值 | 右侧强红占比 > max(基线+2%, 1.5%)，连续 2 帧 |
| 钓鱼松手恢复 | 红色回落到 max(基线+0.5%, 0.75%) 连续 2 帧；最长等 5s 再强制重按 |
| 钓鱼状态识别 | `FishingModeRecognizer` 每 150ms 采样：右下地图图标（ROI 0.82/0.70/0.18/0.30，阈值 0.8，尺度 0.8/1.0/1.25）+ 左下聊天按钮 + 左上 fps/ping 亮像素；两块 HUD 都命中 = Normal，都未命中 = Fishing，冲突或不在世界内 = Unknown |
| 钓鱼模式确认 | 候选连续 400ms 进 Fishing（且必须先确认过 Normal）、连续 500ms 回 Normal；Unknown 不推进计数，也不伪装成退出 |
| 钓鱼模式诊断 | 状态翻转立即记 `[钓鱼识别]`；每 1s 记一次各区域命中分；Unknown 超 3s 告警；退出超 15s 保存整帧 + ROI 裁剪到 `%AppData%\NG_bear\debug` 并安全停止 |
| 钓鱼循环 / 干扰检测 | 30ms / 1000ms（全帧模板匹配约 240ms，300ms 会把循环拖到 6~7fps） |
| 钓鱼上钩响应 | 强档 1 帧直接按左键；普通档连续 2 个不同帧（约 50~100ms） |
| 轮次间退出确认 | 识别器连续确认 Normal（500ms）后才算退出；自动模式再随机等待 1000~3000ms 才抛下一竿，手动模式回到等待抛竿 |
| 钓鱼红竿响应 | 强红超阈值 1 帧即松手（目标 150ms 内） |

---

## 7. 本地数据文件（`%AppData%\NG_bear\`）

路径统一由 `core/Platform/AppPaths.cs`（配置中心）给出，按用途分目录：

| 位置 | 内容 |
| --- | --- |
| `config\hotkeys.json` | 全局热键 |
| `config\capture_settings.json` | 图像捕获设置 |
| `config\overlay_layout.json` | HUD 比例布局 |
| `config\realtime_tasks.json` | 实时功能启用开关 |
| `config\semi_auto_fishing.json` | 半自动钓鱼时序参数（上钩 / 收杆超时） |
| `config\notification_duration.txt` | 顶部提示秒数 |
| `config\plugin_states.json` | 每插件独立的启用开关（键为 DLL 文件名） |
| `config\plugin_enabled.txt` | 旧版插件总开关（仅作为默认值迁移来源） |
| `config\inventory_recognition.json` | 物品识别设置（功能开关 / 识别速度 ms / 自动识别开关） |
| `data\accounts.json` | 账号（明文密码） |
| `data\waypoint_paths.json` | 标点 Guid → 路径点 |
| `data\inventory_ledger.json` | 物品账本 v5：背包 / 储物箱快照、待确认观察、清单日志与最近变动时间 |
| `data\inventory_ledger.json.pre_v5.bak` | 旧版账本迁移前原文件备份（一次性） |
| `icons\` | 用户上传的标点图标 |
| `plugins\` | 可选 Hook 插件 |
| `logs\` | 运行日志，7 天 |
| `debug\` | 识别失败 / 控制台截图 |
| `*.corrupt-*` | 损坏 JSON 隔离备份 |

地图标点本体在安装目录 `Assets\waypoints.json` / `waypoint_folders.json`。
旧版根目录文件由 `AppPaths.MigrateLegacyLayout()` 在启动时迁移，新位置已有文件时保留新文件。

---

## 8. 开发准则

1. 新功能先复用第 4 节工具箱；缺口先问用户，不造相似底层。
2. 重要修改 / 底层能力变化写入本文件第 9 节，不新建重复变更文档。
3. 目标不明确 / 多种互斥方案：拒绝直接执行，先确认。
4. 信息过短：立即停止本轮，提示用户补充或休息。
5. 主线优先，不主动接零散体验优化；先补齐现有功能 → 钓鱼 → 找怪 → 脚本编辑器。
6. 每一次向本文件第 9 节记录变更日志，都必须同步执行一次 `git commit` 并 `git push` 到 origin（一次日志 = 一次提交），保证远程仓库与日志记录一致。

---

## 9. 变更日志（最新在上）

### 2027-01-02 拿放物品暂停识别 + 日志只记录物品变化

- 问题：点击拿取物品会弹出数量输入框且格子高亮，拿放过程中识别器仍在扫描，日志刷出大量中间状态；整组拿放（直接进背包/箱子）也会产生重复识别日志；用户希望日志只体现物品增减。
- 修复：
  - `InventoryScanner.DetectItemInteraction(frame)`：按深灰弹窗面板（BGR≈81,83,82）与橙色确认按钮（BGR≈97,175,255）在面板 ROI 内的占比判断数量弹窗是否打开（实拍帧弹窗 10~13% / 0.7~1.0%，普通界面 ≤0.9% / 0.2%）。
  - `InventoryRecognitionService`：弹窗打开期间暂停自动识别、手动识别、喂拼接与写日志，保持箱子会话存活；弹窗关闭后重置签名与拼接签名，等画面停稳再扫最终状态；新增 `_interactionEpoch` / `_signatureVersion`，交互或画面变化期间开始的扫描结果一律丢弃，覆盖整组拿放等快速连续变化。
  - 选中高亮格处理（拿取后高亮会保留到点击下一个物品）：`InventoryAtlas` 识别高亮底色（亮黄）时把图标区域底色与描边连通填充归一化为正常深灰底再匹配，高亮空格判定为 `Empty`；`InventoryQuantityReader` 对高亮格加粗黑字数字不做猜测，返回「不确定」，由账本沿用该格上次确认的数量，避免把高亮格误读成 1 或错误数字。
  - 自动识别签名阈值 5%→1%，拼接喂入阈值 0.3%→0.1%，保证单个格子图标/数量变化也能触发重扫与重新拼接。
  - `InventoryLedger`：`ApplySessionScan` 返回是否发生物品变化；`RecordInventoryDeltaLocked` 返回 `[物品变化] 中文名 +N/-N（来源，当前 N）` 日志行；只有实际增减才写 `[ChestRecognition] InventoryUpdated=true`，无变化的重复扫描、关箱不再写识别日志；`InventoryRecognitionService` 仓库模式无变化不写识别摘要日志（手动识别 / 调试模式 / 纯视觉追踪保留）。
- 验证：`dotnet build` 0 错误；全量测试 255 / 255 通过（新增物品变化日志与弹窗检测用例）；用实拍帧验证高亮格物品可正确识别（泥土 0.987）且数量标记为不确定，普通格数量仍为 79。
- 回滚：撤销上述文件改动；`DetectItemInteraction` 与交互代次逻辑可独立移除，不影响账本旧接口调用方（仅返回值由 void 改为 bool）。

### 2027-01-02 修复快速切换箱子导致串箱（严格按坐标区分箱子会话）

- 问题：先开有 18 格物品的箱子，快速退出再开空箱子，上一个箱子的物品被识别进新箱子列表。
- 根因：
  - 储物箱会话有 1000ms 宽限，快速关箱/开新箱时旧会话未结束，旧 `ChestGridStitcher` 拼接行和旧 `ChestId` 继续沿用；
  - 关闭箱子后 `ChestPositionService` 仍保留旧坐标样本（3 秒新鲜期），新箱子打开瞬间可能拿到旧坐标；
  - 后台识别任务结束时未校验箱子是否已切换，旧结果可能写入新会话。
- 修复：
  - 每个储物箱会话严格绑定坐标（X/Y/Z + pid）；每次打开箱子必须拿到当前插件坐标才开始会话，拿不到就跳过本帧不喂拼接/不识别；
  - 坐标变化立即结束旧会话（旧物品只提交给旧箱子）、重置拼接器并开新会话；离开储物箱立即清掉最新坐标样本，避免旧坐标被复用；面板离开超过 150ms 再回来也会重开会话；
  - 后台识别前后都校验会话代次 + 绑定坐标 + 当前新鲜坐标，不一致直接丢弃过期结果；`ApplySessionScan` 只作用于原会话。
- 验证：`dotnet build` 0 警告 0 错误；全量测试 253 / 253 通过（新增 ClearLatest 回归测试）。

### 2027-01-02 修复仓库模式失效 + 追踪页物品图标列表

- 问题：启动插件后日志有箱子坐标，但一直显示「物品追踪（纯视觉）」，仓库不记录材料和箱号。
- 根因：`InputCompatService.EnsureChestPositionSubscription` 只在首次订阅插件事件时 `RegisterSource`；辅助停止/游戏重启后 `UnregisterSource` 清掉来源，但 `_chestPositionSubscribed` 仍包含插件，第二次注入直接 return，导致 `ChestPositionService.HasActiveSource=false`，`IsWarehouseMode` 被误判为纯视觉模式。
- 修复：
  - 事件只订阅一次，但每次注入/同进程复用都按当前 pid 重新 `RegisterSource(processId)`；换进程时先清理旧 pid 的相机/箱子来源与缓存。
  - 进入仓库模式时清空纯视觉追踪高亮，仓库识别与物品追踪互不干扰。
  - HUD 控制台追踪页新增可搜索的「物品列表」：显示图标 + 中文名 + 贴图名，点击即可按需求数量加入清单；需求清单行也补上物品图标。
  - `ItemTrackingService` 注入 `InventoryAtlas` 并新增 `AddOrUpdateCanonical`。
- 验证：`dotnet build` 0 警告 0 错误；全量测试 252 / 252 通过；实机重启 NG_bear 并启动后日志出现 `ChestPos=(6721,6430,8)`、`Match=NewChest ChestId=Chest_001 Evidence=ChestPositionNew`，`inventory_ledger.json` 已写入箱子坐标记录。

### 2027-01-02 启动页增加「同时启动游戏」+ 自动识别游戏路径 + 自动关闭公告

- 动机：点击启动按钮直接拉起游戏和辅助，不再依赖官方启动器；支持自动定位 netcraft.exe，并提供启动时自动关闭公告。
- 改动：
  - 新增 `core/Launch/GameLaunchSettings.cs`：持久化 `config/game_launch.json`（`LaunchWithGame` / `GameExePath` / `AutoCloseAnnouncement`）；`GameLocator` 自动识别游戏 exe：已运行进程 → 卸载注册表 → 启动器 `launcher_data\install_dir.txt` → 各固定盘常见安装路径，并支持把目录规范成 `netcraft.exe`。
  - 新增 `core/Launch/GameAnnouncementCloser.cs`：启动时监听游戏日志 `Notice Response / Page :menu/loadding destroy window`，向游戏窗口发送 Esc 关闭公告弹窗，并关闭标题含公告的独立窗口；在拉起游戏前启动以捕获启动阶段公告响应。
  - `MainWindow.xaml(.cs)`：启动页展开设置新增「同时启动游戏」开关，展开显示「游戏安装位置」（路径框 + 自动识别 + 浏览）与「自动关闭公告」开关；点击「启动」在未运行游戏且开启开关时直接 `Process.Start` 游戏（工作目录=游戏目录，参数 `updater=1`），等待游戏窗口出现后自动挂载辅助。
  - `AppPaths.GameLaunchFile`、`App.xaml.cs` 注册服务；启动卡片标题文案随开关切换。
- 验证：`dotnet build` 0 警告 0 错误；全量测试 250 / 250 通过（新增路径识别/设置持久化测试）。
- 回滚：撤销上述改动；`config/game_launch.json` 为独立配置。

### 2027-01-02 调试模式开关 + 储物箱拼接图导出

- 动机：开发测试时需要确认储物箱整箱拼接是否正确，需要一个可控的调试开关。
- 改动：
  - `InventoryOptions.DebugMode` 持久化到 `config/inventory_recognition.json`；实时触发页「物品识别」新增「调试模式（开发测试）」开关。
  - 新增 `core/Inventory/ChestStitchDebugExporter.cs`：调试模式开启时，每次仓库模式整箱识别导出 4×8（30 有效格）拼接预览图（带 R/C 行列编号、格号与识别名称/数量）和触发识别的当前帧到 `%AppData%\NG_bear\debug\chest_stitch`，保留 `latest_stitched.png` / `latest_frame.png` 并记录主日志「调试」分类。
  - `InventoryRecognitionService` 增加 `ChestStitchDebugExporter` 注入与导出调用；`App.xaml.cs` 注册。
- 验证：`dotnet build` 0 警告 0 错误；全量测试 248 / 248 通过（新增导出测试）。
- 回滚：关闭调试开关或撤销上述改动；导出文件位于 `debug\chest_stitch`，删除即可。
- 崩溃修复：`NGBearChestPosHook.cpp` 的 `PollGameLog` 中 `combined[1200]` 在日志尾部 1023 字节 + 本次前缀 512 字节时栈溢出（0xc0000409，故障模块 `NG_Bear_StoragePosHook.dll`）；已扩大到 1537 字节并限制拷贝长度，同时把日志/共享内存路径拼接改为 `_snwprintf_s` 防越界，重新编译并安装 `chestpos.dll` 与原生 Hook。

### 2027-01-02 储物箱整箱拼接识别 + 仓库模式插件门控 + 纯视觉物品追踪高亮

- 动机：逐屏识别 + 行合并会在多组相同物品时重复计数（实际 6 组 99 扫描超出）；且仓库系统依赖箱子位置插件才能确定箱号，未启用插件时需要独立可用的纯视觉物品追踪。
- 改动：
  - 新增 `core/Inventory/ChestGridStitcher.cs`：手动滚动储物箱时按可见行图像签名对齐箱内绝对行（最多 8 行、30 格 = 7×4+2），拼成整箱网格；`InventoryScanner.CaptureChestVisible` / `ScanStitchedChest` 负责裁剪与整箱单次识别；`InventoryGridScan.ReplaceRows/IsFullGrid` 让账本直接替换会话行并在整箱拼齐时立即提交，不再跨屏合并重复行。
  - 仓库模式门控：`ChestPositionService.HasActiveSource` + `InventoryRecognitionService.IsWarehouseMode`。只有箱子位置插件已启用并注入成功才启动储物箱会话、写仓库账本、显示左侧已有库存 HUD；否则进入纯视觉物品追踪，不分配箱号、不写账本。
  - 新增 `core/Inventory/ItemTrackingService.cs`：持久化需求材料清单（`config/item_tracking.json`），消费当前可见画面识别结果并生成高亮格子与缺口汇总；`ItemTrackingService.UpdateVisibleScan/ClearVisible`。
  - 新增 `Views/Windows/InventoryHighlightWindow.xaml(.cs)`：只在游戏画面上框选匹配需求材料的格子（鼠标穿透），由 `InventoryOverlayCoordinator` 驱动；`HudConsoleWindow` 新增「追踪」页，F6 控制台内即可添加/移除材料与需求数量（无需切窗口，支持中文输入法）。
  - 新增 `core/Inventory/InventoryCategories.cs`：`IInventoryCategoryProvider` / `InventoryCategoryService`，默认分类 + 追踪材料分类，后续功能可通过 `RegisterProvider` 扩展；`InventoryListWindow` 增加分类筛选。
  - `InventoryScanner` 格子结果补充 `Left/Width/Height`，供高亮浮窗定位；`ChestPosition.cs`、`InputCompatService.cs`、`HudManager.cs`、`HudConsoleCoordinator.cs`、`App.xaml.cs`、`AppPaths.cs`、`RealtimeTriggerView.xaml` 同步接线与文案。
- 验证：`dotnet build` 0 警告 0 错误；全量测试 247 / 247 通过（新增整箱替换/整箱提交/拼接对齐/物品追踪/分类扩展测试）。
- 回滚：撤销上述文件改动；`item_tracking.json` 为独立配置，删除即可清空追踪清单。

### 2027-01-02 恢复本地开发分支 master；GitHub 仅保留交流分支 main

- 动机：用户说明「上传 GitHub 的代码是提供交流的，本地分支是开发时使用的」，要求本地开发分支可找回并保留。
- 分支安排：恢复本地 `master`（原删除的 `4577dde` 内容已 cherry-pick 进 `main`，未丢失；现 `master` 与 `main` 同指向 `336a64a` 作为开发起点）；`master` 仅本地开发使用，不推送；GitHub 远端只保留 `main`。
- 工作流：平时在本地 `master`（或新开开发分支）提交；需要对外发布时把 `master` 合并/快进到 `main`（`git checkout main; git merge --ff-only master; git push`），上传守卫只允许推送 `main`。
- 找回方法备忘：本地分支误删后可用 `git reflog` 找到旧提交，再 `git branch <名称> <提交哈希>` 恢复（未 gc 前对象仍在）。
- 验证：`git branch -vv` 显示本地 `master`（当前）与 `main`，远端仅 `refs/heads/main`；钩子仍拦截非 `main` 推送。
- 回滚：`git branch -D master` 即可回到仅 main 的状态。

### 2027-01-02 仓库分支收敛为仅 main + 上传守卫

- 动机：用户要求「只有指定的分支才能上传至 GitHub 仓库，删除除指定分支外的 git 上传」，并确认指定分支为 `main`。
- 分支整理：本地 `master` 上两个提交（物品清单/长线扫描/死锁修复、箱子只扫右侧）cherry-pick 到 `origin/main`（7cfded9 Merge PR #1 之上）得到 `2892aa9`、`10ab4db` 并推送；删除远端 `master` 分支与本地 `master` 分支，现远端与本地均只有 `main`。
- 上传守卫：`git config remote.origin.push refs/heads/main:refs/heads/main`（不带分支的 `git push` 只会推 `main`）；新增本地钩子 `.git/hooks/pre-push`，任何试图推送非 `main` 引用的操作都会被拒绝（钩子在本机 `.git` 内，不随仓库分发）。
- 验证：`git ls-remote --heads origin` 仅剩 `refs/heads/main`；测试推送其它分支名被 pre-push 拒绝。代码无变化。
- 回滚：需要恢复时可在 GitHub 设置中改默认分支并重新创建分支；删除 `.git/hooks/pre-push` 与 `git config --unset remote.origin.push` 可解除守卫。

### 2027-01-02 仓库识别只扫描右侧储物箱，不识别左侧精灵背包

- 动机：用户明确「仓库物品识别时不识别左侧背包，仅扫描识别右侧的箱子」；此前容器界面扫描同时识别左侧「精灵背包」并写入背包快照（会覆盖真正「我的背包」快照、内容变化还会触发无意义重扫）。
- `core/Inventory/InventoryScanner.cs`：`Scan` 的 Chest 分支移除 `ChestLeftGrid` 识别，仅扫描 `ChestRightGrid`（右侧储物箱自动行检测）；`ComputeSignature` 的 Chest 区域改为只覆盖右侧储物箱（左侧精灵背包内容变化不再触发仓库重扫）；左侧网格保留仅用于 `DetectPanel` 判断容器界面是否打开。类注释同步说明。
- 验证：Release 构建 0 警告 0 错误；测试 228 / 228 通过（2027-01-02）。实机需确认：打开箱子后左侧精灵背包物品不再进入清单 / 背包快照不再被覆盖。
- 回滚：还原 `core/Inventory/InventoryScanner.cs` 并还原本节。

### 2027-01-02 物品清单表格化 + 搜索 / 排序 + 清单日志

- 动机：用户要求物品清单改为表格显示（图标 + 名称 + 数量），增加搜索与排序（按类型 / 按数量 / 按最新，升序 / 降序），并新增清单日志记录仓库物品的增加 / 减少（带日期与来源）。
- `core/Inventory/InventoryLedger.cs`：数据版本 4 → 5；`InventoryLedgerData` 新增 `Journal`（`InventoryJournalEntry{Timestamp, CanonicalName, Delta, TotalAfter, Source}`，上限 500 条）与 `ItemUpdatedAt`（物品 → 最近一次库存变动时间）；新增 `ComputeConfirmedTotalsLocked` / `RecordInventoryDeltaLocked`，在背包快照替换、箱子快照提交（`CommitSessionRowsLocked`）、待确认手动确认（`ConfirmPendingObservation`）时对比变更前后的已确认总数，为每个增加 / 减少的物品写日志并刷新 `ItemUpdatedAt`；汇总新增 `InventoryLedgerSummary.Journal`（`InventoryJournalSummary`，已解析中文名，最新在上最多 200 条）与 `InventoryLedgerRow.LastUpdatedAt`；旧文件迁移备份为 `.pre_v5.bak`，缺少 `Journal` / `ItemUpdatedAt` 时补空集合（不伪造历史日期）；`Clear()` 一并清空日志。
- `Views/Windows/InventoryListWindow.xaml(.cs)`：清单改为表格（表头 图标 / 名称 / 数量（99/组备注）；行高 50，名称副行显示 贴图名 · 类别，数量副行显示 99 组备注）；新增工具栏：搜索框（按名称 / 贴图名 / 类别过滤、占位文案与「匹配 x / y 种」计数）、排序下拉（按数量 / 按类型 / 按最新）+ 升降序切换按钮；新增「清单日志」面板（日期 / 物品 / 变化 ±（绿增红减）/ 变动后库存 / 来源，最新在上）与空态提示；待确认观察面板保留。`InventoryListRow` 改为图标 + 名称 + 数量模型（新增 `SubText` / `Total` / `LastUpdatedAt`），新增 `InventoryJournalRow`。
- 测试：`tests/NG_bear.Tests/ChestIdentityTests.cs` 新增 `Journal_RecordsIncreasesDecreasesWithDate_AndItemUpdatedAt`（增加 / 减少 / 背包变更 / 重载后保留）与 `Journal_ClearResetsJournal`；T07b / T12 的账本版本断言更新到 v5（`.pre_v5.bak`）。
- 验证：Release 构建 0 警告 0 错误；测试 228 / 228 通过（2027-01-02）。表格、搜索与日志面板观感需实机确认（当前环境无游戏实例）。
- 回滚：还原 `Views/Windows/InventoryListWindow.xaml(.cs)`、`core/Inventory/InventoryLedger.cs`、`core/Inventory/InventoryModels.cs`、`tests/NG_bear.Tests/ChestIdentityTests.cs` 并还原本节；旧账本字段兼容无需回滚数据。

### 2027-01-02 长线扫描（空余时长 / 滑动同箱 / 停稳或关箱默认完成）+ 左侧「已有库存」HUD

- 动机：用户反馈待确认观察大量积压（多为「快照不完整」）；要求滚动时默认同一箱（未退出箱子）、扫描需要画面停稳的「空余时长」、只要箱子未关闭且滑到底部即默认扫描完成；并要求打开箱子后在游戏画面左侧显示已有库存 HUD，拿放材料时实时变化。
- `core/Inventory/InventoryRecognitionService.cs`：`AutoScanDelayMs` → `AutoScanSettleMs`（450ms，面板打开 / 内容变化后停稳才自动扫，滚动时不断顺延）；`ChestSessionGraceMs` 250 → 1000ms（滚动导致面板检测抖动不拆箱）；新增 `ChestIdleCompleteMs`（800ms）与画面签名稳定起点跟踪：箱子保持打开且画面停稳后调用账本提交累计行；扫描完成后重置停稳检查。
- `core/Inventory/InventoryLedger.cs`：`ActiveChestSession` 用 `RowsVersion` / `CommittedVersion` 替代 `ConfirmedCommitted`；新增 `TryCommitSessionProgress(sessionId, when, reason)`；`TryCommitSessionLocked` 拆为 `TryCommitOnCompleteLocked`（扫描到箱底空行时立即提交）与 `CommitSessionRowsLocked`（统一提交 + 清单日志）；`EndChestSession`：已确认身份的会话关闭时默认完成提交（`SessionClosed`），未扫描不产生待确认；仅身份不确定（Uncertain）会话写入待确认观察，中途不再产生 `IncompleteSnapshot` 待确认。
- 新增 `Views/Windows/InventoryStockHudWindow.xaml(.cs)`：左侧「已有库存」HUD（标题、`N 种 · 共 X 件`、物品中文名 / ×数量 / 99 组备注、可滚动、待确认提示），订阅账本与状态变化实时刷新，独立顶层 HUD 样式不抢焦点。
- `core/Hud/InventoryOverlayCoordinator.cs`：创建 / 关闭 / 前台豁免 / 隐藏（切窗、拖动、布局编辑）同时管理识别按钮与库存 HUD；仅当 `CurrentPanel == Chest` 时把库存 HUD 显示在游戏客户区左侧（箱子面板左缘之外），其余收起。
- 测试：T10 改为 `T10_LongScanSession_CommitsWhenSettledOrClosed`，新增 `T10b_CloseChestWithoutBottomRow_CommitsScannedRows`；`PendingObservation_ManualConfirmAndDismiss` 改用身份不确定场景。
- 验证：Release 构建 0 警告 0 错误；测试 226 / 226 通过（本轮新增行为后）。左侧 HUD 位置观感与实机滚动手感待实机确认。
- 回滚：还原 `InventoryRecognitionService.cs`、`InventoryLedger.cs`、`InventoryOverlayCoordinator.cs`、`ChestIdentityTests.cs`，删除 `InventoryStockHudWindow.xaml(.cs)` 并还原本节。

### 2027-01-02 修复启动卡死（持锁写日志死锁）+ 待确认观察手动确认 / 忽略 GUI

- 动机：用户反馈项目启动后直接卡死。日志 `2027-01-01_main.log` 停在 `[ChestObservation] Session_001`，进程仍在运行；根因：`LogService` 后台线程用 `dispatcher.Invoke` 同步等待 UI 线程，而新代码持锁（服务 `_sync` / 账本 `_sync`）时写日志，UI 线程同时经 `RealtimeTriggerView.SyncState → GetInventoryStatusText → StatusText / TryGetAnchor()` 等同一把锁，形成 ABBA 死锁（启动后自动识别检测到储物箱即触发）。另用户询问待确认观察如何确认，补充手动处理界面。
- `core/Inventory/InventoryRecognitionService.cs`：`StartChestSessionLocked(openTickMs, logs)` 只收集日志文本，调用方释放 `_sync` 后 `WriteLogs()` 输出；`LogObservation` 改为 `FormatObservation`。
- `core/Inventory/InventoryLedger.cs`：`SaveLocked` 改为返回错误文本，由 `LogIfError` 在锁外记录；`TryCommitSessionLocked` 日志改为收集参数；`AllocateSessionId` / `BeginChestSession` / `ApplySessionScan` / `EndChestSession` / `Clear` 一律在锁外写日志与触发 `Changed`；新增 `ConfirmPendingObservation(observationId, chestId)`（归入已有箱子或新建箱子并覆盖/写入快照）与 `DismissPendingObservation`。
- `Views/Windows/InventoryListWindow.xaml(.cs)`：汇总增加待确认提示；新增待确认面板（编号 / 会话 / 格数 / 件数 / 时间 / 中文原因 / 候选 + 「归入 #N」「确认为新箱」「忽略」按钮，确认类操作弹二次确认）。
- 验证：Release 构建 0 警告 0 错误；测试 225 / 225 通过（当时）。修复后未再复现日志中断；实机长时间运行需重新确认。
- 回滚：还原 `InventoryRecognitionService.cs`、`InventoryLedger.cs`、`InventoryListWindow.xaml(.cs)` 并还原本节。

### 2027-01-01 储物箱视觉身份识别与库存快照去重（任务书实现）

- 动机：同一箱子重开被当成新箱导致重复库存；按 `AITask/储物箱视觉身份识别与库存去重修改任务书.md` 建立基于视觉证据的箱子身份匹配与库存快照去重。
- 新增 `core/Inventory/ChestVisualIdentity.cs`（`ChestTargetObservation` / `ChestMatchResult` / `ChestIdentityMatcher`：准星目标 16×16 灰度描述子 + 周围 32×18 场景缩略图 NCC，结论 Matched / Uncertain / NewChest，玩家坐标仅作远距冲突约束）、`core/Inventory/FrameHistoryBuffer.cs`（64 帧 / 2.5s 环形历史帧，打开前目标观察，复用检测循环不新增截图线程）、`core/Map/PlayerCoordinateCache.cs`（玩家坐标共享缓存）。
- `core/Inventory/InventoryLedger.cs`：拆分 SessionId / ChestId；`AllocateSessionId` / `MatchChest` / `BeginChestSession` / `ApplySessionScan` / `EndChestSession`；每个 ChestId 仅保存最近一次快照，完整才覆盖、遮挡继承、空位清除；不完整或身份不确定保存为待确认观察；旧账本迁移到 v4、旧箱子标记 legacy 待关联、原文件备份 `.pre_v4.bak`；新增 `[ChestRecognition]` / `[ChestObservation]` 日志。
- `core/Inventory/InventoryRecognitionService.cs`、`core/HudManager.cs`、`App.xaml.cs`、`Views/Windows/InventoryListWindow.xaml.cs`：接入历史帧喂帧、会话身份、坐标缓存与待确认提示。
- 测试：新增 `tests/NG_bear.Tests/ChestIdentityTests.cs` 20 例（T01–T12 + 目标观察 / 歧义 / 坐标冲突 / 目标观察构建），全量 224 通过；提交 `43e3afc`（随后 README 重写 `2832ef3`）。
- 验证：Release 构建 0 警告 0 错误；实机测试 A–G 当时未执行（无游戏实例），需实机确认。详见本节 2027-01-02 的长线扫描与死锁修复两条后续调整。
- 回滚：`git revert 43e3afc` 并还原本节。

### 2027-01-01 储物箱按打开会话编号 + 滚动行序列去重 + 自动识别按内容变化重扫

- 动机：用户要求自动识别时按识别的识别速度持续捕获并在后台识别；箱子内可滚动且滚动物品不重复计数；多个箱子放同一种物品时不能被误合并。
- `core/Inventory/InventoryRecognitionService.cs`：开启自动识别后检测循环每 `识别速度` 捕获一帧；面板出现（稳定动画后）自动识别一次；画面内容变化（滚动 / 物品变动 / 换箱）立即后台重扫，单任务处理最新画面不积压；自动识别只写日志不弹提示，手动「识别」保留提示。
- `core/Inventory/InventoryLedger.cs`：箱号按「打开箱子」分配（持久化不重号，面板消失宽限防抖）；新增行序列对齐合并（重叠行去重、滚回不新增、遮挡格保留旧确定值并可回填、向下滚过整屏追加到末尾）；内容相同的不同箱子各自独立编号（去掉了「内容相同即同箱」规则）；`Clear()` 重置编号；旧格式 v1 / v2 迁移到 v3（带箱号批次）。
- 验证：Release 构建 0 警告 0 错误；全量测试通过；真实截图模拟滚动验证行合并与同内容新箱独立计数（详见提交 `f603b68` 后本轮改动）。
- 回滚：还原 `InventoryRecognitionService.cs`、`InventoryLedger.cs` 并还原本节。

### 2027-01-01 C# 物品识别与初版仓库 / 物品清单系统（从 Python 原型移植）

- 动机：把已验证的 Python 物品识别原型转换为项目内 C#，作为初版仓库 / 物品识别系统；要求在打开背包 / 箱子时自动检测并弹出「识别」按钮，实时触发页新增物品识别卡片（开关、展开后：打开物品录入清单、识别速度默认 20ms、自动识别开关）；需要游戏内中文名、数量按 99/组备注。
- 资源：`assets/Inventory/`（图集 `pages/page_03..41.png`、`index.json`、`item_names.json` 2504 条游戏内中文名、`digits.json`），`NG_bear.csproj` 输出复制到 `Assets/Inventory/`。
- 新增 `core/Inventory/`：`InventoryModels.cs`、`InventoryAtlas.cs`（9752 瓦片、掩码去均值灰度 + 颜色 NCC、16×16 低分辨率预筛 top128、特殊底色格 strict 重算、别名合并）、`InventoryQuantityReader.cs`（黄字数字 OCR + ★收藏标跳过，无数字=1）、`InventoryCatalog.cs`（中文名 / 贴图名 / 类别 / 99 组备注）、`InventoryOptions.cs`（设置存储）、`InventoryLedger.cs`、`InventoryScanner.cs`（背包 9×4、储物箱左 5×4 + 右侧自动行数检测）、`InventoryRecognitionService.cs`。
- 新增 `Views/Windows/InventoryScanButtonWindow.xaml(.cs)`、`core/Hud/InventoryOverlayCoordinator.cs`、`Views/Windows/InventoryListWindow.xaml(.cs)`；修改 `Views/Pages/RealtimeTriggerView.xaml(.cs)`（物品识别卡片与展开面板）、`core/Automation/RealtimeTaskCoordinator.cs`、`RealtimeTaskSettings.cs`（`ItemRecognition = "item_recognition"`）、`core/Platform/AppPaths.cs`（`InventoryRecognitionFile` / `InventoryLedgerFile`）、`core/HudManager.cs`、`App.xaml.cs`。
- 验证：Release 构建 0 警告 0 错误；与 Python 原型真实截图逐格对照一致（7 张储物箱 252 格 + 1 张背包 36 格，状态 / 数量 / 规范名一致，仅别名顺序等良性差异）；图集加载约 1.1s，背包扫描约 0.9s，储物箱扫描约 1.0s。提交 `f603b68`。
- 回滚：`git revert f603b68` 并还原本节。

### 2026-12-16 阶段 5：账号 HUD 精简为只读列表 + 切换按钮

- 动机：HUD 内的账号编辑 / 删除 / 添加、右键菜单与内部弹窗与主窗口「账号管理」页完全重复，还会让 HUD 激活抢走游戏前台；按用户确认改为**完全只读**——每行只留一个常驻「切换账号」按钮，编辑类操作全部收敛到账号管理页。
- `Views/Hud/AccountHudView.xaml`：移除行内「修改 / 删除」按钮、底部「添加新账号」、右键菜单、编辑弹窗与确认遮罩；条目只保留备注名 / 账号与常驻切换按钮；面板高度不再为添加按钮预留空间。
- `Views/Hud/AccountHudView.xaml.cs`：删除拖拽排序（幻影、占位、保存顺序）、右键菜单、编辑 / 添加 / 删除、确认框与弹窗定位、PasswordBox 同步；保留按钮锚点布局、拉窗帘动画、Esc / 点外部收起、切号后把焦点还给游戏。账号变更仍由 `AccountStore.Changed` 自动刷新列表。
- `ViewModels/HudViewModel.cs`：只保留只读列表、选中项、切号与结果提示；删除编辑弹窗状态、`BeginEdit` / `AddNew` / `SaveEdit` / `ResetPassword` / `DeleteAccount` 命令、确认框事件与拖拽排序方法。
- `core/HudManager.cs`：`HideHud` 不再强制关闭编辑弹窗。
- `Views/Styles/Hud/HudTheme.xaml`、`HudTokens.xaml`：删除 `HudAccountEditButton` / `HudAccountDeleteButton` / `HudAccountAddButton` 样式与对应色值、拖动幻影色值；`HudAccountActionButton` 只服务切换按钮。
- 验证：`dotnet build NG_bear.csproj -c Debug` 0 警告 0 错误；`scripts/run-tests.ps1` 195 / 195 通过。HUD 展开观感、切换按钮点击与切号后自动收起需实机确认。
- 回滚：还原 `Views/Hud/AccountHudView.xaml(.cs)`、`ViewModels/HudViewModel.cs`、`core/HudManager.cs`、`Views/Styles/Hud/HudTheme.xaml`、`Views/Styles/Hud/HudTokens.xaml` 并还原本节。

### 2026-12-16 阶段 4：实时触发钓鱼时序参数模型

- 动机：半自动钓鱼的上钩 / 收杆超时一直写死在 `FishingController` 里，实时触发页只有开关、无法调整；需要一份可持久化、可复用的参数模型，同时不影响独立任务页卡片里的参数。
- 新增 `core/Fishing/FishingOptions.cs`：record，含 `BiteTimeoutMs`（默认 30s）/ `ReelTimeoutMs`（默认 20s）、3~300s 范围常量与 `Normalized()` 夹取。
- `core/Fishing/FishingController.cs`：`Start` 改为接收 `FishingOptions?`（不传用默认值），移除散落的 `BiteTimeoutMs` / `ReelTimeoutMs` 常量；新增 `ApplyOptions` 供运行中即时更新（两个超时字段改为 volatile，后台循环下一轮即可读到，不打断当前一轮）。
- 新增 `core/Automation/RealtimeFishingOptions.cs`：半自动参数存储，路径 `config\semi_auto_fishing.json`；读取时夹取，损坏文件隔离为 `.corrupt-*` 并回退默认，保存失败回滚内存值并记错误日志。
- `core/Automation/RealtimeTaskCoordinator.cs`：注入参数存储，启动半自动时带上 `Current`；新增 `GetSemiAutoOptions` / `TrySaveSemiAutoOptions`——保存成功后若半自动正在运行直接 `ApplyOptions`，不重启任务。
- `Views/Pages/RealtimeTriggerView.xaml(.cs)`：卡片头可点击展开参数区（箭头旋转，与独立任务页一致），新增「上钩超时 / 收杆超时」两个 `NumberSpinner`（3~300 秒）；修改立即保存并回填，保存失败回滚并弹提示。
- `Views/Controls/NumberSpinner.xaml.cs`：新增 `ValueChanged` 事件（值没变不触发；程序回填也会触发，调用方自己屏蔽）。
- `core/Platform/AppPaths.cs`：新增 `SemiAutoFishingFile`；`App.xaml.cs` 注册新存储并传入协调器。
- `Views/Pages/IndependentTaskView.xaml.cs`：保持自己卡片里的数量与超时，改为用 `FishingOptions` 传入 `Start`，与半自动参数互不影响。
- 测试：新增 `tests/NG_bear.Tests/FishingOptionsTests.cs` 7 例（默认值、范围夹取、跨实例持久化、写入前规范化、损坏文件回退、保存失败回滚）。
- 验证：`dotnet build NG_bear.csproj -c Debug` 0 警告 0 错误；`scripts/run-tests.ps1` 195 / 195 通过（新增 7 例）。参数区展开观感、微调后立即写盘与运行中即时生效需实机确认。
- 回滚：还原 `FishingController.cs`、`RealtimeTaskCoordinator.cs`、`RealtimeTriggerView.xaml(.cs)`、`NumberSpinner.xaml.cs`、`AppPaths.cs`、`App.xaml.cs`、`IndependentTaskView.xaml.cs` 与 README / 两份 docs 的配置表；删除 `FishingOptions.cs`、`RealtimeFishingOptions.cs`、`FishingOptionsTests.cs` 并还原本节。

### 2026-12-16 阶段 3：独立任务目标窗口选择 + 多开控制台显隐

- 动机：独立任务启动时没有「回到游戏」的动作，多开时也不知道要操作哪个窗口；多开控制台（卡片 + F9）在单窗口 / 无窗口时也一直占着启动页，需要改为默认隐藏、只在多开时出现。
- `core/Window/GameWindowSelector.cs`：新增两个纯函数——`RequiresChoice(windowCount)`（多开才需要用户选择窗口，单开直接用）与 `PickDefaultIndex(windows, preferred)`（选择框默认选中当前前台实例，否则第一个；空列表 -1）。
- 新增 `Views/Dialogs/GameWindowPickerWindow.xaml(.cs)`：多开启动任务前的窗口选择框，逐行显示窗口标题、句柄、序号与是否前台，默认选中当前前台实例，确认按钮文案为「在选中窗口启动」；标题为空时退化为句柄显示。
- `Views/Pages/IndependentTaskView.xaml(.cs)`：构造函数新增 `IWindowManager` / `GameInstanceManager`；点「启动任务」先 `ResolveTargetWindow()`——无窗口弹提示、单窗口直接用、多窗口弹选择框（取消则不启动）；任务真正启动成功后 `Activate` 选中窗口回到游戏，并 `SetActiveInstance` 让 HUD 跟随、取帧与键鼠输入落在同一个窗口。卡片说明文案同步为「多开会先选窗口、启动后切回游戏」。
- `Views/Windows/MainWindow.xaml`：多开控制台卡片命名 `ConsoleCard`，默认 `Visibility="Collapsed"`。
- `Views/Windows/MainWindow.xaml.cs`：`UpdateInstanceHeader` 内改为按实例数调用 `SyncConsoleAvailability`——首次达到 2 个及以上窗口时显示卡片并自动开始 5fps 预览；回落到单窗口 / 无窗口时隐藏卡片并停止抓帧；只在可用状态变化时执行，新增窗口不会把用户手动关掉的预览重新打开。F9 的 `canHandle` 收紧为 `_isRunning && _consoleAvailable`，`ToggleConsole` 增加多开守卫，并把「主窗口带回前台」固定为每次 F9 的第一步（自动预览后按 F9 也能立刻看到控制台）；`ShowIndependentTasks` 传入新依赖。
- 测试：`tests/NG_bear.Tests/GameWindowSelectorTests.cs` 新增 4 例（是否需要选择窗口、默认选中前台实例、前台实例不在列表时退回第一个、空列表 -1）。
- 验证：`dotnet build NG_bear.csproj -c Debug` 0 警告 0 错误；`scripts/run-tests.ps1` 188 / 188 通过（新增 4 例）。多开选择框观感、启动后是否顺利切回游戏、控制台自动出现 / 收回与预览抓帧需实机确认。
- 回滚：还原 `core/Window/GameWindowSelector.cs`、`Views/Pages/IndependentTaskView.xaml(.cs)`、`Views/Windows/MainWindow.xaml(.cs)`、`tests/NG_bear.Tests/GameWindowSelectorTests.cs`，删除 `Views/Dialogs/GameWindowPickerWindow.xaml(.cs)` 并还原本节。

### 2026-12-16 阶段 2：插件清单化与每插件独立开关

- 动机：取消插件页总开关，改为每个插件独立启停；插件目录允许同时安装多个兼容插件。
- `core/Plugins/PluginHost.cs`：不再只返回第一个 `IInputCompatPlugin`，改为扫描「程序目录\plugins」与 `%AppData%\NG_bear\plugins` 并加载全部实现；同名 DLL 以程序目录优先、只加载一次；新增 `LoadedPlugin`（路径 / 文件名 / 实例 / 显示名 / 描述）、`SearchDirectories`、`HasPluginDirectory`，类型加载失败时跳过坏类型继续识别。
- 新增 `core/Plugins/PluginStateStore.cs`：按插件 DLL 文件名把开关存到 `config\plugin_states.json`；写盘失败回滚内存值并记错误日志，损坏文件隔离为 `.corrupt-*`；旧版 `plugin_enabled.txt` 只作为默认值来源（`0` → 全部默认关闭）。
- `core/Plugins/InputCompatService.cs`：移除 `UserEnabled` 总开关，改为 `IsEnabled(fileName)` / `TrySetEnabled(fileName, enabled)`；启动辅助时逐个注入已启用插件，停止辅助时逐个关闭；新增 `Changed` 事件与每插件状态文案，供插件页刷新。
- `Views/Pages/PluginManagerView.xaml(.cs)`：布局改为「页面标题 + 表格卡片（插件 / 文件 / 状态 / 启用）+ 底部风险提示」；每行行尾一个独立 `ToggleSwitch`，未加载的 DLL 显示为不可操作行；移除顶部总开关、总状态文本与旧的插件卡片列表。
- `Views/Windows/MainWindow.xaml.cs`：插件导航改为按 `PluginHost.HasPluginDirectory` 显示。
- `core/Platform/AppPaths.cs`：新增 `PluginStatesFile`；`PluginEnabledFile` 保留为旧版迁移来源。
- 文档：README / 开发交接文档 / 本文件第 7 节配置表同步拆分 `plugin_states.json` 与旧版 `plugin_enabled.txt`；`docs/主窗口UI设计语言与组件规范.md` 的插件页布局同步为表格卡片。
- 验证：`dotnet build tests/NG_bear.Tests/NG_bear.Tests.csproj` 0 警告 0 错误；`scripts/run-tests.ps1` 184 / 184 通过（新增 4 个插件开关用例）。插件页表格观感、行内开关与多插件注入需实机目视确认。
- 回滚：还原 `core/Plugins/PluginHost.cs`、`core/Plugins/InputCompatService.cs`、`Views/Pages/PluginManagerView.xaml(.cs)`、`App.xaml.cs`、`core/Platform/AppPaths.cs`、`Views/Windows/MainWindow.xaml.cs`、README 与三份 docs；删除 `core/Plugins/PluginStateStore.cs`、`tests/NG_bear.Tests/PluginStateStoreTests.cs` 并还原本节。

### 2026-12-16 标点页交互修正：顶部编辑 / 文件夹选中删除 / 占位拖动 / 滚动与倍率浮层

- 动机：按实机反馈修正阶段 1 的五处交互问题：文件夹删不掉、行内按钮变来变去、列表滚动太快、倍率浮层太小且只在滚轮后闪一下、拖动只有插入线看不清落点。
- 顶部工具栏：`WaypointManagerView.xaml` 在「删除选中」左侧新增「编辑选中」（`Edit24`、`OnEditSelectedClick`）；单选标点打开编辑窗、多选标点批量修改、单选文件夹改名、混选或空选弹提示。
- 行内按钮：删除行尾标点「编辑」按钮与文件夹悬停「改名 / 删除」，行模板列数 6 → 4；列表提示文案同步改为「顶部编辑 / 删除作用于选中项」。
- 文件夹删除：文件夹行改为可选中——普通点击展开 / 收起并收敛为单选，Ctrl 切换多选；顶部「删除选中」统一处理标点与文件夹，文件夹确认后直接删（子标点回根目录、不提供撤回），标点仍走 5 秒撤回条；混选时先确认文件夹，取消则整批不动。`Refresh` 会按 Id 恢复选区，展开 / 收起后仍保持选中。
- 拖动：删除 `Views/Controls/InsertionAdorner.cs`；新增 `Views/Controls/DragGhostAdorner.cs`（行截图缩略图）。`BeginDrag` 把被拖行从 `ItemsSource` 换成「去掉被拖行 + 同高占位块」的 `ObservableCollection`，缩略图跟随鼠标且 X / Y 都夹在列表内；`UpdatePlaceholder` 只按鼠标 Y 相对各行的上下半区移动占位块；落点即占位块位置，取消或拖到列表外由 `EndDrag` 还原。`WaypointRow` 新增 `IsPlaceholder` / `PlaceholderHeight` / `ShowDragGrip` 与 `CreatePlaceholder`。
- 滚动：`SmoothScrollBehavior` 每格滚轮改为按 `SystemParameters.WheelScrollLines` 换算像素（-1 视为整页滚动），插值系数 0.35 → 0.2，并增加 1500px/s 的单帧位移上限，滚轮连击不再把列表甩到底。
- 地图倍率浮层：`WaypointMapControl.xaml` 字号 12 → 14 且加粗、内边距加大；`.cs` 改为鼠标停留 220ms 显示、鼠标离开隐藏，滚轮缩放立即显示，去掉原 700ms 自动隐藏计时。
- 验证：`dotnet build tests/NG_bear.Tests/NG_bear.Tests.csproj` 0 警告 0 错误（顶层构建时 `bin/x64/Debug` 的 `NG_bear.exe` 正被运行实例占用，关闭程序后需复跑一次 `dotnet build`）；`scripts/run-tests.ps1` 180 / 180 通过。占位拖动手感、缩略图跟手、滚动速度与倍率浮层需实机目视确认。
- 回滚：恢复 `Views/Controls/InsertionAdorner.cs`，删除 `Views/Controls/DragGhostAdorner.cs`，并 `git checkout -- Views/Pages/WaypointManagerView.xaml Views/Pages/WaypointManagerView.xaml.cs Views/Controls/WaypointMapControl.xaml Views/Controls/WaypointMapControl.xaml.cs Views/Controls/SmoothScrollBehavior.cs`。

### 2026-12-16 标点页交互第一阶段（方案 C · 阶段 1）

- 动机：落实「方案 C（会话化/模型化）」的第一阶段，先解决标点页四个实际问题：文件夹删不掉、查看时被误拖、拖动看不到落点、地图缩放无反馈。
- 新增 `Views/Pages/WaypointDragPlanner.cs`：把「插入位置 → 插到哪个标点前 / 归哪个文件夹 / 是否放进文件夹」抽成纯函数；新增 5 个单测覆盖文件夹内插入、末尾追加、文件夹行、空列表。
- 新增 `Views/Controls/InsertionAdorner.cs`：拖动时在两行之间画 2px 强调色插入线，`WaypointManagerView` 用 `AdornerDecorator` 提供装饰层。
- `WaypointManagerView.xaml`：行模板新增行首 `⋮⋮` 拖动把手（文件夹行不显示）、文件夹行悬停显示「改名 / 删除」；`WaypointManagerView.xaml.cs` 改为只有按住把手才启动拖动，落点交给 `WaypointDragPlanner`，拖到文件夹行统一按「放进文件夹」处理。
- 文件夹删除：确认框后调用已有 `DeleteFolder`（子标点回根目录）；按用户确认**不提供撤回**，避免出现「有撤回按钮但撤不回来」的假入口。
- `WaypointMapControl.xaml(.cs)`：左上角新增缩放倍率胶囊（`×1.25`），滚轮缩放时显示、停手 700ms 自动隐藏；新增 `ZoomChanged` 事件供后续 HUD 复用。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 180 / 180 通过（新增 5 个拖动落点用例）。拖动、插入线、倍率浮层的实际观感需实机目视确认。
- 回滚：删除 `WaypointDragPlanner.cs`、`InsertionAdorner.cs`、`tests/NG_bear.Tests/WaypointDragPlannerTests.cs`，并还原 `WaypointManagerView.xaml(.cs)`、`WaypointMapControl.xaml(.cs)`。
- 计划：`docs/plans/2026-12-16-标点页交互重构-阶段1.md`。

### 2026-12-16 标点页世界下拉改为等分网格弹层、新增布局术语表

- 动机：世界下拉原来是单列竖排 + 滚动，12 个世界要滚动才能看全；改为展开后每个世界一个独立方框、一屏全部预览。
- 新增 `AppComboBoxTileGrid`（`Views/Styles/App/Controls.xaml`）：基于 `AppComboBox`，弹层改用 `UniformGrid Columns="4"`，每项一个独立方框（细描边 + 淡底，悬停提亮，选中强调色描边 + 淡强调底）；弹层不再套 `ScrollViewer`，宽度由内容决定（不跟随输入框拉满）。
- `Views/Styles/App/DesignTokens.xaml` 新增 `AppComboTileWidth`（112）、`AppComboTileHeight`（34）、`AppComboTileMargin`、`AppComboTilePanelPadding`。
- `Views/Pages/WaypointManagerView.xaml`：世界下拉 `WorldNameCombo` 样式由 `AppComboBox` 换成 `AppComboBoxTileGrid`；编号下拉、编辑弹窗与其他页面不动。
- 新增 `docs/布局与样式术语表.md`：列出项目实际用过的容器与组合模式（Grid / StackPanel / WrapPanel / UniformGrid / Canvas / Viewbox / 卡片式列表 / 磁贴下拉 / Toast 等）、尺寸策略术语，以及可直接照抄的需求说法。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 175 / 175 通过；临时 WPF 探针实测弹层 490×136、无 `ScrollViewer`、12 项按 4×3 排列、每项 112×34（探针已删除）。
- 回滚：`git checkout -- Views/Styles/App/Controls.xaml Views/Styles/App/DesignTokens.xaml Views/Pages/WaypointManagerView.xaml`，删除 `docs/布局与样式术语表.md` 并还原本节即可。

### 2026-12-06 标点右键菜单移除、导航顺序与 README 重修

- 地图标点：移除整个列表右键菜单（删除标点、重命名文件夹、删除文件夹）及右键选中逻辑；保留行尾「编辑」、拖动排序、Ctrl / Shift 多选与顶部批量删除。删除 `_contextRow`、三个菜单处理方法和右键预览处理，并移除过期截图 `13-context-menu.png`。
- 导航：顺序调整为 启动 → 实时触发 → 独立任务 → 地图标点 → 账号管理 → 快捷键；插件按条件显示，设置仍在底部。
- README：整体重修，更新账号 / 标点当前交互、界面规范入口、构建命令与文档索引；扩展规则新增第 1 条「大规模改动前先做一次本地 git commit 检查点（不要求推送）」。
- 设计文档：更新截图库为 20 张，明确标点列表不提供右键菜单。
- 验证：构建 0 警告 0 错误；单元测试 171/171 通过；UIA 验证导航顺序为「启动 > 实时触发 > 独立任务 > 地图标点 > 账号管理 > 快捷键 > 插件 > 设置」，右键标点行菜单项数量为 0；刷新 `01-main-window.png`。
- 回滚：恢复 `Views/Pages/WaypointManagerView.xaml(.cs)`、`Views/Windows/MainWindow.xaml`、`README.md`、两份 docs 与截图即可。

### 2026-12-06 滚动流畅度与列表编辑交互修复

- 滚动：`SmoothScrollBehavior` 移除 16.7ms 帧间隔硬限制，改为每个合成帧都推进，并按真实帧间隔做指数插值；60 / 120 / 144Hz 下手感一致，不再人为限帧。滚轮累积、拖动中断、嵌套滚动逻辑不变。
- 下拉框：`AppComboBox` 模板中的 `ToggleButton` 在 WPF-UI 隐式样式下未拉伸（实测 0×0），鼠标点击落到外层 Border，导致下拉框无法展开；为 ToggleButton 显式设置 `HorizontalAlignment` / `VerticalAlignment=Stretch` 修复。已用真实鼠标点击验证地图标点页世界筛选可展开并正常选中。
- 地图标点：移除右键「编辑标点」菜单项；列表行选中后在行尾显示「编辑」按钮，单选进入标点编辑窗、多选进入批量修改；右键保留删除标点与文件夹重命名 / 删除。点击按钮前会清理上一次行点击留下的拖动候选，避免按住按钮时误启动拖拽吞掉 Click；列表提示文案同步更新。
- 账号管理：取消双击账号 / 备注进入编辑；操作列「切换」改为「编辑」，点击进入原有行内编辑流程（保存 / 取消 / 清空密码逻辑不变）。页面不再提供账号切换入口，多开启动与 HUD 填表不受影响。
- 验证：构建 0 警告 0 错误；单元测试 171/171 通过；真实鼠标点击验证世界名 / 编号下拉框均能展开、账号行尾「编辑」进入内联编辑且双击不再触发、标点行尾「编辑」打开编辑弹窗、右键菜单仅剩删除项；刷新 `09-account-manager.png`、`11-waypoint-manager.png`、`13-context-menu.png`。
- 回滚：从 git 恢复 `Views/Controls/SmoothScrollBehavior.cs`、`Views/Styles/App/Controls.xaml`、`Views/Pages/WaypointManagerView.xaml(.cs)`、`Views/Pages/AccountManagerView.xaml(.cs)`、`ViewModels/AccountManagerViewModel.cs` 与三张截图即可。

### 2026-12-06 主窗口 UI 设计语言与组件规范落地

- 目标：执行 `AITask/主窗口 UI 设计语言与组件规范.md`，把主窗口与正式页面从「页面各自写样式」收敛为统一 Token + 组件库；HUD / Overlay / 日志 / 地图 / 雷达严格不动。
- `DesignTokens.xaml` v2.0：颜色改为 `Color` → `SolidColorBrush` 单源，补齐语义色、状态色、选中/边框/横幅/地图色；新增 11 级字体层级、2–32 间距、控件/图标/表格/横幅/预览/弹窗尺寸、4/6/8/10/7/12/1.5 圆角与 1/1.5 描边、5 档弹窗宽度、表格列宽 `GridLength`；旧 Brush 键保留为别名。
- `Controls.xaml`：新增 Display/Subtitle/BodySmall/Label/Mono/EmptyState 文本样式、焦点框，Primary/Secondary/Danger/Subtle/Text/Icon/ToolbarIcon 按钮变体；完整 `AppComboBox`（外框 + 透明 ToggleButton + Popup 阴影）、`AppCheckBox`、`AppContextMenu` 模板。
- `Components.xaml`：新增 `AppTableHeaderBorder` / `AppTableGroupBorder` / `AppTableRowBorder`、语义徽标、空状态；卡片/标签/开关/表格复选框全部 Token 化；为 `ui:TextBox` / `ui:PasswordBox` / `ui:NumberBox` / `ui:Button` 增加隐式几何与字体统一。
- 页面与弹窗：主窗口标题栏、导航、横幅、启动卡片、多开预览全部 Token 化；账号、快捷键、设置、实时触发、独立任务、插件、地图标点补页面标题与描述，表格改用统一表头/行样式，输入与按钮统一 32/34 高，空状态统一；8 个弹窗统一字体 14、宽度等级、内边距与按钮区；标点页右键菜单改为深色 `ui:MenuItem` + 图标，图标按钮补 `AutomationProperties.Name`。
- 组件参考库：`StyleCatalogView` 扩展为 13 个分区（颜色、字体、间距/圆角、按钮、输入、选择、徽标、卡片/列表、表格、折叠、弹窗、菜单、HUD 原样保留）。
- 截图：`docs/ui-reference/` 21 张实际渲染截图；新增 `20-min-size-account.png`、`21-min-size-hotkey.png`（860×540 最小窗口回归，确认无裁切/溢出）；清理 4 张命名重复的旧截图。
- 文档：新增 `docs/主窗口UI设计语言与组件规范.md`（15 节 + 附录），含证据标记 [B]/[W]/[N]/[T]、BGI↔NG_bear 映射表、验收清单与 AI IDE 执行顺序；浅色主题仅保留映射规则，标记为未实现。
- 验证：`dotnet build NG_bear.csproj -p:Platform=x64` 0 警告 / 0 错误；`dotnet test` 171/171 通过；默认与最小窗口截图逐张目视检查通过。
- 回滚：从 git 恢复 `Views/Styles/App/*.xaml`、`Views/Windows/MainWindow.xaml`、`Views/Pages/*.xaml`、`Views/Dialogs/*.xaml`、`Views/Controls/*.xaml`、`Views/Dev/StyleCatalogView.xaml` 与两份文档、截图目录即可。

### 2026-12-06 主窗口动效复刻（规格书前六阶段）

- 新增 `Views/Controls/Motion.cs`：窗口淡入、页面淡入上移、折叠面板高度动画、折叠箭头旋转、对话框回弹、按钮悬停/按下缩放、开关滑块与轨道颜色动画、可见性分组淡入；重复触发时都从当前视觉状态继续。
- 新增 `Views/Controls/NavSelectionIndicator.cs`：导航选中指示条改为独立覆盖层，隐藏 WPF-UI 原生 `ActiveRectangle`；同层切换按 280ms / 52% 关键帧做纵向拉伸再收回，跨层切换用 BackEase 0.12 直接移动，并在导航栏宽度变化后重新对齐。
- 新增 `Views/Controls/SmoothScrollBehavior.cs`：鼠标滚轮改为目标位置 + 每帧 0.35 插值逼近（约 60 FPS），滚动条拖动时可立即中断；与 `ScrollBarAutoHide` 共用视觉树遍历。
- 主窗口：根布局启动淡入；八处页面切换统一走 `PresentPage`，支持页面淡入且重复点击不重复播放；启动卡片与独立任务卡片改为高度动画 + 箭头旋转；导航指示条随窗口尺寸变化重排。
- 样式：`AppSwitchCheckBox` 模板改为可动画结构；快捷键分组展开与底部提示条增加淡入；快捷键分组整行标题关闭按钮缩放反馈；按验收意见移除卡片悬停抬升、列表项悬停位移与列表进入动画。
- 账号与界面清理：删除按钮固定显示「删除选中」，仅选中账号时可用；移除导航栏设置项上方的分隔线；主窗口文本输入框关闭清除按钮并居中显示。
- 修复「测试图像捕获」：窗口枚举移到后台线程；单帧测试改用独立捕获实例，避免与实时识别争用缓存锁；增加 8 秒超时。定位并修复选择窗口列表在 `ControlTemplate` 内引用 `TranslateTransform` 名称导致的未处理异常闪退。
- 验证：构建 0 警告 0 错误；真机截图确认导航指示条显示与同层切换、启动卡片展开中间帧、页面切换、账号页删除按钮与设置分隔线；自动化走通「选择捕获窗口 → 开始捕获 → 捕获结果」流程。单元测试全量通过。
- 未覆盖（规格书后续项）：导航栏整体展开/收起宽度动画、输入框聚焦过渡、下拉框弹出动画、Tooltip / Snackbar、列表删除与排序过渡、对话框关闭动画、触控板惯性。

### 2026-12-04 安装程序切换为 MicaSetup

- 移除 Inno Setup 方案：删除 `installer/NG_bear.iss`、`installer/ChineseSimplified.isl` 与两张向导占位图，安装包不再依赖本机 Inno。
- 新增 `installer/mica/MicaTools.proj`（仅用于还原 MicaSetup.Tools 2.6.1）与 `installer/mica/micasetup.template.json`：应用名 / KeyName 为 NG_bear、ExeName 为 NG_bear.exe、当前用户安装（无 UAC）、默认 `%LOCALAPPDATA%\Programs\NG_bear`、创建开始菜单与可选桌面快捷方式、安装/卸载前关闭运行中的 NG_bear、右侧主图标沿用 `installer_icon.ico`。
- `scripts/publish-release.ps1` 第 11 步改为 MicaSetup 流程：`dotnet restore` 还原工具 → 用内置 7z 将发布目录归档为 NG_bear.7z（lzma2/BCJ2）→ 生成带版本号的 `micasetup.json` → 调用 `makemica.exe` 编译安装程序 → 移动到 `artifacts/release/NG_bear_Setup_v版本_x64.exe`，成功后清理 staging。
- 构建机要求：Visual Studio 2022+ / Build Tools 的 MSBuild、.NET Framework 4.7.2 目标包；首次构建需联网还原 NuGet 包。安装程序界面语言随系统，中文系统显示简体中文。
- 验证：完整脚本跑通，单元测试 164/164，MicaSetup 安装包生成成功（约 147 MB）。
- 回滚：从 git 恢复 `installer/NG_bear.iss` 等文件，并把发布脚本第 11 步换回 ISCC 编译。

### 2026-12-03 安装包实机打包（v0.1.0）

- 安装脚本修复：Inno Setup 6.7.4 不支持 `SetupWindowTitle` 指令，改为在 `InitializeWizard` 中设置 `WizardForm.Caption`。
- 中文语言文件随仓库提供：新增 `installer/ChineseSimplified.isl`（Inno Setup 6.5+ 官方简体中文消息文件），`[Languages]` 改为引用脚本同目录文件，避免依赖本机 `compiler:Languages` 是否存在。
- 按 `scripts/publish-release.ps1` 完成 Release 构建 → 164/164 测试通过 → win-x64 Self-contained 发布（565 个文件，586 MB）→ Assets/原生 DLL/版本/x64 校验通过 → Inno 安装包编译成功。
- 产物：`artifacts/release/NG_bear_Setup_v0.1.0_x64.exe`（154.7 MB）。
- 回滚：恢复 `.iss` 中的 SetupWindowTitle 写法并移除 `installer/ChineseSimplified.isl` 即可（当前 Inno 版本下会编译失败）。

### 2026-12-03 实时开关 / 导航顺序 / 独立任务卡片交互

- 实时触发的 ToggleSwitch 换成自定义药丸开关 `AppSwitchCheckBox`（42×24，蓝色轨道 + 圆形滑块），改用 Click 驱动：打开即启动半自动、关闭立即停止，不再被状态回调强制回弹；控制器自行失败 / 完成时才自动关闭。全自动运行中打开会先停自动再切半自动。
- 修复新增导航项选中样式：`SetActiveNav` 补上 NavRealtime / NavTasks / NavHotkeys 的 IsActive 设置。
- 导航顺序调整：启动 → 实时触发 → 独立任务 → 地图标点 → 快捷键 → 账号管理 → 插件 → 设置。
- 独立任务卡片展开改为与启动页启动卡片一致：整行卡片头可点击，右侧箭头随展开切换 Up/Down，展开区使用分隔线 + 左侧标题/说明 + 右侧微调框，右边距 40 对齐启动按钮；副标题改为简洁启动教程（先启动辅助，再点启动任务；展开可设置数量与超时）。启动失败时弹出自定义警告对话框说明原因。
- 文件：`Views/Styles/App/Components.xaml`、`Views/Pages/RealtimeTriggerView.xaml(.cs)`、`Views/Pages/IndependentTaskView.xaml(.cs)`、`Views/Windows/MainWindow.xaml(.cs)`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。开关手感、导航高亮与卡片展开需重启应用验收。
- 回滚：恢复 ToggleSwitch 与旧卡片布局、导航顺序即可。

### 2026-12-03 交互组件样式统一 + 快捷键页 BGI 布局

- 数字微调框重做（`Views/Controls/NumberSpinner.xaml`）：一个整体圆角输入容器，左侧数字居中，右侧并排的上下箭头（RepeatButton，长按连续调整），样式对齐参考图；独立任务页移除输入框后的「秒」文字。
- 启动卡片展开区：截图模式下拉框去掉固定 150 宽度，改为跟随文本自适应（右对齐、最小 130）；截图间隔输入框移除后方「毫秒」文字并保持文字居中。
- 设置页提示时长输入框同步移除后方「秒」文字并保持居中，输入框样式全局一致。
- 快捷键页完全改为 BGI 风格表格：顶部说明文字、`功能 / 快捷键类型 / 配置快捷键` 表头、可折叠分组（系统控制 / 实时任务）、隔行底色；快捷键类型显示为「全局热键」标签，配置框显示 `< F9 >` 形式，点击进入录入（边框高亮），按组合键立即生效，Esc 取消；分组折叠时箭头旋转。
- 文件：`Views/Controls/NumberSpinner.xaml`、`Views/Pages/IndependentTaskView.xaml`、`Views/Pages/HotkeySettingsView.xaml(.cs)`、`Views/Windows/MainWindow.xaml`、`Views/Pages/SettingsView.xaml`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。微调框、启动卡片对齐与快捷键表格需重启应用实机验收。
- 回滚：恢复 NumberSpinner 旧模板、快捷键页旧列表布局及各处固定宽度 / 后缀文字即可。

### 2026-12-03 触发页 / 启动卡片 / 权限与安装程序调整

- 实时触发页去掉卡片底部提示横条，状态并入副标题；开关不再禁用，全自动任务运行时打开开关会先停止自动任务再切到半自动（自由切换）。
- 独立任务页去掉底部提示横条；三个参数输入框改为右侧带上下箭头的数字微调控件，新增 `Views/Controls/NumberSpinner.xaml(.cs)`（支持输入、回车、失焦校正、长按连续调整）。
- 启动卡片展开区右侧控件（截图模式、截图间隔、图像捕获按钮）右边距 16 → 40，与卡片头的「启动」按钮右边缘对齐。
- 启动卡片按钮文案：「挂载辅助」→「启动」，「停止辅助」→「停止」，相关提示文案同步修改。
- 权限：`app.manifest` 由 `requireAdministrator` 改为 `asInvoker`，默认普通权限启动；仅使用插件时由既有检测逻辑提示以管理员身份重启。启动日志改为普通权限说明（Info）。
- 安装程序：向导改为简体中文（`ChineseSimplified.isl`），窗口标题、欢迎页 / 完成页文案与微软雅黑字体适配程序风格；卸载显示名改为 NG_bear；README 同步普通权限与标点数据位置说明。
- 文件：`Views/Pages/RealtimeTriggerView.xaml(.cs)`、`Views/Pages/IndependentTaskView.xaml(.cs)`、`Views/Controls/NumberSpinner.xaml(.cs)`（新增）、`Views/Windows/MainWindow.xaml(.cs)`、`Views/Pages/SettingsView.xaml.cs`、`app.manifest`、`NG_bear.csproj`、`App.xaml.cs`、`installer/NG_bear.iss`、`installer/README.txt`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。界面、普通权限启动与安装向导需实机验收（安装包需 Inno Setup 6 + 中文语言文件）。
- 回滚：恢复 manifest 为 requireAdministrator、卡片原布局与按钮文案，安装脚本恢复英文语言与旧文案即可。

### 2026-12-03 新增实时触发 / 独立任务 / 快捷键三个页面

- 导航栏新增三项：实时触发（Flash24）、独立任务（Timer24）、快捷键（Keyboard24），页面按需创建。
- 实时触发页：半自动钓鱼开关，直接复用 `FishingController` 手动模式（玩家抛竿、程序识别上钩并收杆），开关常驻；全自动任务运行中时禁止打开，并提示去「独立任务」停止。
- 独立任务页：全自动钓鱼启动 / 停止按钮，卡片参数区可展开：钓鱼数量、上钩超时（秒，±1 微调）、钓鱼超时（秒，±1 微调）；启动时校验并夹取范围（数量 1–999，超时 3–300 秒），状态实时显示。
- `FishingController.Start` 新增 `biteTimeoutMs` / `reelTimeoutMs` 可选参数（默认 30s / 20s，内部夹取 3–300s），原 HUD 控制台调用保持兼容。
- 新增 `core/Platform/HotkeySettings.cs`：五个已有热键的默认值、用户修改、JSON 持久化（`%AppData%\NG_bear\hotkeys.json`）与变更通知；`VirtualKeys` 补充 F12 / LWin / RWin。
- 快捷键页：列出主控台、HUD 控制台、标点 HUD、停止任务、样式目录五项，点击按键框按下新组合即生效；录入时抑制旧热键误触发。
- 主窗口、HUD 控制台、标点 HUD 改为从 `HotkeySettings` 注册热键并监听变更即时重新注册；标题栏 / 首页横幅 / 多开标题 / 标点 HUD 标题中的热键提示同步更新。HUD 控制台键盘钩子的热键判断与抑制也改为读取当前配置。
- 文件：`Views/Pages/RealtimeTriggerView.xaml(.cs)`、`Views/Pages/IndependentTaskView.xaml(.cs)`、`Views/Pages/HotkeySettingsView.xaml(.cs)`、`core/Platform/HotkeySettings.cs`（新增）、`core/Fishing/FishingController.cs`、`core/Platform/VirtualKeys.cs`、`Views/Windows/MainWindow.xaml(.cs)`、`Views/Windows/HudConsoleWindow.xaml(.cs)`、`Views/Windows/WaypointHudWindow.xaml.cs`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。界面与热键修改需重启应用实机验收。
- 回滚：删除三个页面与 `HotkeySettings`，恢复各窗口写死的热键注册即可。

### 2026-12-03 滚动条、账号编辑、标点数据与自定义对话框

- 主窗口滚动条默认隐藏：新增 `Views/Controls/ScrollBarAutoHide.cs`，鼠标进入滚动区域或发生滚动时显示，停止滚动 1.2 秒后隐藏；窗口加载及每次页面切换时挂载，不替换 WPF-UI 滚动条样式。
- 账号页：移除点击密码栏的操作与说明弹窗；「撤回」按钮改名为「取消」；点击编辑行以外区域直接退出编辑，有未保存修改时弹出「保存 / 取消」对话框（保存则写盘，取消恢复原内容）。
- 标点页默认世界改为「暮色森林」（编号 1）。
- 标点数据迁入项目：`Assets/waypoints.json`、`Assets/waypoint_folders.json`（从 `%AppData%\NG_bear` 复制），csproj 随构建复制到输出目录，`WaypointService` 改为读写输出目录 `Assets/` 下的这份文件；标点路径 `waypoint_paths.json` 仍在 AppData。
- 新增统一自定义对话框 `Views/Dialogs/MessageDialog`（FluentWindow，信息 / 警告图标，确定 / 确认 / 保存三套按钮），替换全项目所有 `MessageBox.Show`（启动、账号、标点、图标导入等）。
- HUD 相关提示不再弹窗：设置页「布局调整」未启动 HUD 时改为页面内警告文字；HUD 运行提示继续走 `NotificationService` 提示条。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。滚动条、编辑交互与对话框需重启应用实机验收。
- 回滚：删除 `ScrollBarAutoHide` / `MessageDialog`，恢复上述文件原逻辑，并将标点路径改回 AppData 即可。

### 2026-12-03 取消主窗口黑白灰限制

- 恢复主窗口彩色配色：DesignTokens 中强调色、选中色、语义色、路线 / 标记点、预览描边、品牌渐变、横幅兜底渐变全部还原为原来的彩色值。
- 移除启动时把 WPF-UI 强调色固定为灰色的 `ApplicationAccentColorManager.Apply` 调用，控件强调色回到系统主题色。
- Emoji 图标渲染不再转灰度；`ImageTone.ToGrayscale` 随之删除（已无调用方）。
- 保留上一轮的「卡片图标无底色」与「图像保留原色」改动不变。
- 文件：`Views/Styles/App/DesignTokens.xaml`、`Views/Assets/WaypointIcons.cs`、`App.xaml.cs`；删除 `Views/Assets/ImageTone.cs`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。效果需重启应用实机验收。
- 回滚：恢复上述文件的灰阶值并重新添加 `ImageTone` 即可。

### 2026-12-03 图像恢复彩色 + 卡片图标去底色

- 图像保留原色：地图底图、首页横幅、多开实时预览恢复彩色；标点图片图标也直接使用原图。删除 `GrayscaleImageConverter`，Emoji 图标仍渲染为灰度位图（图标保持黑白灰）。
- 卡片左侧图标底座 `AppCardIconTile` 去掉背景色、描边与圆角，只保留 36×36 占位对齐；所有使用该样式的卡片（启动、设置、插件、账号、标点页头部）图标不再带底板。
- 清理 DesignTokens 中不再使用的 `AppCardIconBackgroundBrush` / `AppCardIconBorderBrush`。
- 文件：`Views/Assets/MapBackgrounds.cs`、`Views/Assets/WaypointIcons.cs`、`Views/Styles/App/Components.xaml`、`Views/Styles/App/DesignTokens.xaml`、`Views/Windows/MainWindow.xaml(.cs)`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。效果需重启应用实机验收。
- 回滚：恢复上述文件的灰度转换与图标底座样式即可。

### 2026-12-03 标点页细节修复 + 主窗口灰度主题

- 标点页右上角按钮设置 `Padding="0"`，修复 WPF-UI 按钮默认内边距把 32×32 图标按钮内容压扁的问题；头部新增「删除选中」按钮，支持批量删除并一次撤回。
- 左侧列表标点图标移除圆形底板；文件夹改用 Segoe Fluent Icons 白色文件夹图标（展开 / 收起两态）。
- 地图标记外层固定 60×60（避免描边显隐时布局跳动），选中描边由 70 缩到与标记同尺寸 60、线宽 2.5 → 2。
- 主窗口灰度主题：DesignTokens 中的强调色、选中色、语义色、路线/标记点、徽标与横幅渐变全部改为黑白灰；启动时调用 `ApplicationAccentColorManager.Apply` 把 WPF-UI 强调色固定为灰色。
- 图标与图片灰度化：新增 `ImageTone.ToGrayscale`（保留 Alpha）与 `WaypointIcons.LoadIcon`（图片转灰度、Emoji 渲染成灰度位图），标点列表、地图标记、图标选择器统一使用；地图底图、首页横幅、多开实时预览同步转灰度。HUD 保持原色，不受影响。
- 文件：`Views/Pages/WaypointManagerView.xaml(.cs)`、`Views/Controls/WaypointMapControl.xaml(.cs)`、`Views/Controls/WaypointIconPicker.xaml(.cs)`、`Views/Assets/WaypointIcons.cs`、`Views/Assets/MapBackgrounds.cs`、`Views/Assets/ImageTone.cs`（新增）、`Views/Converters/GrayscaleImageConverter.cs`（新增）、`Views/Styles/App/DesignTokens.xaml`、`Views/Styles/App/Components.xaml`、`Views/Windows/MainWindow.xaml(.cs)`、`App.xaml.cs`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。图标与灰度效果需重启应用实机验收。
- 回滚：还原上述文件，删除新增的 `ImageTone` / `GrayscaleImageConverter` 即可。

### 2026-12-03 标点页地图吃满高度

- 左右布局改为「地图优先」：右侧列改为 Auto，地图宽高都绑定内容区实际高度（`Viewbox` 显式 Width/Height = `WaypointContent.ActualHeight`），保证地图撑满可用高度且始终正方形。
- 剩余宽度全部给左侧列表，窗口缩放时地图随高度等比变化，列表宽度自动伸缩。
- 文件：`Views/Pages/WaypointManagerView.xaml`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。界面效果需重启应用实机验收。
- 回滚：恢复内容区列定义（1.08* / 16 / *）与原来的顶部对齐 Viewbox 即可。

### 2026-12-03 标点页按参考图重排

- 页面结构改为参考图布局：顶部整行「标点列表」标题（右侧添加标点 / 新建文件夹两个图标按钮），其下整行世界筛选（世界名下拉占满剩余宽度 + 90px 世界编号下拉），下方左侧列表、右侧地图。
- 列表从「面板 + 左强调条」改为独立行卡片：新增 `AppListCardItem` 列表项样式（圆角卡片、行间 6px、悬停提亮、选中淡强调色底 + 强调色描边），行内使用 28px 圆形图标底座 + 名称/坐标两行文字，文件夹展开箭头移到右侧。
- 地图移除外层卡片，直接以 Viewbox 等比缩放并顶部对齐，与列表同一起始位置。
- 文件：`Views/Pages/WaypointManagerView.xaml`、`Views/Styles/App/Components.xaml`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。界面效果需重启应用实机验收。
- 回滚：还原上述两个文件即可。

### 2026-12-03 标点页列表移出浮层 + 标点跟随缩放

- 标点页改回常驻两列布局：左侧 260px 列表卡片、10px 间隔、右侧地图卡片，列表不再以浮层覆盖地图；移除悬停长条按钮、浮层渐显渐隐动画与关闭按钮。
- 列表头部改为两行避免控件被挤压：第一行为「标点列表」标题 + 添加标点 / 新建文件夹两个 32×32 按钮，第二行为世界名下拉（占满剩余宽度）+ 世界编号下拉（60px）。
- 地图标点取消反向缩放（移除 `MarkerScale` 与 `SyncMarkerScale`），滚轮放大时标记随地图一起放大；路径线宽仍按倍率反向换算以保持屏幕粗细。
- 移除地图标点下方的名称文字，只保留图标标记；列表选中后的 1.3 倍放大与强调色描边保留。
- 文件：`Views/Pages/WaypointManagerView.xaml(.cs)`、`Views/Controls/WaypointMapControl.xaml(.cs)`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。布局与缩放效果需重启应用实机验收。
- 回滚：还原上述文件，并恢复浮层布局与 `MarkerScale` 反向缩放即可。

### 2026-12-03 复选框修复 + 标点页浮层地图

- 账号表复选框改用自定义模板 `AppTableCheckBox`（固定 20×20，自带描边与勾选态），修复主题复选框在窄列中被裁切、只剩左边框的问题。
- 标点页改为地图全幅显示，左侧标点列表改为覆盖在地图上的浮层，默认收起，不再挤压地图。
- 地图左边缘 30px 悬停区：鼠标进入时 12×88 强调色长条按钮 150ms 渐显，离开 250ms 渐隐；点击按钮列表浮层 180ms 渐显并以 20px 位移滑入，面板右上角 X 收起。
- 列表选中单个标点时，地图对应标记放大到 1.3 倍并显示强调色描边、名称高亮；取消选中、多选或选中文件夹时恢复普通样式。
- 文件：`Views/Styles/App/Components.xaml`、`Views/Pages/AccountManagerView.xaml`、`Views/Controls/WaypointMapControl.xaml(.cs)`、`Views/Pages/WaypointManagerView.xaml(.cs)`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。悬停动画与标记高亮需重启后实机验收。
- 回滚：还原上述文件，并移除 `WaypointMapControl.SelectedWaypointId` 与浮层动画代码即可。

### 2026-12-03 页面标题精简 + 标点页去重 + 账号多开

- 移除设置、账号、插件、标点四个页面的顶部标题/说明区（`AppPageTitleText`），由卡片头承担分区标题，页面内容占满可用高度。
- 标点页：删除独立的世界筛选工具栏与重复操作提示；世界筛选并入左侧「标点列表」卡片头（左栏 268 → 320），完整的右键 / 拖动 / 多选提示改为列表 ToolTip，避免与卡片说明重复。
- 账号表：复选框列 36 → 48，复选框增加 4 / 12 边距；账号 / 密码 / 备注改为 1.4* / 1.1* / 1.1* 比例分布，账号信息与复选框不再重叠。
- 账号页新增「多开启动（N）」：按勾选数量，从当前运行中的 `netcraft.exe` 读取客户端路径，批量启动游戏窗口；窗口出现后依次激活并调用 `AccountSwitcher` 填写对应账号。没有运行中的客户端时提示先手动进入一次游戏。
- 多开启动为顺序填表、同时拉起窗口；受游戏自身多开限制影响，若客户端阻止多实例，状态行会提示窗口未出现。
- 文件：`Views/Pages/SettingsView.xaml`、`Views/Pages/PluginManagerView.xaml`、`Views/Pages/WaypointManagerView.xaml`、`Views/Pages/AccountManagerView.xaml(.cs)`、`ViewModels/AccountManagerViewModel.cs`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过。界面仍需重启实机窗口验收，多开启动需在实际游戏环境验证。
- 回滚：恢复各页面顶部标题区、标点页工具栏，移除账号页「多开启动」按钮与 `MultiLaunchSelectedAsync` 即可。

### 2026-12-03 启动页截图设置 + 账号页表格化

- 启动页：卡片标题改为「NG_bear 启动」，移除未启动/已启动状态提示，只保留一个启停按钮；卡片头可点击展开/收起（Chevron 图标同步）。
- 展开内容新增截图设置：截图模式下拉框（BitBlt / PrintWindow / CopyFromScreen）、截图间隔（毫秒，默认 50，范围 50~1000）、「测试图像捕获」。
- 测试图像捕获：枚举可见顶层窗口 → 选择目标 → 单帧截图（使用当前截图模式）→ 新窗口预览尺寸与画面。
- 新增 `CaptureSettings`（持久化到 `%AppData%\NG_bear\capture_settings.json`）：`BitBltScreenCapture` 按设置切换后端；`FrameHub` 按设置间隔取帧；共享帧缓存 TTL 100ms → 40ms，保证默认 50ms 间隔下每轮都能拿到新帧。
- HUD 布局入口从首页移到设置页；设置页新增「HUD 布局」卡片（调整 / 重置），仍通过 `HudManager` 控制，运行中才能在实机上调整。
- 账号管理页改为表格：列（勾选 / 账号 / 密码 / 备注 / 操作），双击行进入行内编辑，编辑态显示「保存 / 撤回」；查看态右侧为「切换」。
- 密码列：查看态点击弹出「修改密码需要清空已存储密码，清空操作不可逆」说明；编辑态需先点「清空密码」并二次确认，才会出现新密码输入框；未清空时保存不改动旧密码。
- 批量操作：行首复选框 + 卡片头「删除选中（n）」；表格底部「添加账号」展开内联新增行，填写后直接保存。
- 文件：`core/Capture/CaptureSettings.cs`、`core/Capture/BitBltScreenCapture.cs`、`core/Capture/FrameImage.cs`、`core/Platform/FrameHub.cs`、`core/Window/VisibleWindowCatalog.cs`、`core/Platform/NativeMethods.cs`、`Views/Dialogs/CaptureTargetWindow.*`、`Views/Dialogs/CapturePreviewWindow.*`、`Views/Windows/MainWindow.xaml(.cs)`、`Views/Pages/SettingsView.xaml(.cs)`、`Views/Pages/AccountManagerView.xaml(.cs)`、`ViewModels/AccountManagerViewModel.cs`、`ViewModels/AccountRowViewModel.cs`、`Views/Styles/App/Components.xaml`、`App.xaml.cs`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 164 / 164 通过（新增 CaptureSettings 6 个用例）。界面效果仍需重启实机窗口验收。
- 回滚：还原上述文件并删除新增的 CaptureSettings / 对话框 / AccountRowViewModel 即可；截图设置文件可保留，旧版本会忽略。

### 2026-12-03 主窗口布局优化与统一卡片

- 主窗口默认尺寸改为 900×600（最小 860×540），导航栏展开宽度 180；所有页面在 900×600 下可滚动使用。
- 背景分区：导航区 `AppBackgroundBrush`（#101010）、内容区 `AppSurfaceBackgroundBrush`（#191919）、卡片 `AppCardBackgroundBrush`（#232323），导航右侧加 1px 分隔线；页面内边距收紧为 24,16,24,20。
- 新增统一卡片控件 `Views/Controls/AppCardRow.cs`（`ContentControl` + `Components.xaml` 隐式模板）：固定高 64、左图标 36、中间标题/说明/可选第三行、右侧操作区；设置页、插件页、首页全部改用。
- 首页：启动与 HUD 布局改为两行统一卡片（状态胶囊 + 启停按钮并入右侧操作区）；横幅压缩到 132；多开控制台头部与卡片同高。
- 账号页：左侧列表与右侧编辑改为「卡片头（图标 + 标题 + 操作）+ 内容」，新建按钮移入列表卡片头，账号行增加头像图标；标点页同样加卡片头，添加/新建文件夹按钮移入列表卡片头，静态地图包进卡片容器。
- 列表行高统一为 64（`AppListBoxItemWithAccent`），与卡片行保持一致。
- 文件：`Views/Styles/App/DesignTokens.xaml`、`Views/Styles/App/Components.xaml`、`Views/Controls/AppCardRow.cs`、`Views/Windows/MainWindow.xaml`、`Views/Pages/SettingsView.xaml`、`Views/Pages/PluginManagerView.xaml`、`Views/Pages/AccountManagerView.xaml`、`Views/Pages/WaypointManagerView.xaml`。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 158 / 158 通过。界面效果尚未在重启后的实机窗口截图验收（当前运行的旧实例未关闭）。
- 回滚：还原上述 XAML/样式改动并删除 `AppCardRow.cs` 即可恢复旧布局。

### 2026-12-02 阶段 5：诊断与测试

- 模板自检：新增 `TemplateSelfCheckTests`，校验 15 张模板可加载、尺寸有效，关键模板尺寸与预期一致（9 张 in_world、6 张 login_flow）。
- 匹配分数输出：沿用聊天 `[聊天检测]` 与钓鱼 `[钓鱼识别]` 的分数/尺度日志；状态机保持既有状态细节输出，未增加高频日志。
- ROI 调试图：基于 1771×993 真实帧生成登录、聊天关闭、聊天打开、钓鱼四张 ROI 图，位于 `AITask/最终改造报告-assets/`。
- 真实帧目录：`RealFrameFact` 优先读取 `tests/虚拟机测试情况/v2/debug`，缺失时回退旧 `debug`；两个真实帧测试恢复执行。
- 测试：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 158 / 158 通过（含 2 个模板自检测试、2 个真实帧测试）。
- 交付：[最终改造报告.md](../AITask/最终改造报告.md)，含修改清单、尺度计算、聊天前后对比、坐标验证、两台机器结果和遗留问题。
- 未验证：1600×900、1920×1080；1771 下地图/背包/宝箱/熔炉；登录子页面；账号切换文本输入。

### 2026-12-02 阶段 4：模板迁移（按真实帧数据）

- 新增 `TemplateScaleMode`（`Fixed` / `Runtime` / `Normalized`），`StateTemplate` 增加 `ScaleMode`，默认 `Fixed` 保持原行为；`GameStateMachine` 每帧用 `ViewportMetrics` 取统一尺度，按模板策略走 `RoiMatcher.Find` / `FindNormalized`，并持有 `ScaledTemplateCache`。
- 迁移 `account_login` 为 `Runtime`：1771×993 固定 1.0 为 0.5615，动态 0.930 为 0.8767；世界内误命中最高 0.4247。
- 迁移 `world_hud` 为 `Normalized`：ROI 改为 `(0.82,0.70,0.18,0.30)`，阈值 0.85→0.80；固定 0.5626、缩放模板 0.7911、归一化 0.8180，登录界面误命中 0.1866。
- `LoginScreenMonitor` 的 `login_button` 开启 `UseRuntimeScale`（同一模板，避免状态机识别登录但 HUD 锚点找不到按钮）；`TemplateProbe` 的私有缩放字典替换为 `ScaledTemplateCache`。
- 明确不迁移：`username_box` / `password_box`（固定 1.0 均为 1.0000，动态 0.8022 / 0.7824，低于 0.9 阈值）；`AccountSwitcher` 保持固定 + 预缩放兜底（1771 虚拟机日志实测点击定位置信度 1.000；但按键输入校验未通过，属于输入方式问题，与模板/尺度无关）。
- 暂缓：`login_anchor` / `server_select` / `character_login` 与 `map_open` / `bag_open` / `chest_open` / `furnace_open`，缺少对应 1771 真实帧，保留 `Fixed`。
- 测试：状态机 Runtime/Normalized 分派 2 例、`TemplateProbe.UseRuntimeScale` 1 例、真实 1771 帧迁移判定 1 例；`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 156 / 156 通过。
- 兼容性报告：[阶段4-模板兼容性报告.md](阶段4-模板兼容性报告.md)。
- 风险：`world_hud` 阈值降低 0.05，需在实际运行中观察登录/其他界面是否误判 InWorld；地图/背包等缺少真帧，未做推测性迁移。
- 回滚：所有迁移模板改回 `TemplateScaleMode.Fixed`；`world_hud` 恢复旧 ROI/0.85；登录按钮关闭 `UseRuntimeScale`。

#### 阶段 4 虚拟机 v2 实机验证（19:29-19:40，1771×993）

- 尺度：`当前画面 1771x993 ScaleX 0.9301 ScaleY 0.9306 统一尺度 0.9301`，无比例异常告警。
- 登录：`Unknown → Login`，状态细节 `account_login`，证明阶段 4 的 `Runtime` 迁移在 1771×993 生效；登录锚点 (1021,403) 17×74，账号 HUD 正常显示。
- 世界：`Login → Unknown → InWorld`，细节 `chat_open`；聊天检测打开态 0.819、关闭态 0.882，状态稳定。
- 钓鱼：多轮抛竿/收杆成功（1/1、5/5），退出时 `Fishing → Normal`，地图图标 0.86 @(1542,872)、聊天按钮 0.88（关闭态）；未出现“抛竿前未确认正常游戏画面”或退出超时。
- 19:xx 无异常、无失败、无超时；坐标 OCR 正常（conf 0.93~0.99），HUD 跟随正常。
- 说明：本轮 `world_hud` 未成为状态细节（fps_ping 与 chat_open 优先命中），其 0.80 阈值由真实帧测试覆盖；登录期间未出现误判 InWorld。
- v2 的 `debug` 帧仍是 06:xx 旧帧（本轮无超时未生成新调试图），新证据以 `logs` 为准。

### 2026-12-02 开发机回归验证（阶段 1B-3）

- 环境：开发机 1904×1067，`ScaleX=ScaleY=1.0000`，管理员运行；日志 `%APPDATA%\NG_bear\logs\2026-12-02_main.log` / `state_hud.log`。
- 视觉尺度：启动输出一次 `参考画面：1904x1067`，首次 Tick 输出一次 `当前画面：1904x1067 ScaleX：1.0000 ScaleY：1.0000 统一尺度：1.0000`；运行中无重复刷屏、无尺度异常告警。
- 聊天识别：`Closed` 1.000（关闭态）、`Open` 0.945（打开态，新 ROI 生效）；开关聊天状态切换正确，退出时回到 `Unknown`。
- 钓鱼识别：`Normal` 确认成功，地图图标 1.00 @(1662,938)（客户区整帧坐标）、聊天按钮 1.00（关闭态）；打开聊天后聊天按钮 0.94（打开态），并输出「检测到其他界面（聊天），已停止」。
- 账号切换：账号/密码输入框点击点分别为 (952,462)、(952,517)，置信度 1.000，两次填写均成功；坐标未出现 ROI 二次偏移。
- HUD：切换窗口时正常隐藏，退出正常停止；无异常堆栈。
- 仅有 `[坐标] 文字行裁剪失败，跳过本帧` 的频率限制提示，对应地图文字未渲染时的预期跳过，不是错误。
- 结论：1904×1067 全流程通过；1771×993 的匹配/状态路径已由真实帧生产代码测试覆盖，完整 UI 流程仍未在虚拟机重跑。阶段 4 可以开启，但其验收必须包含 1771×993 全流程实机复测。

### 2026-12-02 阶段 3：统一坐标返回

- `MatchResult` 增加 `Width` / `Height` / `Bounds`，并在类型注释中固化契约：X/Y 是「传入 matcher 的图像」像素坐标；经由 `RoiMatcher` / `TemplateProbe` 返回时必须是当前捕获帧（客户区）坐标，不允许把 ROI 局部坐标直接用于点击或 HUD。
- `OpenCvTemplateMatcher` 在命中/未命中结果中填充模板宽高，作为尺寸来源。
- `RoiMatcher.Find`（含运行时尺度重载）把 ROI 偏移加到 X/Y 上，统一返回客户区坐标；`FindNormalized` 同时返回当前帧下的图标尺寸（模板尺寸 × scale）；matcher 未填尺寸时用当前模板兜底。
- `TemplateProbe`：`Last` 的 X/Y 补上搜索窗口偏移，`LastBounds` 直接取 `Last.Bounds`，两套坐标不再并存。
- `ChatWindowMonitor`：命中矩形尺寸改用 `MatchResult.Width/Height`，删除按 scale 重算模板宽高的逻辑；局部搜索仍只补像素偏移。
- `AccountSwitcher`：输入框定位改走 `RoiMatcher.Find`，删除 `roiY` 二次偏移，点击 Y 直接使用客户区坐标；横坐标仍取客户区中心。
- HUD 坐标检查：`LoginScreenMonitor` 锚点来自 `TemplateProbe.LastBounds`（客户区像素），`AccountHudView` 在跟随客户区的 HUD 窗口内布局，`HudWindowFollower` 负责客户区→屏幕位置；全链路一致，未改 HUD 逻辑。
- 测试：`RoiMatcherTests` 新增 ROI 偏移 2 例并补充 `FindNormalized` 尺寸断言；`TemplateProbeTests` 新增 `Last`/`LastBounds` 客户区坐标 1 例。`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 152 / 152 通过（含真实 1771×993 帧验证）。
- 范围：只统一坐标契约；未迁移模板尺度（阶段 4）、未改阈值、未改 HUD/点击行为。
- 回滚：`MatchResult` 去掉宽高/Bounds；`RoiMatcher` 恢复 ROI 局部坐标；`TemplateProbe` 恢复 `LastBounds` 自行拼接；`ChatWindowMonitor` 恢复按 scale 计算尺寸；`AccountSwitcher` 恢复 `roiY + match.Y`。

### 2026-12-02 阶段 2：统一视觉尺度能力

- `ViewportMetrics` 增加 `AspectDeviation` / `IsAspectMismatch`（X/Y 偏差 > 1% 告警）/ `IsSuspect`（夹取或比例异常）/ `ReferenceDescription`；`Describe()` 增加 `aspect=` 与 `suspect=`。参考尺寸仍只来自 `1904×1067`，不使用显示器分辨率。
- 新增 `core/Vision/ScaledTemplateCache`：按「模板数据指针 + 宽高 + 归一化尺度（3 位小数）」缓存缩放后的模板 Mat；尺度 1.0 直接返回原模板不缓存；容量默认 64，超限整体清空并释放；字典加锁，缓存持有 Mat，调用方不得 Dispose。
- `RoiMatcher.Find(..., scale, matcher, cache)` 增加可选缓存参数，缩放模板策略统一从这里取模板；`FindNormalized` 保持不缩放模板，两种策略不混用。
- `ChatWindowMonitor`：通过 `RoiMatcher.Find` 使用缩放缓存，删除每帧 `Cv2.Resize`；启动时输出一次 `[视觉尺度] 参考画面`，首次 Tick 与客户区尺寸变化时输出 `当前画面/ScaleX/ScaleY/统一尺度`；`IsSuspect` 时告警一次，恢复后重新布防；Dispose 释放缓存。
- `FishingModeRecognizer`：聊天关闭/打开探针改用统一入口 + 缩放缓存；Dispose 释放缓存。地图图标的归一化 ROI 策略不变。
- 测试：`ViewportMetricsTests` 新增常见分辨率与非等比异常 4 例；新增 `ScaledTemplateCacheTests` 6 例（同尺度复用、3 位归一化、不同尺度、超限清空并释放、Dispose 后拒绝、非法尺度）；`RoiMatcherTests` 新增缓存复用 1 例。`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 149 / 149 通过（含真实 1771×993 帧验证）。
- 范围：只建立统一尺度能力并接入聊天/钓鱼现有两个调用方；未迁移 world_hud 状态机、登录、地图、背包、账号切换等模板（阶段 4），未改阈值与坐标对外约定。
- 回滚：删除 `ScaledTemplateCache` 与对应测试；`RoiMatcher.Find` 去掉 `cache` 参数；`ChatWindowMonitor.FindScaled` 恢复即时 `Cv2.Resize`；删除 `[视觉尺度]` 日志与 `ViewportMetrics` 的 aspect/suspect 字段。

### 2026-12-02 阶段 1B：聊天打开态 ROI + 钓鱼模式归一化匹配

- 背景：真实 1771×993 帧（`tests/虚拟机测试情况.zip`）确认 `chat_open` 实际位置在客户区归一化 (0.243, 0.666)，原聊天 ROI（y 0.80~1.0）覆盖不到；同时 `world_hud` 地图图标在动态尺度 0.9301 下缩放模板只有 0.7911（低于 0.8），导致钓鱼模式识别长期停在 Unknown、退出等待超时。
- 新增 `RoiMatcher.Find(..., double scale, ...)`：ROI 内按运行时尺度缩放模板后匹配，返回坐标相对 ROI；供钓鱼识别统一取尺度，默认 1.0 调用保持不变。
- 新增 `RoiMatcher.FindNormalized(...)`：把当前帧 ROI 放大回参考空间（1/scale），用原尺寸模板匹配，再把命中坐标换算回当前帧像素（X/Y 已加 ROI 偏移）；用于小图标避免缩放模板的特征损失。
- 修改 `App.xaml.cs`：聊天关闭态保持 `(0, 0.80, 0.35, 0.20)`；聊天打开态改为独立 ROI `(0.18, 0.60, 0.14, 0.14)`；钓鱼干扰模板「聊天」同步使用打开态 ROI。`ChatWindowMonitor` 的 open 全图首扫/局部跟踪逻辑不变。
- 修改 `core/Fishing/FishingModeRecognizer.cs`：每帧从 `ViewportMetrics.PrimaryScale` 取运行时尺度；聊天关闭/打开分别使用独立 ROI 与缩放模板匹配；地图图标改用 `FindNormalized` 归一化匹配，删除固定 `{0.8, 1.0, 1.25}` 多尺度；退出超时调试裁剪增加打开态聊天 ROI。
- 实测分数（真实 1771×993 帧）：`chat_closed` 动态 0.8821（固定 1.0 为 0.6298）；`chat_open` 新 ROI 固定 1.0 为 0.8487、动态 0.9301 为 0.8185、归一化 0.9192；`world_hud` 固定多尺度最佳 0.56、动态缩放 0.7911、归一化 0.8180；登录界面/关闭态误命中均低于 0.56。开发机 1904×1067 上 `chat_closed`、`world_hud` 仍为 1.0000。
- 测试：新增 `RoiMatcherTests` 2 例（缩放模板尺寸、归一化 ROI 坐标回算）；新增 `FishingModeRecognizerTests` 4 例（1771×993 关闭态 Normal、打开态新 ROI Normal、打开态在旧 ROI 不被采用、1904×1067 不回归）；新增 `RealVmFrameVerificationTests` 1 例（直接读取 `tests/虚拟机测试情况` 的真实 1771×993 帧，跑生产匹配与钓鱼模式识别路径；本地缺帧时自动跳过）。`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 138 / 138 通过。
- 真实帧生产路径验证（C# / OpenCvSharp，非 Python 近似）：关闭态帧 `chat_closed` 命中 0.8821、地图归一化 0.8180，连续确认后 `State=Normal`、`ChatSource=关闭态`；打开态帧 `chat_open` 固定 1.0 命中 0.8487、动态 0.9301 命中 0.8185、地图归一化 0.8180，连续确认后 `State=Normal`、`ChatSource=打开态`。
- 范围：仅阶段 1B 聊天 ROI 与钓鱼模式尺度；未改 `GameStateMachine` 主逻辑、账号切换、坐标 OCR 阈值、HUD 布局、DPI manifest，未降低任何阈值。
- 回滚：删除 `RoiMatcher.Find(scale)` / `FindNormalized` 与 `FishingModeRecognizerTests.cs`、新增的 `RoiMatcherTests` 用例；`App.xaml.cs` 恢复共享 `chatRoi`；`FishingModeRecognizer` 恢复固定多尺度 `TemplateProbe` 与 `ChatRoi`。

### 2026-12-02 固化 AI 协作硬性规则（变更日志 / 范围 / 休息叫停）

- 在第 0.1 节新增 9 条硬性交付规则：改代码必须记变更日志、严格按批准范围执行、完成即构建与全量测试、数据不得伪造、测试验证实际行为、日志低噪声且可诊断、阶段结束即停、连续对话十几轮主动提醒休息、状态异常立即叫停。
- 背景：阶段 1A 完成后遗漏了第 9 节变更日志记录；用户要求把规则固化，避免重复提醒。
- 验证：纯文档变更，不涉及代码与测试；当前代码基线仍为 131 / 131 通过、构建 0 警告。
- 回滚：删除第 0.1 节及本节记录。

### 2026-12-02 阶段 1A：聊天识别动态尺度修复

- 背景：朋友客户端 1771×993（ScaleX=0.930147、ScaleY=0.930647）；`chat_closed` 固定 1.0 匹配实测仅 0.7079，低于 0.8 阈值，聊天关闭状态识别失败。阶段 0 调查确认根因：模板按 1904×1067 参考客户区采集，运行时未按实际捕获帧缩放。
- 新增 `core/Vision/ViewportMetrics.cs`：参考尺寸 1904×1067；保留原始 `ScaleX` / `ScaleY`；`RawPrimaryScale = min(ScaleX, ScaleY)`；`PrimaryScale` 夹到 [0.50, 2.50]；`IsClamped` + `Describe()` 保留原始异常值；`FromFrame(Mat)` 只读实际捕获帧宽高，不承担模板缓存 / DPI / 模板元数据职责。
- 修改 `core/Recognition/ChatWindowMonitor.cs`：`Tick` 每帧从 `FrameLease.Image` 计算 `ViewportMetrics`，`chat_closed` / `chat_open` 主匹配由固定 1.0 改为 `PrimaryScale`；保留全图首扫、局部 ROI、连续 3 次失败回全图、6 帧 Unknown、50ms 周期、`ResolveState`、多尺度兜底与 ROI 配置不变。
- 日志：状态变化时固定输出 `state / closed 分数 / open 分数 / scaleX / scaleY / PrimaryScale`；新增 `DiagnosticLogging` 开关，开启后每 Tick 输出；未执行的模板写「未执行」，不伪造 0；尺度超范围时每个异常周期只告警一次，并保留 raw 值。
- 测试：新增 `ViewportMetricsTests` 6 例（1904×1067、1771×993、1280×720、2560×1440、上下限 clamp）；`ChatWindowMonitorTests` 新增 5 例（参考尺寸 40×32 原尺寸、1771×993 动态尺寸 37×30、真实 `OpenCvTemplateMatcher` 命中、状态变化日志、逐 Tick 诊断日志）。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 131 / 131 通过；真实 1904×1067 帧 `chat_closed=1.0000`；1771×993 模拟帧固定 1.0 为 `0.7079`（未命中），动态 `0.930147` 为 `0.9218`（命中，≥0.8）；`chat_open` 在 1904×1067 下尺度仍为 1.0，行为不变，其他尺寸按主尺度缩放。
- 回滚：删除 `core/Vision/ViewportMetrics.cs` 与 `tests/NG_bear.Tests/ViewportMetricsTests.cs`；`ChatWindowMonitor.Tick` 恢复固定 1.0 匹配；`Apply` 恢复旧签名与仅状态变化日志；撤销 `DiagnosticLogging` 与新增日志方法；`ChatWindowMonitorTests` 删除新增用例并恢复局部搜索宽度断言。
- 范围：阶段 1A 仅修复尺度与诊断；聊天 ROI、状态机、钓鱼识别、控制器、账号切换、TemplateProbe、CoordinateRecognizer、HUD、DPI manifest 与其他模板阈值均未修改。阶段 1B（ROI / 参考空间匹配）等待人工审核后再开始。

### 2026-12-01 Windows 发布体系与 Inno Setup 安装程序（v0.1.0）

- 版本唯一来源：`NG_bear.csproj` 的 `<Version>0.1.0</Version>`，同步 AssemblyVersion / FileVersion / InformationalVersion、安装程序版本与安装包文件名；关闭 `IncludeSourceRevisionInInformationalVersion`，避免版本号带 git hash。
- 新增 `scripts/publish-release.ps1`：清理旧产物 → Release 构建 → 单元测试（默认必跑，`-SkipTests` 跳过并警告）→ `dotnet publish -c Release -r win-x64 --self-contained true` → 校验 Assets 47 个文件、11 个原生 DLL（OpenCv / Paddle / MKL / ONNX）、Self-contained 运行时标记、FileVersion/ProductVersion、exe + 原生 DLL 的 x64 PE 架构、是否混入测试工程/源码 → 复制 README → 调用 ISCC 生成安装包；任一步失败立即中止，不在测试失败后继续打包。
- 新增 `installer/NG_bear.iss`：Inno Setup 6，x64，当前用户安装到 `{localappdata}\Programs\NG_bear`（`PrivilegesRequired=lowest`，不降低 exe 的 requireAdministrator manifest）；固定 AppId、开始菜单快捷方式、可选桌面快捷方式、安装后启动、卸载保留 `%AppData%\NG_bear`；`InitializeSetup` 检测 VC++ 2015-2022 运行库并给出下载引导。
- 安装资源为临时占位（`installer/assets/installer_icon.ico`、`wizard_large.bmp`、`wizard_small.bmp`，深色底 + 青色 NG + 棕色熊耳），已在 .iss 注释标注待替换；`installer/README.txt` 覆盖安装、启动、卸载、数据位置、明文密码与封号风险提示。
- `.gitignore` 增加 `artifacts/`：自包含发布目录与约 155MB 安装包是本地交付物，不入库。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 120 / 120；publish 校验全通过（Assets 47、原生 DLL 11、x64 0x8664、FileVersion 0.1.0.0 / ProductVersion 0.1.0）；静默安装 exit 0，安装目录含 exe、Assets、paddle_inference_c、卸载器，开始菜单已创建；覆盖安装后 AppData 标记文件保留、开始菜单仍 2 项；静默卸载后安装目录与快捷方式清除，AppData 文件数 20/20 不变。
- 待办：干净 Windows x64（无 VS / .NET SDK / Desktop Runtime）机器的安装与 PaddleOCR/OpenCV 启动验证需人工完成；正式品牌图标与向导图待替换。
- 回滚：删除 `scripts/publish-release.ps1`、`installer/`，移除 csproj 的 Version/Product 元数据与 `.gitignore` 的 `artifacts/` 行。

### 2026-12-01 钓鱼模式识别统一（Unknown / Normal / Fishing + 退出确认修复）

- 现象：钓鱼中可以识别鱼漂/气泡/鱼竿变色并收杆，但结束后无法可靠确认已退出钓鱼模式，自动模式不能连续多轮、手动模式完成后回不到等待抛竿；`Complete` / `Fail` 提前把 `_inFishingMode` 置 false，`WaitingExit` 又用另一套左上角差异判断，同一时刻存在两套互斥结论。
- 根因：
  1. 模式判断分散在业务阶段：左上角 5% 基准差（进入 24 / 退出 18）、`world_hud` 连续缺失、各阶段自己的 `_modeFrames`；
  2. `world_hud` ROI (0.90, 0.78, 0.10, 0.20) 过窄，模板实际尺寸 38×42，历史上多次出现匹配不到；
  3. 退出超时后直接把 Unknown 当成已退出继续，掩盖识别失败。
- 改动：
  - 新增 `core/Fishing/FishingModeRecognizer.cs`：只做画面识别，输出 `Unknown / Normal / Fishing`。证据 = 右下地图图标（ROI 0.82/0.70/0.18/0.30，阈值 0.8，多尺度 0.8/1.0/1.25）+ 左下聊天按钮（chat_closed / chat_open）+ 左上 fps/ping 亮像素（世界内 sanity）。两块 HUD 都命中 = Normal，都未命中 = Fishing，互相矛盾 / 不在世界内 = Unknown；
  - 连续确认：Fishing 候选 400ms、Normal 候选 500ms 才生效；必须先确认过 Normal 才允许进入 Fishing，Unknown 不推进任何计数；
  - `FishingController` 删除 `_inFishingMode`、`_modeFrames`、`_worldHudMissingFrames`、`_modeExitLogged`、`_exitQuietSince`、进入/退出阈值常量；各阶段只消费识别结果。`Complete` / `Fail` 只结束轮次，不再改模式状态；`WaitingExit` 只接受 Normal，Unknown / Fishing 继续等待；
  - 退出超 15s 不再“按已退出继续”，改为保存整帧 + 地图/聊天/fps 三块 ROI 裁剪到 `%AppData%\NG_bear\debug`，记录各区域分数并安全停止；
  - 自动模式抛竿前必须确认 Normal，Unknown 不允许右键；手动模式 `WaitingCast` 按识别结果显示“等待抛竿 / 画面识别不确定”；
  - 左上角 5% 基准差只保留诊断日志，不参与模式切换。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 120 / 120 通过；实机需观察 `[钓鱼识别]` 日志：正常世界地图图标命中分应 ≥ 0.8，钓鱼时地图+聊天同时未命中；若某区域长期冲突，按保存的 ROI 裁剪校准坐标/模板，不要直接降阈值。
- 回滚：删除 `FishingModeRecognizer`，恢复 `FishingController` 的 `_inFishingMode` / 左上角双阈值 / `world_hud` 连续缺失逻辑与 App 构造函数参数。

### 2026-11-29 钓鱼退出检测重新标定（阈值 24 / 18 + 超时兜底）

- 现象：23:17 实机日志显示游戏已在 23:17:37 退出钓鱼（左上角差异 46 → 26 → 14 → 9.8），但程序仍停在收杆，日志没有任何退出检测痕迹。
- 根因：
  1. 左上角 95×53 区域包含 fps/ping 文本，数字变化让“未抛竿”差异漂到 9~14，而退出阈值仍是 6，永远达不到；
  2. 上一版新增的 `world_hud`（快捷栏）检测在当前界面匹配不到（启动时“快捷栏不可见”告警即证明），不能作为退出证据。
- 修复：
  - 阈值重新标定：进入 12 → 24，退出 6 → 18（实测未抛竿 9~14，钓鱼中 45~95）；
  - 移除 `world_hud` 退出检测与启动告警，避免无效匹配和误报；
  - 新增退出留痕：从“已抛竿”回到“未抛竿”时记 `检测到已退出钓鱼模式（左上角差异 X < 18）`；
  - `ReelTimeoutMs` 60s → 20s；`Retrying` 增加 15s 硬上限（`ExitWaitMaxMs`），基准失准时也能强制重抛，不再无限停在钓鱼状态。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 120 / 120 通过；实机重启后观察日志出现“检测到已退出钓鱼模式”与“已稳定退出钓鱼模式，随机等待 Xms 后抛竿”。
- 回滚：阈值恢复 12 / 6，删除 `ExitWaitMaxMs`、`_exitWaitStartedAt`、`_modeExitLogged` 相关逻辑，`ReelTimeoutMs` 恢复 60000。

### 2026-11-28 钓鱼结束检测（快捷栏恢复作为第二条退出证据）

- 现象：钓鱼已经结束（收杆 / 取消），程序仍停在钓鱼状态：`IsRunning` 一直为 true、状态文字停在“收杆 / 等待确认退出”，日志 HUD 也不收起。
- 日志根因：23:10:22 启动时角色仍在钓鱼（上一轮刚停止），`CaptureModeBaseline` 把钓鱼画面当成了“未抛竿”基准；之后左上角画面差异一直是 77~96，永远回不到 `ModeExitDiff`（6）以下，而 `WaitingBite` / `Reeling` / `Slack` 只靠这一个差异判退出。
- 新增检测：右下快捷栏（`world_hud`）连续 3 帧重新出现 = 已退出钓鱼状态（`hudRestored`），与左上角差异同权：等待上钩 → 失败重抛；收杆 / 松手 → 本轮完成；`WaitingExit` / `Retrying` 也接受它，不再无限等待。启动时快捷栏不可见只记 Warning（模板可能匹配不到，不能把启动卡死，模板失效时行为退回原判断）。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 120 / 120 通过；实机观察：中途收杆 / 取消后应在约 150ms 内进入重抛或手动等待，日志出现 `已退出钓鱼模式（快捷栏已恢复）`。
- 回滚：移除 `hudRestored` 参数与 `IsWorldHudVisible` 调用，恢复 `TickRetrying(now)` 和各阶段只判断 `!mode`。
- 后续（11-29）：实机发现 `world_hud` 模板在当前界面匹配不到，本检测未生效；已改为阈值重新标定 + 超时兜底，见上一条。

### 2026-11-28 F6 热键失效：程序改为强制以管理员身份启动

- 现象：游戏内按 F6（含 Fn+F6）唤不出 HUD 控制台，日志里没有任何热键相关记录；手动以管理员身份启动后恢复正常。
- 根因：奶块以管理员权限运行（netcraft 进程完整性级别为 High），NG_bear 普通权限启动时前台是管理员窗口，UIPI 会拦截 `GetAsyncKeyState` 读取（以及 `SendInput` 注入）——热键轮询永远读到“未按下”，后台鼠标输入同样会失效。与 `HotkeyService` 轮询逻辑无关。
- 修复：新增 `app.manifest`（`requestedExecutionLevel = requireAdministrator`），`NG_bear.csproj` 用 `<ApplicationManifest>` 引用；`App.OnStartup` 把当前权限写入日志（管理员 → “以管理员身份运行”；非管理员 → Warning 提示热键 / 后台输入会失效）。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 120 / 120 通过；`findstr requireAdministrator` 确认已嵌入 exe。
- 回滚：删除 `app.manifest` 与 csproj 的 `ApplicationManifest`；撤销 `App.OnStartup` 的权限日志。

### 2026-11-28 日志 HUD 在钓鱼界面保持显示（仍跟随聊天）

- 现象：钓鱼时游戏会把快捷栏/聊天按钮一起隐藏，`ChatWindowMonitor` 从 `Closed` 变 `Unknown`；日志 HUD 按“未知即隐藏”的旧规则跟着消失，钓鱼过程看不到 HUD 日志。
- 改动：`HudVisibilityPolicy.ShouldShowLog` 增加 `fishing` 参数——钓鱼运行期间，聊天状态 `Unknown` 也显示日志 HUD；检测到聊天 `Open` 仍隐藏，`Closed` 正常显示；非钓鱼时 `Unknown` 仍隐藏。`HudManager` 传入 `FishingController.IsRunning`。
- 验证：`dotnet build` 0 警告 0 错误；120 / 120 测试通过（新增钓鱼 Unknown / Open / Closed 与总开关关闭用例）。
- 回滚：`ShouldShowLog` 去掉 `fishing` 参数，恢复 `enabled && chatState == Closed`；`HudManager` 不再传 `IsRunning`。

### 2026-11-28 钓鱼轮次间稳定退出 + 随机重抛延迟

- 现象：全自动完成/失败后几乎立刻抛下一竿（实测完成到下一竿 40~500ms），游戏还在收杆/结算动画，出现“刚已抛竿、左上角差异就只剩 2~4”的误判；22:13:08、22:14:20 两次失败属于这类。
- 改动：新增 `WaitingExit` 阶段；自动模式下 `Complete()` / `Fail()` 不再直接进 `Casting`，而是先确认退出、再随机等待：
  1. 左上角差异连续 500ms < `ModeExitDiff(6)` 才视为稳定退出；
  2. 稳定退出后随机等 1000~3000ms 才右键抛下一竿；
  3. 手动模式确认退出后直接回 `WaitingCast`，不加随机延迟。
- 日志：稳定退出时会打印 `已稳定退出钓鱼模式，随机等待 XXXXms 后抛竿`；阶段文字显示“已完成 X/Y 次，等待确认退出钓鱼模式”。
- 验证：`dotnet build` 0 警告 0 错误；116 / 116 测试通过；实机需观察完成→下一竿间隔是否落在约 1.5~3.5s（500ms 确认 + 1000~3000ms 随机）。
- 回滚：删除 `WaitingExit` 分支，`Complete()` / `Fail()` 恢复直接 `SetPhase(Casting)`，`TickRetrying` 恢复原 3 帧退出 + `RetryDelayMs`。

### 2026-11-27 钓鱼气泡识别修正（高亮水面漏判）

- 现象：新钓点水面本身白+浅蓝占比 3.6%~6.6%，气泡峰值只比基线高 1~2.8pp（约 1.2~1.6 倍），旧的 `max(基线×1.8, 0.5%)` 基本达不到，上钩后不按左键，鱼跑掉后连续 3 次失败停止。
- 识别改动：中心 ROI 24%×26% → 20%×22%（更贴近准星，减少远景浪花）；基线由 3s 窗口均值改为中位数（气泡/落水水花不会抬高自身阈值）；上钩改双档：强档 `max(基线×1.6, 基线+1.5%)` 1 帧直接收杆，普通档 `max(基线×1.2, 基线+0.6%, 0.5%)` 需连续 2 个不同帧；确认帧用 `FrameLease.Sequence` 去重，避免 30ms 循环重复取同一帧导致“2 帧确认”名不副实。日志新增中位基线 / 普通阈值 / 强阈值。
- 循环吞吐：实测干扰探针里的地图/背包是全帧模板匹配（1920×1106 分别约 115ms / 98ms，5 个探针合计约 240ms），按 300ms 间隔执行把 30ms 钓鱼循环拖到约 6~7fps，气泡最亮的几帧经常采样不到；干扰检测改为 1000ms，循环恢复约 30ms，只在每秒出现一次约 240ms 的卡顿。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 116 / 116 通过；实机需重新跑自动钓鱼，按日志“等待上钩指标”核对峰值是否越过普通/强阈值。
- 回滚：`BiteRoi` 恢复 `(0.38, 0.38, 0.24, 0.26)`；`_biteWindow` 恢复 `Queue<double>` + `Average()`；上钩阈值恢复 `max(基线×1.8, 0.5%)`、1 帧；`InterferenceIntervalMs` 恢复 300。

### 2026-11-27 钓鱼初版（单轮托管）

- 新增 `core/Fishing/FishingController.cs`：右键长按 1400~2000ms 抛竿 → 中央白色水花突增判上钩 → 左键收杆；右侧鱼竿强红占比相对基线抬升判变色，300ms 内松手、恢复后重按；左上角 5% 基准恢复判本轮完成；失败自动重抛，连续 3 次停止。无画面时全部计时暂停。
- 底层输入扩展（不新建服务）：`IGameInputService` / `GameInputService` 新增 `SendBackgroundMouseDown` / `SendBackgroundMouseUp`（左/右键），`ActionKit` 新增 `MouseDown` / `MouseUp`；`NativeMethods` 补 `WM_RBUTTONDOWN` / `WM_RBUTTONUP`。
- HUD 控制台功能页新增“钓鱼”区块：开始/停止 + 实时阶段文字；开始前自动收起控制台并把前台交还游戏（FrameHub 只在前台产帧）。
- 长按兼容：实测消息级 `WM_RBUTTONDOWN` 只能触发一次、无法长按（游戏读系统按键状态）。钓鱼改用 `SendInput` 系统级鼠标按下/抬起（`SendSystemMouseDown/Up`），不移动光标、不抢焦点，仅前台发送；无画面 / 停止时无条件释放；按下失败提示以管理员运行。
- 上钩识别：只看屏幕中心 24%×26% 区域，统计白色 + 浅蓝色气泡像素占比（浅蓝范围的 R 抬高，排除深蓝水面），相对抛竿后 1.5s 基线突增、连续 2 帧即上钩。阈值已放宽到 `max(基线×1.8, 基线+0.5%, 0.5%)`，日志新增本轮气泡峰值，便于按实际画面校准。
- 实机日志（19:31）：松手后 Slack 2s 超时强制重按时红色仍有 3.0%，鱼竿未恢复导致失败。改为恢复阈值 `max(基线+0.5%, 0.75%)`、Slack 超时 5s，并每秒输出“松手恢复指标”。
- 实机日志显示 `world_hud` 在正常世界内不可见，完成判定已改为左上角 5% 基准对比，不再依赖 `world_hud`。
- 钓鱼状态识别：启动后第一帧自动截左上角 5%×5% 作为「未抛竿」基准；与基准平均绝对差 ≥10 连续 2 帧 = 已抛竿。收杆/松手阶段恢复基准 = 本轮完成（解决无红杆的鱼）；等待上钩阶段恢复 = 鱼跑了，自动重抛；抛竿后 6s 未进入钓鱼模式按失败重抛。
- 日志 HUD 在钓鱼运行期间强制显示（不看聊天状态）；`FishingController.IsRunning` 改为显式运行标志，循环结束必发 `StatusChanged`，HUD 才能及时收起。
- 实机换钓点（19:50）后水面白/浅蓝基线升到 3.7%，旧的固定 2.5% 单帧爆发阈值导致刚进入等待就误判上钩、1~2 秒即被左上角状态判成“完成”。已删除固定爆发阈值，上钩只按相对基线 `max(基线×1.8, 基线+0.5%, 0.5%)` 判定。
- 手动抛竿改为开关常驻：功能页“手动抛竿”开启后 `Start(autoCast: false)`，常驻等待玩家抛竿；左上角基准变化即进入上钩/收杆流程，每轮完成后回到等待（`WaitingCast`），直到关闭开关。失败不自动重抛，先进入 `Retrying` 等左上角恢复（确认退出钓鱼模式）再回到等待，避免还停在钓鱼模式里误判。
- 响应速度：上钩确认从 2 帧降到 1 帧并删除 150ms 缓冲，确认当帧直接按左键；红竿从 2 帧降到 1 帧，检测到当帧立即松手。
- 自动模式失败后也先等左上角恢复再重抛；3 秒未退出补一次左键单击取消。
- 上钩阈值改为滑动基线：每次进入等待（每次抛竿）清空队列，持续累积最近 3 秒（60 帧）中心气泡占比，阈值 = `max(窗口均值×1.8, 0.5%)`；不再固定使用抛竿后 1.5s 的基线，水面光照/钓点变化时阈值会自动跟着走。
- 钓鱼进入/退出改为双阈值滞回（进入 ≥12、退出 ≤6），确认帧 3 / 4；循环 30ms、干扰检测放宽到 300ms，压缩上钩与红竿的响应延迟。
- 日志 HUD 不再因钓鱼运行强制显示；模块“坐标”的实时日志只写文件、不进 HUD。
- 回退：钓鱼独立 `FishingStateMachine` 类、InWorld 辅助模板 `world_hud_auto` 与 `TemplateRoiStore` 已删除，恢复 Controller 内部阶段与旧状态机。原因：钓鱼模式下游戏会隐藏右下快捷栏等 InWorld 模板（日志 `状态细节：InWorld / 无匹配` 后转 `Unknown`），辅助模板同样不可见，无法维持状态。
- InWorld 长线主证据改为左上角像素探针 `fps_ping`：ROI (0,0,8%,2%)，亮度 ≥190 的像素占比 ≥3%（实机截图实测 7~10%），不依赖模板图。`fps_label` / `ping_label` 小模板方案放弃（23×16 含背景，0.85 阈值一次未命中）。
- `world_hud_template.png` 重新从实机截图（1904×1067）裁剪为 48×48 的地图 M 按钮，作为 InWorld 备用证据。
- 状态确认改为非对称：进入新状态连续 3 轮（900ms），退出到 Unknown 连续 5 轮（1.5s），消除频繁切换。
- `chat_open` / `chat_closed` / `map_open` / `bag_open` / `chest_open` / `furnace_open` 只在短线做界面细节，不参与长线状态判定。
- 半自动钓鱼进入判定改为右下 `world_hud`（48×48 地图按钮）连续 3 帧未命中（阈值 0.8，ROI 0.90/0.78/0.10/0.20）；不再用左上角差异判断进入。成功/失败仍用左上角实时截图（未抛竿基准，仅内存），不落盘。
- 控制台功能页新增“截图到 debug”按钮：`BitBltScreenCapture.Capture`（PrintWindow）截当前游戏窗口，保存到 `%AppData%\NG_bear\debug\console_shot_yyyyMMdd_HHmmss_fff.png`，控制台覆盖也不会截成控制台。
- 全自动钓鱼支持次数：控制台输入 1~999，达标停止，未达标自动进入下一轮；连续失败 3 次仍提前停止。
- F12 停止任务：`HudConsoleWindow` 注册，钓鱼运行期间生效，停止并释放按键。
- 修复“全自动次数”输入框无法输入：控制台键盘钩子默认吞掉所有按键，焦点在 `FishingCountBox` 时改为放行给 WPF。
- F6 灵敏度：轮询 100ms → 40ms；`GetAsyncKeyState` 同时读高位（当前按住）和低位（上次查询以来按下过），短按不再漏；同一轮每个键只采样一次，避免低位锁存被多绑定消耗。
- 节奏缓冲：抛竿后 1.5s 稳定期不判上钩、上钩后 150ms 再收杆、松手后至少 250ms 再重按、重抛间隔 1.5s。
- 钓鱼中检测到地图 / 背包 / 聊天 / 容器 / 熔炉界面（2 帧确认）立即松手并停止本轮。
- 实机验收：用日志 `钓鱼` 分类的“等待上钩指标 / 收杆指标”校准阈值。
- 验证：`dotnet build` 0 警告 0 错误；`scripts/run-tests.ps1` 116 / 116 通过。
- 回滚：删除 `core/Fishing/`，移除 `App.xaml.cs` 注册、`HudManager` / `HudConsoleCoordinator` 构造参数、控制台钓鱼区块，撤销 `IGameInputService` / `ActionKit` / `NativeMethods` 新增方法。

### 2026-11-27 适配官方启动器（NetcraftLauncher）

- 背景：游戏新增官方启动器 `NetcraftLauncher`（`updater.exe`，独立进程），不再点开就直达游戏；
  原流程会拉起启动器后等 30 秒 `netcraft.exe`，更新稍久就报启动超时。
- 行为：主界面改为「只挂载已进入的游戏」——不再拉起启动器、不再保存/选择游戏路径；
  没有 `netcraft.exe` 进程时提示用户先通过官方启动器进入游戏；进程已存在但主窗口未就绪时最多等 30 秒。
- `WindowManager.FindWindow` 收紧为只认 `GameProfile.MainWindowClass`，删除「第一个可见窗口」兜底，
  避免把启动器 / 更新器 / CEF 弹窗误绑成游戏窗口。
- 文件：`Views/Windows/MainWindow.xaml(.cs)`、`core/Window/WindowManager.cs`、`core/GameProfile.cs`、
  README 与交接文档；删除 `game_path.txt` 相关 UI 与读写。
- 回滚：恢复 `OnToggleRunClick` 的 `Process.Start` 分支与路径选择 UI，并恢复 `FindWindow` 的 `firstVisible` 兜底。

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
- 测试：164 / 164 通过；构建 0 警告（2026-12-03 启动页 / 账号页改造后验证）。
- 统一尺度能力：`ViewportMetrics` 提供参考尺寸/ScaleX/ScaleY/异常检测；`ScaledTemplateCache` 提供有界缩放缓存；聊天与钓鱼的缩放模板匹配统一走 `RoiMatcher.Find`。
- 新增功能文件：`Views/Pages/SettingsView`、`Views/Hud/NotificationHudView`、`core/Hud/NotificationService`（随本次提交入库）。
- HudManager 约 1060 行；原拆分计划已清理，当前没有执行中的拆分计划。
- 钓鱼初版（2026-11-27）已实现：单轮托管 + 自动重抛 3 次；实机验收时按日志指标校准阈值。

### 已知问题

| 问题 | 影响 | 处理 |
| --- | --- | --- |
| `chat_open_template.png` 可能过期 | 聊天识别失败 → 日志 HUD 常显 | 1771×993 真帧已验证：固定 1.0 = 0.8487、动态 0.9301 = 0.8185；开发机 1904×1067 需继续观察 |
| 仅前台识别 | 切走程序识别暂停 | 设计取舍 |
| 游戏更新改模板/窗口类名 | 识别失效 | 更新 `Assets/Templates` / `GameProfile.MainWindowClass` |
| 官方启动器更新/进入游戏 | 辅助不参与 | 用户自行进入游戏后再挂载 |
| 后台输入依赖 Hook 插件 | 不装插件按键可能不驱动角色 | UI 已提示，不恢复主程序注入 |
| 账号密码明文 | 本机泄露风险 | 交接说明；加密需迁移 |
| HudManager 过大 | 修改易回归 | 按计划拆分，避免同时改时序 |
| 钓鱼阈值未实机校准 | 上钩/变色可能误判或漏判 | 按日志“等待上钩指标 / 收杆指标”调 `FishingController` 常量 |
| 游戏以管理员运行 | SendInput 被 UIPI 阻止，长按无效 | 辅助同样以管理员身份启动 |
| `world_hud_template.png` 状态机 ROI 仍偏窄 | InWorld 长线备用证据可能漏检 | 钓鱼模式已改用归一化 ROI（1771×993 实测 0.8180）；状态机 ROI `(0.90,0.78,0.10,0.20)` 与阈值 0.85 未在本次范围内，留待阶段 2/4 |
| 阶段 1B 已过真实帧匹配与开发机全流程，尚未在虚拟机跑完整 UI 流程 | 1771×993 下的 HUD、状态机联动、钓鱼自动化实机行为未复测 | 开发机 1904×1067 已验证通过（2026-12-02）；仍需用新构建在 1771×993 环境复测聊天开关与钓鱼，`[钓鱼识别]` 地图图标应 ≥0.8 |
| 历史工作区未提交 | 丢失风险 | 已随 2026-11-27 提交解决 |

### V1 顺序

1. 先补齐现有功能（含实机验收 11-22 改动）。
2. 钓鱼。
3. 主窗口 WPF-UI 布局优化（2026-12-03 完成）。
4. 启动页截图设置 + 账号管理表格化（2026-12-03 完成）。
5. 找怪（日常任务）：V1 暂缓，需外部训练 YOLO 模型，预定 V3 加入。
6. 脚本编辑器。

不做：自动登录、自动行走/导航、纯视觉寻路。

### 深挖索引（按需读取，不要全量扫）

| 需要什么 | 读哪里 |
| --- | --- |
| 完整架构、三条链路细节、历史、交接清单 | `docs/开发交接文档.md` |
| 布局 / 样式的准确叫法与项目实际用法 | `docs/布局与样式术语表.md` |
| 11-21 重构细节、行为变化、回滚 | 已清理，可用 `git show 5cc6bf5:docs/重构修改文档.md` 查看 |
| 实机验收项 | 已清理，可用 `git show 5cc6bf5:docs/测试清单.md` 查看 |
| HudManager 拆分 | 暂无计划文件，按需重新规划 |
| 状态机设计意图 | 以 `core/StateMachine/` 与交接文档为准 |
| 取帧/模板/OCR | `core/Platform/FrameHub.cs`、`core/Vision/`、`core/Recognition/PaddleOcrEngine.cs` |
| 坐标/地图/标点 | `core/Map/`、`ViewModels/MapViewModel.cs` |
| 输入/自动化/切号 | `core/MultiInstance/GameInputService.cs`、`core/Automation/`、`core/Account/AccountSwitcher.cs` |
| HUD 显隐/生命周期 | `core/HudManager.cs`、`core/Hud/HudVisibilityPolicy.cs` |
| 构建/测试入口 | `NG_bear.csproj`、`scripts/run-tests.ps1` |
| 发布/安装入口 | `scripts/publish-release.ps1`、`installer/NG_bear.iss`、`installer/README.txt`；版本改 `NG_bear.csproj` 的 `<Version>` |
| 发布产物（不入库） | `artifacts/publish/win-x64`、`artifacts/release/NG_bear_Setup_v<版本>_x64.exe`、`README.txt` |
