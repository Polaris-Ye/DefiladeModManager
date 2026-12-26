# 工程规范（目录整洁 + 环境隔离）

> 约束来源：用户要求「所有运行环境保留在工程文件夹内，不装全局环境变量/环境；文件夹保持整洁规范」。
> 本文是这两条约束的**唯一权威说明**，所有新增文件必须遵守。

## 1. 环境隔离原则（零污染）

| 工具 | 安装位置（工程内） | 是否写全局 |
|---|---|---|
| NuGet 包缓存 | `.build/nuget-packages/` | ❌（csproj `RestorePackagesPath`） |
| .NET 构建产物 | `app/bin/`、`app/obj/` | ❌ |
| Rust / Cargo、npm（已移除） | 无 —— 2026-12-24 已随旧栈一并清除 | — |

- 当前 WinUI 3 工程**不需要任何环境变量**即可构建（直接 `dotnet build`）。
- 验证命令：`reg query HKCU\Environment` 不应出现 `RUSTUP_HOME`/`CARGO_HOME`。
- `.build/`、`app/bin/`、`app/obj/` 被 `.gitignore` 忽略，不进版本库。

## 2. 目录整洁规范（顶层只放必要项）

允许出现在工程根的顶层项（其余一律进子目录）：

```
Defilade Mod Manager/
├─ .build/            # 构建缓存（gitignore；目前仅 nuget-packages/ 与空的 tmp/）
├─ .workbuddy/        # 工作区记忆/会话（本地保留，gitignore，不进仓库）
├─ app/               # WinUI 3 + C# 桌面应用（唯一主工程；.NET 8 + Windows App SDK）
├─ archive/           # 历史版本归档（本地保留，gitignore，不进仓库）
├─ docs/              # 文档：ARCHITECTURE / NEXUS_API / NEXUS_BROWSER / UI_WINUI3 / UI_CHARTER / CONVENTIONS / ADR
│                     # （session-logs/ 为本地会话日志，gitignore，不进仓库）
├─ scripts/           # 工程脚本（如 push.sh：一键提交 + 推送 GitHub）
├─ .gitignore
├─ README.md
```

> `.tools/`（工程内 Rust/npm 工具链）已于 2026-12-24 随旧栈一起清除，不再是顶层项。

规则：
1. **一个文件必须归属一个目录**：源码进 `app/`，文档进 `docs/`，产物进 `.build/`。根目录禁止散落临时文件（`*.log`、`*.tmp`、`test.*`）。
2. **命名**：目录 `kebab-case`；C# 类型 `PascalCase`；文档 `UPPER_SNAKE.md`（ADR 用 `ADR-000N-*.md`）。
3. **禁止提交**：`.build/`、`app/bin/`、`app/obj/`、`*.log`、`*.db`、密钥。
4. **临时文件**：放 `.build/tmp/`，不污染根目录。
5. **新增顶层项需先更新本文件**；没有归属的新文件不放根目录。
6. **仓库只保留程序相关的源代码与文档**（用户 2026-12-26 明确要求）：`.workbuddy/`（记忆/对话）、`docs/session-logs/`（会话日志）、`archive/`（历史快照/归档）**只在本地保留、不进仓库**（已列入 `.gitignore`）；本地对话、记忆、开发想法等都不公开。
7. **git 提交说明只写面向用户的版本改动**（用户 2026-12-26 明确要求）：写成「加了什么功能 / 修了什么 / 文档 / 工程配置」这类版本改动；**不写**内部过程、记录/日志、目录整理、删除什么、心情路程，也不出现个人信息/账号（这些只在本地会话日志里）。示例：`新增：Mod 配组一键切换`、`修复：前置状态圆点不刷新`、`文档：更新 README`。`scripts/push.sh` 的默认提交说明为「更新代码 YYYY-MM-DD」。

## 3. 旧 Tauri/React 栈（已归档）

2026-12-24 起界面全面换为 WinUI 3 + C#，旧的 Tauri 2 + React + Rust 栈**已从工程根移除**，完整源码留存在
`archive/legacy-2026-12-24/source.zip`（43 条目 / 302,677 字节 / sha256 `a4165efa…`），清单见同目录 `manifest.json`。
归档不含 `.build/` 与 `.tools/` 的依赖缓存（这些缓存已于 2026-12-24 一并清除：`.tools/` 1.1G、`.build/cargo-target` 9.7G、`.build/npm-cache` 534M）。恢复方法：解压 `source.zip` 到临时目录即可查看旧代码；**不需要**也**不再维护**旧栈构建。

## 4. 开发期依赖缓存位置

- NuGet：`.build/nuget-packages/`（`app/DefiladeModManager.csproj` 的 `RestorePackagesPath` 指定）
- 提示：若想连 NuGet 缓存都放到 `.build/` 之外，需同步改 csproj，且不写全局环境变量。

## 5. WinUI 3 工程（app/）

当前主界面为 **WinUI 3 + C#**（.NET 8 + Windows App SDK 1.8，unpackaged 自包含）：

- 代码：`app/Models/`、`app/Services/`（GameService/AppStore/NexusClient/AppState/PrereqService）、`app/Pages/`（ModsPage/NexusPage/SettingsPage/PrereqPage）、`app/App.xaml(.cs)`、`app/MainWindow.xaml(.cs)`、`app/Program.cs`（自定义入口）。
- 构建：`dotnet build app/DefiladeModManager.csproj -p:Platform=x64 -v q`
  （NuGet 缓存固定在 `.build/nuget-packages`，由 csproj 的 `RestorePackagesPath` 指定，**不写全局环境变量**）。
- 输出：`app/bin/x64/Debug/net8.0-windows10.0.19041.0/DefiladeModManager.exe`。
- 运行数据（不进工程）：`%APPDATA%\com.defilade.modmanager\`（defilade.db SQLite、nexus-cache）。
- 忽略项：`app/bin/`、`app/obj/`（已加入 `.gitignore`）。
- 构建坑：若 XamlCompiler 报 `MSB3073 退出代码 1` 且无错误详情，删 `app/obj` + `app/bin` 后重建。
- 窗口尺寸：只在 `MainWindow` 的 `Activated` 里用 `AppWindow.MoveAndResize` 设**一次**；不要反复 `SetWindowPos` 纠偏（会覆盖 WinUI 的「还原尺寸」缓存）。
