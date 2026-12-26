# Nexus 内置浏览器（目录 + 网页复用 + 下载接管）

> 状态：已实现（2026-12-25，evt-0129）。
> 回退点：`archive/snapshots/2026-12-25-prenxweb/`（改动前快照）+ `archive/snapshots/2026-12-25-nxweb/`（改动后快照）。

## 1. 为什么这样做

原来的 Nexus 页是「自己画一遍网页」：列表 + 详情 + 描述 + 文件列表全是 GraphQL 拉的、
BBCode 自己渲染、图片自己下。问题：

- Nexus 页面本身的 **描述、截图、文件说明、登录态**是它自家渲染的，我们复刻永远慢半拍；
- 免费账号下载必须在网页上点 **Manual download**，API 拿不到直链（v1 `download_link.json` 403）；
- 文件命名、版本号、可选文件（OPT/OLD）的语义只有 Nexus 页面知道。

所以改成三层分工：

| 层 | 谁负责 | 说明 |
| --- | --- | --- |
| **目录** | 我们（`NexusPage` 列表） | GraphQL v2 分页目录，搜索/排序/多列/中文摘要 |
| **详情** | 复用 Nexus 网页（`NexusBrowser` 内嵌 WebView2） | 点「用内置浏览器打开」→ 直接加载 `https://www.nexusmods.com/defilade/mods/{id}`，登录态在 WebView2 里，文件页/描述/图片都是 Nexus 自己渲染 |
| **下载** | 我们接管（`DownloadStarting`） | 用户在页面点 Manual download → 我们不让 WebView2 弹自己的下载 UI，把 zip 落到 `downloads/nexus-{id}.zip` → `DownloadCompleted` → `ImportMod` 安装 |

**汉化保留**：详情面板的「翻译成中文」按钮（`TranslateButton`）+ `BbCodeParser` 富文本渲染
+ `TranslateService` 全部原样保留，未改动；`DetailInstallButton` 只在 `downloads/nexus-{id}.zip`
存在时可用。

## 2. 结构

```
NexusPage.xaml
└── Grid (Padding 24,20,24,16; Rows: Header / Notice / Content)
    ├── Page header（搜索/排序/刷新）
    ├── ContentGrid  Row=2（ListCol * | DetailCol 380）
    │   ├── ModList（目录；每项右侧 [内置浏览器] 按钮 → ListItemBrowser_Click）
    │   ├── DetailPanel（详情；底部 [用内置浏览器打开] + [从 zip 安装] + 翻译按钮）
    │   └── EmptyState / LoadingRing
    └── controls:NexusBrowser  Row=0 RowSpan=3（整页 overlay，Visibility=Collapsed）
```

`NexusBrowser`（`app/Controls/NexusBrowser.xaml(.cs)`）：

- 顶部工具条（标准 `Button` + `FontIcon`）：后退 / 前进 / 当前 URL 文本 / 在系统浏览器打开 / 关闭。
- 主体：`Microsoft.UI.Xaml.Controls.WebView2` + `LoadingPanel`（`ProgressRing` + 提示）。
- 事件：`DownloadCompleted(string path)`、`NavigationFinished(bool ok)`、`BrowserCloseRequested`。
- `DownloadPathResolver`：宿主注入，返回 `downloads/nexus-{modId}.zip`（解析 URL 里的 `/defilade/mods/(\d+)`）。

### 为什么 overlay 放在 ContentGrid 外面

`ContentGrid` 的行高是 `*`（没有确定高度），把 `WebView2` 放在它里面会拿到 0 高度或不确定高度，
WebView2 不渲染。把 `NexusBrowser` 放在外层 `Grid` 的 `Grid.Row="0" Grid.RowSpan="3"`，
它吃的是页面 `Grid` 的星号行高，有确定高度。**这是踩过的坑，改布局时别挪回去。**

## 3. 流程

1. 目录（`NexusPage`）点某一项的「内置浏览器」图标，或详情面板点「用内置浏览器打开」→
   `OpenBrowserForMod(modId)` → `Browser.Visibility = Visible` → `Browser.Navigate(url)`。
2. `NexusBrowser.EnsureWebAsync()`：自建环境 + `Web.EnsureCoreWebView2Async(env)`（**必须显式指定 userDataFolder**，
   见 §6 踩坑）→ 挂 `DownloadStarting` / `NavigationStarting` / `NavigationCompleted` / `SourceChanged` →
   `core.Navigate(url)`。
3. 用户在 Nexus 页面（WebView2 内）浏览；登录态与 Cookie 由默认 WebView2 用户数据目录保存。
4. 点 **Manual download**：
   - `OnDownloadStarting`：`args.Handled = true`（不弹系统下载 UI）；
     `DownloadPathResolver(_currentUrl)` → `args.ResultFilePath = downloads/nexus-{id}.zip`；
   - `op.StateChanged` 到 `Completed` → `DispatcherQueue.TryEnqueue(() => DownloadCompleted?.Invoke(this, result))`。
5. `NexusPage.OnBrowserDownloadCompleted`：解析文件名里的 mod id（或退回 `_detailModId`）→
   `InstallDownloadedZipAsync(path, modId)`：
   - `Task.Run(() => _state.ImportMod(zip))`（解包到 `mods/<name>/`）；
   - `modId` 已知时把 `ModRow.Source = "nexus"`、`NexusModId = id` 后 `UpsertMod`；
   - `_host.ShowNotice("已安装 …")` → `CloseBrowser()` → `_host.RefreshModsAfterInstall()`。

`MainWindow.RefreshModsAfterInstall()`：若 `_modsPage` 已创建则 `ReloadAsync()`；没创建过就不管
（进入页面时会自动扫描）。

## 4. 相关文件

| 文件 | 改动 |
| --- | --- |
| `app/Controls/NexusBrowser.xaml` / `.xaml.cs` | 新建：工具条 + WebView2 + 下载接管 |
| `app/Pages/NexusPage.xaml` | 加 `controls:` 命名空间、列表项浏览器按钮、详情两个新按钮、overlay |
| `app/Pages/NexusPage.xaml.cs` | 响应式布局、`OpenBrowserForMod/CloseBrowser`、`ResolveDownloadPath/ParseNexusModId`、`InstallDownloadedZipAsync` |
| `app/MainWindow.xaml.cs` | 新增 `RefreshModsAfterInstall()` |

## 5. 回退（快照）

工程没有 git 仓库，改动前已做源码快照：

```
archive/snapshots/2026-12-25-prenxweb/
  app-source.zip   # 23 个 app 源文件（改动前）
  manifest.json    # label / basis(evt-0128) / restore 说明
```

回退方法：

```bash
cd "H:/Defilade Mod Manager"
unzip -o archive/snapshots/2026-12-25-prenxweb/app-source.zip
# 然后删掉 app/Controls/NexusBrowser.xaml(.cs)（改动前不存在）
```

回到改动前的行为：Nexus 页仍能看到列表 + 详情 + 翻译，但没有内置浏览器入口
（旧版详情底部还是原来的按钮；`DetailInstallButton` 等不存在）。

改动后另存一个快照，方便「用了一阵觉得不行再回到这一版」：

```
archive/snapshots/2026-12-25-nxweb/
  app-source.zip   # 含 NexusBrowser（改动后）
  manifest.json
```

## 6. 未决 / 后续

### 实测踩坑（2026-12-25）：`0x80080005` + userDataFolder

WinUI 3 **非 MSIX**（`WindowsPackageType=None`）应用里 `Web.EnsureCoreWebView2Async()` 用默认环境会失败：

- `CoreWebView2Initialized` 事件给出 `COMException 0x80080005`（CO_E_SERVER_EXEC_FAILURE）；
- 没有 `msedgewebview2.exe` 子进程；exe 旁的 `DefiladeModManager.exe.WebView2/` 是空目录。

根因是 **默认 userDataFolder 在 exe 旁边**，在只读/受限位置建不出来（官方 issue 也提到「default is protected for unpackaged apps」）。

**修法（现已写入 `NexusBrowser.EnsureWebAsync`）**：显式建环境，userDataFolder 指到 `%LOCALAPPDATA%\com.defilade.modmanager\webview2`，
并带 `--no-sandbox`（本机 Win11 + WebView2 159 带沙箱渲染子进程起不来；旧 Tauri 栈 evt-0067 已证实过一次）：

```csharp
var userData = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "com.defilade.modmanager", "webview2");
Directory.CreateDirectory(userData);
var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--no-sandbox" };
var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, userData, options);
await Web.EnsureCoreWebView2Async(env);
```

实测结果：`CoreWebView2Initialized: exception=(none)`、`core=ok`，进程树里出现
`msedgewebview2.exe`（浏览器/GPU/网络/存储/渲染 5 个进程，父进程是管理器），带 `--no-sandbox`。
诊断日志：`%APPDATA%\com.defilade.modmanager\browser.log`（`WriteInitLog`，初始化失败/成功都会记）。

> `PrereqPage` 的「半自动更新（内置浏览器）」对话框仍是 `new WebView2().EnsureCoreWebView2Async()`（默认）、
> **也有同样风险**，后续应改成同一套 `CreateWithOptionsAsync` + userDataFolder，或直接复用 `NexusBrowser`。
>
> 「用内置浏览器打开后 Nexus 页面真的渲染出来」的截图确认还没做（用户在工作，已停止界面操作）。

### 其他待办

- `PrereqPage` 的 WebView2 对话框与 `NexusBrowser` 去重（同上）。
- `DetailInstallButton` 目前只会在点击时检查 zip；点「用内置浏览器打开」后回到详情不会自动刷新它。
