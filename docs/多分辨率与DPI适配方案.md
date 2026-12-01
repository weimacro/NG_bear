
# 多分辨率 / DPI 适配基准方案（v1.1 合并版）

> 文档版本：v1.1（2026-12-01）
> 文档状态：后续开发唯一基准；**代码尚未按本文实施**
> 合并来源：
> - 原《多分辨率与DPI适配方案》v1.0（系统基线：坐标系、规则、DPI/HUD、测试矩阵；内容已合并至本文件）
> - [视觉模板尺度适配与聊天窗口识别修复方案](../AITask/视觉模板尺度适配与聊天窗口识别修复方案.md)（执行编排：阶段 0 调查、聊天优先、阶段门禁、交付报告）
> 替代关系：本文件是后续唯一执行基准；AITask 文档仅保留为历史参考，不再单独维护。
> 阶段 0 调查：[阶段0-调查报告.md](../AITask/阶段0-调查报告.md)
> 触发事故：2026-12-01，朋友机器（1920×1080、系统缩放 100%）聊天关闭模板 `chat_closed` 未命中，日志 HUD 不显示
> 关联文档：[开发交接文档](./开发交接文档.md) · [AI 开发日志](./AI开发日志.md)

---

## 0. 结论与使用方式

### 0.1 一句话

这次不是“某个模板坏了”，而是**识别链路同时混用了「客户区像素」「参考分辨率像素」「固定缩放尺度」三套语义**：模板在 1904×1067 的客户区采集，朋友机器客户区是 1771×993，游戏 UI 随客户区线性缩放到约 **0.930**，而现有匹配主路径仍然按 **1.0** 找，固定兜底里又没有 0.93，最终小图标置信度不足。

### 0.2 三条铁律

1. **坐标只有一个来源：当前帧的客户区像素。** 不允许用桌面分辨率、窗口外框尺寸、WPF 逻辑尺寸代替客户区尺寸。
2. **尺度只有一个入口：`ViewportMetrics`。** 任何识别器不得自己写 `0.93`、`0.85`、`1.15` 这类常量，也不得各自实现“客户区 ÷ 参考尺寸”。
3. **运行时尺度是主路径，固定尺度只能兜底。** 固定尺度集合永远无法覆盖连续变化的窗口尺寸；固定集合只用于“运行时尺度失效后的最后尝试”。

### 0.3 五个必须先定的决策

| # | 决策 | 结论 |
| --- | --- | --- |
| D1 | 统一尺度怎么算 | **`min(scaleX, scaleY)` 为主尺度**；当 X/Y 偏差 >3% 时，把 `max(scaleX, scaleY)` 作为第二候选；两者都可带 ±2% 邻域。用 1600×1067、2560×1080 实测后再固化规则 |
| D2 | 匹配入口怎么放 | **一个公共入口，两种内部策略**：公共入口仍是 `TemplateProbe.Tick`；内部提供“参考空间匹配（小图标）”和“缩放模板匹配（大模板）”两个方法，坐标换算与缓存只有一份 |
| D3 | 第一阶段改多少 | **只做聊天最小闭环**：最小 `ViewportMetrics` + `ChatWindowMonitor` + `FishingModeRecognizer` 聊天证据 + 为状态机/钓鱼提供独立聊天 ROI；不碰状态机主逻辑、切号、钓鱼干扰 |
| D4 | `chat_open` ROI 怎么改 | **先实测复现 y≈0.665，再改 ROI**；不允许直接把 0.665 写死；`chat_open` 与 `chat_closed` 使用各自 ROI |
| D5 | DPI 什么时候处理 | **不阻塞聊天修复**：阶段 0 只记录当前实际 DPI 感知级别；manifest 与 HUD 物理/DIP 验证放到阶段 3 |

### 0.4 阶段总览

| 阶段 | 目标 | 主要改动 | 退出标准 |
| --- | --- | --- | --- |
| **阶段 0** | 调查与复现 | 不改代码；读代码、抓真实帧、测分数、确认 ROI/DPI | 输出调查报告与前后分数表 |
| **阶段 1** | 聊天最小闭环 | 最小 `ViewportMetrics`、`ChatWindowMonitor`、`FishingModeRecognizer` 聊天证据、独立 ROI | 1771×993 下聊天 Closed/Open 稳定、日志 HUD 正常；build + 原有测试全绿 |
| **阶段 2** | 统一匹配能力 | `TemplateProbe` 运行时尺度、有界缓存、`MatchResult.Scale`、统一坐标契约；迁移 InWorld、钓鱼干扰、账号切换 | 两台机器 + 合成 0.93/1.0/1.35 测试通过 |
| **阶段 3** | 鲁棒性 | 小图标参考空间匹配、OCR/账号行高像素阈值、模板健康/清单、DPI/HUD、诊断包 | 1280×720 ~ 2560×1440、100% ~ 200% DPI 通过 |
| **阶段 4** | 矩阵与发布 | 两机 + 多窗口尺寸 + DPI + 多开；完整回归；发布门禁 | 矩阵全绿，交付报告完整 |

### 0.5 新成员阅读路径

1. 先读第 0、1、2 节：理解事故、五个坐标系和五个决策。
2. 再读第 4.4 节：记住 R1~R12，这是 PR 的硬门槛。
3. 改识别代码前读第 5.2~5.7 节：尺度入口、两种策略、缓存、像素阈值。
4. 提 PR 前读第 8.2 节：按清单附证据，避免“只在我机器上能跑”。

---

## 1. 事故复盘：1080p 机器日志 HUD 不显示

### 1.1 现场数据

| 项目 | 开发机 | 朋友机 |
| --- | --- | --- |
| 桌面分辨率 | 1920×1200 | 1920×1080 |
| 系统缩放 | 100% | 100% |
| 游戏客户区 | 1904×1067（模板采集基准） | 1771×993（截图实测） |
| 宽高比 | 1.7844 | 1.7835 |
| 客户区宽比 `1771 / 1904` | 1.000 | **0.9301** |
| 客户区高比 `993 / 1067` | 1.000 | **0.9306** |

> `1771×993` 是“客户区”尺寸，不是桌面分辨率。屏幕 1920×1080 的机器，窗口化运行游戏时客户区通常会小于 1920×1080，具体取决于窗口边框、标题栏和是否最大化。

### 1.2 根因链

```text
朋友机 1920×1080、100% 系统缩放
  → 游戏窗口化，客户区 1771×993
  → 游戏 UI 随客户区线性缩放：1771 / 1904 ≈ 0.930
  → ChatWindowMonitor 主路径按 1.0 匹配
  → 兜底固定尺度是 {0.85, 1.15, 1.35}，没有 0.93
  → 38×30 的 chat_closed 模板最近候选是 1.0（差约 7%）或 0.85（差约 9%）
  → CCoeffNormed 置信度低于阈值 0.8，判定未命中
  → ChatWindowState 从未进入 Closed
  → 非钓鱼场景下 HudVisibilityPolicy.ShouldShowLog 只在 Closed 时返回 true
  → 日志 HUD 不显示
```

对应代码：

- 聊天识别固定兜底：[ChatWindowMonitor.cs](../core/Recognition/ChatWindowMonitor.cs#L45)
- 聊天识别主路径 `1.0`：[ChatWindowMonitor.cs](../core/Recognition/ChatWindowMonitor.cs#L153-L184)
- 日志 HUD 只在聊天关闭时显示：[HudVisibilityPolicy.cs](../core/Hud/HudVisibilityPolicy.cs#L44-L47)

### 1.3 为什么现有兜底没救回来

`ChatWindowMonitor` 的固定兜底尺度是 `{0.85, 1.15, 1.35}`，且只在 1.0 连续失败 1.5 秒后才尝试一次。朋友机器的实际尺度是 `0.930`：

| 候选尺度 | 与 0.930 的相对误差 | 38×30 模板缩放后尺寸 | 结果 |
| --- | --- | --- | --- |
| 0.85 | 8.6% | 32.3×25.5 | 模板偏小，置信度不足 |
| **0.93（实际）** | 0% | 35.3×27.9 | 应命中，但不在候选集 |
| 1.00 | 7.0% | 38×30 | 模板偏大，置信度不足 |
| 1.15 | 23.7% | 43.7×34.5 | 明显偏大 |

小模板对尺度误差非常敏感：`chat_closed` 只有 38×30，7% 的尺度误差意味着边缘错开 2~3 像素；对 `CCoeffNormed` 来说，这足以把分数压到阈值以下。

### 1.4 这不是单点 Bug：同类风险清单

| 模块 | 当前尺度策略 | 风险 |
| --- | --- | --- |
| `ChatWindowMonitor` | 1.0 主路径 + 固定 `{0.85,1.15,1.35}` 兜底 | **已发生**：0.93 机器不命中 |
| `GameStateMachine` | `StateTemplate` 只按 1.0 匹配；InWorld 另有比例像素探针 | `world_hud` 备用证据在非基准尺寸下失效；登录模板可能失效 |
| `FishingModeRecognizer` | 地图图标 `{0.8,1.0,1.25}`；聊天按钮只按 1.0 | 0.93 机器聊天证据缺失，模式判定 Unknown |
| `FishingController` 干扰界面探针 | 未配置 `Scales`，只按 1.0 | 地图/背包/容器/熔炉界面在非基准尺寸下漏检 |
| `LoginScreenMonitor` | `TemplateProbe` 未配置 `Scales` | 登录界面若也随客户区缩放，输入框锚点会偏 |
| `AccountSwitcher` | 固定 `{0.9,1.1}` 缩放模板；校验行高 60px | 切号点击点与 OCR 校验行在非基准尺寸下偏移/裁字 |
| `CoordinateRecognizer` | ROI 用比例，但文字行阈值是绝对像素 | 小窗口下文字像素数不足、膨胀核过大/过小 |
| HUD 布局 | 比例布局，已基本正确 | DPI 感知级别未显式声明，跨屏移动可能被系统虚拟化 |

> 两个“不是分辨率”的干扰项：`Assets/Templates/in_world/world_hud_template.png` 在基线上就存在不命中的已知问题；`chat_open_template.png` 也可能过期。**运行时尺度不能修复过期模板**，阶段 0/3 必须先做模板健康检查，避免把模板问题误判成分辨率问题。

---

## 2. 基础概念：五个坐标系

### 2.1 坐标系定义

| 编号 | 名称 | 单位 | 典型来源 | 谁使用 |
| --- | --- | --- | --- | --- |
| S | 屏幕物理像素 | px | `GetClientScreenRect`、`SetWindowPos`、`CopyFromScreen` | 窗口跟随、HUD 定位、屏幕直采 |
| C | 游戏客户区像素 | px | 截图 `Mat` 的坐标；`Mat.Width/Height` | **所有识别、ROI、匹配结果、点击坐标** |
| R | 参考客户区像素 | px | 模板采集时的客户区，当前基准 `1904×1067` | 模板尺寸、像素阈值常量、ROI 调参记录 |
| N | 归一化比例 | 0~1 | `RectangleF` ROI、`OverlayLayout` | ROI、HUD 比例布局 |
| D | WPF 逻辑像素（DIP） | DIP | `ActualWidth`、`Width`、`Canvas.Left` | XAML 布局、动画、字体 |

### 2.2 三个“分辨率”不是一回事

1. **桌面分辨率**：显示器/桌面大小，例如 1920×1080。它不决定游戏 UI 大小。
2. **游戏客户区**：游戏实际渲染区域，例如 1771×993。**它才决定游戏 UI 缩放。**
3. **系统 DPI 缩放**：Windows 显示设置里的 100% / 125% / 150%。它影响 Win32 坐标是否被虚拟化、WPF 的 DIP 换算，但不等于游戏 UI 缩放。

> 本次事故中系统缩放两边都是 100%，问题仍然发生，说明**不能用 DPI 缩放解释游戏 UI 缩放**。

### 2.3 换算公式

以当前模板基准 `R = 1904×1067` 为例：

```text
scaleX = clientWidth  / 1904
scaleY = clientHeight / 1067

主尺度 primary = min(scaleX, scaleY)
当 |scaleX - scaleY| > 0.03 时，追加第二候选 secondary = max(scaleX, scaleY)
两者都夹到 [0.50, 2.50]

参考像素 → 客户区像素：clientPx = round(referencePx * scale)
客户区像素 → 参考像素：referencePx = clientPx / scale
```

为什么用 `min` 作为主尺度：

- 当前事故两台机器的 X/Y 比例几乎一致（0.9301 vs 0.9306），`min` 与均值/高度/宽度方案结果相同；
- 非等比窗口下，`min` 是保守选择，避免模板被放大到超出搜索区域；
- 当 X/Y 偏差超过 3%，说明窗口不是等比缩放，**不能假设某一根轴一定正确**；此时把 `max` 作为第二候选，用真实帧的匹配分数决定。

### 2.4 代码中的坐标语义（现状）

- `BitBltScreenCapture` 明确返回“客户区坐标系”的 `Mat`，并裁掉标题栏/边框：[BitBltScreenCapture.cs](../core/Capture/BitBltScreenCapture.cs#L185-L233)
- `FrameHub` 只把这一帧发布给所有识别器：[FrameHub.cs](../core/Platform/FrameHub.cs#L149-L177)
- `RoiMatcher` 把比例 ROI 换算成当前帧像素：[RoiMatcher.cs](../core/Vision/RoiMatcher.cs#L35-L50)
- HUD 统一窗口按客户区物理像素铺满：[HudWindowFollower.cs](../core/Hud/HudWindowFollower.cs#L118-L140)
- WPF 内部用 DIP，部分代码已做换算：[AccountHudView.xaml.cs](../Views/Hud/AccountHudView.xaml.cs#L205-L214)、[MapHudView.xaml.cs](../Views/Hud/MapHudView.xaml.cs#L134-L140)

---

## 3. 现状盘点（代码审计）

### 3.1 已经做对的部分

| 项 | 现状 | 结论 |
| --- | --- | --- |
| 截图坐标 | 统一为客户区像素，裁剪掉非客户区 | 保持，不要改 |
| ROI | 统一 `RectangleF` 比例 + `RoiMatcher` | 保持，新增 ROI 必须用比例 |
| HUD 布局 | `OverlayLayout` 存比例，不存像素 | 保持 |
| 像素探针 | `BrightRatio` 用比例面积统计 | 天然抗分辨率变化 |
| 钓鱼气泡/鱼竿阈值 | 相对基线、比例区域 | 基本抗分辨率变化 |
| 模板解码 | `TemplateStore` 一图一解码 | 保持 |

### 3.2 风险点逐项表

| # | 位置 | 现状 | 风险 | 处理阶段 |
| --- | --- | --- | --- | --- |
| A1 | [TemplateProbe.cs](../core/Vision/TemplateProbe.cs#L23-L24) | `Scales` 为空时只跑 1.0 | 所有未显式配置尺度的探针都只适配基准尺寸 | 阶段 2 |
| A2 | [TemplateProbe.cs](../core/Vision/TemplateProbe.cs#L148-L161) | 按固定 scale 缩放模板并缓存 | 尺度连续变化时缓存无界；缩小模板损失细节 | 阶段 2/3 |
| A3 | [ChatWindowMonitor.cs](../core/Recognition/ChatWindowMonitor.cs#L45) | 固定兜底 `{0.85,1.15,1.35}` | 0.93 不在集合，事故根因 | **阶段 1** |
| A4 | [GameStateMachine.cs](../core/StateMachine/GameStateMachine.cs#L267-L268) | `Find` 只用模板原尺寸 | 世界内/登录状态在非基准尺寸下失效 | 阶段 2 |
| A5 | [FishingModeRecognizer.cs](../core/Fishing/FishingModeRecognizer.cs#L44-L56) | 地图固定多尺度；聊天只 1.0；聊天 ROI 为左下 35%×20% | 聊天证据在 0.93 下缺失；ROI 位置需实机复核 | **阶段 1** |
| A6 | [FishingController.cs](../core/Fishing/FishingController.cs#L328-L335) | 干扰界面探针未配 `Scales` | 钓鱼时地图/背包/容器界面漏检 | 阶段 2 |
| A7 | [AccountSwitcher.cs](../core/Account/AccountSwitcher.cs#L82-L87) | 固定 `{0.9,1.1}` 缩放模板 | 与运行时尺度不匹配；缩放模板常驻内存 | 阶段 2 |
| A8 | [AccountSwitcher.cs](../core/Account/AccountSwitcher.cs#L20) | 校验行高固定 60px | 小窗口裁字、大窗口带入无关内容 | 阶段 3 |
| A9 | [CoordinateRecognizer.cs](../core/Map/CoordinateRecognizer.cs#L30-L45) | ROI 比例；文字行阈值绝对像素 | 小窗口文字像素数不足；膨胀核尺寸不匹配 | 阶段 3 |
| A10 | [app.manifest](../app.manifest) | 未声明 DPI 感知 | 不同系统/兼容性设置下 Win32 坐标可能被虚拟化 | 阶段 3 |
| A11 | 模板资产 | 基准尺寸未登记，存在过期模板 | 新模板可能在别的尺寸采集，运行时尺度算错 | 阶段 3 |
| A12 | 测试 | 假窗口固定 800×600，无跨尺度用例 | 回归无法提前发现 | 阶段 1/2 |

### 3.3 测试覆盖缺口

- [ChatWindowMonitorTests.cs](../tests/NG_bear.Tests/ChatWindowMonitorTests.cs#L346-L370) 的假窗口固定 `800×600`，无法覆盖 0.93 / 1.35 等真实客户区。
- [TemplateProbeTests.cs](../tests/NG_bear.Tests/TemplateProbeTests.cs#L16-L30) 只测了固定 `Scales`，没有“运行时尺度”和“尺度缓存”用例。
- 没有用真实模板资产做“参考帧缩放到 0.93 / 1.35 后仍能命中”的离线回归。

---

## 4. 设计目标、边界与硬性规则

### 4.1 目标

1. 同一份程序，在 **1280×720 ~ 2560×1440 客户区**、**100% ~ 200% 系统 DPI** 下，核心识别功能一致可用。
2. 识别结果不依赖“开发机恰好是 1904×1067”。
3. 新增识别功能时，开发者不需要重复思考尺度问题，默认走统一入口。
4. 任何跨尺寸失效都能从日志定位：客户区尺寸、尺度、模板、ROI、置信度、命中位置。

### 4.2 非目标

- 不重构整个视觉识别系统；
- 不重写现有状态机；
- 不重新设计截图系统；
- 不为每种分辨率制作独立模板包；
- 不通过全面降低匹配阈值掩盖尺度问题；
- 不一次性迁移全部模板；只迁移确实受尺度影响的模板，避免为了“统一”而扩大改动面；
- 不引入没有实际职责的新服务层/管理器层；
- 不修改与本次问题无关的业务功能。

### 4.3 支持范围

| 维度 | 支持 | 尽力而为 | 明确不支持 |
| --- | --- | --- | --- |
| 客户区宽度 | 1280 ~ 2560 | 1024 ~ 3200 | < 960 |
| 客户区高度 | 720 ~ 1440 | 600 ~ 1800 | < 540 |
| 系统 DPI | 100% ~ 200% | 250% | 非整数缩放导致的 Win32 虚拟化 |
| 窗口模式 | 窗口化、最大化、无边框 | 独占全屏 | 游戏最小化时识别 |

> 超出范围时程序不应崩溃或误判：识别器返回 `Unknown`，日志输出一次“不支持的分辨率”警告。

### 4.4 硬性规则（PR 检查用）

| 编号 | 规则 | 反例 |
| --- | --- | --- |
| **R1** | 识别输入只用客户区像素；不得用桌面分辨率/窗口外框/WPF 尺寸推算 | `GetSystemMetrics(SM_CXSCREEN)` 参与模板缩放 |
| **R2** | 新 ROI 一律用 0~1 比例；不得写死像素矩形 | `new Rectangle(0, 800, 350, 200)` |
| **R3** | 尺度只从 `ViewportMetrics.FromFrame(frame)` 取；不得各模块自算 | `frame.Width / 1904.0` 散落在识别器里 |
| **R4** | 固定尺度只能作为兜底；主路径必须是运行时尺度 | 只给 `Scales = {0.9, 1.1}` |
| **R5** | 绝对像素阈值必须经 `scale` 换算；阈值不得“拍脑袋”固定 | `MinTextRowPixels = 500` 不随尺度变化 |
| **R6** | 模板必须在参考客户区采集并登记；换尺寸采集必须登记参考尺寸 | 在 1771×993 截了新模板，直接覆盖旧文件 |
| **R7** | 禁止用降低阈值掩盖尺度/ROI 问题 | 把 `0.8` 改成 `0.55` 让日志变绿 |
| **R8** | 新识别/改识别必须提交跨尺寸测试证据 | 只在开发机 1904×1067 点一遍 |
| **R9** | 一个探针只在一个识别线程使用；尺度缓存必须按帧计算，不得全局单例 | 全局 `static double _scale` 被多开窗口共用 |
| **R10** | 窗体和 HUD 不得同时用 WPF 尺寸属性与 `SetWindowPos` 控制同一窗口 | 同一窗口既改 `Width` 又 `MoveWindow` |
| **R11** | 参考空间匹配与缩放模板匹配不得混用坐标换算；两种策略必须分别测试 | 把参考空间坐标直接当客户区坐标点击 |
| **R12** | 匹配失败只能降低置信度或输出 `Unknown`；不得仅因失败直接判定 Closed/正常 | 两个模板都没命中就判定“聊天已关闭” |

---

## 5. 目标架构

### 5.1 分层

```text
┌─────────────────────────────────────────────────────────────┐
│ 业务层：状态机 / 聊天 / 登录 / 钓鱼 / 切号 / 坐标 OCR          │
│ 只消费 TemplateProbe / RoiMatcher / ViewportMetrics 的结果     │
└───────────────────────────┬─────────────────────────────────┘
                            │
┌───────────────────────────▼─────────────────────────────────┐
│ 匹配层：TemplateProbe（一个公共入口，两种内部策略）            │
│   ├─ 参考空间匹配：小图标放 ROI，匹配原尺寸模板               │
│   └─ 缩放模板匹配：大模板按尺度缩放，在原 ROI 内匹配           │
│ 运行时尺度主路径 → ±2% 邻域 → 固定兜底                        │
└───────────────────────────┬─────────────────────────────────┘
                            │
┌───────────────────────────▼─────────────────────────────────┐
│ 观测层：ViewportMetrics（客户区宽高 / 参考宽高 / 尺度 / 换算） │
│ 唯一事实来源：当前帧 Mat.Width / Mat.Height                   │
└───────────────────────────┬─────────────────────────────────┘
                            │
┌───────────────────────────▼─────────────────────────────────┐
│ 取帧层：FrameHub → BitBltScreenCapture（客户区像素）           │
└─────────────────────────────────────────────────────────────┘
```

### 5.2 唯一尺度入口 `ViewportMetrics`

建议新增 `core/Vision/ViewportMetrics.cs`：

```csharp
using System;
using System.Collections.Generic;

namespace NG_bear.core.Vision
{
    /// <summary>
    /// 当前帧的客户区尺度快照。所有识别器只从这里取尺度，不得自行计算。
    /// 线程约定：值类型、不可变，可跨线程传递。
    /// </summary>
    public readonly record struct ViewportMetrics(int ClientWidth, int ClientHeight)
    {
        // 模板采集基准：所有模板默认按这个客户区采集。
        // 修改此常量 = 全量模板重采集，必须走模板变更流程。
        public const int ReferenceWidth = 1904;
        public const int ReferenceHeight = 1067;

        // 非等比告警 / 第二候选阈值
        public const double AspectWarnDelta = 0.01;
        public const double AspectSecondCandidateDelta = 0.03;

        public double ScaleX => ClientWidth / (double)ReferenceWidth;
        public double ScaleY => ClientHeight / (double)ReferenceHeight;

        /// <summary>主尺度：保守取较小轴；夹到支持范围。</summary>
        public double PrimaryScale
            => Math.Clamp(Math.Min(ScaleX, ScaleY), 0.50, 2.50);

        /// <summary>第二候选：仅当 X/Y 偏差较大时使用。</summary>
        public double SecondaryScale
            => Math.Clamp(Math.Max(ScaleX, ScaleY), 0.50, 2.50);

        public double AspectDelta => Math.Abs(ScaleX - ScaleY);

        public bool IsAspectWarning => AspectDelta > AspectWarnDelta;
        public bool IsAspectMismatch => AspectDelta > AspectSecondCandidateDelta;
        public bool IsReference => Math.Abs(PrimaryScale - 1.0) < 0.005;

        public static ViewportMetrics FromFrame(OpenCvSharp.Mat frame)
            => new(frame.Width, frame.Height);

        public int ToClientPx(int referencePx)
            => Math.Max(1, (int)Math.Round(referencePx * PrimaryScale));

        public double ToClientPx(double referencePx)
            => referencePx * PrimaryScale;

        public double ToReferencePx(double clientPx)
            => clientPx / PrimaryScale;

        /// <summary>主尺度 + 邻域；非等比时追加第二候选。</summary>
        public IReadOnlyList<double> BuildScaleCandidates(double tolerance = 0.02)
        {
            var scales = new List<double> { PrimaryScale };
            if (IsAspectMismatch) scales.Add(SecondaryScale);

            AddNeighbors(scales, PrimaryScale, tolerance);
            if (IsAspectMismatch) AddNeighbors(scales, SecondaryScale, tolerance);

            return scales;
        }

        private static void AddNeighbors(List<double> scales, double center, double tolerance)
        {
            scales.Add(Math.Clamp(center * (1 - tolerance), 0.50, 2.50));
            scales.Add(Math.Clamp(center * (1 + tolerance), 0.50, 2.50));
        }
    }
}
```

设计要点：

- 输入永远是 `frame.Width/Height`，不是窗口矩形，也不是桌面分辨率。
- 参考尺寸优先放在 `ViewportMetrics` 常量；如果现有视觉配置已有统一入口，则扩展它，不新增重复配置系统。
- 不新增“尺寸变化轮询”；尺度随取帧计算，窗口尺寸变化自然反映到下一帧。
- `PrimaryScale` 用 `min`，避免模板被放大到超出搜索区域；非等比时用 `SecondaryScale` 兜底。
- `AspectDelta > 1%` 必须输出警告；`> 3%` 时不允许静默只用一个尺度，必须记录并尝试第二候选。
- `BuildScaleCandidates` 只在主尺度失败时使用，避免每帧多倍开销。

### 5.3 一个公共入口，两种内部策略

`TemplateProbeConfig` 增加：

```csharp
public enum TemplateMatchStrategy
{
    /// <summary>小图标：裁剪 ROI 放大到参考空间，用原尺寸模板匹配。</summary>
    ReferenceSpace,

    /// <summary>大模板：按尺度缩放模板，在原 ROI 内匹配。</summary>
    ScaledTemplate,
}

public sealed class TemplateProbeConfig
{
    // 原有字段保持不变
    public TemplateMatchStrategy Strategy { get; init; } = TemplateMatchStrategy.ScaledTemplate;
    public bool UseRuntimeScale { get; init; } = true;
    public double ScaleTolerance { get; init; } = 0.02;
    public IReadOnlyList<double> FallbackScales { get; init; } = Array.Empty<double>();
    public int MaxCachedScales { get; init; } = 12;
}
```

匹配流程：

```text
Tick(frame)
  1. viewport = ViewportMetrics.FromFrame(frame)
  2. scales = UseRuntimeScale ? [viewport.PrimaryScale] : [1.0]
  3. 主尺度未命中且允许兜底时：
       scales += viewport.BuildScaleCandidates(ScaleTolerance)
       scales += FallbackScales（去重、夹到 [0.5, 2.5]）
  4. 每个 scale：
       - Strategy == ReferenceSpace → FindReferenceSpace(...)
       - Strategy == ScaledTemplate  → FindScaledTemplate(...)
  5. 取最高置信度；记录 Last.Scale
```

关键约束：

- **稳态只跑 1 档运行时尺度**，性能与现状基本一致。
- 邻域尺度和固定兜底只在“主尺度未命中”时追加；全帧模板的兜底仍受原节流控制。
- 两种策略的坐标换算只写在 `TemplateProbe` 内部，业务层拿到的永远是最佳结果与客户区坐标。
- `MatchResult` 增加 `Scale`，日志才能区分“尺度没覆盖”和“模板坏了”。

### 5.4 参考空间匹配（小图标）

适用对象：`chat_closed`（38×30）、`chat_open`（19×19）、`world_hud`（38×42）、`login_button`（25×25）这类小模板。

```text
S = 当前搜索矩形（客户区像素）
s = 使用的尺度
refRect = Round(S * (1 / s))
refImage = Resize(frame[S], refRect.Size, Cubic)
m = matcher.Find(refImage, originalTemplate, threshold)   // 1.0
clientX = S.X + round(m.X * s)
clientY = S.Y + round(m.Y * s)
clientW = round(template.Width  * s)
clientH = round(template.Height * s)
```

优点：保留模板原始像素细节，避免缩小模板造成的边缘模糊；小 ROI 放大成本低。
限制：只对小模板开启；参考空间匹配只允许用于小 ROI，**禁止对整帧使用**；放大后的阈值可能需要按模板单独标定；必须与缩放模板方案做 A/B 对比，不能凭感觉选择。

### 5.5 缩放模板匹配（大模板）

适用对象：`map_open`（317×48）、背包/容器标题、文字或较大图形模板。

```text
S = 当前搜索矩形（客户区像素）
templateS = Resize(originalTemplate, round(size * s))
m = matcher.Find(frame[S], templateS, threshold)
clientX = S.X + m.X
clientY = S.Y + m.Y
clientW = round(template.Width  * s)
clientH = round(template.Height * s)
```

优点：不需要放大整个 ROI，大区域处理成本低；保持现有匹配流程。
限制：缩小模板会损失细节，小图标不优先使用；缩放插值方式需要实测定标。

### 5.6 尺度缓存、量化与迟滞

当前 `TemplateProbe.GetTemplate(scale)` 用 `double` 直接做 key，窗口尺寸连续变化会导致缓存无限增长。建议：

```csharp
// 量化到 0.005；1.0 附近直接用原模板
double key = Math.Round(scale / 0.005) * 0.005;
if (Math.Abs(key - 1.0) < 0.005) return original;
```

- 每个探针最多缓存 `MaxCachedScales` 个缩放模板（建议 12），超出按最近最少使用清理。
- 缓存键 = 模板 ID + 匹配策略 + 量化尺度；同一模板和尺度不重复缩放。
- 窗口拖动/缩放时客户区尺寸连续变化：量化后通常只会产生少数几档。
- 尺度变化时旧 Mat 必须释放；程序退出时统一释放；禁止使用已释放的 Mat。
- 不要为了缓存引入复杂框架；模板数量少时简单字典即可。

### 5.7 绝对像素阈值换算

以下常量目前是“参考分辨率像素”，必须经过 `viewport.ToClientPx(...)`：

| 位置 | 常量 | 当前值 | 换算规则 | 0.93 时 | 1.35 时 |
| --- | --- | --- | --- | --- | --- |
| [CoordinateRecognizer.cs](../core/Map/CoordinateRecognizer.cs#L39-L45) | `TextMaskDilateSize` | 5 | `scale` | 5 | 7 |
| 同上 | `MinTextRowPixels` | 500 | `scale²`（文字像素面积） | 432 | 911 |
| 同上 | `MinTextColPixels` | 3 | `scale` | 3 | 4 |
| 同上 | `TextLinePadding` | 6 | `scale` | 6 | 8 |
| [CoordinateRecognizer.cs](../core/Map/CoordinateRecognizer.cs#L32) | `RoiMinHeight` | 64 | `scale`，下限 32 | 60 | 86 |
| [AccountSwitcher.cs](../core/Account/AccountSwitcher.cs#L20) | `RowHeight` | 60 | `scale` | 56 | 81 |

实现建议：

```csharp
ViewportMetrics viewport = ViewportMetrics.FromFrame(frame);

int dilate = viewport.ToClientPx(5);
int minRowPixels = Math.Max(50, (int)Math.Round(500 * viewport.PrimaryScale * viewport.PrimaryScale));
int padding = viewport.ToClientPx(6);
int rowHeight = viewport.ToClientPx(60);
```

注意：

- 阈值换算默认使用 `PrimaryScale`；如果某模块使用了 `SecondaryScale` 并命中，必须用同一尺度换算，不能混用。
- 不要对 OCR 输入做整体放大/缩小来“适配分辨率”，现有注释已说明放大后模型会缩回固定高度，反而丢字（[CoordinateRecognizer.cs](../core/Map/CoordinateRecognizer.cs#L126-L131)）。
- 只缩放**裁剪几何**和**像素统计阈值**，不改变 OCR 模型输入策略。

### 5.8 模板资产、健康检查与清单

当前所有模板默认在 `1904×1067` 采集，但代码没有记录这件事。阶段 3 增加轻量清单 `Assets/Templates/template-meta.json`：

```json
{
  "referenceViewport": { "width": 1904, "height": 1067 },
  "templates": {
    "in_world/chat_closed_template.png": {
      "capturedClient": { "width": 1904, "height": 1067 },
      "roi": [0.0, 0.80, 0.35, 0.20],
      "threshold": 0.80,
      "scaleMode": "runtime",
      "capturedAt": "2026-11-20",
      "capturedBy": "dev-A",
      "notes": "1080p 窗口化、100% DPI"
    }
  }
}
```

落地策略：

- 清单缺失时全部按全局 `referenceViewport` 处理，不阻塞现有代码。
- 新模板必须登记；否则 PR 不通过。
- 启动时对每个模板在参考帧上打分，低于阈值输出“模板可能过期”，不要用降低阈值掩盖。
- 阈值调整只允许基于多帧证据、按模板单独调整；`world_hud` 的 0.80 实验值不能直接作为默认值。
- 清单只解决“模板采集尺寸”，不替代代码里的 ROI/阈值；避免把配置系统做得过重。

### 5.9 DPI 与 HUD 规则

1. **显式声明 Per-Monitor V2**：当前 [app.manifest](../app.manifest) 只声明管理员权限，没有 DPI 段。阶段 3 增加：

```xml
<application xmlns="urn:schemas-microsoft-com:asm.v3">
  <windowsSettings>
    <dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true/pm</dpiAware>
    <dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness>
  </windowsSettings>
</application>
```

2. **启动时记录实际感知级别**：用 `GetDpiForWindow` / `GetAwarenessFromDpiAwarenessContext` 输出一条日志，避免“以为自己是 DPI 感知、实际被系统虚拟化”。
3. **物理像素与 DIP 的边界**：
   - Win32（`GetClientScreenRect`、`SetWindowPos`、`CopyFromScreen`）只用物理像素；
   - WPF 布局/动画只用 DIP；
   - 两者转换集中在少数几个视图文件，新增代码不得散落 `/ 1.5`、`* 1.25` 这类魔法数。
4. **HUD 比例布局保持不变**：`OverlayLayout` 存比例，`HudManager` 用客户区物理像素换算（[HudManager.cs](../core/HudManager.cs#L987-L995)），比例语义是正确的；DPI 部分按本节第 1~3 条验证。
5. **不要同时改 WPF 尺寸和 `SetWindowPos`**：项目历史已踩过这个坑，HUD 尺寸/位置只由 `HudWindowFollower` 驱动（[HudWindowFollower.cs](../core/Hud/HudWindowFollower.cs#L126-L137)）。

### 5.10 可观测性

每次启动、客户区尺度变化超过 1% 时输出：

```text
[视觉尺度] 参考画面：1904x1067
[视觉尺度] 当前画面：1771x993
[视觉尺度] ScaleX：0.9301  ScaleY：0.9306
[视觉尺度] 主尺度：0.9301  第二候选：0.9306  偏差：0.05%
```

识别状态翻转时带上尺度与分数：

```text
[聊天检测] state=Closed open=- closed=0.842 scale=0.930 strategy=ReferenceSpace
```

失败诊断（节流，例如 2 秒最多一次）：

```text
%AppData%\NG_bear\debug\scale_20261201_223000\
  frame.png           整帧
  chat_roi.png        当前 ROI 裁剪
  chat_scaled.png     按运行时尺度缩放后的模板（或参考空间匹配输入）
  match_marked.png    最终匹配位置标记图
  meta.txt            客户区、scale、ROI、模板尺寸、最佳分数、命中位置、策略
```

> 朋友机器出问题时，让用户直接发这个目录，比反复问“你屏幕多大”有效。诊断功能必须能按需开启，正常运行不持续写大量图片。

---

## 6. 分阶段实施计划

> 严格执行阶段顺序；每个阶段完成后先构建、测试、输出报告，再进入下一阶段。阶段 0 不修改代码。

### 6.1 阶段 0：调查与复现（不改代码）

#### 6.1.1 调查清单

| 调查项目 | 必须确认的内容 | 当前线索 |
| --- | --- | --- |
| 截图来源 | 实际返回的画面尺寸与坐标系 | `BitBltScreenCapture.CaptureClientArea` 返回客户区像素；`FrameHub` 50ms 产帧 |
| 参考尺寸 | 模板对应的原始画面尺寸 | 当前按 1904×1067；需确认所有模板一致 |
| ROI | 绝对像素还是归一化坐标 | `StateTemplate.Roi` / `RoiMatcher` 用比例；`ChatWindowMonitor` 内部 ROI 格式需确认 |
| 模板匹配 | 是否支持多尺度、默认尺度 | `TemplateProbe` 支持 `Scales`，为空时 1.0；`ChatWindowMonitor` 自有固定兜底 |
| 坐标返回 | 返回整帧还是裁剪区域坐标 | `MatchResult.X/Y` 相对搜索图；`TemplateProbe` 已映射回整帧；`ChatWindowMonitor.FindChatOpen` 手动映射 |
| 点击输入 | 使用什么坐标系 | 客户区像素；`AccountSwitcher` 用整帧中心 + 模板高度比例 |
| 聊天识别 | 打开/关闭分别用什么证据 | `chat_closed` 先查；`chat_open` 全图/局部；6 帧未命中 Unknown |
| 缓存 | 是否重复缩放、是否释放 | `TemplateProbe._scaledImages` 无上限；`AccountSwitcher` 固定缩放模板常驻 |
| DPI | 当前实际感知级别 | `app.manifest` 未声明；需用 API 实测 |
| 模板健康 | 基线是否命中 | `world_hud`、`chat_open` 有已知过期风险 |

#### 6.1.2 实机复现步骤

1. 在开发机（1904×1067）和朋友机（1771×993）分别进入游戏世界。
2. 分别抓取：聊天关闭、聊天打开、地图打开、背包打开、正常界面整帧。
3. 保存到 `%AppData%\NG_bear\debug\stage0\<machine>\`，文件名带场景与尺寸。
4. 对 `chat_open`、`chat_closed`、`world_hud` 分别测：
   - 1.0 尺度 + 当前 ROI 的最佳分数；
   - 运行时尺度 + 当前 ROI 的最佳分数；
   - 运行时尺度 + 候选 ROI 的最佳分数；
   - 命中位置/矩形。
5. 确认 `chat_open` 实际图标 bbox 是否在 y≈0.665；如果不在，记录真实值。
6. 确认当前 DPI 感知级别，以及 `GetClientScreenRect` 与截图尺寸是否一致。

#### 6.1.3 调查输出

```markdown
| 调查项目 | 确认结果 | 证据（日志/截图/文件） | 影响 |
| --- | --- | --- | --- |
| 截图尺寸 | 1771×993 | frame.png | 尺度 0.930 |
| 参考尺寸 | 1904×1067 | 模板记录 | ... |
| chat_closed 分数 | 1.0: 0.xx / runtime: 0.xx | score.txt | ... |
| chat_open 分数/位置 | 1.0: 0.xx / runtime: 0.xx；bbox=(x,y,w,h) | marked.png | ... |
| ROI 是否覆盖 | 是/否 | roi.png | ... |
| 模板是否过期 | 是/否 | 参考帧分数 | ... |
| DPI 感知 | PerMonitorV2 / SystemAware / Unaware | 日志 | ... |
```

**退出标准：** 调查报告完成；能明确回答“聊天失败是尺度、ROI、模板过期还是阈值问题”；给出阶段 1 的具体 ROI 与尺度方案。**未完成调查不得进入阶段 1。**

### 6.2 阶段 1：聊天最小闭环

目标：先在朋友机 1771×993 上把聊天识别和日志 HUD 修好，不扩大改动面。

| 步骤 | 文件 | 改法 | 验收 |
| --- | --- | --- | --- |
| 1-1 | 新增 `core/Vision/ViewportMetrics.cs` | 实现 5.2 的最小版本（参考尺寸、ScaleX/ScaleY、主尺度、候选） | 单测覆盖 1904×1067、1771×993、2560×1440、1280×720 |
| 1-2 | `core/Recognition/ChatWindowMonitor.cs` | `Tick` 内取 `ViewportMetrics`；主路径用 `PrimaryScale`；固定兜底保留但仅作最后尝试；日志带 scale | 1771×993 下 `Closed` 命中；日志出现 scale |
| 1-3 | `core/Recognition/ChatWindowMonitor.cs` + `App.xaml.cs` | 为状态机/钓鱼提供独立聊天 ROI；`chat_open` 的 ROI 由阶段 0 实测确定，不直接写 0.665；`ChatWindowMonitor` 的 `chat_open` 首帧仍保持全图扫描（当前 `FindChatOpen` 不读取 `_chatOpen.Roi`） | 两个状态都能稳定命中，且不缩小 ChatWindowMonitor 的 open 搜索范围 |
| 1-4 | `core/Fishing/FishingModeRecognizer.cs` | 聊天证据使用同一尺度与阶段 0 确定的 ROI；阶段 1 **不注入** `ChatWindowMonitor`（生命周期耦合），只复用同一 ROI 与尺度计算，不重复实现状态机；阶段 2 再评估是否复用其状态输出 | 1771×993 下 Normal/Fishing 不误判 |
| 1-5 | 日志 | 启动/尺度变化输出 `[视觉尺度]` 行 | 两台机器日志可直接对比 |

> 阶段 1 **不修改** `GameStateMachine`、`AccountSwitcher`、`FishingController` 干扰探针、HUD 布局、DPI manifest。

聊天识别最小改动示意：

```csharp
private void Tick()
{
    using FrameLease lease = _frames.Acquire(200);
    if (!lease.IsValid) return;

    Mat frame = lease.Image;
    ViewportMetrics viewport = ViewportMetrics.FromFrame(frame);
    double scale = viewport.PrimaryScale;

    // 1) 关闭图标：主路径用运行时尺度
    MatchResult closed = Find(frame, _chatClosed, scale);
    if (closed.IsFound)
    {
        // ... 原有逻辑不变
    }

    // 2) chat_open：主路径同样用运行时尺度
    MatchResult open = FindChatOpen(frame, scale);
    // ...
}
```

> 以上为示意，实际类型是 `StateTemplate`，ROI 在其 `Roi` 属性，`Find` 的签名是 `Find(Mat, StateTemplate, double)`；不要新增并行 ROI 参数。`FindChatOpen` 的首帧是全图扫描，当前**不读取** `_chatOpen.Roi`；阶段 1 保持这一行为，避免缩小聊天打开状态的搜索范围。独立 ROI 只用于状态机/钓鱼证据，或阶段 2 的显式配置。

**退出标准：**

- 先在 1771×993 测试机通过，再回开发机 1904×1067 回归；
- 聊天关闭 → `Closed`；聊天打开 → `Open`；再关闭 → `Closed`；
- 状态切换响应 ≤500ms，日志输出实际耗时；
- 日志 HUD 随聊天状态正确显示/隐藏；
- `dotnet build` 0 警告；`scripts/run-tests.ps1` 全绿；
- 不允许通过降低阈值或删除状态确认来“制造”通过。

### 6.3 阶段 2：统一匹配能力

目标：把阶段 1 的最小尺度能力扩展为统一入口，迁移其余受尺度影响的识别模块。

| 步骤 | 文件 | 改法 | 验收 |
| --- | --- | --- | --- |
| 2-1 | `core/Vision/TemplateProbe.cs` | 增加 `UseRuntimeScale`、`Strategy`、`ScaleTolerance`、`FallbackScales`、有界缓存、`Last.Scale` | 现有测试全绿；0.93 合成帧命中 |
| 2-2 | `core/Recognition/MatchResult.cs` | 增加 `Scale` 字段 | 现有测试不报错 |
| 2-3 | `core/StateMachine/GameStateMachine.cs` + `App.xaml.cs` | `StateTemplate` 增加 `ScaleMode`；InWorld 模板用 Runtime；登录模板先 Fixed（待验证） | 1771×993 下 InWorld 稳定；登录不回归 |
| 2-4 | `core/Fishing/FishingController.cs` | 干扰界面探针启用运行时尺度 | 地图/背包/容器界面在 1771×993 下能检出 |
| 2-5 | `core/Account/AccountSwitcher.cs` | 用运行时尺度替换 `{0.9,1.1}`；缩放模板按尺度有界缓存 | 1771×993 下账号/密码框定位成功 |
| 2-6 | 统一坐标契约 | 所有匹配结果返回当前帧客户区像素；ROI 局部坐标必须加回 offset；参考空间坐标必须乘回尺度 | 坐标测试通过，登录/切号/自动操作点击点不偏移 |

> `LoginScreenMonitor` 在阶段 2 先显式 `UseRuntimeScale = false`（唯一例外）；阶段 3 完成登录界面缩放验证后再切换。

统一入口的两种策略：

```csharp
private MatchResult FindScaledTemplate(Mat search, Mat template, double scale)
{
    Mat scaled = GetScaledTemplate(template, scale);
    MatchResult m = _matcher.Find(search, scaled, threshold);
    m.Scale = scale;
    return m;
}

private MatchResult FindReferenceSpace(Mat search, Mat template, double scale)
{
    // search 已按 1/scale 放大；命中后由调用方映射回客户区
    MatchResult m = _matcher.Find(search, template, threshold);
    m.Scale = scale;
    return m;
}
```

**退出标准：**

- 阶段 1 的聊天修复不回退；
- 1904×1067 与 1771×993 两台机器均通过；
- 合成帧 0.93 / 1.0 / 1.35 三档命中与坐标返回正确；
- 原有测试全部通过，不允许删除或跳过测试；
- 性能：参考机识别循环耗时不高于改动前 10%。

### 6.4 阶段 3：鲁棒性

| 步骤 | 内容 | 验收 |
| --- | --- | --- |
| 3-1 | 小图标参考空间匹配 A/B：`chat_open`、`chat_closed`、`world_hud`、`login_button` | 在 0.75~1.35 下分数不低于缩放模板方案；坐标正确 |
| 3-2 | 像素阈值换算（5.7）：OCR 文字行、账号校验行高 | 1280×720 坐标 OCR 成功率 ≥95% |
| 3-3 | 模板健康检查 + 清单（5.8） | 启动能发现过期模板；新模板必须登记 |
| 3-4 | DPI 显式声明与启动日志（5.9） | 125%/150% DPI 下客户区尺寸与截图尺寸一致 |
| 3-5 | 失败诊断包（5.10） | 任一识别失败可在 debug 目录拿到可复现材料 |
| 3-6 | 跨尺度单测补齐 | CI 全绿 |

**退出标准：** 1280×720 ~ 2560×1440、100% ~ 200% DPI 通过；模板过期与尺度问题能从诊断包区分；不允许用降阈值掩盖问题。

### 6.5 阶段 4：矩阵与发布

| 步骤 | 内容 |
| --- | --- |
| 4-1 | 两机 + 多窗口尺寸 + DPI + 多开完整矩阵 |
| 4-2 | 发布前回归：`dotnet build`、`scripts/run-tests.ps1`、合成矩阵、实机矩阵 |
| 4-3 | 输出最终交付报告（见 10.3） |
| 4-4 | 附回滚方案与遗留问题 |

**退出标准：** 矩阵全绿；未完成项明确列出；不允许把未验证功能描述为已完成。

### 6.6 阶段门禁

- 每个阶段结束必须：构建通过、测试全绿、输出阶段报告、附真实证据。
- 阶段 1 未在 1771×993 通过，不得进入阶段 2。
- 阶段 2 未在两台机器 + 合成 0.93/1.0/1.35 通过，不得进入阶段 3。
- 发现方案与当前代码冲突时，**以当前实际代码为准**，先说明冲突与原因，不要强行套用本文。

---

## 7. 测试方案

### 7.1 单元测试清单

| 测试 | 断言 |
| --- | --- |
| `ViewportMetricsTests.Reference_ReturnsOne` | 1904×1067 → `PrimaryScale ≈ 1.0` |
| `ViewportMetricsTests.FriendMachine_Returns093` | 1771×993 → `PrimaryScale ≈ 0.9301` |
| `ViewportMetricsTests.NonUniform_AddsSecondCandidate` | 偏差 >3% 时候选包含 `SecondaryScale` |
| `ViewportMetricsTests.ClampsUnsupportedSizes` | 500×300 / 8000×6000 → 夹到 `[0.5, 2.5]` |
| `TemplateProbeTests.RuntimeScale_HitsScaledTemplate` | 帧缩放到 0.93 后仍命中 |
| `TemplateProbeTests.RuntimeScale_FallsBackWhenPrimaryMisses` | 主尺度失败后邻域/固定兜底生效 |
| `TemplateProbeTests.ScaleCache_IsBounded` | 连续 100 个不同尺度不无限增长 |
| `TemplateProbeTests.ReferenceSpaceMatch_MapsBoundsBack` | 命中矩形映射回客户区坐标正确 |
| `ChatWindowMonitorTests.ClosedTemplate_HitAtNonReferenceScale` | 0.93 帧 → `Closed` |
| `CoordinateRecognizerTests.PixelThresholds_ScaleWithViewport` | 0.67 / 1.35 下不裁字、不误判 |

### 7.2 合成缩放回归（离线）

1. 在参考机抓一张进入世界、聊天关闭的整帧（1920×1080 窗口化，客户区 1904×1067）。
2. 用 `Cv2.Resize` 生成 0.75 / 0.85 / 0.93 / 1.00 / 1.10 / 1.35 六档帧。
3. 对每个模板输出：最佳尺度、置信度、命中位置、是否达到阈值、使用的策略。
4. 结果写入 `tests/reports/scale-matrix.md`，作为 PR 证据。

> 合成缩放只能验证“匹配算法对尺度变化是否鲁棒”，不能完全替代实机；游戏 UI 的缩放插值、字体渲染与 `Cv2.Resize` 不完全一致。最终验收仍以实机矩阵为准。

### 7.3 实机矩阵

| 场景 | 客户区 | DPI | 必测项 |
| --- | --- | --- | --- |
| 开发基准 | 1904×1067 | 100% | 全功能回归（防止改坏基准） |
| 朋友机窗口化 | 1771×993 | 100% | 聊天 Closed/Open、日志 HUD、世界状态、坐标 OCR、钓鱼模式、切号 |
| 1080p 最大化/无边框 | 约 1920×1080 | 100% | 同上 |
| 720p 窗口 | 约 1280×720 | 100% | 模板最小尺寸、OCR 小字、HUD 比例 |
| 2K 窗口 | 约 2560×1440 | 100% | 模板放大、性能、HUD 比例 |
| 125% DPI | 1920×1080 屏幕 | 125% | Win32 坐标是否虚拟化、HUD 是否模糊/偏移 |
| 150% DPI | 2560×1440 屏幕 | 150% | 同上 |
| 跨屏移动 | 两屏不同 DPI | 混合 | HUD 跟随、截图坐标系、字体清晰度 |
| 多开不同尺寸 | 两个客户区不同 | 100% | 尺度是否按各自帧计算，不串用 |

每个场景记录：

```text
日期 / 机器 / 客户区 / DPI / 窗口模式
[视觉尺度] 日志行
聊天 Closed/Open 切换耗时
日志 HUD 是否显示
世界状态是否稳定 60s
坐标 OCR 100 帧成功率
钓鱼模式 10 轮是否正确
切号 10 次成功率
截图（必要时）
```

### 7.4 验收标准

- 聊天状态在 500ms 内正确翻转；日志 HUD 跟随正确。
- 世界内状态连续 60 秒不抖动、不误判登录。
- 坐标 OCR 100 帧成功率 ≥95%，且无跳变误判。
- 钓鱼模式 10 轮内 `Normal/Fishing` 判定与参考机一致。
- 账号切换 10/10 成功，点击点落在输入框内。
- HUD 面板相对客户区的比例误差 ≤1%。
- 参考机性能不退化：识别循环耗时不高于改动前 10%。

### 7.5 发布门禁

1. `dotnet build` 0 警告；
2. `scripts/run-tests.ps1` 全绿；
3. 跨尺度单测 + 合成矩阵通过；
4. 实机矩阵至少覆盖“参考机 + 朋友机 + 一个非 16:10 尺寸”；
5. 阶段报告与回滚方案齐全。

---

## 8. 协作规约（两人以上）

### 8.1 分支与提交

- 识别相关改动单独分支：`fix/scaling-*`、`feat/recognition-*`；
- 一个 PR 只做一类事（见 [README.md](../README.md#L40-L52)）；
- 不把“格式化/重命名”和“尺度改动”混在一个提交里，便于回滚。

### 8.2 识别类 PR 检查清单

```markdown
## 改动
- 改了什么识别器/模板/ROI

## 影响范围
- 客户区尺寸：1904×1067 / 1771×993 / 其他
- DPI：100% / 125% / 150%
- 窗口模式：窗口化 / 最大化 / 无边框

## 证据
- [视觉尺度] 日志行
- 关键状态翻转日志（带 scale/confidence/strategy）
- 必要时附 debug 目录截图

## 测试
- 新增/修改的单测
- 合成缩放矩阵结果

## 回滚
- 回滚哪个提交/配置即可恢复
```

### 8.3 模板变更流程

1. 必须在参考客户区（当前 1904×1067）采集；如果只能在其他尺寸采集，必须登记 `capturedClient`。
2. 采集时同时记录：世界/界面、窗口模式、DPI、聊天开/关、缩放比例。
3. 不允许直接覆盖旧模板：先备份旧图，PR 附“旧/新模板对比 + 参考帧分数”。
4. ROI 只有在“模板变化导致位置变化”时才改；改 ROI 必须附命中位置证据。
5. 模板过期（基线不命中）优先重采集，不允许降阈值。

### 8.4 代码归属建议

| 范围 | 建议 owner | 评审要求 |
| --- | --- | --- |
| `core/Vision`、`core/Recognition` | 识别负责人 | 至少 1 人 review；涉及 `TemplateProbe` 必须双人 |
| `core/StateMachine`、`App.xaml.cs` 模板配置 | 识别负责人 | 附状态机回归日志 |
| `core/HudManager`、`Views/Hud`、`Views/Windows` | UI/HUD 负责人 | 附 DPI/多尺寸截图 |
| `installer`、发布脚本 | 发布负责人 | 版本号只改 `csproj` |
| 本文档 + AI 开发日志 | 当次改动者 | 规则变化必须同步 |

### 8.5 文档与日志

- 新增/修改识别规则：更新本文第 4.4 节或第 5 节，并在文末变更记录追加一行；
- 行为变化：按项目约定更新 [AI 开发日志](./AI开发日志.md) 第 9 节；
- 已知问题：更新 [AI 开发日志](./AI开发日志.md) 第 10 节“已知问题”表。

---

## 9. 风险、回滚与常见坑

### 9.1 风险表

| 风险 | 影响 | 缓解 |
| --- | --- | --- |
| 登录界面不随客户区缩放 | 登录模板启用运行时尺度后反而失效 | 登录模板阶段 2 保持 Fixed，阶段 3 实测后切换 |
| 非等比窗口尺度估计错误 | 超宽屏/窄窗口模板偏大或偏小 | `min` 为主 + `max` 第二候选；±2%；实测 1600×1067 / 2560×1080 |
| 全帧模板多尺度导致 CPU 上升 | 钓鱼 30ms 循环被拖慢 | 主路径只跑运行时尺度；兜底受原节流限制；实测耗时 |
| 模板缩放插值损失 | 小图标置信度反而下降 | 小图标做参考空间 A/B；实测选择插值方式 |
| 尺度缓存无界 | 内存增长 | 量化 + 上限 12 个/探针 + 正确释放 |
| DPI 未声明 | Win32 坐标被虚拟化，截图/点击错位 | 显式 PerMonitorV2 + 启动日志 |
| 多开窗口尺寸不同 | 全局尺度串用 | 尺度只从当前帧计算；禁止 static 全局缓存 |
| 用降阈值掩盖问题 | 误检率上升，问题延后爆发 | R7；模板健康检查 + 实机证据 |

### 9.2 回滚策略

- 每个阶段独立提交；`TemplateProbeConfig.UseRuntimeScale` 可按功能开关回退。
- 阶段 1 聊天改动可单独回滚，不影响其他模块。
- 模板变更保留旧图；回滚时恢复旧图 + 旧 ROI。
- 发布回滚：按 `csproj` 版本号回到上一版安装包。

### 9.3 常见坑（来自项目历史）

- 不要用 `GetSystemMetrics(SM_CXSCREEN)` 代替客户区尺寸；
- 不要在窗口拖动过程中频繁 `Resize` HUD；
- 不要同时用 WPF `Width/Height` 和 `SetWindowPos` 控制同一窗口；
- 不要用固定尺度集合“碰运气”；
- 不要在 OCR 前把整块 ROI 放大/缩小来适配分辨率；
- 不要把“模板过期”误判成“分辨率问题”，先看参考帧分数；
- 不要用 `WM_NCHITTEST` 做跨进程分区透明（项目已放弃）；
- 不要新增单字母热键（与输入冲突）。

---

## 10. 执行纪律与交付报告

### 10.1 执行纪律

1. 第一阶段只做阶段 0 调查，不修改代码；调查完成后再进入阶段 1。
2. 每个阶段完成后：构建、测试、输出结果，再进入下一阶段；不允许跳过验证。
3. 不允许删除或跳过原有测试来制造通过结果。
4. 不允许通过大幅降低阈值掩盖尺度/ROI/模板问题。
5. 不允许只在开发机测试；阶段 1 必须先过 1771×993。
6. 不允许把未验证的功能描述为已完成。
7. 发现本文与当前代码冲突：以当前实际代码为准，先说明冲突及原因。

### 10.2 阶段报告模板

```markdown
# 阶段 N 报告

## 1. 实际修改清单
- 新增/修改/删除的文件及职责

## 2. 尺度计算结果
- 两台机器的客户区、ScaleX/ScaleY、主尺度、第二候选

## 3. 识别对比
- 修复前/后的分数、ROI、尺度、命中位置、状态切换耗时

## 4. 坐标验证
- 参考空间 / ROI 空间 / 当前截图空间转换是否通过测试

## 5. 测试结果
- 构建结果
- 自动化测试结果
- 实机运行结果
- 未完成的测试项目

## 6. 遗留问题
- 具体模板、具体尺寸、具体分数、原因
```

### 10.3 最终交付清单

1. 实际修改清单（新增/修改/删除 + 职责）；
2. 两台机器的尺度计算结果；
3. 聊天识别修复前后对比（open/closed 分数、ROI、尺度、耗时）；
4. 坐标转换验证结果；
5. 构建、自动化测试、实机测试结果；
6. 未完成项与遗留问题；
7. 回滚方案。

---

## 11. FAQ

**Q1：为什么不给每个分辨率做一套模板？**
维护成本高、资产膨胀，而且窗口尺寸是连续变化的，不可能枚举完。运行时尺度是主方案；只有某个模板在参考空间匹配仍不稳定时，才考虑专门资产。

**Q2：为什么不把整帧缩放到 1904×1067 再识别？**
全帧缩放成本高，且会改变 OCR 输入尺寸；只对小图标 ROI 做参考空间放大，性价比最高。

**Q3：0.93 不在固定兜底里，加一个 0.93 不就行了？**
不行。用户窗口可以是 0.91、0.96、1.07……固定集合永远追不上。必须用客户区尺寸动态计算。

**Q4：系统缩放都是 100%，为什么还会缩放？**
游戏 UI 跟随**客户区尺寸**，不是系统 DPI。1920×1080 桌面窗口化后客户区只有 1771×993，游戏 UI 自然缩小。

**Q5：为什么不直接用 ORB/SIFT 特征匹配？**
游戏 UI 图标小、纹理少、重复背景多，特征点不稳定；模板匹配 + 运行时尺度更可控、更容易测试。

**Q6：参考分辨率为什么是 1904×1067？**
这是现有模板的采集基准，不是“正确分辨率”。它必须作为常量显式登记；如果未来全量重采集，可以整体更换，但不能让不同模板混用不同基准。

**Q7：用户拖动窗口改变大小怎么办？**
每帧从 `Mat.Width/Height` 重新计算尺度；量化缓存避免抖动；窗口拖动期间 HUD 已经会隐藏，识别可以继续用最新帧。

**Q8：多开两个窗口尺寸不同怎么办？**
尺度必须按“当前帧”计算，不能进程级缓存。`FrameHub` 只产当前目标窗口的帧，识别器每次 Tick 用该帧尺寸即可。

**Q9：模板在参考机都不命中，运行时尺度能救吗？**
不能。先做模板健康检查/重采集，再谈尺度。`world_hud_template.png` 目前就有基线不命中的已知问题。

---

## 附录 A：关键代码索引

| 主题 | 文件 | 关键位置 |
| --- | --- | --- |
| 客户区截图 | [BitBltScreenCapture.cs](../core/Capture/BitBltScreenCapture.cs) | 185-233 行：客户区坐标系与裁剪 |
| 单帧总线 | [FrameHub.cs](../core/Platform/FrameHub.cs) | 149-177 行：唯一产帧点 |
| 比例 ROI | [RoiMatcher.cs](../core/Vision/RoiMatcher.cs) | 35-50 行：比例转像素 |
| 模板探测 | [TemplateProbe.cs](../core/Vision/TemplateProbe.cs) | 23-24 行尺度配置；136-161 行缩放与缓存；184-201 行 ROI |
| 聊天识别 | [ChatWindowMonitor.cs](../core/Recognition/ChatWindowMonitor.cs) | 45 行固定兜底；142-198 行 Tick；284-307 行匹配 |
| 状态机 | [GameStateMachine.cs](../core/StateMachine/GameStateMachine.cs) | 267-268 行模板匹配；271-286 行像素探针 |
| 状态模板配置 | [App.xaml.cs](../App.xaml.cs) | 127-192 行：登录/世界内模板与 ROI |
| 钓鱼模式 | [FishingModeRecognizer.cs](../core/Fishing/FishingModeRecognizer.cs) | 44-56 行 ROI/尺度；80-115 行探测 |
| 钓鱼干扰 | [FishingController.cs](../core/Fishing/FishingController.cs) | 328-335 行探针创建 |
| 账号切换 | [AccountSwitcher.cs](../core/Account/AccountSwitcher.cs) | 20 行行高；82-87 行固定尺度；192-245 行定位 |
| 坐标 OCR | [CoordinateRecognizer.cs](../core/Map/CoordinateRecognizer.cs) | 30-45 行 ROI/像素阈值；95-99 行裁剪 |
| HUD 跟随 | [HudWindowFollower.cs](../core/Hud/HudWindowFollower.cs) | 118-140 行铺满客户区 |
| HUD 布局 | [OverlayLayout.cs](../core/Overlay/OverlayLayout.cs) | 8-30 行比例布局 |
| HUD 比例换算 | [HudManager.cs](../core/HudManager.cs) | 987-995 行 |
| WPF DPI 换算 | [AccountHudView.xaml.cs](../Views/Hud/AccountHudView.xaml.cs)、[MapHudView.xaml.cs](../Views/Hud/MapHudView.xaml.cs) | 物理 ↔ DIP |
| 日志显隐规则 | [HudVisibilityPolicy.cs](../core/Hud/HudVisibilityPolicy.cs) | 44-47 行 |
| DPI 清单 | [app.manifest](../app.manifest) | 当前无 DPI 段 |
| 聊天测试 | [ChatWindowMonitorTests.cs](../tests/NG_bear.Tests/ChatWindowMonitorTests.cs) | 346-370 行假窗口 |
| 模板测试 | [TemplateProbeTests.cs](../tests/NG_bear.Tests/TemplateProbeTests.cs) | 16-30 行探针构造 |

---

## 附录 B：术语表

| 术语 | 含义 |
| --- | --- |
| 客户区（Client Area） | 游戏实际渲染区域，不含标题栏/边框；截图 `Mat` 的坐标空间 |
| 参考客户区 | 模板采集时的客户区，当前为 1904×1067 |
| 运行时尺度 | `当前客户区 / 参考客户区`，每帧计算 |
| ROI | 相对客户区的比例搜索区域（0~1） |
| CCoeffNormed | OpenCV 归一化相关系数，1.0 表示完全一致 |
| 参考空间匹配 | 把 ROI 放大回参考分辨率，用原尺寸模板匹配，再映射回客户区 |
| 缩放模板匹配 | 把模板按尺度缩放，在当前 ROI 内匹配 |
| DIP | WPF 逻辑像素；物理像素 = DIP × DPI 缩放 |
| Per-Monitor V2 | Windows DPI 感知模式，窗口跨不同 DPI 显示器时保持清晰与坐标正确 |

---

## 附录 C：模板采集与验收记录模板

```markdown
### 模板记录：<文件名>
- 采集日期：
- 采集人：
- 采集客户区：<宽×高>
- 系统 DPI：<100% / 125% / 150%>
- 窗口模式：<窗口化 / 最大化 / 无边框 / 全屏>
- 游戏状态：<登录 / 世界内 / 聊天打开 / 聊天关闭 / 钓鱼>
- 文件路径：
- ROI：
- 阈值：
- 参考帧最佳分数：
- 备注：
```

---

## 变更记录

| 日期 | 版本 | 变更 | 作者 |
| --- | --- | --- | --- |
| 2026-12-01 | v1.0 | 初版：事故复盘、五坐标系、现状审计、运行时尺度方案、P0/P1/P2、测试矩阵、协作规约 | NG_bear 开发组 |
| 2026-12-01 | v1.1 | 合并版：吸收阶段 0 调查、聊天优先、阶段门禁与交付报告；统一为阶段 0~4；确定五个决策点；补充两种匹配策略、R11~R12 | NG_bear 开发组 |
