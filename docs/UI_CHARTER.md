# Defilade Mod Manager — UI 纲领（Fluent / WinUI 3 设计准则）

> 状态：**生效（2026-12-25）**
> 适用：`app/` 下全部 WinUI 3 界面（C# / Windows App SDK 1.8）。
> 参考：微软 Fluent 2 设计体系、WinUI 3 控件规范、IT之家 Windows 9.0（2026-12-25，WinUI 3 重构版）的实践。
> 权威性：与 `docs/ADR/ADR-0003-winui3-ui.md`（技术选型）互补——本文管**界面怎么做才「对」**，ADR 管**用什么技术做**。

---

## 1. 总纲

**一句话：用 Windows 自己的语言，把 Mod 管理器做成 Windows 11 设置页那样「看一眼就懂、点一下就对」。**

五条底线（冲突时按序让位：前一条永远赢）：

| # | 准则 | 含义 | 反面教材 |
|---|---|---|---|
| 1 | **原生优先** | 标准 WinUI 3 控件 + Fluent 令牌；不造控件、不改模板 | 自绘圆角卡片、手写 Toggle |
| 2 | **克制** | 一屏一个主任务；能删的元素就删；不为了「好看」加装饰 | 渐变、阴影、大标题占半屏 |
| 3 | **一致** | 同一个含义只有一种视觉表达（见 §4 令牌表） | 三个页面三种圆角 |
| 4 | **自适应** | 窗口从 900 拉到 3840 都不能坏：不挤压、不溢出、不出现横向滚动条 | 固定 `MinWidth` 卡死窄窗、固定两栏 |
| 5 | **可及** | 键盘可走通、焦点可见、对比度达标、读屏有名字 | 只支持鼠标的图标按钮 |

> 边界条款（来自用户 2026-12-24 的明确要求）：
> **除非特殊情况，不要使用自定义控件，尽可能完全按照 WinUI 3 规范来做。**
> 「特殊情况」只有三种：① 标准控件确实没有该能力（需在代码注释写明原因）；② 系统级窗口集成（标题栏、托盘、系统主题）；③ 视觉资源缺失（如新控件未随 SDK 发布）。其余一律用标准控件。

---

## 2. 技术底座（必须遵守的实现约束）

| 项 | 规定 |
|---|---|
| UI 框架 | WinUI 3（Windows App SDK 1.8），`net8.0-windows10.0.19041.0`，`Platforms=x64` |
| 窗口 | 未打包 `WindowsPackageType=None`，`WindowsAppSDKSelfContained=true` |
| 主题 | 跟随系统浅色/深色；`Application.RequestedTheme` 在 `App` 构造里设一次；系统标题栏同步（`DwmSetWindowAttribute`） |
| 材质 | `Window.SystemBackdrop`：Win11 → `MicaBackdrop`；Win10 → `DesktopAcrylicBackdrop`；运行时用 `IsSupported` 判定，失败回退纯色 |
| 控件 | 只用 `Microsoft.UI.Xaml.Controls` 标准控件；**禁止 `ControlTemplate` 覆盖**、**禁止自写 `UserControl` 替代标准控件**、**禁止第三方控件库**（除非另有 ADR） |
| 图标 | `FontIcon` / `SymbolIcon` / `PathIcon`（Segoe Fluent Icons，`&#xE7xx;`） |
| 颜色 | 只用 `ThemeResource` 的 Brush/Color 令牌；**禁止硬编码 `#RRGGBB`**（BBcode 解析出的描述颜色是**内容数据**，不在此列） |
| 字体 | 正文 `Segoe UI Variable`（系统默认）；等宽 `Cascadia Mono, Consolas, Courier New` |
| 本地化 | 所有可见文字走资源（当前中文直接写在 XAML，后续抽 `.resw` 时再迁） |

---

## 3. 视觉规范（令牌表——只认这张表）

### 3.1 圆角（Fluent 规范：内层 4 / 外层 8）

| 场景 | 圆角 | 令牌 |
|---|---|---|
| 页面内卡片、列表项、输入框、按钮 | **4** | `ControlCornerRadius` / `OverlayCornerRadius` 自动给控件；自建 `Border` 一律 `4` |
| 弹窗、浮层、Flyout、Tooltip、TeachingTip | **8** | 控件自带 |
| 图片、缩略图、头像 | 4 | — |

> 现状债：`ModsPage`/`NexusPage`/`SettingsPage` 里存在 6/7/8/9/10 的自写 `CornerRadius`，必须统一收回 `4`（弹窗类除外）。

### 3.2 间距（4px 栅格）

| 项 | 值 |
|---|---|
| 页面内边距 | `24,20,24,16` |
| 卡片内边距 | `16`（列表项 `14,10`） |
| 组间距（StackPanel Spacing） | `4` / `8` / `12` / `16` 四档，不出现 5、10、14 等杂数 |
| 元素间距 | 同一容器内统一一个值，不混用 |

### 3.3 字号层级（对齐 Fluent `TextBlock` 官方样式，不自造数值）

| 层级 | 官方样式 | 字号/字重 | 用途 |
|---|---|---|---|
| 页面标题 | `TitleTextBlockStyle` | 28 / SemiBold | 每页唯一主标题 |
| 区块标题 | `SubtitleTextBlockStyle` | 20 / SemiBold | 卡片/分组标题 |
| 卡片标题 | `BodyStrongTextBlockStyle` | 14 / SemiBold | 列表项标题、设置项名 |
| 正文 | `BodyTextBlockStyle` | 14 / Regular | 说明文字 |
| 辅助 | `CaptionTextBlockStyle` | 12 / Regular，Secondary 色 | 路径、计数、时间 |

> 现状债：`App.xaml` 现有 5 个自写 `TextBlock` 样式（`PageTitleStyle` 等），应改为基于官方样式派生或直接引用官方 `StaticResource`。

### 3.4 颜色与材质令牌（只列常用，全部来自 ThemeResource）

| 用途 | 令牌 |
|---|---|
| 正文主色 | `TextFillColorPrimaryBrush` |
| 正文次色 | `TextFillColorSecondaryBrush` |
| 禁用/占位 | `TextFillColorTertiaryBrush` |
| 卡片底 / 描边 | `CardBackgroundFillColorDefaultBrush` / `CardStrokeColorDefaultBrush` |
| 分层底 | `LayerFillColorDefaultBrush` / `SolidBackgroundFillColorBaseBrush` |
| 强调 | `AccentFillColorDefaultBrush`、`AccentButtonStyle` |
| 状态 | 正常 `SystemFillColorSuccessBrush` / 待处理 `SystemFillColorCautionBrush` / 错误 `SystemFillColorCriticalBrush` |
| 焦点 | `FocusStrokeColorOuterBrush`（系统自动） |

### 3.5 动效

- 只用 WinUI 内置过渡（`EntranceThemeTransition`、`ContentThemeTransition`、`NavigationThemeTransition`、ToolTip/Flyout 内置动画）。
- 时长遵循系统（约 150ms 级）；**不自写 Storyboard 做装饰动画**；不阻塞输入的动画一律异步。

---

## 4. 组件规范（用哪个标准控件）

| 需求 | 标准控件 | 禁止 |
|---|---|---|
| 侧栏导航 | `NavigationView`（`PaneDisplayMode=Left`，`IsPaneOpen=True`，`OpenPaneLength=240`） | 自绘侧栏 |
| 页头主操作 | `Button` + `AccentButtonStyle`（唯一主按钮） | 彩色自绘按钮 |
| 页面次要操作 | 默认 `Button`；图标+文字用 `StackPanel Orientation=Horizontal Spacing=6`（`FontIcon` 14px + `TextBlock`） | 纯文字无图标、纯图标无提示 |
| 危险操作 | `Button` + 二次确认 `ContentDialog` | 无确认直接删 |
| 设置项 | `ToggleSwitch` / `ComboBox` / `TextBox` / `PasswordBox`，每项一行「标题 + 说明 + 控件」 | 自绘开关、CheckBox 模拟开关 |
| 信息提示 | `InfoBar`（`Severity` 区分） | 自绘提示条 |
| 空态 / 加载 / 错误 | 空态：居中 `FontIcon` + 说明 + 主按钮；加载：`ProgressRing`；错误：`InfoBar` + 重试按钮 | 空白页、纯文字「加载中」 |
| 列表 | `ListView`（默认 `ItemsStretch=Fill`）；数据量大用 `ItemsRepeater` + 虚拟化 | 一堆 `StackPanel` 堆子项 |
| 表格型 | 无官方 DataGrid → 用 `ItemsRepeater`/`ListView` 列式布局；不得引第三方表格库除非写 ADR | — |
| 菜单 | `MenuBar` / `MenuFlyout` / `CommandBar` | 自绘下拉 |
| 展开分组 | `Expander`（默认折叠的「旧文件」即用此） | 自绘折叠 |
| 富文本 | `RichTextBlock`（可选文本）；需要编辑才用 `RichTextBox` | `TextBlock` 拼标签 |
| 弹窗 | `ContentDialog`（`XamlRoot` 必须设） | 自绘遮罩 |
| 教程 / 引导 | `TeachingTip` | 自绘气泡 |
| 滚动 | 页面唯一 `ScrollViewer`（`VerticalScrollBarVisibility=Auto`）；页面内禁止嵌套垂直滚动 | 双层滚动条 |
| 工具提示 | `ToolTipService.ToolTip`，纯图标按钮**必须**有 | 无 |

---

## 5. 布局与自适应（窗口 900–3840 逻辑 px 都成立）

### 5.1 断点（按窗口内容区宽度）

| 断点 | 宽度 | 行为 |
|---|---|---|
| 紧凑（compact） | < 640 | 侧栏折叠成图标（`NavigationView` 自动）；单列；详情页全屏（导航进入） |
| 中等（medium） | 640–1007 | 侧栏展开；列表单列 + 详情面板右侧（约 380）或下方 |
| 宽（wide） | ≥ 1008 | 侧栏展开；内容区可多列（列表 2–3 列网格）；详情并排 |

### 5.2 硬规则

1. **禁止页面级 `MinWidth`/`MinHeight` 硬下限**（当前三页都有 `MinWidth="720"`，必须去掉）。
2. 布局用 `Grid` 星号列 + `Auto`，不写死像素宽度（详情面板 380 这类可用 `MinWidth/MaxWidth` 约束）。
3. 用 `AdaptiveTrigger`（`VisualStateManager`）或监听 `ActualWidth` 切换布局状态；切换不得丢失输入内容/滚动位置。
4. 文本一律 `TextWrapping=Wrap` 或 `TextTrimming=CharacterEllipsis`，禁止溢出截断无提示。
5. 高 DPI：目标 100% / 125% / 150% / 200%；图标与文字用逻辑 px，位图用 `BitmapImage` 自动缩放；不做像素级硬编码。
6. 键盘：Tab 顺序自然；Esc 关浮层；Enter 触发主按钮；焦点环不得被自定义样式抹掉。

---

## 6. 状态与反馈

- **三态齐备**：每个列表/面板都必须有 空 / 加载 / 错误 三态（PR 验收项）。
- **长任务**：`ProgressRing` + 可取消（`Task` + `CancellationToken`），不冻结 UI 线程；完成后 `InfoBar` 或状态文字更新。
- **乐观反馈**：开关类操作先改 UI，失败回滚并 `InfoBar` 报错。
- **错误文案**：说人话 + 给下一步（「检测失败：未找到 Defilade 目录 —— 点此指定」），不抛异常字符串。
- **系统集成**：主题跟随、系统标题栏同步、Windows 透明效果开关关闭时的回退。

---

## 7. 材质与外观设置（后续 backlog，先写规矩后实现）

- 设置 → 界面：**背景材质** 单选（`Mica` 默认 / `Mica Alt` / `Acrylic` / 纯色），按平台能力 `IsSupported` 自动禁用不支持的项。**（已实现，2026-12-25）**
- 设置 → 界面：**窄屏详情行为**（并排 / 全屏）、**列表多列**（开关，默认开）。
- 存储：设置写入 `%APPDATA%\com.defilade.modmanager\defilade.db` 的 `settings` 表（键 `ui_backdrop`、`ui_list_columns` …），重启生效（材质可即时生效）。
- 任何针对平台的判断都走 `IsSupported` 而不是判断系统版本号。

---

## 8. 验收清单（每个 UI 变更合并前必须过）

- [ ] 只用标准控件；没有 `ControlTemplate`、没有自绘控件、没有硬编码颜色
- [ ] 所有圆角属于「4（内）/ 8（浮层）」两档
- [ ] 字号用官方 `TextStyle` 层级，不自造第五档
- [ ] 页面无 `MinWidth` 硬下限；在 900 宽与 3840 宽下均不挤压/不溢出
- [ ] 空/加载/错误三态齐备
- [ ] 键盘可走通、纯图标按钮有 ToolTip 与 `AutomationProperties.Name`
- [ ] 浅色/深色模式都看过（截图对比）
- [ ] 有 `x:Name` 供自动化与后续测试（或 `AutomationId`）
- [ ] 改动记录进 `docs/session-logs/`；涉及新规范时更新本文件

---

## 9. 现状债清单（2026-12-25 首批清偿后）

| # | 位置 | 问题 | 处理 |
|---|---|---|---|
| D1 | ✅已修 | 18 处自写 `CornerRadius`（6/7/8/9/10）→ 全部收回 `4` | — |
| D2 | ✅已修 | 5 个自造 `TextBlock` 样式 → 全部基于官方 `TitleTextBlockStyle`/`CaptionTextBlockStyle`/`BodyStrongTextBlockStyle` 派生 | — |
| D3 | ✅已修 | 三页 `MinWidth="720"` 已去掉；窗口最小宽 760→480 | — |
| D4 | ✅已修 | 材质切换：设置→外观 下拉（Mica / Mica Alt / Acrylic / 纯色），`IsSupported` 判定 + 回退，写 `ui_backdrop` | — |
| D5 | ✅已修 | NexusPage 窄屏（<640）详情全屏+返回按钮；宽屏 ≥1008 列表 2~3 列；ModsPage ≥680 两列 / ≥1200 三列 | — |
| D6 | `MainWindow` | 标题栏未与内容区集成（`ExtendsContentIntoTitleBar` 未启用） | 评估后再做，需先做高 DPI 适配 |
| D7 | 全局 | 缺 `AutomationProperties.Name`、缺空/加载/错误三态统一组件 | 逐页补 |

---

## 10. 参考

- `docs/ADR/ADR-0003-winui3-ui.md` — 技术选型（为什么 WinUI 3）
- `docs/UI_WINUI3.md` — 早期选型对比（历史留档）
- IT之家 Windows 9.0（2026-12-25）：证明「纯 WinUI 3 标准控件 + Fluent 规范」可做成熟产品；其材质切换 / 自适应分栏 / 多列响应式 / 反转布局 / 高 DPI 六项实践与本纲领 §5、§7 对应
