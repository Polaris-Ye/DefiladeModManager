using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
    private bool _initialized;
    private string _currentUrl = "";

    /// <summary>下载完成（zip 已落盘）。参数：本地文件路径。</summary>
    public event EventHandler<string>? DownloadCompleted;

    /// <summary>页面导航完成（含失败）。参数：是否成功。</summary>
    public event EventHandler<bool>? NavigationFinished;

    /// <summary>用户点工具条的关闭按钮。</summary>
    public event EventHandler? BrowserCloseRequested;

    public NexusBrowser()
    {
        InitializeComponent();
        Loaded += (_, _) => _ = EnsureWebAsync();
        Unloaded += (_, _) => DetachWeb();
        // 官方诊断事件：初始化失败时在这里能拿到真实异常（EnsureCoreWebView2Async 的 Task 可能"成功"却留下 null）。
        Web.CoreWebView2Initialized += OnCoreWebView2Initialized;
        // 诊断：把关键阶段"上屏"到工具条文字，界面不依赖外部日志就能看出卡在哪一步。
        // （注意：DownloadStarting 事件确实会被触发——Nexus 页的 StaticDelivery URL 会先弹下载，
        //  之前只因为工具条文字被遮罩盖住而看不到这里发生了什么。）
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            Debug.WriteLine("[NexusBrowser] Loaded");
        });
    }

    // -----------------------------------------------------------------------
    // 导航 API
    // -----------------------------------------------------------------------

    public string CurrentUrl => _currentUrl;

    /// <summary>宿主在下载开始时调用：为这次下载指定落盘路径。</summary>
    public Func<string, string?>? DownloadPathResolver { get; set; }

    /// <summary>在浏览器里打开指定地址（等 WebView2 就绪后执行）。</summary>
    public async void Navigate(string url)
    {
        _currentUrl = url;
        PageTitleText.Text = url;
        await EnsureWebAsync();
        if (Web.CoreWebView2 is not null)
        {
            Web.CoreWebView2.Navigate(url);
        }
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
    // WebView2 初始化与事件
    // -----------------------------------------------------------------------

    private async Task EnsureWebAsync()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            // WinUI 3 非 MSIX 应用：默认 userDataFolder 在 exe 旁边（`xxx.exe.WebView2`），
            // 打包到 Program Files 等只读位置时会建不出目录 → EnsureCoreWebView2Async 抛
            // 0x80070005 / 0x80080005。这里显式指定到用户可写的 %LOCALAPPDATA%：
            //   %LOCALAPPDATA%\com.defilade.modmanager\webview2
            // 并附加 --no-sandbox（本机 Win11 + WebView2 159 带沙箱时渲染子进程起不来，见旧 Tauri 栈 evt-0067）。
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "com.defilade.modmanager", "webview2");
            try { Directory.CreateDirectory(userData); } catch { /* 失败就让 WebView2 自己报错 */ }
            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--no-sandbox",
            };
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, userData, options);
            await Web.EnsureCoreWebView2Async(env);
            var core = Web.CoreWebView2;
            WriteInitLog($"after EnsureCoreWebView2Async(env): core={(core is null ? "null" : "ok")}");
            if (core is null)
            {
                LoadingText.Text = "内置浏览器不可用（WebView2 运行时缺失？）";
                return;
            }
            core.DownloadStarting += OnDownloadStarting;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;
            core.SourceChanged += OnSourceChanged;
            if (!string.IsNullOrEmpty(_currentUrl)) core.Navigate(_currentUrl);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("NexusBrowser EnsureWebAsync failed: " + ex.Message);
            LoadingText.Text = "内置浏览器初始化失败：" + ex.Message;
            WriteInitLog("EnsureWebAsync failed: " + ex);
        }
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

    /// <summary>初始化失败时把异常写到 %APPDATA%\com.defilade.modmanager\browser.log 便于排查。</summary>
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
            if (Web.CoreWebView2 is { } core)
            {
                core.DownloadStarting -= OnDownloadStarting;
                core.NavigationStarting -= OnNavigationStarting;
                core.NavigationCompleted -= OnNavigationCompleted;
                core.SourceChanged -= OnSourceChanged;
            }
        }
        catch { /* ignore */ }
        _initialized = false;
    }

    private void OnSourceChanged(Microsoft.Web.WebView2.Core.CoreWebView2 sender, object args)
    {
        try
        {
            var src = sender.Source;
            if (string.IsNullOrEmpty(src)) return;
            _currentUrl = src;
            DispatcherQueue.TryEnqueue(() => PageTitleText.Text = src);
        }
        catch { /* ignore */ }
    }

    private void OnNavigationStarting(Microsoft.Web.WebView2.Core.CoreWebView2 sender,
        Microsoft.Web.WebView2.Core.CoreWebView2NavigationStartingEventArgs args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            LoadingText.Text = "正在加载 Nexus 页面…";
            LoadingPanel.Visibility = Visibility.Visible;
            LoadingRing.IsActive = true;
        });
    }

    private void OnNavigationCompleted(Microsoft.Web.WebView2.Core.CoreWebView2 sender,
        Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs args)
    {
        var ok = args.IsSuccess;
        var status = args.WebErrorStatus.ToString();
        DispatcherQueue.TryEnqueue(() =>
        {
            LoadingRing.IsActive = false;
            LoadingPanel.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            if (!ok) LoadingText.Text = "页面加载失败：" + status;
        });
        NavigationFinished?.Invoke(this, ok);
    }

    private void OnDownloadStarting(Microsoft.Web.WebView2.Core.CoreWebView2 sender,
        Microsoft.Web.WebView2.Core.CoreWebView2DownloadStartingEventArgs args)
    {
        // 接管下载：不让 WebView2 弹自己的下载 UI，由我们决定落盘位置与安装时机。
        args.Handled = true;
        var path = args.ResultFilePath;
        try
        {
            var resolved = DownloadPathResolver?.Invoke(_currentUrl);
            if (!string.IsNullOrEmpty(resolved))
            {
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
            if (st == Microsoft.Web.WebView2.Core.CoreWebView2DownloadState.Completed)
            {
                var result = path;
                try
                {
                    var actual = op.ResultFilePath;
                    if (!string.IsNullOrEmpty(actual)) result = actual;
                }
                catch { /* 用 DownloadStarting 捕获的路径兜底 */ }
                DispatcherQueue.TryEnqueue(() => DownloadCompleted?.Invoke(this, result));
            }
        };
    }

    // -----------------------------------------------------------------------
    // 工具条按钮
    // -----------------------------------------------------------------------

    private void BackButton_Click(object sender, RoutedEventArgs e) => GoBack();
    private void ForwardButton_Click(object sender, RoutedEventArgs e) => GoForward();

    private void ExternalButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrEmpty(_currentUrl))
                Process.Start(new ProcessStartInfo { FileName = _currentUrl, UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        // 关闭 = 让宿主把浏览器面板藏起来（宿主订阅）
        BrowserCloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
