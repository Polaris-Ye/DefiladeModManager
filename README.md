# Defilade Mod Manager

面向 [Defilade](https://www.nexusmods.com/defilade) 的 Windows Mod 管理器。

原生 WinUI 3 界面，只使用 Fluent 标准控件；浏览、下载、安装、更新一个窗口内完成。

## 功能

- **Mod 管理**：自动检测游戏、导入 Mod、启用/停用；支持配组，一键切换整套启用状态
- **Nexus 浏览**：在应用内分页浏览、搜索、排序 Defilade 的 Nexus Mod，查看详情与描述
- **内置浏览器下载**：应用内打开 Nexus 页面，点击下载后自动接管安装
- **Mod 前置管理（DefiladeSE）**：检测 / 检查更新 / 安装 / 卸载，状态一眼可见
- **自动翻译**：接入任意 OpenAI 兼容接口，把英文描述译成中文

## 系统要求

- Windows 10 1809 及以上（x64）
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)（Win11 自带）
- 可选：Nexus Mods Personal API Key（在应用「设置」里填写）

## 构建

```bash
dotnet build app/DefiladeModManager.csproj -p:Platform=x64
```

产物位于 `app/bin/x64/Debug/net8.0-windows10.0.19041.0/DefiladeModManager.exe`。

## 文档

- [架构与选型](docs/ARCHITECTURE.md)
- [UI 规范](docs/UI_CHARTER.md)
- [内置浏览器](docs/NEXUS_BROWSER.md)
- [Nexus API](docs/NEXUS_API.md)
- [工程规范](docs/CONVENTIONS.md)

## 贡献者

- [@Polaris-Ye](https://github.com/Polaris-Ye) — 作者
- [DeepSeek](https://github.com/deepseek) — 协作开发

## 许可

[MIT](LICENSE)
