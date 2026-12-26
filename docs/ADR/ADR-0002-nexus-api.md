# ADR-0002: Nexus Mods API 集成（N 网 Token API）

- 日期：2026-12-23
- 状态：Proposed（待用户确认账号等级与 nxm 协议）
- 相关：`docs/NEXUS_API.md`

## 背景
用户要求 Mod 的获取、更新、列表通过 N 网 Token API 实现。

## 决策（提议）
1. 元数据（列表/搜索/详情/文件清单/更新检查）使用 **Personal API Key**，Rust `defilade-nexus` crate 封装，带令牌桶限流、429 退避、磁盘缓存。
2. 下载分三模式：
   - Premium：API 直连 CDN 链接；
   - 免费：注册 `nxm://` 协议（或内嵌浏览器登录捕获）+ nxm 的 key/expires 换链接；
   - 兜底：手动拖入压缩包。
3. Key 存 Windows Credential Manager / DPAPI，不落明文。
4. 公开分发前按 Nexus 政策注册应用（slug + SSO）。

## 后果
- 免费账号无法「一键自动下载」，必须走 nxm 或浏览器；这是平台限制，不是实现问题。
- 需要安装器写 `nxm://` 注册表键。
- 需遵守 Nexus AUP，限流与脱敏是硬要求。
