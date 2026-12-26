# Nexus Mods API 集成方案

> 回答：Mod 的获取、更新、列表能否通过 N 网（Nexus Mods）Token API 实现？
> 结论：**能，但要分「读」和「写（下载）」两层，且下载受 N 网账号等级限制。**

## 1. 可行性总览

| 能力 | 能否用 Personal API Key | 备注 |
|---|---|---|
| Mod 列表 / 搜索 / 详情（名称、作者、版本、简介、文件清单） | ✅ 可以 | REST v1 `api.nexusmods.com/v1` 或 GraphQL v2 |
| 检查更新（比对本地的版本/文件哈希） | ✅ 可以 | 拉 `files.json` 或 GraphQL `modFileContents`；缓存 + 限流 |
| 自动下载（Premium 账号） | ✅ 可以 | `.../files/{fileId}/download_link.json` 直接返回 CDN 链接 |
| 自动下载（普通账号） | ❌ 不能纯靠 key | `download_link.json` 返回 **403「premium only」**；需借用站点的 `nxm://` 链接里的一次性 `key`/`expires`，或走浏览器登录拿 CDN 链接 |
| 提交/管理（endorse、tracked 等） | ✅ 可以（需用户授权） | 可选，非核心 |

关键依据（Nexus 官方/社区）：
- Personal API key 适用于**个人使用或测试阶段应用**；公开分发的应用需向 `support@nexusmods.com` 注册（拿 app slug，之后可用 SSO）。
- v1 `download_link.json`：「For premium users…；Non-premium members must provide the key and expiry from the .nxm link provided by the website」。
- 限流：约 300/600 请求突发、每秒恢复 1 个；服务端超限返回 429 → 客户端必须**退避 + 本地缓存**。
- SSO：`wss://sso.nexusmods.com`，用户在浏览器打开 `https://www.nexusmods.com/sso?id=<uuid>` 授权，websocket 回传 APIKEY。

## 2. 推荐实现架构

```
前端（React） ──IPC──▶ Rust `defilade-nexus` crate
                          ├─ auth: Personal key 存储（Windows Credential Manager / 加密存储）
                          ├─ client: reqwest + 令牌桶限流 + 429 指数退避 + 磁盘缓存
                          ├─ metadata: list/search/get mod, files, 更新比较
                          └─ download:
                               ├─ Premium  → API 直链 → 断点续传下载器
                               └─ 免费用户 → nxm:// 协议处理 或 内嵌浏览器登录
```

### 2.1 密钥与登录
- **Personal API Key**：设置页粘贴；落盘用 Windows Credential Manager（`keyring` crate）或 DPAPI 加密，**绝不进 SQLite 明文、不进日志**。请求头：`apikey: <key>`。
- **SSO（可选、体验最好）**：用户在浏览器点「授权」，应用用 websocket 等 key 回传。
- **公开分发前**：按 Nexus 规则注册应用（slug + 名称 + logo），否则有被限流/封 key 的风险。

### 2.2 列表 / 搜索 / 更新检查
- `GET /v1/games/defilade/mods.json`（可按 `sort`、时间窗、分类过滤）拉取列表与总数。
- `GET /v1/games/defilade/mods/{modId}.json` + `.../files.json` 拿文件清单与版本。
- **更新判断**：用 `file_id`/`version`/`uploaded_timestamp` 与本地 `mods` 表比对；本地记录 `(mod_id, file_id, 文件哈希)`。
- 缓存策略：列表 5–15 分钟 TTL，详情 1 小时；只对「用户可见/关注」的 Mod 做后台更新检查，避免烧配额。

### 2.3 下载的三种模式（按优先级）
1. **Premium 自动下载（全自动）**：调 `download_link.json` 拿 CDN 链接 → 下载器（断点续传、校验 MD5、临时文件原子重命名）→ 入 Mod 库。
2. **免费账号 + nxm 协议（半自动，推荐的免费体验）**：
   - 应用注册 `nxm://` 协议（Windows Registry / Tauri deep-link），并在安装程序里写入；
   - 用户在 Mod 页点「Download: Mod Manager」→ 系统把 `nxm://defilade/mods/103/files/123?key=...&expires=...` 交给本应用；
   - 本应用用 API key + nxm 里的 `key/expires` 调 `download_link.json` 换 CDN 链接 → 下载；
   - 或者直接弹内置浏览器/系统浏览器完成，页面下载链接由应用捕获（拿不到直接下载流，需要网页自动化，稳定性差一些）。
   - 注意：这就是 Vortex/Mod Organizer 的做法，用户已习惯。
3. **手动拖入 / 本地 zip**：任何 Mod 页面下载的压缩包拖进应用即安装（兜底 100% 可用）。

### 2.4 与「安装」的衔接
- Defilade 的 Mod 多数是「解压到 `Defilade.exe` 同级目录的 `mods/<mod名>/`，靠 **DefiladeSE** 加载」（示例：`mods/israel/mod.json`、`mods/zh_tw_localization/mod.json`）。
- 因此 `defilade-mods` 适配器要处理：
  - 压缩包结构探测（是否有 `mods/*/mod.json`、是否有 `DefiladeSE` 依赖）；
  - 依赖检查：未装 DefiladeSE 时提示并给出自动安装入口；
  - 版本更新：按 `mod_id + file_id` 记录来源，更新时对比新文件清单 → 重新部署并保留用户配置（`mod.json` 里的设置尽量不动）。

## 3. 速率与合规
- 客户端令牌桶：**默认 ≤ 1 req/s 持续**，突发 ≤ 30；429 → 指数退避（1s→2s→4s…上限 60s），并暂停该用户请求队列。
- 元数据优先 GraphQL v2 一次取多字段，减少请求数。
- 不要把 API key 写进 GitHub、日志或错误弹窗；分享日志时脱敏。
- 下载文件校验：优先用 API 给的 `md5`，本地算完再入库。
- 版权：只下载用户有权下载的 Mod，不在应用内再分发压缩包。

## 4. 需要确认
1. 你的 Nexus 账号是 **Premium** 吗？（决定能否全自动下载）
2. 是否接受注册 `nxm://` 协议（安装器写注册表）做免费半自动下载？
3. 列表/搜索是做「N 网 Defilade 全量浏览」，还是只做「已安装 Mod 的更新检查」？

## 4.1 决定（2026-12-23）：非 Premium 下的下载最优解

用户已确认：**非 Premium、接受 nxm 协议**。问「模拟浏览器行为的半自动是否最优」。

**结论：最优解是「内嵌浏览器会话（WebView2）+ nxm 收链」，而不是驱动真实浏览器做自动化。**

三档对比：

| 方案 | 操作步数 | 稳定性 | 风险 | 评价 |
|---|---|---|---|---|
| 纯 nxm 深链（系统浏览器 → 点 Mod Manager Download → 回调本应用） | 2–3 步 | 高 | 低 | 最稳的兜底，必须保留 |
| **内嵌 WebView2 会话（推荐）**：应用内打开 Mod 页 → 用户点「Mod Manager Download」→ 拦截 `nxm://` → 用 API key + key/expires 换 CDN 直链 → 下载 | 1–2 步 | 高 | 低 | 体验最好，且完全走站点正常流程 |
| 驱动真实浏览器（Playwright/Selenium 自动点按钮） | 0 步 | 低（页面改版即挂） | 高（绕过交互、触发风控、违反 AUP） | **不推荐** |

**推荐实现（两条腿）**：
1. **主路径**：Tauri 内嵌 WebView2（独立 data dir 持久化 Nexus 登录态）加载 `https://www.nexusmods.com/defilade/mods/<id>`；前端/后端监听导航事件，捕获 `nxm://...` 链接（用户在页面上点「Mod Manager Download」时产生）→ 解析 `key`/`expires` → 调 `download_link.json` → 下载。
2. **兜底**：注册 `nxm://` 协议（安装器写注册表），用户用系统浏览器时也能回传本应用；再不行就手动拖入压缩包。

**红线**：不要写脚本自动点击/绕过人机校验/抓取未授权下载链接——那既脆弱也违反 Nexus API 使用政策。所有「点击下载」由用户亲手完成，应用只负责**接收结果**。

这也解决了 nxm 方案的唯一痛点（用户要先在网页点一下）——在应用内嵌页面里完成，一步到位。

## 5. 参考
- API 文档（v2 GraphQL）：https://graphql.nexusmods.com/
- 快速开始 / 鉴权（v1）：`https://api.nexusmods.com/v1`，头部 `apikey`；`.../files/{id}/download_link.json`
- SSO 说明：`github.com/Nexus-Mods/node-nexus-api`（wss://sso.nexusmods.com）
- API 使用政策：https://help.nexusmods.com/article/114-api-terms-of-use
- 限流：约 300/600 突发、1 req/s 恢复；429 退避（node-nexus-api README）
