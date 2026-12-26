# Defilade Mod Manager

一个面向游戏 **Defilade**（Godot 4.x 等距视角 RTS）的 Windows 桌面 **Mod 管理器 + 游戏启动器**。

界面完全采用 **WinUI 3 / Fluent 规范**，只使用官方标准控件；目标是「优雅、简洁、大方、高效、稳定」。

> 仓库只保留程序相关的源代码与文档。本地记忆、会话日志、开发想法等不进入本仓库（见 `.gitignore` 与 `docs/CONVENTIONS.md`）。

## 功能

- **已安装 Mod**：扫描/导入/启用/停用，配组（启用状态快照）、一键配组切换
- **Nexus 浏览**：GraphQL v2 分页目录、搜索/排序、Mod 详情与 BBCode 描述富文本、自动翻译（OpenAI 兼容 API）
- **内置浏览器**：应用内 WebView2 打开 Nexus 页面，接管 `Manual download` 的 zip 下载并安装
- **前置管理（DefiladeSE）**：检测 / 版本检查 / 更新 / 初装 / 重装 / 卸载；左下角状态圆点（绿=正常，橙=待更新，红=未安装）
- **设置**：Nexus API Key、翻译服务（地址 / Key / 模型）、界面背景（Mica / Acrylic 等）

## 技术栈

| 项 | 选型 |
|---|---|
| 语言 / 运行时 | C# / .NET 8（`net8.0-windows10.0.19041.0`） |
| UI | WinUI 3（`Microsoft.WindowsAppSDK 1.8`，未打包 `WindowsPackageType=None`，自包含 `WindowsAppSDKSelfContained=true`） |
| 数据 | SQLite（`Microsoft.Data.Sqlite`） |
| 网络 | Nexus Mods API v2（GraphQL）+ 内置 WebView2 |

## 构建

前置：.NET 8 SDK（Windows x64）。NuGet 包缓存在工程内 `.build/nuget-packages`（csproj 已指定），不写全局环境变量。

```bash
dotnet build app/DefiladeModManager.csproj -p:Platform=x64 -v q
```

产物：`app/bin/x64/Debug/net8.0-windows10.0.19041.0/DefiladeModManager.exe`

> 若构建报 `MSB3073 退出代码 1` 且无错误详情，删 `app/obj` + `app/bin` 后重建。

运行数据（不进仓库）：`%APPDATA%\com.defilade.modmanager\`（`defilade.db`、`nexus-cache`、`browser.log`、`crash.log`）。
WebView2 数据：`%LOCALAPPDATA%\com.defilade.modmanager\webview2`。

## 目录结构

```
app/                    WinUI 3 + C# 主工程
  Pages/                ModsPage / NexusPage / PrereqPage / SettingsPage
  Controls/             NexusBrowser（内置 WebView2 浏览器控件）
  Services/             AppState / AppStore / GameService / NexusClient / PrereqService / TranslateService
  Models/               数据模型与 BBCode 解析
docs/                   架构、Nexus API、内置浏览器、UI 规范、ADR 等文档
scripts/                push.sh 一键提交并推送 GitHub
```

文档入口：

| 文档 | 内容 |
|---|---|
| `docs/ARCHITECTURE.md` | 技术选型与架构（历史决策） |
| `docs/ADR/` | 架构决策记录（Nexus API、WinUI 3 路线） |
| `docs/NEXUS_API.md` | Nexus Mods API v2 / GraphQL 说明 |
| `docs/NEXUS_BROWSER.md` | 内置浏览器与下载接管 |
| `docs/UI_WINUI3.md` / `docs/UI_CHARTER.md` | WinUI 3 设计规范与界面纲领 |
| `docs/CONVENTIONS.md` | 工程规范（目录整洁 + 环境隔离 + 仓库范围） |

## 贡献者

- [@Polaris-Ye](https://github.com/Polaris-Ye) — 作者
- DeepSeek — 共同创作者（代码与文档的协作编写）

## 许可

本仓库代码以 MIT 许可发布（详见 `LICENSE`）。
