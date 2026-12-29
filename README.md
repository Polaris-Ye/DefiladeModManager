# Defilade Mod Manager

面向 [Defilade](https://www.nexusmods.com/defilade) 的 Windows Mod 管理器与启动器。

原生 WinUI 3 界面；浏览、下载、安装、启停、配组、更新与启动，一个窗口里完成。

## 功能

- **Mod 管理**：自动检测游戏，支持文件选择和拖拽 `.zip` 批量导入、搜索与状态筛选、启用 / 停用（直接同步 DefiladeSE 的 `disabled_mods`）、卸载与批量启停
- **一键启动游戏**：页头主按钮直接启动 Defilade，自动检测游戏运行状态
- **配组（Profile）**：把当前所有 Mod 的启用状态保存为一组，支持新增、重命名、更新与一键切换
- **Nexus 浏览**：在应用内浏览、搜索、排序 Defilade 的 Nexus Mod，带封面缩略图及本机已安装 / 可更新徽标
- **内置浏览器下载**：在应用内打开 Nexus 页面（含只读网址条、自动下载接管与进度提示），下载后自动识别压缩包结构并安装
- **自动关联与版本更新检测**：自动将本地 Mod 与 Nexus 目录匹配，支持自动 / 手动关联与版本更新提醒
- **Mod 前置管理**：检测 DefiladeSE 是否安装、检查更新、安装 / 重装 / 卸载（自动还原原版引导 DLL）
- **社区汉化管理**：一键检测、安装、更新、切换语言及卸载 Defilade_zh 中文汉化补丁
- **自动翻译**：内置「翻译简介」面板，接入任意 OpenAI 兼容接口将 Mod 描述译为中文
- **原生外观与数据安全**：支持浅色 / 深色 / 跟随系统主题、Mica / Acrylic / 纯色背景材质、自定义数据与缓存路径；API Key 使用 Windows DPAPI 加密存储

## 使用

1. 在「已安装 Mod」页点击「检测游戏」（或手动指定游戏根目录）
2. 左侧「Nexus 浏览」可查找、浏览并用内置浏览器下载安装 Mod
3. 首次使用 Nexus 功能，请到「设置」填写 Personal API Key

## 系统要求

- Windows 10 1809 及以上（x64）
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)（或使用源码发布版本）
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)（Windows 11 已自带）

## 贡献者

- [@Polaris-Ye](https://github.com/Polaris-Ye) — 作者

## 许可

[MIT](LICENSE)
