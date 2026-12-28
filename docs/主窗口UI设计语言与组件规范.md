# NG_bear 主窗口 UI 设计语言与组件规范 v2.0

> 适用范围：NG_bear 主窗口、正式页面、模态弹窗、右键菜单与主窗口内的空状态 / 提示条。
> 明确排除：所有 HUD、Overlay、日志浮层、地图浮层、雷达 HUD 与其他透明覆盖层。本次工作不修改这些区域的视觉与布局。
>
> 参考对象：BetterGI（本地源码 `E:\study\BGI-NG`）。NG_bear 只复用视觉语言与组件规则，不复刻其功能布局。
>
> 证据标记：
> - **[B]** BetterGI 源码直接提取
> - **[W]** WPF-UI 框架默认，由主题管理；BGI 未在源码中固化为 HEX 的部分不猜测具体值
> - **[N]** NG_bear 独立设计值
> - **[T]** 由基色按固定规则派生（文中注明规则）

---

## 1. 目标与范围

### 1.1 目标

1. 建立一套可复用、可扩展、可验收的主窗口设计系统，而不是逐页修补颜色。
2. 所有页面、弹窗、控件共享同一套颜色、字体、尺寸、间距、圆角与描边。
3. 新增页面或控件时，只需引用 Token 与既有组件样式，不再各自定义视觉值。
4. 与 BetterGI 的视觉语言保持可解释的对应关系：能直接复刻的复刻，需要适配的说明原因，不适用的明确标注。
5. 保留 NG_bear 现有功能布局与交互，不为了“像 BGI”而改变信息架构。

### 1.2 不做什么

- 不改 HUD / Overlay / 日志 / 地图 / 雷达 HUD 的任何视觉与布局。
- 不新增未使用的基础控件，只为当前真实场景建立组件。
- 不引入第三方字体或图标包。
- 不做与 UI 设计语言无关的功能重构。
- 不猜测 BetterGI 中由 WPF-UI 主题管理的 HEX 颜色；未提取到的值明确标记为待测量。

### 1.3 落地成果

| 类别 | 文件 | 说明 |
| --- | --- | --- |
| 设计变量 | `Views/Styles/App/DesignTokens.xaml` | 颜色、字体、尺寸、间距、圆角、描边、弹窗宽度等全部 Token |
| 控件样式 | `Views/Styles/App/Controls.xaml` | 文字层级、按钮、ComboBox、CheckBox、右键菜单、焦点框 |
| 复合组件 | `Views/Styles/App/Components.xaml` | 卡片、列表、表格、徽标、Toast、开关、WPF-UI 输入控件几何 |
| 组件参考库 | `Views/Dev/StyleCatalogView.xaml` | Ctrl+Shift+D 打开，直接引用生产资源 |
| 主窗口 | `Views/Windows/MainWindow.xaml` | 标题栏、导航、横幅、启动卡片、多开预览全部 Token 化 |
| 正式页面 | `Views/Pages/*.xaml` | 统一页面标题、描述、表格、空状态与控件尺寸 |
| 弹窗 | `Views/Dialogs/*.xaml` | 统一宽度等级、内边距、字体、按钮布局 |
| 截图参考库 | `docs/ui-reference/*.png` | 20 张实际渲染截图 |
| 本规范 | `docs/主窗口UI设计语言与组件规范.md` | 设计语言、BGI 映射、验收清单与 AI IDE 执行指南 |

---

## 2. Design Tokens

### 2.1 文件与引用规则

1. **值只写在 `DesignTokens.xaml`**。页面、控件样式、弹窗不得出现颜色 HEX、字号、圆角字面量。
2. 颜色先定义 `Color`，再定义 `SolidColorBrush`；`Brush` 必须引用 `Color`，保证单一事实来源。
3. 旧键名（如 `AppBackgroundBrush`、`AppCardBackgroundBrush`、`AppTextMutedBrush`）保留为语义别名，避免破坏既有页面。
4. 尺寸用 `sys:Double`；边距用 `Thickness`；圆角用 `CornerRadius`；表格列宽用 `GridLength`。
5. 页面只使用语义 Brush，不直接使用 `Color`。例如用 `AppSurfaceSecondaryBrush`，不用 `#FF232323`。

### 2.2 颜色 Token

| Token | 值（ARGB） | 用途 | 来源 |
| --- | --- | --- | --- |
| `AppWindowBackgroundColor` | `#FF101010` | 标题栏、导航、窗口底色 | [N] |
| `AppSurfacePrimaryColor` | `#FF191919` | 内容区一级表面 | [N] |
| `AppSurfaceSecondaryColor` | `#FF232323` | 卡片、列表面板二级表面 | [N] |
| `AppSurfaceTertiaryColor` | `#FF2E2E2E` | 输入框、次级控件三级表面 | [N] |
| `AppSurfaceElevatedColor` | `#FF2E2E2E` | 浮层 / Toast 表面 | [N] |
| `AppSurfaceSunkenColor` | `#FF1A1A1A` | 地图画布、凹陷区域 | [N] |
| `AppSurfacePreviewColor` | `#FF151515` | 多开预览卡片底 | [N] |
| `AppHoverColor` | `#16FFFFFF` | 列表项悬停 | [N] |
| `AppControlHoverColor` | `#26FFFFFF` | 更明显的控件悬停 | [N] |
| `AppSubtleFillColor` | `#12FFFFFF` | 极轻底色、标签 | [N] |
| `AppSelectionColor` | `#334CC2FF` | 选中态、导航激活态 | [N] |
| `AppTextPrimaryColor` | `#FFF5F5F5` | 主要文字 | [N] |
| `AppTextSecondaryColor` | `#FFB8B8B8` | 次要文字 | [N] |
| `AppTextTertiaryColor` | `#FF8A8A8A` | 辅助 / 表头文字 | [N] |
| `AppTextDisabledColor` | `#FF6B6B6B` | 禁用文字 | [N] |
| `AppTextOnAccentColor` | `#FFFFFFFF` | 强调色底上的文字 | [N] |
| `AppBannerTextSecondaryColor` | `#D9FFFFFF` | 横幅副标题 | [N] |
| `AppBorderPrimaryColor` | `#24FFFFFF` | 主要边框 | [N] |
| `AppBorderSecondaryColor` | `#12FFFFFF` | 次要边框 | [N] |
| `AppBorderStrongColor` | `#33FFFFFF` | 悬停边框、横幅描边 | [N] |
| `AppDividerColor` | `#16FFFFFF` | 分割线 | [N] |
| `AppAccentColor` | `#FF4CC2FF` | 主强调色 | [N] |
| `AppAccentHoverColor` | `#FF67CBFF` | 强调色悬停 | [T] 强调色与白色 85:15 混合 |
| `AppAccentPressedColor` | `#FF41A5D9` | 强调色按下 | [T] 强调色与黑色 85:15 混合 |
| `AppAccentAltColor` | `#FF00E5FF` | 辅助强调色 | [N] |
| `AppSuccessColor` | `#FF3CB371` | 成功 | [N] |
| `AppWarningColor` | `#FFFFA500` | 警告 | [N] |
| `AppErrorColor` | `#FFCD5C5C` | 错误 | [N] |
| `AppDangerColor` | `#FFE81123` | 危险操作 | [N] |
| `AppInformationColor` | `#FF4CC2FF` | 信息（与强调色同值） | [N] |
| `AppTableHeaderColor` | `#0AFFFFFF` | 表头底色 | [N] |
| `AppTableGroupColor` | `#0DFFFFFF` | 表格分组标题 | [N] |
| `AppTableRowAlternateColor` | `#06FFFFFF` | 隔行底色 | [N] |
| `AppTableRowHoverColor` | `#0DFFFFFF` | 表格行悬停 | [N] |
| `AppTagColor` | `#1AFFFFFF` | 分类标签 | [N] |
| `AppBannerOverlayColor` | `#66000000` | 横幅快捷键胶囊底 | [N] |
| `AppScrimColor` | `#AA000000` | 预览图底部压暗 | [N] |
| `AppMapCanvasBackgroundColor` | `#FF1A1A1A` | 地图画布 | [N] |
| `AppMapCanvasBorderColor` | `#FF333333` | 地图边框 | [N] |
| `AppRouteStrokeColor` | `#FFA0522D` | 路径线 | [N] |
| `AppMapMarkerDotColor` | `#8000E5FF` | 标点光晕 | [N] |

状态色的 15% 透明底：`AppSuccessSubtleColor #263CB371`、`AppWarningSubtleColor #26FFA500`、`AppErrorSubtleColor #26CD5C5C`、`AppInformationSubtleColor #264CC2FF`、`AppDangerSubtleColor #26E81123`，用于状态徽标。

### 2.3 字体 Token

| Token | 值 | 用途 |
| --- | --- | --- |
| `AppFontFamily` | `Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI` | 全局界面字体 |
| `AppFontFamilyMono` | `Cascadia Mono, Consolas, Microsoft YaHei UI` | 坐标、版本号等等宽场景 |
| `AppIconFontFamily` | `Segoe Fluent Icons` | Fluent 图标字体 |
| `AppFontSizeDisplay` | 30 | 品牌大标题（预留） |
| `AppFontSizePageTitle` | 26 | 页面标题 |
| `AppFontSizeSubtitle` | 20 | 二级标题 |
| `AppFontSizeSectionTitle` | 16 | 分区标题 |
| `AppFontSizeBody` | 14 | 正文、列表主文字、控件文字 |
| `AppFontSizeBodySmall` | 13 | 紧凑正文、数字输入 |
| `AppFontSizeCaption` | 12 | 说明、辅助信息 |
| `AppFontSizeLabel` | 12 | 表单项标签、表头（SemiBold） |
| `AppFontSizeSmall` | 11 | 最小辅助文字、徽标 |
| `AppFontSizeMicro` | 10 | 折叠箭头、角标 |
| `AppFontSizeLogo` | 9 | 标题栏 Logo 文字 |
| `AppLineHeightBody` | 20 | 正文行高 |
| `AppLineHeightCaption` | 18 | 说明行高 |

### 2.4 尺寸 Token

| 类别 | Token | 值 |
| --- | --- | --- |
| 窗口 | `AppWindowDefaultWidth` / `Height` | 900 × 600 |
| 窗口 | `AppWindowMinWidth` / `MinHeight` | 860 × 540 |
| 标题栏 | `AppTitleBarHeight` | 32 |
| 标题栏 | `AppTitleBarLogoSize` / `LogoFontSize` | 22 / 9 |
| 标题栏 | `AppTitleBarTitleFontSize` | 13 |
| 导航 | `AppNavPaneWidth` / `CompactWidth` | 180 / 48 |
| 导航 | `AppNavIconSize` | 20 |
| 导航 | `AppNavIndicatorWidth` / `Height` | 3 / 16 |
| 控件 | `AppControlHeightSmall` / `Default` / `Large` | 28 / 32 / 34 |
| 输入 | `AppInputHeight` | 32 |
| 按钮 | `AppButtonHeight` / `MinWidth` | 32 / 76 |
| 按钮 | `AppPrimaryActionMinWidth` | 112 |
| 图标 | `AppIconSizeMicro` → `XLarge` | 10 / 14 / 16 / 18 / 20 / 22 |
| 图标 | `AppIconSizeListTile` / `ListImage` | 28 / 24 |
| 卡片 | `AppCardRowHeight` / `IconSize` | 64 / 36 |
| 表格 | `AppTableHeaderHeight` | 34 |
| 表格 | `AppTableRowHeight` / `Compact` | 52 / 38 |
| 表格 | `AppTableCheckColumnWidth` / `ActionColumnWidth` | 48 / 150 |
| 横幅 | `AppBannerHeight` | 132 |
| 多开预览 | `AppPreviewTileWidth` / `Height` | 240 / 135 |
| 数值控件 | `AppNumberSpinnerWidth` / `Height` | 120 / 32 |
| 弹窗 | `AppDialogWidthNarrow` / `Compact` / `Standard` / `Medium` / `Wide` | 400 / 360 / 440 / 460 / 760 |

### 2.5 间距与圆角 Token

**间距等级**：`2 / 4 / 6 / 8 / 10 / 12 / 16 / 20 / 24 / 32`（`AppSpace2` … `AppSpace32`）。

| Token | 值 | 用途 |
| --- | --- | --- |
| `AppPagePadding` | 24,16,24,20 | 常规页面内边距 |
| `AppPagePaddingCompact` | 16 | 地图等双栏页面 |
| `AppPageHeaderMargin` | 0,0,0,16 | 页面标题区到底部内容 |
| `AppPageHeaderTitleMargin` | 0,0,0,4 | 标题到描述 |
| `AppCardPadding` | 16 | 卡片内边距 |
| `AppCardRowPadding` | 16,0 | 卡片标题行左右内边距 |
| `AppCardTextMargin` | 12,0,12,0 | 卡片图标到文字 |
| `AppDialogContentMargin` | 20,10,20,0 | 弹窗内容区 |
| `AppDialogFooterMargin` | 20,12 | 弹窗按钮区 |
| `AppDialogButtonGap` | 0,0,8,0 | 弹窗按钮间距 |

**圆角**：`AppCornerRadiusSmall` 4、`Medium` 6、`Large` 8、`XLarge` 10、`Nested` 7、`Pill` 12、`Indicator` 1.5。
嵌套规则：内层圆角 = 外层圆角 − 描边厚度（例如 8 − 1 = 7）。
**描边**：`AppBorderThicknessDefault` 1、`AppBorderThicknessEmphasis` 1.5。

---

## 3. 颜色规范

### 3.1 表面层级

从底到顶共 5 级，靠色差分层，不靠阴影：

1. 窗口 / 导航：`#101010`
2. 内容区：`#191919`
3. 卡片 / 列表面板：`#232323`
4. 输入框 / 次级控件：`#2E2E2E`
5. 浮层 / Toast：`#2E2E2E` + 描边 + 位置区分

凹陷区域（地图画布）用 `#1A1A1A`，多开预览卡片底用 `#151515`。

### 3.2 文字对比度

| 层级 | 颜色 | 使用场景 |
| --- | --- | --- |
| 主要 | `#F5F5F5` | 页面标题、正文、列表主文字 |
| 次要 | `#B8B8B8` | 说明、状态值、图标 |
| 辅助 | `#8A8A8A` | 表头、占位、极弱提示 |
| 禁用 | `#6B6B6B` | 禁用按钮 / 输入框文字 |
| 强调底文字 | `#FFFFFF` | Primary 按钮 |
| 横幅次要 | `#D9FFFFFF` | 横幅副标题、快捷键胶囊 |

### 3.3 边框与分割线

- 主要边框 `#24FFFFFF`：卡片、输入框、下拉框。
- 次要边框 `#12FFFFFF`：嵌套面板。
- 强边框 `#33FFFFFF`：悬停、横幅胶囊。
- 分割线 `#16FFFFFF`：行分隔、区块分隔。

### 3.4 强调色与状态色

- 主强调 `#4CC2FF`；悬停 `#67CBFF`；按下 `#41A5D9`。
- 选中背景 `#334CC2FF`（20% 强调色）。
- 成功 `#3CB371`、警告 `#FFA500`、错误 `#CD5C5C`、危险 `#E81123`、信息 `#4CC2FF`。
- 状态徽标统一使用 15% 透明底 + 状态色文字，不额外加边框。

### 3.5 浅色主题

NG_bear 当前固定深色，不提供浅色切换。新增浅色主题时的规则：

- 只替换 Token 的 Color 值，不修改任何控件模板。
- 表面层级顺序保持“窗口 → 内容 → 卡片 → 控件”逐级变亮（浅色下逐级变暗或保持白底 + 描边）。
- 文字对比度不低于 WCAG AA（正文 4.5:1）。
- 状态色保持不变，透明底改为 12%–15%。
- 具体浅色值需在实现时测量并补入本表，禁止直接照搬深色值。

---

## 4. 字体规范

### 4.1 NG_bear 字体层级

| 层级 | 字号 / 字重 | 典型用途 |
| --- | --- | --- |
| Display | 30 / Bold | 品牌大标题（预留） |
| Title | 26 / Bold | 页面标题 |
| Subtitle | 20 / SemiBold | 页面内二级标题 |
| Section | 16 / SemiBold | 卡片分区标题 |
| Body | 14 / Regular | 正文、列表主文字、控件文字 |
| BodySmall | 13 / Regular | 紧凑正文、数字输入 |
| Label | 12 / SemiBold | 表单项标签、表头 |
| Caption | 12 / Regular | 说明、辅助信息 |
| Small | 11 / Regular | 最小辅助文字、徽标 |
| Micro | 10 / Regular | 折叠箭头、角标 |
| Logo | 9 / Bold | 标题栏 Logo |
| Mono | 12 / Regular | 坐标、版本号 |

规则：

- 页面标题只使用 `AppPageTitleText`，每页最多一个。
- 页面描述只使用 `AppCaptionText`，紧跟在页面标题下方，间距 4。
- 表格表头统一 `AppTableHeaderText`（11 / SemiBold / 辅助色）。
- 正文不手动设 `FontSize`；通过 Style 选择层级。
- 不使用斜体；不使用全大写英文标签。

### 4.2 BetterGI 字体证据

- BGI 在 `App.xaml` 中通过 `FontFamily` 资源使用 **MiSans**（`/Resources/Fonts/MiSans-Regular.ttf#MiSans`）[B]。
- 标题层级使用 WPF-UI 的 `FontTypography`（Title / Subtitle / BodyStrong / Body / Caption），具体字号由 WPF-UI 主题管理 [W]。
- BGI 未在源码中为每个字号写死像素值，因此本规范不把 WPF-UI 默认字号当作 BGI 自有 Token。
- NG_bear 不随包分发 MiSans，使用系统 Fluent 字体；如需改为 MiSans，只需替换 `AppFontFamily`，并确保字体授权与随包分发。

---

## 5. 尺寸与间距规范

### 5.1 控件高度

- 小控件 / 行内按钮：28（`AppControlHeightSmall`）
- 标准按钮 / 输入框 / 下拉框：32（`AppButtonHeight` / `AppInputHeight`）
- 主操作按钮：34（`AppControlHeightLarge`）
- 数值控件：32（`AppNumberSpinnerHeight`）
- 表格行：52（标准）/ 38（紧凑）
- 卡片标题行：64

### 5.2 间距使用规则

- 控件内部：2 / 4 / 6
- 同组元素：8 / 10 / 12
- 区块之间：16 / 20 / 24
- 页面级：32
- 页面内边距：24,16,24,20；地图双栏页：16。
- 卡片内边距：16；卡片标题行左右：16；图标到文字：12。
- 禁止出现 3、7、9、11、13、14、18、22、40 等非体系间距（测量值或类型值除外）。
- 现有代码中的 2 / 4 / 6 / 8 / 10 / 12 / 16 / 20 / 24 均视为合规。

### 5.3 响应式尺寸

- 默认窗口 900×600；最小 860×540。
- 导航 180；紧凑 48（由 WPF-UI 导航折叠控制）。
- 弹窗宽度不超过 760，保证在最小窗口内可完整显示。
- 表格固定列：勾选 48、操作 150；其余列按星号分配。
- 快捷键表固定列：类型 110、配置 170；功能列自适应。

---

## 6. 基础组件状态

所有组件均使用 `FontFamily="{StaticResource AppFontFamily}"`，除等宽与图标外不例外。

### 6.1 按钮

| 变体 | 默认 | 悬停 | 按下 | 禁用 | 焦点 |
| --- | --- | --- | --- | --- | --- |
| Primary `AppPrimaryButton` | 强调色底 / 白字 / 4 圆角 | 透明度 0.85 | 透明度 0.7 | 透明度 0.4 + 禁用字色 | 2px 内缩强调色焦点框 |
| Secondary `AppSecondaryButton` | `#2E2E2E` 底 + 1px 边框 | 透明度 0.85 | 透明度 0.7 | 透明度 0.4 | 同上 |
| Subtle `AppSubtleButton` | 透明底 | `#16FFFFFF` 填充 | `#26FFFFFF` 填充 | 0.5 + 禁用字色 | 同上 |
| Text `AppTextButton` | 透明底 / 强调字色 | 同上 | 同上 | 0.5 | 同上 |
| Danger `AppDangerButton` | `#E81123` 底 / 白字 | 透明度 0.85 | 透明度 0.7 | 透明度 0.4 | 同上 |
| Icon `AppIconButton` | 28×28 / 透明 | 填充 + 透明度 0.85 | 填充 + 0.7 | 0.4 | 同上 |
| Toolbar `AppToolbarIconButton` | WPF-UI Button / 32×32 / 0 内边距 | WPF-UI 主题 | WPF-UI 主题 | WPF-UI 主题 | 强调色焦点框 |

WPF-UI `ui:Button` 继续使用 `Appearance`（Primary / Secondary / Danger），不套用原生按钮模板；只统一字体、字号、光标与焦点框。

### 6.2 输入控件

| 控件 | 高度 | 字号 | 圆角 | 边框 | 焦点 | 禁用 |
| --- | --- | --- | --- | --- | --- | --- |
| `ui:TextBox` | 32 | 14 | WPF-UI 主题 | `#24FFFFFF` | 主题强调色 | 主题降低对比度 |
| `ui:PasswordBox` | 32 | 14 | WPF-UI 主题 | 同上 | 同上 | 同上 |
| `ui:NumberBox` | 32 | 14 | WPF-UI 主题 | 同上 | 同上 | 同上 |
| `AppComboBox` | 32 | 14 | 6 | `#24FFFFFF` | 强调色描边 | 0.5 + 禁用字色 |
| `NumberSpinner` | 32 | 13 | 6 | `#24FFFFFF` | 外层强调色描边 | 不提供禁用态（由调用方 IsEnabled 控制） |

输入规则：

- 文本默认不居中；只有账号、密码、备注、坐标等“表格单元格型”输入居中。
- 删除尾部清空按钮（`ClearButtonEnabled=False`）按页面语义决定；表格型输入统一关闭。
- 输入框不出现自定义背景色，统一使用 WPF-UI 主题或 `AppControlBackgroundBrush`。

### 6.3 选择控件

| 控件 | 尺寸 | 默认 | 悬停 | 选中 | 禁用 |
| --- | --- | --- | --- | --- | --- |
| `AppCheckBox` | 18 方框 / 20 命中区 | 透明底 + 辅助色 1.5px 边 | 强调色边 | 选中底 `#334CC2FF` + 强调色边 + 对勾 | 0.5 + 禁用字色 |
| `AppTableCheckBox` | 18 / 20 | 同上 | 同上 | 同上 | 同上 |
| `AppSwitchCheckBox` | 42×24 / 滑块 18 | 控件底色 + 1px 边 | 次要色边 | 强调色边 + 滑块在右 | 0.5 |
| `ui:ToggleSwitch` | WPF-UI 默认 | 主题 | 主题 | 主题 | 主题 |

开关的滑块位移动画由 `Motion.SwitchFeedback` 统一接管，不在页面里写 Storyboard。

### 6.4 数值输入

- 使用 `NumberSpinner`（自定义）或 `ui:NumberBox`（WPF-UI）。
- 宽度 120，高 32；箭头按钮 20×24，圆角 4。
- 数字字号 13，居中；上下箭头为 1.4px 描边 Path，颜色 `#8A8A8A`。
- 焦点由外层 Border 统一显示强调色描边，输入框本身不显示焦点框。

### 6.5 标签与徽标

| 类型 | 样式 | 用途 |
| --- | --- | --- |
| 普通标签 | `AppChipBorder` + `AppCaptionText` | 版本号、快捷键、计数 |
| 状态徽标 | `AppStatusBadgeBorder` + `AppStatusBadgeText` | 运行中、进行中 |
| 成功 / 警告 / 错误 / 信息 | `AppSuccessBadge*` 等 | 状态结果 |
| 分类标签 | `AppChipBorder` + `AppCaptionText` | 全局热键、分组 |
| 数值徽标 | `AppStatusBadgeBorder` + `AppStatusBadgeText` | 多开数量 |

徽标圆角 4，内边距 6,1；普通标签内边距 8,2；分类标签内边距 10,2。

---

## 7. 导航与组合组件

### 7.1 主窗口标题栏

| 项目 | NG_bear 值 | BGI 参考 |
| --- | --- | --- |
| 窗口 | 900×600，最小 860×540，Mica | FluentWindow 1050×700，Backdrop Auto [B] |
| 标题栏高度 | 32 | WPF-UI TitleBar 默认 [W] |
| Logo | 22×22，圆角 6，渐变底，9 号 Bold | 无独立 Logo（BGI 标题栏为系统标题）[B] |
| 标题 | 13 SemiBold，左侧 Logo 后 10px | 由 WPF-UI TitleBar 管理 [W] |
| 系统按钮 | WPF-UI 最小化 / 最大化 / 关闭，32 宽 | WPF-UI 默认 [W] |
| 右侧信息 | 版本胶囊、F9 多开主控台胶囊 | 无 [B] |

标题栏悬停 / 按下状态由 WPF-UI 主题管理，不在 NG_bear 内重写。

### 7.2 NavigationView

| 项目 | NG_bear 值 | BGI 参考 |
| --- | --- | --- |
| 导航宽度 | 180 | 160 [B] |
| 紧凑宽度 | 48 | WPF-UI 默认 [W] |
| 图标尺寸 | 20 | WPF-UI 默认 [W] |
| 项目高度 | 实测 40 | WPF-UI 默认 [W] |
| 项目间距 | 0（行高内） | WPF-UI 默认 [W] |
| 选中背景 | WPF-UI 主题 + 选中态 | WPF-UI 主题 [W] |
| 悬停背景 | WPF-UI 主题 | WPF-UI 主题 [W] |
| 选中指示条 | 3×16，圆角 1.5，强调色；280ms，52% 拉伸，BackEase 0.12 | BGI 有自定义动画指示条 [B] |
| 分组标题 | 当前未使用 | WPF-UI 支持 [W] |
| 分隔区域 | 关闭（`IsFooterSeparatorVisible=False`） | BGI 使用默认分隔 [W] |

导航宽度从 160 调整为 180 的原因：NG_bear 使用中文标签（账号管理、地图标点），160 会挤压文字。

### 7.3 页面内容布局

标准页面结构：

1. 页面标题：`AppPageTitleText`（26 / Bold）。
2. 页面描述：`AppCaptionText`（12），与标题间距 4。
3. 标题区到底部内容：16。
4. 工具栏：右对齐，32 高图标按钮。
5. 主内容：卡片、表格或双栏。
6. 底部操作 / 空状态：表格内空状态居中，页面底部操作右对齐。
7. 滚动：页面级纵向滚动；列表内部独立滚动；不出现横向滚动。

页面实现：

| 页面 | 布局 |
| --- | --- |
| 启动（首页） | 横幅 + 启动卡片 + 多开预览卡片；首页使用品牌横幅替代页面标题（BGI HomePage 同款） |
| 实时触发 | 页面标题 + 单卡片 |
| 独立任务 | 页面标题 + 可展开卡片 |
| 地图标点 | 页面标题 + 工具栏 + 世界筛选 + 左列表（300）/ 右地图（*） |
| 快捷键 | 页面标题 + 表格卡片 |
| 账号管理 | 页面标题 + 表格卡片 + 底部新增行 |
| 插件 | 页面标题 + 表格卡片（每插件一行 + 行内开关）+ 风险提示 |
| 设置 | 页面标题 + 提示卡片 + HUD 设置卡片 |

### 7.4 卡片

- `AppCardBorder`：`#232323` 底、1px `#24FFFFFF` 边、8 圆角、16 内边距。
- 卡片不使用阴影；靠背景色差和描边分层。
- 卡片悬停不抬升、不缩放、不位移（已按用户要求移除）。
- 卡片标题行 64 高；图标 36 占位；图标到文字 12。
- 卡片内分割线 1px `#16FFFFFF`。

### 7.5 列表

- 标准列表 `AppListBoxItemWithAccent`：行高 64，悬停 `#16FFFFFF`，选中同底色 + 左侧 3×（行高−12）强调条。
- 卡片列表 `AppListCardItem`：行间距 6，默认 `#232323`，悬停 `#2E2E2E`，选中 `#334CC2FF` + 强调色 1px 边。
- 列表项不做悬停位移、不做回弹缩放。
- 列表内部滚动条由 WPF-UI 主题管理。

### 7.6 表格

- 表头：34 高，底色 `#0AFFFFFF`，底部 1px 分割线，文字 11 / SemiBold / `#8A8A8A`。
- 数据行：52 高（账号）/ 38 高（快捷键），底部 1px `#16FFFFFF`。
- 行悬停：`#0DFFFFFF`。
- 隔行：`#06FFFFFF`（快捷键表）。
- 固定列：勾选 48，操作 150；账号/密码/备注按 1.4 / 1.1 / 1.1 分配。
- 表格外层使用卡片，表格本身不重复画外边框。
- 空状态：`AppEmptyStateText` 居中。

### 7.7 折叠面板

- 标题行 64，左右 16，图标 36，右侧主按钮 34 + 展开箭头 14。
- 标题行整行可点击；点击只切换内容区可见性。
- 内容区与标题行之间 1px 分割线。
- 展开内容 16,12,16,4（启动设置）/ 16,12,16,14（独立任务）。
- 展开箭头旋转 180°，由 `Motion.Rotate` 统一实现。
- 不使用 WPF-UI `Expander` 默认外观，保持与启动卡片一致的卡片式折叠。

### 7.8 Toast / 空状态

- Toast：`AppToastBorder`，三级表面 + 8 圆角 + 1px 边，由 `Motion.VisibilityFade` 淡入。
- 删除撤回 Toast：底部 3px 倒计时条，内层圆角 7（外层 8 − 1）。
- 空状态：`AppEmptyStateText`，12 / 辅助色 / 居中 / 上下 16。

---

## 8. 弹窗与浮层

### 8.1 弹窗层级

| 层级 | 宽度 | 用途 | 实现 |
| --- | --- | --- | --- |
| 提示 | 400 | MessageDialog | `AppDialogWidthNarrow` |
| 紧凑表单 | 360 | 文件夹命名 | `AppDialogWidthCompact` |
| 标准表单 | 440 | 标点编辑、批量修改 | `AppDialogWidthStandard` |
| 较宽表单 | 460 | 选择捕获窗口 | `AppDialogWidthMedium` |
| 预览 | 760 | 捕获结果 | `AppDialogWidthWide` |

### 8.2 统一规则

- 窗口：WPF-UI `FluentWindow`，`ExtendsContentIntoTitleBar=True`，`WindowBackdropType=Mica`，透明背景。
- 字体：`AppFontFamily` / 14，与主窗口一致（所有弹窗显式设置）。
- 内容内边距：20,10,20,0；标题说明与内容之间 12；底部按钮 20,12。
- 按钮：右对齐，取消在左、主操作在右，间距 8；主操作使用 `Appearance="Primary"`。
- 关闭按钮：使用 WPF-UI 标题栏默认关闭按钮。
- 遮罩：主窗口内不使用自定义遮罩；模态弹窗由 `ShowDialog` 阻塞。
- 阴影：Mica 窗口本身不额外加阴影；浮层（ComboBox / ContextMenu）使用 16px 模糊、2px 下移、35% 黑色阴影。

### 8.3 各弹窗

| 弹窗 | 宽度 | 高度 | 说明 |
| --- | --- | --- | --- |
| MessageDialog | 400 | SizeToContent | 图标 22、标题 + 正文、两个 76×32 按钮 |
| WaypointEditWindow | 440 | 710 | 名称 / 世界 / 编号 / 图标；NumberSpinner ×3 |
| WaypointFolderWindow | 360 | 200 | 单个名称输入 |
| WaypointBatchEditWindow | 440 | 600 | 两个 AppCheckBox + 世界 / 编号 + 图标选择 |
| CaptureTargetWindow | 460 | 520 | 窗口列表（AppListBoxItemWithAccent） |
| CapturePreviewWindow | 760 | 560 | 图片预览 + 保存按钮 |

### 8.4 菜单与右键菜单

- 承载：原生 `ContextMenu` + `AppContextMenu` 样式。
- 菜单项：`ui:MenuItem`，保持 WPF-UI 主题的悬停 / 选中 / 禁用状态。
- 菜单底板：`#2E2E2E`、1px `#24FFFFFF`、8 圆角、4 内边距、16px 模糊阴影。
- 菜单项图标：16px Fluent 图标；文字 14；图标与文字间距由 WPF-UI 模板管理。
- 标点列表不提供右键菜单；编辑统一使用选中行行尾的「编辑」按钮，删除使用顶部工具栏，避免同一操作存在多套入口。
- 分隔线：使用 `ui:Separator`（当前未使用）。
- 子菜单箭头：由 WPF-UI 模板管理（当前未使用）。
- 快捷键区域：由 WPF-UI 模板管理（当前未使用）。

---

## 9. 图标规范

- 图标库：WPF-UI `ui:SymbolIcon`（Segoe Fluent Icons）。
- 风格：Regular / 线性；不混用 Filled 与彩色位图图标。
- 尺寸：10（折叠箭头）、14（行内）、16（默认）、18（卡片图标）、20（导航 / 大图标）、22（弹窗图标）。
- 颜色：强调色（主图标）、`#B8B8B8`（次要）、`#8A8A8A`（表头 / 提示）。
- 禁用：跟随文字禁用色或整体 0.5 透明度。
- 图标与文字间距：6（行内）、12（卡片图标到文字）。
- 常用映射：

| 功能 | 图标 | 尺寸 |
| --- | --- | --- |
| 启动 / 运行 | `Play24` | 18 / 16 |
| 多开控制台 | `DeveloperBoard24` | 18 |
| 实时触发 | `Flash24` | 20 |
| 独立任务 | `Timer24` | 20 |
| 添加 | `Add24` | 16 |
| 删除 | `Delete24` | 16 |
| 文件夹 | `Folder24` | 16 |
| 编辑 | `Edit24` | 16 |
| 账号 | `Person24` | 18 |
| 折叠 | `ChevronDown24` | 14 / 10 |
| 提示 | `Info24` | 22 |
| 上传图标 | `ImageAdd24` | 16 |

- 图标按钮必须设置 `AutomationProperties.Name`；仅图标、无文字的按钮不得裸奔。
- 不使用 Emoji 作为界面图标；标点 Emoji 属于用户数据，不受此限制。

---

## 10. 主题规范

### 10.1 BetterGI 的主题实现

BGI 使用 WPF-UI 4.0.2 + Violeta 主题 [B]，支持：

| 主题 | 窗口背景 | Backdrop | 证据 |
| --- | --- | --- | --- |
| DarkNone | `#202020` | None | `WindowHelper.cs` [B] |
| LightNone | `#F3F3F3` | None | 同上 |
| DarkMica | Transparent | Mica | 同上 |
| LightMica | Transparent | Mica | 同上 |
| DarkAcrylic | `#64000000` | Acrylic | 同上 |
| LightAcrylic | `#64FFFFFF` | Acrylic | 同上 |

WPF-UI Violeta 主题负责控件背景、文字、边框、悬停、选中、禁用等颜色；BGI 未把这些颜色固化为自有 HEX，因此本规范不给出猜测值 [W]。

### 10.2 NG_bear 的主题实现

- 当前固定深色：窗口 `#101010`，内容 `#191919`，卡片 `#232323`，控件 `#2E2E2E`。
- 主窗口使用 Mica；弹窗使用 Mica。
- 不提供浅色切换；设置页也不暴露主题开关。
- 所有组件只引用 Token；未来新增浅色主题时，不改组件模板。

### 10.3 未来浅色映射规则

1. 新增 `ThemeLight.xaml`，覆盖 `App*Color` 键值。
2. 保持语义键名不变；组件样式不感知主题。
3. 文字与背景对比度 ≥ 4.5:1；次要文字 ≥ 3:1。
4. 状态色不变，透明底改为 12%–15%。
5. 图标颜色跟随文字语义键。
6. 主题切换后必须重跑截图参考库与对比度检查。

---

## 11. 响应式布局

| 场景 | 行为 |
| --- | --- |
| 窗口 900×600（默认） | 导航 180，内容区约 720；所有页面完整显示 |
| 窗口 860×540（最小） | 导航仍 180；内容区约 680；账号表列宽压缩但不出横向滚动；快捷键固定列 110+170 仍可容纳；地图右栏缩小但仍可交互 |
| 窗口 ≥ 1200 | 内容区变宽；卡片/表格按星号列拉伸；不新增列 |
| 导航折叠 | WPF-UI 紧凑模式 48；图标居中；文字隐藏 |
| 页面滚动 | 页面级纵向滚动；列表内部独立滚动；地图区域裁剪 |
| 表格溢出 | 账号表固定勾选 48 + 操作 150，其余星号；不横向滚动 |
| 快捷键表溢出 | 功能列压缩；类型/配置列固定 110/170 |
| 弹窗 | 最大宽度 760；在 860 最小窗口内仍完整显示；高度超出屏幕时由系统限制 |
| 图表 / 卡片排列 | 首页纵向堆叠；账号/快捷键单列；地图双栏固定比例；不因窗口宽度变成多列卡片 |
| 内容裁切 | 禁止文字被裁切；长文本换行或省略号；表格行固定高度内垂直居中 |

**验收方式**：将窗口缩到 860×540，依次打开启动、账号管理、快捷键、地图标点、设置、样式目录，确认无横向滚动、无文字裁切、无按钮溢出。截图见 `ui-reference/20-min-size-account.png` 与 `ui-reference/21-min-size-hotkey.png`。

---

## 12. 证据来源与未确认项

### 12.1 证据来源

| 编号 | 来源 | 用途 |
| --- | --- | --- |
| A | WPF-UI 4.3.0 默认控件与主题（NG_bear） | 控件模板、焦点、禁用、输入框外观 |
| B | BetterGI `App.xaml` | Violeta 主题、MiSans、ControlCornerRadius=6、PagePadding=48,20,48,28 |
| B | BetterGI `View/MainWindow.xaml` | FluentWindow 1050×700、NavigationView OpenPaneLength=160、Backdrop Auto、标题栏按钮 |
| B | BetterGI `View/Pages/HomePage.xaml` | 首页 Margin 42,16,42,12、横幅 200 高 / 8 圆角、Title/Subtitle/BodyStrong、CardExpander |
| B | BetterGI `Helpers/Ui/WindowHelper.cs` | DarkNone `#202020`、LightNone `#F3F3F3`、Acrylic `#64000000` / `#64FFFFFF`、Mica 透明 |
| B | BetterGI `AGENTS.md` | WPF-UI 4.0.2；局部样式应通过 BasedOn 继承 WPF-UI 默认样式 |
| C | Windows / WPF 原生控件默认值 | Window、ComboBox、ContextMenu 行为 |
| N | NG_bear `DesignTokens.xaml` / `Controls.xaml` / `Components.xaml` | 本规范全部 NG_bear 值 |
| N | `docs/ui-reference/*.png` | 实际渲染截图 |
| N | UIA 测量 | 导航项高度 40、主窗口最小尺寸下的布局 |

### 12.2 未确认项（不得当作已实现）

1. WPF-UI Violeta 主题的精确 HEX 颜色未在 BGI 源码中固化；本规范只记录“主题管理”，不写猜测值。
2. BGI 导航项悬停 / 选中的精确色值、标题栏内部高度、按钮内部 padding 未逐一测量；标记 [W]。
3. BGI 首页横幅使用图片背景，具体图片来源与裁切规则不在本次范围。
4. WPF-UI `TextBox` / `PasswordBox` / `NumberBox` 的焦点与禁用色由 4.3.0 主题管理，NG_bear 未覆盖。
5. BGI 的 Acrylic / Mica 在无桌面合成环境下的回退色见 `WindowHelper.GetFallbackBackgroundColor`，本规范未展开。
6. 浅色主题尚未在 NG_bear 实现，只给出映射规则。

---

## 13. BetterGI ↔ NG_bear 映射

| BGI 元素 | BGI 证据 | NG_bear 实现 | 类型 |
| --- | --- | --- | --- |
| FluentWindow 1050×700 | MainWindow.xaml [B] | 900×600，最小 860×540 | 适配复刻 |
| 标题栏 + 系统按钮 | WPF-UI TitleBar [W] | 32 高 + 22 Logo + 13 标题 + 版本胶囊 | 适配复刻 |
| NavigationView 160 | OpenPaneLength=160 [B] | 180，中文标签；自定义 3×16 指示条与 280ms 动画 | 适配复刻 |
| 首页横幅 200 / 8 圆角 | HomePage.xaml [B] | 132 / 10 圆角，渐变兜底 + 压暗层 + 快捷键胶囊 | 适配复刻（尺寸按 NG 窗口缩放） |
| 首页 Margin 42,16,42,12 | HomePage.xaml [B] | 页面内边距 24,16,24,20；横幅外边距 24 | 适配调整（NG 窗口更窄） |
| CardExpander | HomePage.xaml [B] | 启动卡片 / 独立任务卡片：64 标题行 + 分割线 + 展开设置 | 适配复刻 |
| 卡片 / 状态胶囊 / 按钮 | WPF-UI + Violeta [W] | `AppCardBorder` / `AppChipBorder` / 具名按钮样式 | 复刻规则，独立取值 |
| WPF-UI 输入控件 | ui:TextBox / NumberBox [W] | 统一 32 高 + 14 字号 + 焦点框 | 适配复刻 |
| 数据表格 | BGI 多处使用 DataGrid / ItemsControl [B] | 自绘 Border + Grid 表格：表头 34 / 行 52 / 38 | NG_bear 独立设计 |
| 右键菜单 | 原生 ContextMenu + ui:MenuItem [B] | `AppContextMenu` + `ui:MenuItem` + 图标 | 适配复刻 |
| TabView | BGI 未作为主窗口主导航 [B] | 未使用 | 不需要实现 |
| 主题切换（Dark / Light / Mica / Acrylic） | WindowHelper.cs [B] | 当前仅深色 + Mica；浅色规则已留 | 部分实现 |
| HUD / Overlay / 日志 / 地图 / 雷达 | BGI 有大量 HUD [B] | 明确排除，不修改 | 不实现 |
| MiSans 字体 | App.xaml [B] | 系统 Fluent 字体；可替换 | 适配调整 |
| ControlCornerRadius 6 | App.xaml [B] | 4 / 6 / 8 / 10 层级；控件 6 | 适配扩展 |
| PagePadding 48,20,48,28 | App.xaml [B] | 24,16,24,20 | 适配调整 |

**结论**：NG_bear 在窗口骨架、标题栏、导航、横幅、卡片折叠、输入控件与右键菜单上复刻 BGI 的视觉语言；在表格、账号管理、地图双栏等 BGI 没有直接对应的场景独立设计；HUD 严格不纳入。

---

## 14. 截图参考库

目录：`docs/ui-reference/`。所有截图均为当前构建的实际渲染，使用 Ctrl+Shift+D 组件参考库与正式页面导航截取。

| 文件 | 内容 |
| --- | --- |
| `01-main-window.png` | 主窗口：标题栏、导航、横幅、启动卡片、多开预览 |
| `02-catalog-colors-typography.png` | 组件参考库：颜色语义 |
| `03-catalog-typography-spacing.png` | 字体层级、间距等级、圆角等级 |
| `04-catalog-buttons-inputs.png` | 按钮、输入控件、数值控件 |
| `05-catalog-selection-badges-cards.png` | 选择控件、徽标、卡片与列表 |
| `06-catalog-table.png` | 表格表头 / 数据行 / 悬停 |
| `07-catalog-expander-dialog.png` | 折叠面板、弹窗示例 |
| `08-catalog-hud.png` | HUD 展示区（不在规范范围，仅保留原样） |
| `09-account-manager.png` | 账号管理页（操作列为「编辑」按钮） |
| `10-hotkey-settings.png` | 快捷键页 |
| `11-waypoint-manager.png` | 地图标点页（选中行显示行尾「编辑」按钮） |
| `12-settings.png` | 设置页 |
| `14-realtime-trigger.png` | 实时触发页 |
| `15-independent-task.png` | 独立任务页 |
| `16-waypoint-edit-dialog.png` | 标点编辑弹窗 |
| `17-capture-target-dialog.png` | 选择捕获窗口弹窗 |
| `18-capture-result-dialog.png` | 捕获结果弹窗 |
| `19-tooltip.png` | 工具栏图标按钮 Tooltip |
| `20-min-size-account.png` | 最小窗口 860×540：账号管理页 |
| `21-min-size-hotkey.png` | 最小窗口 860×540：快捷键页 |

![主窗口](ui-reference/01-main-window.png)

![组件参考库 - 颜色与字体](ui-reference/02-catalog-colors-typography.png)

![组件参考库 - 按钮与输入](ui-reference/04-catalog-buttons-inputs.png)

![账号管理](ui-reference/09-account-manager.png)

![地图标点](ui-reference/11-waypoint-manager.png)

---

## 15. 验收清单

### 15.1 交付物验收

- [x] 1. Design Tokens 表：颜色、字体、尺寸、间距、圆角、描边全部落盘。
- [x] 2. 颜色规范：语义色、状态色、透明底、选中态、边框、横幅、地图。
- [x] 3. 字体规范：Display / Title / Subtitle / Section / Body / BodySmall / Caption / Label / Small / Micro / Mono。
- [x] 4. 尺寸与间距：控件高、图标、行高、弹窗宽度、间距等级。
- [x] 5. 基础组件状态：按钮、输入、选择、数值、标签与徽标。
- [x] 6. 组合组件：卡片、列表、表格、折叠、弹窗、菜单、Toast、空状态。
- [x] 7. 图标规范：库、尺寸、颜色、间距、常用映射、无障碍名称。
- [x] 8. 主题规范：BGI 多主题证据 + NG_bear 深色 + 浅色映射规则。
- [x] 9. 响应式规则：默认 / 最小窗口、导航折叠、表格列、弹窗宽度、内容裁切。
- [x] 10. 证据来源与 BGI↔NG_bear 映射表。
- [x] 11. 截图参考库：20 张实际渲染截图。
- [x] 12. AI IDE 执行清单（见 15.3）。

### 15.2 质量验收

- [x] 主窗口与所有正式页面无硬编码颜色（HUD 除外）。
- [x] 主窗口与所有正式页面无硬编码字号、圆角（HUD 除外）。
- [x] 所有弹窗显式使用 `AppFontFamily` / 14。
- [x] 所有页面有页面标题与描述（首页使用品牌横幅，作为 BGI 同款例外）。
- [x] 账号、快捷键、标点列表、插件列表的空状态统一。
- [x] 图标按钮具备 `AutomationProperties.Name`。
- [x] 右键菜单为深色主题，与页面一致。
- [x] 表格行悬停、表头底色、隔行色统一。
- [x] 按钮、输入、选择、数值、卡片、列表、表格、折叠、标签、弹窗均有参考库样例。
- [x] 构建 0 警告 / 0 错误。
- [x] 单元测试全部通过（171/171）。
- [x] 捕获测试流程可用：选择窗口 → 开始捕获 → 捕获结果。
- [x] HUD / Overlay / 日志 / 地图 HUD 未被修改。
- [ ] 浅色主题：未实现（当前产品固定深色；规则已留，不列入本次验收）。

### 15.3 AI IDE 执行清单

新增或修改界面时，按以下顺序执行：

1. **查 Token**：先看 `DesignTokens.xaml` 是否已有需要的颜色、字号、间距、圆角。
2. **加 Token**：缺什么补什么；颜色先 `Color` 后 `Brush`；不要先写死再替换。
3. **选组件**：优先使用 `AppCardBorder`、`AppTableHeaderBorder`、`AppTableRowBorder`、`AppChipBorder`、`AppComboBox`、`AppCheckBox`、`AppEmptyStateText`。
4. **做页面**：`AppPagePadding` + 页面标题 + 描述 + 卡片/表格；不新增页面级样式。
5. **做弹窗**：从 5 个宽度等级中选一个；字体、内边距、按钮区使用弹窗 Token。
6. **做图标按钮**：设置 `AutomationProperties.Name` 与 `ToolTip`；尺寸从图标 Token 中选。
7. **加参考库**：在 `StyleCatalogView` 添加样例；确保引用生产资源，不复制样式。
8. **自检**：搜索 `#`、`FontSize="数字"`、`CornerRadius="数字"`，确认正式页面无残留（HUD 除外）。
9. **构建测试**：`dotnet build NG_bear.csproj -p:Platform=x64`，`dotnet test`。
10. **视觉回归**：最小窗口 860×540 + 默认 900×600 截图；更新 `docs/ui-reference/`。
11. **补文档**：更新本规范与 `docs/AI开发日志.md`。
12. **不碰 HUD**：任何 HUD / Overlay / 日志 / 地图 / 雷达相关文件不纳入本次改动。

### 15.4 禁止事项

- 禁止在页面里写 `#FF...`、`FontSize="14"`、`CornerRadius="6"`。
- 禁止为单个页面新增一套按钮 / 输入框样式。
- 禁止给卡片加悬停抬升、给列表加悬停位移、给分组加回弹缩放。
- 禁止用阴影代替表面层级（浮层除外）。
- 禁止混用 Emoji 与 Fluent 图标作为界面图标。
- 禁止在 HUD 区域应用本规范的颜色或组件样式。
- 禁止把 WPF-UI 主题管理的颜色猜成 HEX 写进 Token。

---

## 附录 A：Token 速查

```xml
<!-- 背景 -->
AppWindowBackgroundColor      #FF101010
AppSurfacePrimaryColor        #FF191919
AppSurfaceSecondaryColor      #FF232323
AppSurfaceTertiaryColor       #FF2E2E2E
AppSurfaceSunkenColor         #FF1A1A1A
AppSurfacePreviewColor        #FF151515

<!-- 文字 -->
AppTextPrimaryColor           #FFF5F5F5
AppTextSecondaryColor         #FFB8B8B8
AppTextTertiaryColor          #FF8A8A8A
AppTextDisabledColor          #FF6B6B6B
AppTextOnAccentColor          #FFFFFFFF

<!-- 边框 / 分割 -->
AppBorderPrimaryColor         #24FFFFFF
AppBorderSecondaryColor       #12FFFFFF
AppBorderStrongColor          #33FFFFFF
AppDividerColor               #16FFFFFF

<!-- 强调 / 状态 -->
AppAccentColor                #FF4CC2FF
AppAccentHoverColor           #FF67CBFF
AppAccentPressedColor         #FF41A5D9
AppSelectionColor             #334CC2FF
AppSuccessColor               #FF3CB371
AppWarningColor               #FFFFA500
AppErrorColor                 #FFCD5C5C
AppDangerColor                #FFE81123
```

```xml
<!-- 字体 -->
AppFontFamily        Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI
AppFontFamilyMono    Cascadia Mono, Consolas, Microsoft YaHei UI
AppIconFontFamily    Segoe Fluent Icons

<!-- 字号 -->
30 / 26 / 20 / 16 / 14 / 13 / 12 / 11 / 10 / 9

<!-- 间距 -->
2 / 4 / 6 / 8 / 10 / 12 / 16 / 20 / 24 / 32

<!-- 圆角 -->
4 / 6 / 8 / 10 / 7（嵌套）/ 12（药丸）/ 1.5（指示条）
```

---

## 附录 B：本次实际落地清单

| 变更 | 文件 |
| --- | --- |
| 扩展 Token：语义色别名、状态色、表格色、字体层级、间距、尺寸、圆角、弹窗宽度 | `DesignTokens.xaml` |
| 新增文字层级、Subtle/Text 按钮、焦点框、AppComboBox、AppCheckBox、右键菜单、空状态 | `Controls.xaml` |
| 新增表头 / 分组 / 数据行样式、状态徽标变体、WPF-UI 输入控件统一几何 | `Components.xaml` |
| 主窗口横幅 / 启动卡片 / 多开预览 / 标题栏 / 导航全部 Token 化 | `MainWindow.xaml` |
| 页面标题与描述、表格样式、输入尺寸、空状态 | `Views/Pages/*.xaml` |
| 弹窗宽度等级、字体、内边距、按钮布局 | `Views/Dialogs/*.xaml` |
| 组件参考库扩展为 13 个分区 | `StyleCatalogView.xaml` |
| 图标按钮无障碍名称 | `WaypointManagerView.xaml`、`WaypointIconPicker.xaml` |
| 20 张实际渲染截图（含 2 张最小窗口回归） | `docs/ui-reference/*.png` |
| 本规范 | `docs/主窗口UI设计语言与组件规范.md` |

---

**版本**：v2.0
**最后更新**：2026-12-06
**维护规则**：任何新页面 / 新控件先改本规范与 Token，再写实现；不允许反向在页面里发明样式。
