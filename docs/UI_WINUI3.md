# UI 技术选型：WinUI 3（Windows 11 同款）能否用？怎么用？

> 结论：**可以，但必须先做路线选择**——WinUI 3 是 C#/C++ 原生框架，与我们此前推荐的 Tauri（Rust + Web 前端）不是同一套技术栈。两条路各有取舍，下面给出对比与推荐。

## 1. 什么是「WinUI 3」
- 微软官方原生 UI 框架（Windows App SDK 的一部分），XAML + C# 或 C++/WinRT。
- 提供 **Fluent Design** 控件、**Mica / Acrylic** 材质、圆角、深浅色自动跟随系统主题；Windows 11 的设置、照片、PowerToys 等就是这类风格。
- 支持打包（MSIX）与未打包（`WindowsPackageType=None`）两种分发；1.5+ 未打包自包含支持 `PublishSingleFile`（首启解压到临时目录）。
- 已知限制：无包标识时不能自动更新/后台任务/文件关联（需传统安装器如 WiX/Inno 或 MSIX）；稳定版**没有官方 DataGrid**（第三方 `WinUI.TableView`）；XAML 设计器当前不支持 WinUI 3；部分特性仅 Win11（如 `CoreTextServicesManager`）。

## 2. 三条路线对比

| 维度 | A. Tauri 2 + Fluent 主题（推荐） | B. 纯原生 WinUI 3（C#/.NET 或 C++） | C. Electron + Fluent 主题 |
|---|---|---|---|
| 视觉是否「Win11 同款」 | **高**：可做到 95% 像（Mica 透窗、Fluent 圆角、Segoe UI Variable、系统色、暗色跟随） | 100% 原生 | 高 |
| 后端（哈希/解压/部署/进程） | Rust crate，性能最优 | C#：够用，需自写并行/大文件；C++：性能也好但开发慢 | Node：一般，大文件 IO 要多线程/子进程 |
| 体积 / 内存 | 5–10MB / 30–80MB | 约 30–80MB（自包含运行时）/ 40–100MB | 100MB+ / 150MB+ |
| 生态 / 开发速度 | React 生态最大，组件现成 | WinUI 生态较小，复杂列表要自己搭 | 生态最大 |
| 跨平台 | Windows/mac/Linux | **仅 Windows** | 三平台 |
| 与 Nexus API / IPC | 现有方案不变 | 直接 `HttpClient`，无 IPC 概念 | 同 Tauri，走 IPC |
| 风险 | 需模拟 Fluent 细节（Mica 要用 `window-vibrancy`/`mica` 类插件） | 学习 XAML 绑定、MVVM、打包分发；控件坑多 | 只是更重 |

## 3. 推荐：路线 A —— Tauri + Fluent/WinUI 风格

理由：
1. Mod 管理器的**重活在后端**（并行哈希、解压、硬链接部署、子进程），Rust 明显优于 C#（C++ 持平但开发慢）。
2. 视觉上「Win11 同款」完全可以用主题实现：**Tailwind 设计 token + Fluent 令牌**（圆角 8px、亚克力/云母背景、`Segoe UI Variable`、系统强调色、深浅自动切换），加上 Tauri 的 `mica-effect` / `window-vibrancy` 窗口材质插件，做出来的观感和原生设置页基本一致。
3. 已经定好的 Nexus API 模块（Rust `defilade-nexus`）、WebView2 渲染、调试工具都不浪费；未来要做 Linux/mac 也只是主题适配。

可用的 Fluent 组件方案（前端）：
- **Fluent UI React v9（`@fluentui/react-components`）**：微软官方 Fluent 2 组件库，最接近 Win11 观感，与 React 19 兼容；适合「要像 Win11 设置页」的场景。
- 或 **shadcn/ui + 自写 Fluent token**：更轻、更可控，适合追求自定义「优雅简洁」。
- 两者二选一即可，不要混用两套控件库。

**Mica 窗口实现**：Tauri 2 可用 `window-vibrancy`（`apply_mica`）或 `mica` 相关插件；原生 WinUI 3 用 `MicaBackdrop`/`SystemBackdrop`。

## 4. 何时选路线 B（纯 WinUI 3）
- 你明确要 100% 原生观感、只做 Windows、并且愿意用 C#（WPF/WinUI 经验）或 C++ 来写；
- 能接受 XAML 绑定 + MVVM（CommunityToolkit.Mvvm）+ 未打包分发（Inno Setup/WiX）的工程成本；
- 复杂表格用 `WinUI.TableView`（CommunityToolkit 的 DataGrid 未移植到 WinUI 3，不要用）。
- 此时 Nexus API 层直接用 `HttpClient` 写在 C# 的 `Services/Nexus/` 即可；DefiladeSE 集成（解压到 `mods/<name>/mod.json`）、进程启动与 Rust 方案相同，只是语言不同。

## 5. 建议的决策问题
- Q1：是否只做 Windows？（只 Windows + 想要 100% 原生 → B；要跨平台或要 Rust 性能 → A）
- Q2：你更想写 C#/XAML，还是 TypeScript/React + Rust？
- Q3：能否接受「95% 像 Win11」而非逐像素一致？

默认推荐：**路线 A（Tauri 2 + Fluent UI React v9 + Mica）**，可随时把前端换皮成 WinUI 风格而不动后端。

## 6. 决定（2026-12-23）

用户已选定 **路线 A**：Tauri 2 + Fluent 主题。组件库取 **Fluent UI React v9**（微软官方 Fluent 2）为主，辅以自写 token 调整；窗口材质用 Mica（`window-vibrancy`）。仅 Windows 做首要目标，但保留跨平台可能。
