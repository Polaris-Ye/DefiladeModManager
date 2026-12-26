# ADR-0003: UI 路线（WinUI 3 vs Tauri + Fluent 主题）

- 日期：2026-12-23
- 状态：Proposed（待用户二选一）
- 相关：`docs/UI_WINUI3.md`

## 背景
用户问前端/UI 能否使用 Windows 11 同款的 WinUI 3。

## 选项
- **A（推荐）**：Tauri 2 外壳 + React 19 + **Fluent UI React v9**（或 shadcn + Fluent tokens）+ Mica 窗口材质（`window-vibrancy`）。保留 Rust 后端与跨平台能力，视觉接近 Win11 原生。
- **B**：纯原生 WinUI 3（C#/.NET 或 C++/WinRT）XAML + MVVM，仅 Windows，100% 原生观感；需承担 XAML/打包/控件生态成本。
- **C**：Electron + Fluent 主题（体积大，不推荐）。

## 提议
选 A。理由：后端重活在 Rust（哈希/解压/硬链接部署/进程），视觉上 Fluent 主题可达到 95% 像 Win11；Nexus API 模块与 IPC 设计不变。

## 后果
- A：需模拟 Mica/Fluent 细节；需锁定 Fluent UI React v9 与 React 19 的兼容版本。
- B：仅 Windows；放弃已选的 Tauri/Rust 技术栈；`WinUI.TableView` 替代 DataGrid；未打包分发需 Inno Setup/WiX。
