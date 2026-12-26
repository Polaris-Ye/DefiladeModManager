# Defilade Mod Manager — 技术选型与架构

> 状态：**历史决策文档（第一版结论，2026-12-23）—— 已被 ADR-0003 取代**
> 约束：桌面端、Windows 优先、界面要优雅简洁、性能与长期稳定性优先
>
> ⚠️ 本文描述的 Tauri 2 + React + Rust 栈已于 2026-12-24 全面换成 **WinUI 3 + C#**（见 `docs/ADR/ADR-0003-winui3-ui.md`）。
> 旧栈源码已归档至 `archive/legacy-2026-12-24/source.zip`，工程根目录已清理；本文仅作**选型对比与思路留档**保留。

## 0. 结论速览（TL;DR）

| 层 | 选型 | 一句话理由 |
|---|---|---|
| 应用外壳 | **Rust + Tauri 2** | 体积 5–10MB、内存 30–80MB；Rust 后端天然适合海量文件的哈希/解压/落盘 |
| 前端框架 | **React 19 + TypeScript** | 生态最大、类型稳定，组件与状态模型最适合 Mod 列表/冲突/虚拟滚动的复杂状态 |
| 构建工具 | **Vite 7** | 秒级热更新、Tauri 官方一等公民 |
| 路由 | **TanStack Router**（或 React Router） | 类型安全路由；单窗口应用也可退化为单页 + 状态机 |
| 样式 | **Tailwind CSS v4 + shadcn/ui（+ Radix 原语）** | 设计 token 化、无障碍可用、无运行时开销 |
| 前端状态 | **Zustand**（本地 UI 状态）+ **TanStack Query**（异步缓存） | 删除模板化（Redux）的样板，Query 管 IPC 缓存/失效/乐观更新 |
| 列表/虚拟化 | **TanStack Virtual** | 几千 Mod 不卡顿 |
| 后端语言 | **Rust（crate 模块化）** | 与外壳同语言；`rayon` 做并行哈希/IO；`tokio` 做异步任务队列 |
| 数据存储 | **SQLite（rusqlite，bundled）** | 单文件、事务可靠、备份即拷文件、离线无服务 |
| IPC 契约 | **tauri-specta / tauri-plugin-kdt** 生成 TS 类型 | 前后端类型同源，调用不会拼错字段 |
| 进程/日志 | **tauri-plugin-shell + tauri-plugin-log** | 子进程生命周期可控；结构化日志可归档 |

**如果必须一句式替代方案**：跳过 Rust 学习曲线 → **Electron + React**；想最快做出可用的本地 app → **Python + pywebview**（见 §6 对比）。但以「优雅 + 高效 + 稳定」为目标，Tauri 是首选。

## 1. 为什么是「本地外壳 + Web 前端」而不是传统 EXE

Mod 管理器/启动器的核心难点不在界面，而在：
1. 大文件校验（SHA-256/CRC）、批量解压、目录覆盖、回滚——**IO 密集**；
2. 长任务（下载、解压、校验）不能阻塞界面——**需要并发任务队列**；
3. 配置/状态要原子落盘——**需要事务**；
4. 界面要好看、可维护——**Web 技术栈最省力**。

这正是 Tauri 的甜区：Rust 处理 1–3，WebView2（Windows 自带）渲染 4。

## 2. 推荐架构（Cargo Workspace + 单可执行文件）

```
Defilade Mod Manager/
├─ src/                      # React 前端（Vite）
│  ├─ features/              # 按领域切分：mods / launch / conflicts / settings
│  ├─ components/ui/         # shadcn/ui 原子组件
│  ├─ stores/                # Zustand：UI 状态、任务队列视图
│  ├─ lib/ipc.ts             # 生成的强类型 invoke 封装
│  └─ routes/
├─ src-tauri/                # Tauri 外壳（窗口、菜单、权限、i18n）
├─ crates/                   # 业务核心，均可脱离 GUI 单测
│  ├─ defilade-core/         # 领域模型与纯逻辑：Mod、Profile、Rule、冲突计算
│  ├─ defilade-fs/           # 文件系统：哈希、解压、链接模式、事务回滚
│  ├─ defilade-mods/         # 各游戏/引擎的 Mod 格式适配（Defilade 的装载约定放这）
│  ├─ defilade-launch/       # 进程启动、参数、环境变量、注入、退出监控
│  └─ defilade-store/        # SQLite 仓储层、迁移、备份
├─ docs/
│  ├─ ARCHITECTURE.md        # 本文
│  └─ session-logs/          # 全量会话记录（md + jsonl）
└─ .workbuddy/memory/        # 工作区记忆
```

**分层原则**：`src-tauri` 只做「接线」（命令映射、事件转发、窗口），所有业务在 `crates/*`。这样核心逻辑可单测、可做 CLI、将来换外壳（Electron/Web 版）零成本。

## 3. 关键设计决策

### 3.1 安装模式：优先「硬链接 + 部署清单」，而不是拷贝
- Deploy 时把启用的 Mod 文件**硬链接**到游戏目录（同盘零拷贝、秒装秒卸）。
- 维护一份 `deployment manifest`（哪个源文件 → 哪个目标路径、层级、优先级）。
- 卸载/切换 Profile 时按清单精准删除，天然支持**冲突检测**（两 Mod 争同一路径 → 提示覆盖顺序）。
- 跨盘时降级为复制，并记录校验和，便于校验完整性。
- 对必须实体的游戏再提供「直接安装」模式（把 Mod 解压进游戏目录，同样记清单以便回滚）。

### 3.2 长任务与 IPC
- 所有耗时操作（解压/校验/下载/部署）进 **Rust 任务队列**，带 `task_id`、进度、可取消。
- 通过 Tauri `event` 向前端推送进度（节流，如 10 次/秒），避免 IPC 风暴。
- 前端 TanStack Query 订阅任务状态，乐观更新列表项。

### 3.3 数据模型（SQLite 草案）
```
games(id, name, install_path, exe_path, adapter)
mods(id, game_id, name, version, source_path, archive_hash, enabled)
mod_files(mod_id, rel_path, size, hash)             -- 展开后的文件清单
profiles(id, name, created_at)                      -- 配置档
profile_mods(profile_id, mod_id, order)             -- 优先级用 order 表达
deployments(id, profile_id, game_dir, mode, state)  -- 当前部署清单
deployment_files(deployment_id, src, dst, action)   -- 可回滚
settings(key, value)
```

### 3.4 稳定性手段
- `RUST_BACKTRACE=1` + `tauri-plugin-log` 写滚动日志，崩溃可追溯。
- 所有写操作走「**先写临时文件再原子重命名**」；数据库只开 WAL。
- 任何删除/覆盖先记入 `deployment manifest`，提供「一键恢复原状」。
- Tauri capability 最小权限原则；只用 `fs` 的**允许范围**（scoped paths）。
- 单实例锁（`tauri-plugin-single-instance`），避免两个进程同时写游戏目录。
- 自动更新用 `tauri-plugin-updater`（可选）。

### 3.5 性能要点
- Rust 侧 `rayon` 并行做 SHA-256；大文件用流式分块哈希（`sha2` + `memmap2` 可选）。
- 压缩包只读目录（`zip`/`sevenz-rust`）做「不落盘预览」。
- 前端列表用 TanStack Virtual；图标/封面走本地协议 `asset://` + 缓存。
- 首屏只加载目录元数据，文件明细按需查。

## 4. 抽取为 crate 的接口草案（示意）

```rust
// defilade-core/src/lib.rs
pub trait GameAdapter {
    fn detect_install(&self) -> Option<PathBuf>;
    fn scan_mods(&self, game_dir: &Path) -> Vec<ModCandidate>;
    fn validate_mod(&self, mod_dir: &Path) -> Result<ModMeta>;
    fn deploy_plan(&self, mods: &[ModMeta], profile: &Profile) -> DeployPlan;
}

// defilade-launch/src/lib.rs
pub struct LaunchSpec {
    pub exe: PathBuf,
    pub args: Vec<String>,
    pub env: Vec<(String, String)>,
    pub cwd: Option<PathBuf>,
}
pub fn launch(spec: LaunchSpec) -> Result<ChildHandle>;
```

Tauri 命令层只暴露：
`scan_game`、`import_mod`、`toggle_mod`、`reorder_mods`、`deploy_profile`、`launch_game`、`get_task`、`cancel_task`、`list_artifacts`。

## 5. 是否用 Electron / 纯 Rust GUI

- **Tauri**：体积与内存最优，Rust 业务强；代价是团队要接受 Rust，且部分原生能力要多写。
- **Electron**：前端体验完全一致、生态无死角；代价是 100MB+ 体积与更高内存。
- **纯 Rust GUI（egui / Slint / GPUI）**：极致性能、单一进程；代价是 UI 生态与美观度打磨成本高，复杂列表/主题要手写。
- **Python + pywebview**：最快原型，适合先验证「Defilade 的 Mod 装载规则」；不适合长期分发。

> 建议：**先用 Tauri + React 搭骨架；把 Defilade 特有的装载规则（文件放哪、清单格式、启动参数）封装进 `defilade-mods` crate**。若你更倾向先快速验证玩法，我可以先出一个 Python 原型，规则稳定后再迁到 Rust。

## 6. 需要你确认的输入（影响实现细节）

1. **Defilade 是什么引擎/平台？**（Unity？自研？Steam 游戏？）
2. **Mod 的常见形态**？（zip 包、文件夹、替换资源、BepInEx/MelonLoader 插件、还是纯数据表？）
3. **游戏是否允许启动参数/注入？**（需要直接执行 exe？需要传自定义参数？）
4. **是否需要联网**？（下载 Mod、更新、在线库 → 需要 HTTP 客户端与鉴权）
5. **是否要跨平台**？（只 Windows 就够，还是同时 mac/Linux）

拿到 1–4 后，我可以直接把 `GameAdapter` 的 Defilade 实现和部署清单格式定稿。

## 7. 实施里程碑（建议）

| 阶段 | 内容 | 产出 |
|---|---|---|
| M0 | 项目脚手架（Tauri 2 + Vite + React + shadcn） | 能跑的空壳 |
| M1 | 游戏检测 + Mod 扫描/导入 + SQLite | 能列出 Mod |
| M2 | 部署引擎（硬链接 + manifest + 冲突检测） | 能启停 Mod |
| M3 | 启动器（进程、参数、退出监控） | 能启动游戏 |
| M4 | 打磨：虚拟列表、主题、任务进度、日志、打包分发 | 可分发 |
