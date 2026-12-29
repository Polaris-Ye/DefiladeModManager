using DefiladeModManager.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Storage.Pickers;

namespace DefiladeModManager.Pages;

public sealed partial class PrereqPage : Page
{
    private readonly MainWindow _host;
    private readonly AppState _state;
    private PrereqService.PrereqState? _st;
    private PrereqService.RemoteRelease? _remote;
    private DispatcherQueueTimer? _infoTimer;

    public PrereqPage(MainWindow host, AppState state)
    {
        _host = host;
        _state = state;
        InitializeComponent();
        _infoTimer = DispatcherQueue.CreateTimer();
        _infoTimer.IsRepeating = false;
        _infoTimer.Tick += (_, _) => PageInfoBar.IsOpen = false;
        Loaded += (_, _) => _ = ReloadAsync();
    }

    private Brush Res(string key)
    {
        try { return (Brush)Application.Current.Resources[key]; }
        catch { return new SolidColorBrush(Microsoft.UI.Colors.Gray); }
    }

    /// <summary>重新检测本地状态并刷新界面（不清空已拿到的远程信息）。</summary>
    public async Task ReloadAsync()
    {
        try
        {
            var gameDir = _state.GameDir ?? "";
            var st = await Task.Run(() => PrereqService.Check(gameDir));
            _st = st;

            // 用已有远程信息重算 NeedsUpdate；没有远程信息时用缓存/指纹兜底
            st.NeedsUpdate = PrereqService.ResolveNeedsUpdate(_state, st, _remote?.Version);
            if (_remote is not null) PrereqService.ApplyRemote(st, _remote);

            Render();
            _host.ApplyPrereqStatus(st.Installed, st.NeedsUpdate);

            // 首次进页面且还没拉过远程：后台自动查一次（有 key 才会成功）
            if (_remote is null && _state.NexusConfigured && st.Installed)
                _ = CheckUpdateAsync(showDialog: false);
        }
        catch (Exception ex)
        {
            ShowError("刷新前置状态失败：" + ex.Message);
        }
    }

    private void Render()
    {
        var st = _st;
        if (st is null) return;

        // 状态横幅
        if (!st.Installed)
        {
            StatusIcon.Glyph = "\uE783"; // Warning
            StatusIcon.Foreground = Res("SystemFillColorCriticalBrush");
            StatusText.Text = "未安装";
        }
        else if (st.NeedsUpdate)
        {
            StatusIcon.Glyph = "\uE896"; // Sync/update
            StatusIcon.Foreground = Res("SystemFillColorCautionBrush");
            StatusText.Text = "待更新";
        }
        else
        {
            StatusIcon.Glyph = "\uE73E"; // CheckMark
            StatusIcon.Foreground = Res("SystemFillColorSuccessBrush");
            StatusText.Text = "正常";
        }

        DescriptionText.Text = st.Description;

        // 本地信息
        LocalVersionText.Text = "已安装版本：" + (string.IsNullOrEmpty(st.Version) ? (st.Installed ? "（未能读到版本号）" : "—") : "v" + st.Version);
        LocalDetailsText.Text = st.Details ?? "";
        LocalSourceText.Text = string.IsNullOrEmpty(st.VersionSource) ? "" : "版本来源：" + st.VersionSource;
        InstallPathBox.Text = string.IsNullOrWhiteSpace(_state.GameDir)
            ? "（尚未检测到游戏目录）"
            : System.IO.Path.Combine(_state.GameDir, "mods", PrereqService.RuntimeDirName);

        // 远程信息
        if (_remote is not null)
        {
            RemoteVersionText.Text = "最新版本：v" + _remote.Version;
            RemoteDetailsText.Text = string.IsNullOrEmpty(_remote.FileName)
                ? ""
                : $"文件：{_remote.FileName}（{_remote.SizeText}）";
            RemoteTimeText.Text = string.IsNullOrEmpty(_remote.UploadedText) ? "" : "上传于 " + _remote.UploadedText;
            if (!string.IsNullOrWhiteSpace(_remote.ChangelogText))
                ChangelogText.Text = _remote.ChangelogText;
        }
        else
        {
            RemoteVersionText.Text = "最新版本：—（点「检查更新」从 Nexus 获取）";
            RemoteDetailsText.Text = "";
            RemoteTimeText.Text = "";
        }

        // 按钮文案与可用性
        if (st.Installed && st.NeedsUpdate)
        {
            InstallButtonText.Text = "更新到最新";
            InstallButtonIcon.Glyph = "\uE896";
        }
        else if (st.Installed)
        {
            InstallButtonText.Text = "重装 / 离线安装…";
            InstallButtonIcon.Glyph = "\uE8B7";
        }
        else
        {
            InstallButtonText.Text = "初次安装";
            InstallButtonIcon.Glyph = "\uE710";
        }

        // 未检测到游戏时，安装/卸载不可用
        bool hasGame = !string.IsNullOrWhiteSpace(_state.GameDir) && System.IO.Directory.Exists(_state.GameDir);
        InstallButton.IsEnabled = hasGame;
        UninstallButton.IsEnabled = hasGame && st.Installed;
        CheckUpdateButton.IsEnabled = _state.NexusConfigured && hasGame;

        // 提醒条
        if (!hasGame)
        {
            _infoTimer?.Stop();
            PageInfoBar.Severity = InfoBarSeverity.Warning;
            PageInfoBar.Title = "尚未检测到 Defilade，请先到「已安装 Mod」页检测游戏";
            PageInfoBar.IsOpen = true;
        }
        else if (!st.MissingBackup && st.Installed)
        {
            // 有原版备份是正常情况，不需要长期提示
            PageInfoBar.IsOpen = false;
        }
        else if (st.Installed && st.MissingBackup)
        {
            _infoTimer?.Stop();
            PageInfoBar.Severity = InfoBarSeverity.Informational;
            PageInfoBar.Title = "缺少原版引导 DLL 备份（libsentry_orig.dll）";
            PageInfoBar.Message = "卸载时无法还原原版 Sentry 崩溃报告；可在 Steam 中验证文件完整性恢复。";
            PageInfoBar.IsOpen = true;
        }
        else
        {
            PageInfoBar.IsOpen = false;
        }
    }

    private void ShowError(string msg)
    {
        _infoTimer?.Stop();
        PageInfoBar.Severity = InfoBarSeverity.Error;
        PageInfoBar.Title = msg;
        PageInfoBar.Message = "";
        PageInfoBar.IsOpen = true;
    }

    private void ShowOk(string title, string message = "")
    {
        PageInfoBar.Severity = InfoBarSeverity.Success;
        PageInfoBar.Title = title;
        PageInfoBar.Message = message;
        PageInfoBar.IsOpen = true;
        if (_infoTimer is not null)
        {
            _infoTimer.Stop();
            _infoTimer.Interval = TimeSpan.FromSeconds(6);
            _infoTimer.Start();
        }
    }

    // -----------------------------------------------------------------------
    // 检测状态
    // -----------------------------------------------------------------------

    private async void DetectButton_Click(object sender, RoutedEventArgs e)
    {
        DetectButton.IsEnabled = false;
        DetectButtonText.Text = "检测中…";
        try
        {
            var st = await Task.Run(() => PrereqService.Check(_state.GameDir ?? ""));
            _st = st;
            st.NeedsUpdate = PrereqService.ResolveNeedsUpdate(_state, st, _remote?.Version);
            Render();
            _host.ApplyPrereqStatus(st.Installed, st.NeedsUpdate);
            _host.ShowNotice(st.Installed
                ? $"DefiladeSE 已安装：v{st.Version ?? "?"}（{st.NeedsUpdate switch { true => "待更新", false => "正常" }}）"
                : "DefiladeSE 未安装");
        }
        catch (Exception ex)
        {
            ShowError("检测失败：" + ex.Message);
        }
        finally
        {
            DetectButton.IsEnabled = true;
            DetectButtonText.Text = "检测状态";
        }
    }

    // -----------------------------------------------------------------------
    // 检查更新
    // -----------------------------------------------------------------------

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await CheckUpdateAsync(showDialog: true);
    }

    private async Task CheckUpdateAsync(bool showDialog)
    {
        if (!_state.NexusConfigured)
        {
            if (showDialog)
                ShowError("未配置 Nexus API Key，无法检查更新。请到「设置」页填写 Personal API Key。");
            return;
        }

        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButtonText.Text = "检查中…";
        try
        {
            var remote = await PrereqService.GetRemoteReleaseAsync(_state);
            _remote = remote;
            var st = await Task.Run(() => PrereqService.Check(_state.GameDir ?? ""));
            _st = st;
            PrereqService.ApplyRemote(st, remote);
            PrereqService.ResolveNeedsUpdate(_state, st, remote.Version);
            Render();
            _host.ApplyPrereqStatus(st.Installed, st.NeedsUpdate);

            if (showDialog)
            {
                if (!st.Installed)
                    _host.ShowNotice($"DefiladeSE 未安装；Nexus 最新版本 v{remote.Version}");
                else if (st.NeedsUpdate)
                    _host.ShowNotice($"发现新版本 v{remote.Version}（已装 v{st.Version ?? "?"}），点「更新到最新」");
                else
                    _host.ShowNotice($"DefiladeSE 已是最新（v{st.Version ?? remote.Version}）");
            }
        }
        catch (Exception ex)
        {
            if (showDialog) ShowError("检查更新失败：" + ex.Message);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = _state.NexusConfigured;
            CheckUpdateButtonText.Text = "检查更新";
        }
    }

    // -----------------------------------------------------------------------
    // 安装 / 更新
    // -----------------------------------------------------------------------

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        var st = _st;
        bool hasGame = !string.IsNullOrWhiteSpace(_state.GameDir) && System.IO.Directory.Exists(_state.GameDir);
        if (!hasGame)
        {
            ShowError("尚未检测到游戏目录，请先到「已安装 Mod」页检测游戏。");
            return;
        }

        bool needUpdate = st is { Installed: true, NeedsUpdate: true };

        // 待更新时先问：半自动更新（打开下载页 + 自动识别下载好的 zip）还是手动选择压缩包
        if (needUpdate)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "更新 DefiladeSE",
                Content = $"已安装 v{st!.Version ?? "?"}，Nexus 最新 v{_remote?.Version ?? "?"}。\n\n" +
                          "• 半自动更新：打开 Nexus 下载页，点一次「Manual download」后管理器自动识别并安装（无需 Premium）\n" +
                          "• 手动安装：自己选一个已下载的压缩包",
                PrimaryButtonText = "半自动更新",
                SecondaryButtonText = "选择已下载的压缩包…",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None) return;
            if (result == ContentDialogResult.Primary)
            {
                await SemiAutoUpdateAsync();
                return;
            }
            // Secondary → 走下面的手动选包
        }
        // 选压缩包
        string? path;
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".zip");
            picker.SuggestedStartLocation = PickerLocationId.Downloads;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_host);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            path = file.Path;
        }
        catch (Exception ex)
        {
            ShowError("打开文件选择器失败：" + ex.Message);
            return;
        }

        await InstallFromZipAsync(path, needUpdate);
    }

    // -----------------------------------------------------------------------
    // 半自动更新：打开 Nexus 下载页 → 用户点一次 Manual download → 自动识别并安装
    // -----------------------------------------------------------------------

    private async Task SemiAutoUpdateAsync()
    {
        var downloads = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var fileName = _remote?.FileName;
        var prefix = PrereqService.OpenNexusDownloadPage(fileName);
        var since = DateTime.Now;

        ShowOk("已打开 Nexus 下载页",
            "在页面里点一次「Manual download」（免费账号即可）。管理器会自动检测下载好的压缩包并安装，无需再回来选择文件。");

        // 轮询下载目录：最多等 3 分钟，每 2 秒看一次
        var deadline = DateTime.Now.AddMinutes(3);
        string? zip = null;
        while (DateTime.Now < deadline)
        {
            await Task.Delay(2000);
            zip = PrereqService.FindNewDownloadZip(downloads, prefix, since);
            if (zip is not null) break;
        }

        if (zip is null)
        {
            ShowError("没有在下载目录发现新的压缩包，可改为手动选择已下载的文件。");
            return;
        }

        // 稍等片刻确保浏览器写完文件
        try { await Task.Delay(800); } catch { }
        _host.ShowNotice("已检测到下载文件：" + System.IO.Path.GetFileName(zip));
        await InstallFromZipAsync(zip, isUpdate: true);
    }

    private async Task InstallFromZipAsync(string path, bool isUpdate)
    {
        if (IsGameRunning())
        {
            ShowError("游戏正在运行：请先关闭 Defilade 再操作前置运行时。");
            return;
        }
        InstallButton.IsEnabled = false;
        InstallButtonText.Text = isUpdate ? "更新中…" : "安装中…";
        try
        {
            var gameDir = _state.GameDir!;
            await Task.Run(() => PrereqService.InstallFromZip(gameDir, path));

            var st = await Task.Run(() => PrereqService.Check(gameDir));
            _st = st;
            // 刚装完，如果之前有远程信息就用它判断是否还待更新
            st.NeedsUpdate = PrereqService.ResolveNeedsUpdate(_state, st, _remote?.Version);
            Render();
            _host.ApplyPrereqStatus(st.Installed, st.NeedsUpdate);
            _host.ShowNotice(isUpdate
                ? $"DefiladeSE 已更新到 v{st.Version ?? "?"}"
                : $"DefiladeSE 已安装（v{st.Version ?? "?"}）");
            ShowOk(isUpdate ? "更新完成" : "安装完成", $"已安装到 {System.IO.Path.Combine(gameDir, "mods", PrereqService.RuntimeDirName)}");
        }
        catch (Exception ex)
        {
            ShowError((isUpdate ? "更新失败：" : "安装失败：") + ex.Message);
        }
        finally
        {
            InstallButton.IsEnabled = true;
            Render();
        }
    }

    // -----------------------------------------------------------------------
    // 卸载
    // -----------------------------------------------------------------------

    private async void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        var st = _st;
        if (st is null || !st.Installed) return;
        if (IsGameRunning())
        {
            ShowError("游戏正在运行：请先关闭 Defilade 再卸载前置运行时。");
            return;
        }

        var hasBackup = !st.MissingBackup;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "卸载 DefiladeSE",
            Content = "将删除 mods\\DefiladeSE。\n" +
                      (hasBackup
                          ? "并把备份的原版 libsentry_orig.dll 还原为 libsentry.windows.release.x86_64.dll。"
                          : "没有原版 DLL 备份：会删除被替换的引导 DLL，之后请在 Steam 中「验证文件完整性」以恢复原版。") +
                      "\n\n已安装的 Mod 文件不会被删除，但缺少前置后大多数 Mod 不会生效。",
            PrimaryButtonText = "卸载",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        UninstallButton.IsEnabled = false;
        try
        {
            var gameDir = _state.GameDir!;
            var res = await Task.Run(() => PrereqService.Uninstall(gameDir));
            var st2 = await Task.Run(() => PrereqService.Check(gameDir));
            _st = st2;
            _remote = null;
            Render();
            _host.ApplyPrereqStatus(st2.Installed, false);

            var msg = res.RestoredBackup ? "已删除 mods\\DefiladeSE，并还原原版引导 DLL。" :
                      res.RemovedBootstrapDll ? "已删除 mods\\DefiladeSE 与被替换的引导 DLL，请在 Steam 中验证文件完整性以恢复原版。" :
                      "已删除 mods\\DefiladeSE。";
            if (res.Warnings.Count > 0) msg += "\n" + string.Join("\n", res.Warnings);
            ShowOk("卸载完成", msg);
            _host.ShowNotice("已卸载 DefiladeSE");
        }
        catch (Exception ex)
        {
            ShowError("卸载失败：" + ex.Message);
        }
        finally
        {
            Render();
        }
    }

    // -----------------------------------------------------------------------
    // 半自动更新（内置浏览器）：标准 ContentDialog + Microsoft.UI.Xaml.Controls.WebView2
    //   1) 在应用内打开 Nexus 下载页，用户登录后点一次「Manual download」
    //   2) WebView2 的 CoreWebView2.DownloadStarting 事件里拿到下载文件路径
    //   3) 直接在应用内触发安装（isUpdate:true）
    // 相较于旧版（系统浏览器 + 轮询下载目录），这条路不依赖浏览器把文件落到 Downloads，
    // 也不需要在外部窗口点来点去；WebView2 的 DownloadStarting 是本轮的核心能力。
    // -----------------------------------------------------------------------

    private async void OpenBrowserDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_state.GameDir is null)
        {
            ShowError("尚未检测到游戏目录，请先到「已安装 Mod」页检测游戏。");
            return;
        }
        await ShowBrowserDialogAsync();
    }

    /// <summary>
    /// 复用 NexusBrowser 的共享 WebView2 环境：
    ///   %LOCALAPPDATA%\com.defilade.modmanager\webview2 + --no-sandbox。
    /// </summary>
    private static Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment> GetOrCreateWebEnvAsync() =>
        Controls.NexusBrowser.GetSharedEnvironmentAsync();

    private async Task ShowBrowserDialogAsync()
    {
        var url = PrereqService.NexusUrl + "?tab=files";
        var web = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            MinHeight = 460,
            MinWidth = 640,
        };
        // 失败的真正原因（可能发生在对话框已关闭、DispatcherQueue 已销毁时）写入 browser.log
        void LogInit(string text)
        {
            try
            {
                var dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "com.defilade.modmanager");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "browser.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [PrereqDialog] {text}\r\n");
            }
            catch { /* ignore */ }
        }
        var statusText = new TextBlock
        {
            Style = Application.Current.Resources["MutedTextStyle"] as Style,
            Text = "正在打开 Nexus 下载页…",
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        var host = new Grid();
        host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(web, 0);
        Grid.SetRow(statusText, 1);
        host.Children.Add(web);
        host.Children.Add(statusText);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "半自动更新：DefiladeSE",
            Content = host,
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.None,
        };

        // WebView2 官方诊断事件：初始化失败时在这里能拿到真实异常
        // （EnsureCoreWebView2Async 的 Task 可能"成功"却留下 null）。
        web.CoreWebView2Initialized += (_, args) =>
        {
            var msg = args.Exception is null ? "(none)" : args.Exception.ToString();
            LogInit("CoreWebView2Initialized: exception=" + msg);
            if (args.Exception is not null)
            {
                DispatcherQueue.TryEnqueue(() =>
                    statusText.Text = "内置浏览器初始化失败：" + args.Exception.Message);
            }
        };

        // 把下载事件挂到 WebView2 的 CoreWebView2 上：
        //   DownloadStarting 能拿到 ResultFilePath（下载保存位置）与 DownloadOperation；
        //   下载完成后在 UI 线程关掉对话框并触发安装（isUpdate:true）。
        // 注意：DownloadStarting / StateChanged / NavigationCompleted 都可能在工作线程上触发，
        // 所有 UI 改动都经 DispatcherQueue 回主线程。
        void OnDownloadStarting(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2DownloadStartingEventArgs args)
        {
            var path = args.ResultFilePath;
            args.Handled = true; // 接管本次下载（不走默认下载 UI），由我们判定何时安装
            var name = System.IO.Path.GetFileName(path);
            DispatcherQueue.TryEnqueue(() => statusText.Text = "检测到下载：" + name + "，准备安装…");
            var op = args.DownloadOperation;
            if (op is null)
            {
                // 极少数情况下没有 DownloadOperation：等文件落盘后直接安装
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1500);
                    DispatcherQueue.TryEnqueue(async () =>
                    {
                        try { dialog.Hide(); } catch { }
                        await InstallFromZipAsync(path, isUpdate: true);
                    });
                });
                return;
            }
            op.StateChanged += (_, __) =>
            {
                var st = op.State;
                if (st == Microsoft.Web.WebView2.Core.CoreWebView2DownloadState.Completed)
                {
                    // 注意：ResultFilePath 在 DownloadOperation 上；若投影里没有该属性，
                    // 用 DownloadStarting 捕获的路径（下载期间固定不变）。
                    var result = path;
                    try
                    {
                        var prop = op.GetType().GetProperty("ResultFilePath");
                        if (prop?.GetValue(op) is string p && !string.IsNullOrEmpty(p)) result = p;
                    }
                    catch { /* 用捕获值兜底 */ }
                    DispatcherQueue.TryEnqueue(async () =>
                    {
                        try { dialog.Hide(); } catch { }
                        await InstallFromZipAsync(result, isUpdate: true);
                    });
                }
                else if (st == Microsoft.Web.WebView2.Core.CoreWebView2DownloadState.Interrupted)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        statusText.Text = "下载被中断（可重新点一次 Manual download，或改用外部浏览器）。";
                    });
                }
            };
        }

        // 对话框 Opened 后 WebView2 才 GuaranteeCoreWebView2（模板展开）；此时挂事件。
        // 初始化失败时补丁：不用 bare EnsureCoreWebView2Async()，而是先建/复用带
        // --no-sandbox 的自定义环境（与 NexusBrowser 一致），否则本机渲染进程起不来。
        //
        // 注意：ContentDialog 在 Opened 期间 WebView2 可能还没进入可视树，这时
        // EnsureCoreWebView2Async 会"成功"但 CoreWebView2 仍是 null（实测 core=null）。
        // 兜底：等一次 LayoutUpdated 让模板完成加载后再试；若已就绪则直接导航。
        void Wire(Microsoft.Web.WebView2.Core.CoreWebView2 core)
        {
            LogInit("wired, navigating");
            core.DownloadStarting += OnDownloadStarting;
            core.NavigationCompleted += (_, e) =>
            {
                var ok = e.IsSuccess;
                var status = e.WebErrorStatus;
                DispatcherQueue.TryEnqueue(() =>
                {
                    statusText.Text = ok
                        ? "请在页面里点一次「Manual download」（免费账号即可）。"
                        : "页面加载失败：" + status;
                });
            };
            core.Navigate(url);
        }

        async Task InitAsync(bool retryAfterLoaded)
        {
            try
            {
                var env = await GetOrCreateWebEnvAsync();
                LogInit($"EnsureCoreWebView2Async(env) begin, retry={retryAfterLoaded}");
                await web.EnsureCoreWebView2Async(env);
                var core = web.CoreWebView2;
                LogInit($"after EnsureCoreWebView2Async(env): core={(core is null ? "null" : "ok")}");
                if (core is not null)
                {
                    Wire(core);
                    return;
                }
                if (!retryAfterLoaded)
                {
                    // 还没就绪：等模板真正加载（ContentDialog 展示后）再试一次
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        statusText.Text = "正在准备内置浏览器…";
                        web.Loaded += (_, _) => _ = InitAsync(retryAfterLoaded: true);
                    });
                    return;
                }
                DispatcherQueue.TryEnqueue(() => statusText.Text =
                    "内置浏览器不可用（WebView2 运行时缺失？）");
            }
            catch (Exception ex)
            {
                LogInit("EnsureCoreWebView2Async failed: " + ex);
                DispatcherQueue.TryEnqueue(() => statusText.Text = "内置浏览器初始化失败：" + ex.Message);
            }
        }

        dialog.Opened += (_, __) => { RunInit(); };
        void RunInit()
        {
            try { _ = InitAsync(retryAfterLoaded: false); } catch { /* InitAsync 内部已兜底 */ }
        }

        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            LogInit("dialog.ShowAsync failed: " + ex);
            ShowError("打开内置浏览器失败：" + ex.Message);
        }
    }

    private static bool IsGameRunning()
    {
        try
        {
            return System.Diagnostics.Process.GetProcessesByName("Defilade").Length > 0
                || System.Diagnostics.Process.GetProcessesByName("Defilade.exe").Length > 0;
        }
        catch { return false; }
    }
}
