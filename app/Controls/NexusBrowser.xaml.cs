using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using DefiladeModManager.Models;
using DefiladeModManager.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;

namespace DefiladeModManager.Controls;

/// <summary>
/// 内置 Nexus 浏览器：一个 WebView2 全页 + 顶部标准工具条。
/// 用于「浏览页提供目录，详情页直接复用 Nexus 网页」——用户在内置浏览器里看到的是
/// Nexus 官方页面（登录态、文件列表、描述、图片都由 Nexus 自己渲染），
/// 点击下载时由 <see cref="DownloadCompleted"/> 把 zip 路径交给上层安装（docs/NEXUS_BROWSER.md）。
/// </summary>
public sealed partial class NexusBrowser : UserControl
{
    private static Task<CoreWebView2Environment>? _sharedEnvTask;

    private Task? _initTask;
    private bool _eventsAttached;
    private string? _pendingNavigateUrl;
    private string _currentUrl = "";
    private int _copiedVersion;

    // 翻译简介 Flyout 状态（按 modId 内存缓存译文，避免重复消耗 Token）
    private readonly Dictionary<long, (string? Plain, string? Translated)> _descCache = new();
    private string? _flyoutOriginalBb;
    private string? _flyoutPlain;
    private string? _flyoutTranslated;
    private bool _flyoutShowingOriginal;
    private int _flyoutRequestVersion;

    /// <summary>下载完成（zip 已落盘）。参数：本地文件路径。</summary>
    public event EventHandler<string>? DownloadCompleted;

    /// <summary>下载失败或被中断。参数：错误描述。</summary>
    public event EventHandler<string>? DownloadFailed;

    /// <summary>页面导航完成（含失败）。参数：是否成功。</summary>
    public event EventHandler<bool>? NavigationFinished;

    /// <summary>用户点工具条的返回或关闭按钮。</summary>
    public event EventHandler? BrowserCloseRequested;

    /// <summary>用户点工具条「汉化」按钮（由宿主导航到汉化管理页，避免重复弹窗逻辑）。</summary>
    public event EventHandler? PatchRequested;

    public NexusBrowser()
    {
        InitializeComponent();
        Loaded += (_, _) => _ = EnsureWebAsync();
        Unloaded += (_, _) => DetachWeb();
        // 官方诊断事件：初始化失败时在这里能拿到真实异常（EnsureCoreWebView2Async 的 Task 可能"成功"却留下 null）。
        Web.CoreWebView2Initialized += OnCoreWebView2Initialized;
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            Debug.WriteLine("[NexusBrowser] Loaded");
        });
    }

    // -----------------------------------------------------------------------
    // 共享 WebView2 环境（NexusBrowser 与 PrereqPage 对话框共用同一实例）
    // -----------------------------------------------------------------------

    public static Task<CoreWebView2Environment> GetSharedEnvironmentAsync()
    {
        if (_sharedEnvTask is { IsCompletedSuccessfully: true }) return _sharedEnvTask;
        if (_sharedEnvTask is { IsCompleted: false }) return _sharedEnvTask;
        _sharedEnvTask = CreateSharedEnvironmentAsync();
        return _sharedEnvTask;
    }

    private static async Task<CoreWebView2Environment> CreateSharedEnvironmentAsync()
    {
        try
        {
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "com.defilade.modmanager", "webview2");
            try { Directory.CreateDirectory(userData); } catch { /* 失败就让 WebView2 自己报错 */ }
            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--no-sandbox",
            };
            return await CoreWebView2Environment.CreateWithOptionsAsync(null, userData, options);
        }
        catch
        {
            _sharedEnvTask = null;
            throw;
        }
    }

    // -----------------------------------------------------------------------
    // 导航 API
    // -----------------------------------------------------------------------

    public string CurrentUrl => _currentUrl;

    /// <summary>宿主在下载开始时调用：为这次下载指定落盘路径。参数：(当前页面 URL, 原始下载文件名)。</summary>
    public Func<string, string, string?>? DownloadPathResolver { get; set; }

    /// <summary>在浏览器里打开指定地址（等 WebView2 就绪后执行）。</summary>
    public async void Navigate(string url)
    {
        _currentUrl = url;
        _pendingNavigateUrl = url;
        UpdateAddressAndModIdUi();
        AddressCopiedBadge.Visibility = Visibility.Collapsed;
        NavErrorBar.IsOpen = false;
        await EnsureWebAsync();
        if (Web.CoreWebView2 is not null)
            await FlushPendingNavigationAsync(Web.CoreWebView2);
    }

    public void GoBack()
    {
        try { if (Web.CoreWebView2?.CanGoBack == true) Web.CoreWebView2.GoBack(); } catch { /* ignore */ }
    }

    public void GoForward()
    {
        try { if (Web.CoreWebView2?.CanGoForward == true) Web.CoreWebView2.GoForward(); } catch { /* ignore */ }
    }

    public void Reload()
    {
        try { Web.CoreWebView2?.Reload(); } catch { /* ignore */ }
    }

    // -----------------------------------------------------------------------
    // WebView2 初始化与事件生命周期
    // -----------------------------------------------------------------------

    private void AttachEvents(CoreWebView2 core)
    {
        if (_eventsAttached) return;
        _eventsAttached = true;
        core.DownloadStarting += OnDownloadStarting;
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.SourceChanged += OnSourceChanged;
    }

    private async Task EnsureWebAsync()
    {
        if (Web.CoreWebView2 is { } readyCore)
        {
            AttachEvents(readyCore);
            await FlushPendingNavigationAsync(readyCore);
            return;
        }

        _initTask ??= InitCoreAsync();
        try
        {
            await _initTask;
        }
        catch
        {
            _initTask = null;
            return;
        }

        if (Web.CoreWebView2 is { } core)
        {
            AttachEvents(core);
            await FlushPendingNavigationAsync(core);
        }
    }

    private async Task InitCoreAsync()
    {
        try
        {
            var env = await GetSharedEnvironmentAsync();
            await Web.EnsureCoreWebView2Async(env);
            var core = Web.CoreWebView2;
            WriteInitLog($"after EnsureCoreWebView2Async(env): core={(core is null ? "null" : "ok")}");
            if (core is null)
            {
                ShowNavError("内置浏览器不可用（WebView2 运行时缺失？）");
                return;
            }
            AttachEvents(core);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("NexusBrowser EnsureWebAsync failed: " + ex.Message);
            ShowNavError("内置浏览器初始化失败：" + ex.Message);
            WriteInitLog("EnsureWebAsync failed: " + ex);
            throw;
        }
    }

    private Task FlushPendingNavigationAsync(CoreWebView2 core)
    {
        var target = _pendingNavigateUrl;
        if (!string.IsNullOrEmpty(target))
        {
            _pendingNavigateUrl = null;
            core.Navigate(target);
        }
        return Task.CompletedTask;
    }

    private void OnCoreWebView2Initialized(Microsoft.UI.Xaml.Controls.WebView2 sender,
        Microsoft.UI.Xaml.Controls.CoreWebView2InitializedEventArgs args)
    {
        try
        {
            WriteInitLog("CoreWebView2Initialized: exception=" + (args.Exception?.ToString() ?? "(none)"));
        }
        catch { /* ignore */ }
    }

    private static void WriteInitLog(string text)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "com.defilade.modmanager");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "browser.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}\r\n");
        }
        catch { /* ignore */ }
    }

    private void DetachWeb()
    {
        try
        {
            if (Web.CoreWebView2 is { } core && _eventsAttached)
            {
                core.DownloadStarting -= OnDownloadStarting;
                core.NavigationStarting -= OnNavigationStarting;
                core.NavigationCompleted -= OnNavigationCompleted;
                core.SourceChanged -= OnSourceChanged;
            }
        }
        catch { /* ignore */ }
        _eventsAttached = false;
    }

    private void UpdateAddressAndModIdUi()
    {
        AddressText.Text = string.IsNullOrEmpty(_currentUrl) ? "about:blank" : _currentUrl;
        var id = CurrentModId;
        ModIdText.Text = string.IsNullOrEmpty(id) ? "—" : id;
        ModIdLabel.Text = "Mod ID";
    }

    private void SetLoadingIndicator(bool loading)
    {
        AddressLoadingRing.IsActive = loading;
        AddressLoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        ReloadButton.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowNavError(string message)
    {
        SetLoadingIndicator(false);
        NavErrorBar.Title = "页面加载失败";
        NavErrorBar.Message = message;
        NavErrorBar.IsOpen = true;
    }

    private void OnSourceChanged(CoreWebView2 sender, object args)
    {
        try
        {
            var src = sender.Source;
            if (string.IsNullOrEmpty(src)) return;
            _currentUrl = src;
            var canBack = sender.CanGoBack;
            var canForward = sender.CanGoForward;
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateAddressAndModIdUi();
                BackButton.IsEnabled = canBack;
                ForwardButton.IsEnabled = canForward;
            });
        }
        catch { /* ignore */ }
    }

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            NavErrorBar.IsOpen = false;
            SetLoadingIndicator(true);
        });
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        var ok = args.IsSuccess;
        var status = args.WebErrorStatus.ToString();
        var canBack = sender.CanGoBack;
        var canForward = sender.CanGoForward;
        DispatcherQueue.TryEnqueue(() =>
        {
            SetLoadingIndicator(false);
            BackButton.IsEnabled = canBack;
            ForwardButton.IsEnabled = canForward;
            if (!ok)
            {
                NavErrorBar.Title = "页面加载失败";
                NavErrorBar.Message = status;
                NavErrorBar.IsOpen = true;
            }
        });
        NavigationFinished?.Invoke(this, ok);
    }

    private void OnDownloadStarting(CoreWebView2 sender, CoreWebView2DownloadStartingEventArgs args)
    {
        // 接管下载：不让 WebView2 弹自己的下载 UI，由我们决定落盘位置与安装时机。
        args.Handled = true;
        var path = args.ResultFilePath;
        var originalName = Path.GetFileName(path);
        try
        {
            var resolved = DownloadPathResolver?.Invoke(_currentUrl, originalName);
            if (!string.IsNullOrEmpty(resolved))
            {
                var parent = Path.GetDirectoryName(resolved);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                try { if (File.Exists(resolved)) File.Delete(resolved); } catch { /* ignore */ }
                args.ResultFilePath = resolved;
                path = resolved;
            }
        }
        catch { /* 解析失败就用 WebView2 默认路径 */ }

        var op = args.DownloadOperation;
        if (op is null)
        {
            // 没有 DownloadOperation（极少见）：轮询文件落盘后直接上报
            var fallbackPath = path;
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 120; i++)
                {
                    await Task.Delay(500);
                    try
                    {
                        if (File.Exists(fallbackPath) && new FileInfo(fallbackPath).Length > 0)
                        {
                            DispatcherQueue.TryEnqueue(() => DownloadCompleted?.Invoke(this, fallbackPath));
                            return;
                        }
                    }
                    catch { /* ignore */ }
                }
            });
            return;
        }

        op.StateChanged += (_, __) =>
        {
            var st = op.State;
            if (st == CoreWebView2DownloadState.Completed)
            {
                var result = path;
                try
                {
                    var actual = op.ResultFilePath;
                    if (!string.IsNullOrEmpty(actual)) result = actual;
                }
                catch { /* 用 DownloadStarting 捕获的路径兜底 */ }
                DispatcherQueue.TryEnqueue(() =>
                {
                    DownloadToastBar.Visibility = Visibility.Collapsed;
                    DownloadCompleted?.Invoke(this, result);
                });
            }
            else if (st == CoreWebView2DownloadState.Interrupted)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    DownloadToastBar.Visibility = Visibility.Collapsed;
                    DownloadFailed?.Invoke(this, "下载被中断，请检查网络后重试");
                });
            }
        };
        op.BytesReceivedChanged += (_, __) =>
        {
            try
            {
                var recv = op.BytesReceived;
                var total = op.TotalBytesToReceive;
                DispatcherQueue.TryEnqueue(() =>
                {
                    DownloadToastBar.Visibility = Visibility.Visible;
                    if (total > 0)
                    {
                        var pct = Math.Clamp(recv * 100.0 / total, 0, 100);
                        DownloadProgressBar.IsIndeterminate = false;
                        DownloadProgressBar.Value = pct;
                        DownloadStatusText.Text = $"正在下载 {pct:0}%（{recv / 1024.0:0.0} / {total / 1024.0:0.0} KB）";
                    }
                    else
                    {
                        DownloadProgressBar.IsIndeterminate = true;
                        DownloadStatusText.Text = $"正在下载（{recv / 1024.0:0.0} KB）…";
                    }
                });
            }
            catch { /* ignore */ }
        };
        DispatcherQueue.TryEnqueue(() =>
        {
            DownloadToastBar.Visibility = Visibility.Visible;
            DownloadProgressBar.IsIndeterminate = true;
            DownloadStatusText.Text = "已开始下载…";
        });
    }

    // -----------------------------------------------------------------------
    // 工具条按钮
    // -----------------------------------------------------------------------

    private void BackButton_Click(object sender, RoutedEventArgs e) => GoBack();
    private void ForwardButton_Click(object sender, RoutedEventArgs e) => GoForward();
    private void ReloadButton_Click(object sender, RoutedEventArgs e) => Reload();

    private void ReturnButton_Click(object sender, RoutedEventArgs e) => BrowserCloseRequested?.Invoke(this, EventArgs.Empty);

    private void AddressBarButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentUrl)) return;
        var myVer = ++_copiedVersion;
        try
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(_currentUrl);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            AddressCopiedBadge.Visibility = Visibility.Visible;
            _ = Task.Delay(1500).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
            {
                if (myVer == _copiedVersion) AddressCopiedBadge.Visibility = Visibility.Collapsed;
            }));
        }
        catch { /* ignore */ }
    }

    private void ModIdButton_Click(object sender, RoutedEventArgs e)
    {
        var id = CurrentModId;
        if (string.IsNullOrEmpty(id))
        {
            ModIdLabel.Text = "无 Mod ID";
            return;
        }
        try
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(id);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            ModIdLabel.Text = "已复制";
            _ = Task.Delay(1500).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
            {
                if (ModIdLabel is not null) ModIdLabel.Text = "Mod ID";
            }));
        }
        catch { /* ignore */ }
    }

    /// <summary>当前 URL 里的 Nexus Mod ID（/defilade/mods/123…）；没有则为空。</summary>
    private string CurrentModId
    {
        get
        {
            if (string.IsNullOrEmpty(_currentUrl)) return "";
            var m = System.Text.RegularExpressions.Regex.Match(_currentUrl,
                @"/defilade/mods/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : "";
        }
    }

    private void ExternalButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrEmpty(_currentUrl))
                Process.Start(new ProcessStartInfo { FileName = _currentUrl, UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) =>
        BrowserCloseRequested?.Invoke(this, EventArgs.Empty);

    private void PatchButton_Click(object sender, RoutedEventArgs e) =>
        PatchRequested?.Invoke(this, EventArgs.Empty);

    // -----------------------------------------------------------------------
    // 翻译简介（标准 Flyout）
    // -----------------------------------------------------------------------

    private async void TranslateFlyout_Opened(object sender, object e)
    {
        var reqVersion = ++_flyoutRequestVersion;
        _flyoutOriginalBb = null;
        _flyoutPlain = null;
        _flyoutTranslated = null;
        _flyoutShowingOriginal = false;
        TranslateToggleButton.Visibility = Visibility.Collapsed;
        TranslateHintText.Visibility = Visibility.Collapsed;
        TranslateContent.Blocks.Clear();
        TranslateTitleText.Text = "Mod 简介";

        var modIdStr = CurrentModId;
        if (string.IsNullOrEmpty(modIdStr) || !long.TryParse(modIdStr, out var modId))
        {
            TranslateHintText.Text = "请先打开某个具体的 Nexus Mod 页面。";
            TranslateHintText.Visibility = Visibility.Visible;
            TranslateLoadingPanel.Visibility = Visibility.Collapsed;
            TranslateLoadingRing.IsActive = false;
            return;
        }

        TranslateTitleText.Text = $"Mod #{modId} 简介";
        TranslateLoadingPanel.Visibility = Visibility.Visible;
        TranslateLoadingRing.IsActive = true;
        TranslateLoadingText.Text = TranslateService.Configured ? "正在获取并翻译简介…" : "正在获取简介…";

        try
        {
            var state = AppState.Instance;
            if (!state.NexusConfigured)
            {
                if (reqVersion != _flyoutRequestVersion) return;
                TranslateHintText.Text = "尚未配置 Nexus API Key，请先到「设置」填写 Personal API Key。";
                TranslateHintText.Visibility = Visibility.Visible;
                return;
            }

            if (_descCache.TryGetValue(modId, out var cached) && !string.IsNullOrEmpty(cached.Plain))
            {
                _flyoutPlain = cached.Plain;
                _flyoutTranslated = cached.Translated;
                if (string.IsNullOrEmpty(_flyoutTranslated))
                {
                    _flyoutShowingOriginal = true;
                    TranslateHintText.Text = "未配置自动翻译 API Key，当前显示原文。可在「设置 → 自动翻译」中配置。";
                    TranslateHintText.Visibility = Visibility.Visible;
                    RenderBbDescription(_flyoutPlain);
                }
                else
                {
                    RenderTranslateView();
                }
                return;
            }

            var detail = await state.NexusGetModAsync(modId);
            if (reqVersion != _flyoutRequestVersion) return;

            var raw = string.IsNullOrWhiteSpace(detail.Description) ? detail.Summary : detail.Description;
            _flyoutOriginalBb = raw;
            var plain = BbCodeParser.ToPlainText(raw).Trim();
            if (plain.Length > 1600) plain = plain[..1600] + "…";
            _flyoutPlain = plain;

            if (string.IsNullOrWhiteSpace(plain))
            {
                TranslateHintText.Text = "该 Mod 暂无文字简介。";
                TranslateHintText.Visibility = Visibility.Visible;
                RenderPlainDescription(string.Empty);
                return;
            }

            if (TranslateService.Configured)
            {
                TranslateLoadingText.Text = "正在翻译成中文…";
                var translated = await TranslateService.TranslateAsync(plain);
                if (reqVersion != _flyoutRequestVersion) return;
                _flyoutTranslated = translated;
                _descCache[modId] = (plain, translated);
                _flyoutShowingOriginal = false;
                RenderTranslateView();
            }
            else
            {
                _descCache[modId] = (plain, null);
                _flyoutShowingOriginal = true;
                TranslateHintText.Text = "未配置自动翻译 API Key，当前显示原文。可在「设置 → 自动翻译」中配置。";
                TranslateHintText.Visibility = Visibility.Visible;
                RenderBbDescription(raw);
                TranslateToggleButton.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            if (reqVersion != _flyoutRequestVersion) return;
            TranslateHintText.Text = "加载简介失败：" + ex.Message;
            TranslateHintText.Visibility = Visibility.Visible;
        }
        finally
        {
            if (reqVersion == _flyoutRequestVersion)
            {
                TranslateLoadingRing.IsActive = false;
                TranslateLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void TranslateFlyout_Closed(object sender, object e)
    {
        _flyoutRequestVersion++;
    }

    private void TranslateToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _flyoutShowingOriginal = !_flyoutShowingOriginal;
        RenderTranslateView();
    }

    private void RenderTranslateView()
    {
        var hasTranslation = !string.IsNullOrWhiteSpace(_flyoutTranslated);
        if (_flyoutShowingOriginal)
        {
            TranslateHintText.Text = "当前显示原文（BBCode 渲染）。";
            TranslateHintText.Visibility = Visibility.Visible;
            RenderBbDescription(_flyoutOriginalBb ?? _flyoutPlain);
            TranslateToggleButton.Content = "查看译文";
            TranslateToggleButton.Visibility = hasTranslation ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            TranslateHintText.Text = "当前显示中文译文（自动翻译）。";
            TranslateHintText.Visibility = Visibility.Visible;
            RenderPlainDescription(_flyoutTranslated ?? _flyoutPlain);
            TranslateToggleButton.Content = "查看原文";
            TranslateToggleButton.Visibility = hasTranslation && !string.IsNullOrWhiteSpace(_flyoutOriginalBb)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void RenderPlainDescription(string? text)
    {
        TranslateContent.Blocks.Clear();
        var t = (text ?? "").Replace("\r", "");
        foreach (var line in t.Split('\n'))
        {
            var p = new Paragraph { Margin = new Thickness(0, 1, 0, 6) };
            p.Inlines.Add(new Run { Text = line });
            TranslateContent.Blocks.Add(p);
        }
        if (TranslateContent.Blocks.Count == 0)
            TranslateContent.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
    }

    private void RenderBbDescription(string? bbcode)
    {
        TranslateContent.Blocks.Clear();
        foreach (var block in BbCodeParser.Parse(bbcode))
        {
            var para = new Paragraph
            {
                TextAlignment = block.Centered ? TextAlignment.Center : TextAlignment.Left,
                Margin = new Thickness(block.IsQuote ? 12 : 0, 1, 0, 6),
            };
            if (block.IsListItem)
                para.Inlines.Add(new Run { Text = "• " });

            foreach (var span in block.Spans)
            {
                var run = new Run { Text = span.Text };
                if (span.Style.HasFlag(BbStyle.Bold)) run.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                if (span.Style.HasFlag(BbStyle.Italic)) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
                if (span.Style.HasFlag(BbStyle.Underline)) run.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
                if (span.Style.HasFlag(BbStyle.Strike)) run.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
                if (span.Style.HasFlag(BbStyle.Code))
                {
                    run.FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New");
                    run.FontSize = 11.5;
                }
                if (!string.IsNullOrEmpty(span.ColorHex))
                {
                    try
                    {
                        var c = Windows.UI.Color.FromArgb(255,
                            Convert.ToByte(span.ColorHex[1..3], 16),
                            Convert.ToByte(span.ColorHex[3..5], 16),
                            Convert.ToByte(span.ColorHex[5..7], 16));
                        run.Foreground = new SolidColorBrush(c);
                    }
                    catch { /* 颜色非法就保持默认色 */ }
                }
                if (span.Size > 0)
                {
                    run.FontSize = Math.Clamp(12.5 + (span.Size - 3) * 1.8, 9, 22);
                }
                para.Inlines.Add(run);
            }
            TranslateContent.Blocks.Add(para);
        }
        if (TranslateContent.Blocks.Count == 0)
            TranslateContent.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
    }
}
