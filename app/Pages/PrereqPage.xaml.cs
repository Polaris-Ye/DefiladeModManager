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

            st.NeedsUpdate = PrereqService.ResolveNeedsUpdate(_state, st, _remote?.Version);
            if (_remote is not null) PrereqService.ApplyRemote(st, _remote);

            Render();
            _host.ApplyPrereqStatus(st.Installed, st.NeedsUpdate);

            if (_remote is null && _state.NexusConfigured)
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

        if (!st.Installed)
        {
            StatusIcon.Glyph = "\uE783";
            StatusIcon.Foreground = Res("SystemFillColorCriticalBrush");
            StatusText.Text = "未安装";
        }
        else if (st.NeedsUpdate)
        {
            StatusIcon.Glyph = "\uE896";
            StatusIcon.Foreground = Res("SystemFillColorCautionBrush");
            StatusText.Text = "待更新";
        }
        else
        {
            StatusIcon.Glyph = "\uE73E";
            StatusIcon.Foreground = Res("SystemFillColorSuccessBrush");
            StatusText.Text = "正常";
        }

        DescriptionText.Text = st.Description;

        LocalVersionText.Text = "已安装版本：" + (string.IsNullOrEmpty(st.Version) ? (st.Installed ? "（未能读到版本号）" : "—") : "v" + st.Version);
        LocalDetailsText.Text = st.Details ?? "";
        LocalSourceText.Text = string.IsNullOrEmpty(st.VersionSource) ? "" : "版本来源：" + st.VersionSource;
        InstallPathBox.Text = string.IsNullOrWhiteSpace(_state.GameDir)
            ? "（尚未检测到游戏目录）"
            : System.IO.Path.Combine(_state.GameDir, "mods", PrereqService.RuntimeDirName);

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

        if (st.Installed && st.NeedsUpdate)
        {
            InstallButtonText.Text = string.IsNullOrEmpty(_remote?.Version) ? "更新到最新" : $"更新到 v{_remote!.Version}";
            InstallButtonIcon.Glyph = "\uE896";
        }
        else if (st.Installed)
        {
            InstallButtonText.Text = "重新安装";
            InstallButtonIcon.Glyph = "\uE8B7";
        }
        else
        {
            InstallButtonText.Text = "安装 DefiladeSE";
            InstallButtonIcon.Glyph = "\uE710";
        }

        bool hasGame = !string.IsNullOrWhiteSpace(_state.GameDir) && System.IO.Directory.Exists(_state.GameDir);
        InstallButton.IsEnabled = hasGame;
        ManualZipButton.IsEnabled = hasGame;
        UninstallButton.IsEnabled = hasGame && st.Installed;
        CheckUpdateButton.IsEnabled = _state.NexusConfigured && hasGame;

        if (!hasGame)
        {
            _infoTimer?.Stop();
            PageInfoBar.Severity = InfoBarSeverity.Warning;
            PageInfoBar.Title = "尚未检测到 Defilade，请先到「已安装 Mod」页检测游戏";
            PageInfoBar.Message = "";
            PageInfoBar.IsOpen = true;
        }
        else if (st.Installed && !st.MissingBackup)
        {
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
    // 检测状态 / 检查更新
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
                    _host.ShowNotice($"发现新版本 v{remote.Version}（已装 v{st.Version ?? "?"}），点「更新到 v{remote.Version}」");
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
    // 安装 / 更新（统一半自动内置浏览器流程 + 本地 zip 兜底）
    // -----------------------------------------------------------------------

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (!HasValidGameDir())
        {
            ShowError("尚未检测到游戏目录，请先到「已安装 Mod」页检测游戏。");
            return;
        }
        if (IsGameRunning())
        {
            ShowError("游戏正在运行：请先关闭 Defilade 再操作前置运行时。");
            return;
        }
        var st = _st;
        if (st is not null && !st.Installed && _remote is null && _state.NexusConfigured)
            _ = CheckUpdateAsync(showDialog: false);

        bool isUpdate = st is { Installed: true };
        await ShowBrowserDialogAsync(isUpdate);
    }

    private async void ManualZipButton_Click(object sender, RoutedEventArgs e)
    {
        if (!HasValidGameDir())
        {
            ShowError("尚未检测到游戏目录，请先到「已安装 Mod」页检测游戏。");
            return;
        }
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
        await InstallFromZipAsync(path, isUpdate: _st is { Installed: true }, cleanupAfter: false);
    }

    private bool HasValidGameDir() =>
        !string.IsNullOrWhiteSpace(_state.GameDir) && System.IO.Directory.Exists(_state.GameDir);

    private async Task InstallFromZipAsync(string path, bool isUpdate, bool cleanupAfter)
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
            InstallButton.IsEnabled = HasValidGameDir();
            Render();
            if (cleanupAfter)
            {
                try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { /* ignore */ }
            }
        }
    }

    // -----------------------------------------------------------------------
    // 内置浏览器半自动安装/更新（首次安装与更新同一路径）
    // -----------------------------------------------------------------------

    private static Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment> GetOrCreateWebEnvAsync() =>
        Controls.NexusBrowser.GetSharedEnvironmentAsync();

    private async Task ShowBrowserDialogAsync(bool isUpdate)
    {
        var url = PrereqService.NexusUrl + "?tab=files";
        var web = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            MinHeight = 460,
            MinWidth = 640,
        };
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
            Title = isUpdate ? "更新 DefiladeSE" : "安装 DefiladeSE",
            Content = host,
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.None,
        };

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

        void OnDownloadStarting(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2DownloadStartingEventArgs args)
        {
            args.Handled = true;
            var tempZip = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"DefiladeSE-{Guid.NewGuid():N}.zip");
            try { args.ResultFilePath = tempZip; } catch { tempZip = args.ResultFilePath; }
            var path = args.ResultFilePath;
            var name = System.IO.Path.GetFileName(path);
            DispatcherQueue.TryEnqueue(() => statusText.Text = "检测到下载：" + name + "，准备安装…");
            var op = args.DownloadOperation;
            if (op is null)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1500);
                    DispatcherQueue.TryEnqueue(async () =>
                    {
                        try { dialog.Hide(); } catch { }
                        await InstallFromZipAsync(path, isUpdate, cleanupAfter: true);
                    });
                });
                return;
            }
            op.StateChanged += (_, __) =>
            {
                var st = op.State;
                if (st == Microsoft.Web.WebView2.Core.CoreWebView2DownloadState.Completed)
                {
                    var result = path;
                    try
                    {
                        var actual = op.ResultFilePath;
                        if (!string.IsNullOrEmpty(actual)) result = actual;
                    }
                    catch { /* 用捕获值兜底 */ }
                    DispatcherQueue.TryEnqueue(async () =>
                    {
                        try { dialog.Hide(); } catch { }
                        await InstallFromZipAsync(result, isUpdate, cleanupAfter: true);
                    });
                }
                else if (st == Microsoft.Web.WebView2.Core.CoreWebView2DownloadState.Interrupted)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        statusText.Text = "下载被中断（可重新点一次 Manual download，或改用「本地压缩包…」）。";
                    });
                }
            };
        }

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
                        ? "请在页面里点一次「Manual download」（免费账号即可），管理器会自动捕获并安装。"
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
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        statusText.Text = "正在准备内置浏览器…";
                        web.Loaded += (_, _) => _ = InitAsync(retryAfterLoaded: true);
                    });
                    return;
                }
                DispatcherQueue.TryEnqueue(() => statusText.Text = "内置浏览器不可用（WebView2 运行时缺失？）");
            }
            catch (Exception ex)
            {
                LogInit("EnsureCoreWebView2Async failed: " + ex);
                DispatcherQueue.TryEnqueue(() => statusText.Text = "内置浏览器初始化失败：" + ex.Message);
            }
        }

        void RunInit()
        {
            try { _ = InitAsync(retryAfterLoaded: false); } catch { /* InitAsync 内部已兜底 */ }
        }
        dialog.Opened += (_, __) => RunInit();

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

    private static bool IsGameRunning() => GameService.IsGameRunning();
}
