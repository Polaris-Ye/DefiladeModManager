using DefiladeModManager.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DefiladeModManager.Pages;

/// <summary>
/// 汉化管理页：Defilade_zh 社区汉化补丁的 检测 / 安装 / 更新 / 卸载。
/// 数据来自 <see cref="LocalizationPatchService"/>；安装走官方 install.ps1 的非交互模式（-NoMenu）。
/// 全部用 WinUI 3 标准控件（对照 PrereqPage 的写法）。
/// </summary>
public sealed partial class PatchPage : Page
{
    private readonly MainWindow _host;
    private readonly AppState _state;
    private LocalizationPatchService.PatchState? _st;
    private string? _remoteVersion;
    private bool _busy;
    private DispatcherQueueTimer? _infoTimer;

    public PatchPage(MainWindow host, AppState state)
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

    /// <summary>重新检测本地汉化状态并刷新界面（不清空已拿到的远程版本）。</summary>
    public async Task ReloadAsync()
    {
        try
        {
            var gameDir = _state.GameDir ?? "";
            var st = await Task.Run(() => LocalizationPatchService.Check(gameDir));
            _st = st;
            st.LatestVersion = _remoteVersion;
            st.HasUpdate = LocalizationPatchService.IsNewer(st.Version, _remoteVersion);
            Render();
            _host.RefreshPatchStatus();

            // 首次进页面且还没拉过远程：后台查一次最新版本
            if (_remoteVersion is null && !string.IsNullOrWhiteSpace(gameDir))
                _ = CheckUpdateAsync(showDialog: false);
        }
        catch (Exception ex)
        {
            ShowError("刷新汉化状态失败：" + ex.Message);
        }
    }

    private void Render()
    {
        var st = _st;
        if (st is null) return;

        if (!st.Installed)
        {
            StatusIcon.Glyph = "\uE783"; // Warning
            StatusIcon.Foreground = Res("SystemFillColorCriticalBrush");
            StatusText.Text = "未安装";
        }
        else if (st.HasUpdate)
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

        // 本地信息
        LocalVersionText.Text = "已安装版本：" +
            (string.IsNullOrEmpty(st.Version) ? (st.Installed ? "（未能读到版本号）" : "—") : "v" + st.Version);
        LocalDetailsText.Text = st.Installed
            ? "hid.dll（loader）+ defilade_zh\\（bootstrap.gd / VERSION / config.cfg）"
            : "";
        LocalLangText.Text = st.Installed ? "当前语言：" + LangName(st.Lang) : "";
        InstallPathBox.Text = string.IsNullOrWhiteSpace(_state.GameDir)
            ? "（尚未检测到游戏目录）"
            : System.IO.Path.Combine(_state.GameDir, "defilade_zh");

        // 远程信息
        if (_remoteVersion is not null)
        {
            RemoteVersionText.Text = "最新版本：v" + _remoteVersion;
            RemoteDetailsText.Text = "GitHub Releases（Minidoracat/Defilade_zh）";
            RemoteTimeText.Text = st.HasUpdate ? "本地 v" + (st.Version ?? "?") + "，可更新到 v" + _remoteVersion : "";
        }
        else
        {
            RemoteVersionText.Text = "最新版本：—（点「检查更新」从 GitHub 获取）";
            RemoteDetailsText.Text = "";
            RemoteTimeText.Text = "";
        }

        // 按钮文案与可用性
        if (st.Installed && st.HasUpdate)
        {
            InstallButtonText.Text = "更新汉化";
            InstallButtonIcon.Glyph = "\uE896";
        }
        else if (st.Installed)
        {
            InstallButtonText.Text = "重新安装";
            InstallButtonIcon.Glyph = "\uE8B7";
        }
        else
        {
            InstallButtonText.Text = "安装汉化";
            InstallButtonIcon.Glyph = "\uE710";
        }

        bool hasGame = !string.IsNullOrWhiteSpace(_state.GameDir) && System.IO.Directory.Exists(_state.GameDir);
        InstallButton.IsEnabled = hasGame && !_busy;
        UninstallButton.IsEnabled = hasGame && st.Installed && !_busy;
        CheckUpdateButton.IsEnabled = hasGame && !_busy;

        if (!_busy && st.Installed)
        {
            LangBox.SelectedIndex = st.Lang switch
            {
                "zh_TW" => 1,
                "auto" => 2,
                _ => 0,
            };
        }

        if (!hasGame)
        {
            _infoTimer?.Stop();
            PageInfoBar.Severity = InfoBarSeverity.Warning;
            PageInfoBar.Title = "尚未检测到 Defilade，请先到「已安装 Mod」页检测游戏";
            PageInfoBar.IsOpen = true;
        }
    }

    private static string LangName(string? lang) => lang switch
    {
        "zh_TW" => "繁体中文",
        "zh_CN" => "简体中文",
        "en" => "已停用",
        _ => "跟随系统",
    };

    private string SelectedLang() => (LangBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "zh_CN";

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
    // 检测 / 检查更新
    // -----------------------------------------------------------------------

    private async void DetectButton_Click(object sender, RoutedEventArgs e)
    {
        DetectButton.IsEnabled = false;
        DetectButtonText.Text = "检测中…";
        try
        {
            var st = await Task.Run(() => LocalizationPatchService.Check(_state.GameDir ?? ""));
            st.LatestVersion = _remoteVersion;
            st.HasUpdate = LocalizationPatchService.IsNewer(st.Version, _remoteVersion);
            _st = st;
            Render();
            _host.ShowNotice(st.Installed
                ? $"汉化已安装：v{st.Version ?? "?"}（{LangName(st.Lang)}）"
                : "汉化未安装");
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
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButtonText.Text = "检查中…";
        try
        {
            var latest = await LocalizationPatchService.GetLatestVersionAsync();
            _remoteVersion = latest;
            var st = await Task.Run(() => LocalizationPatchService.Check(_state.GameDir ?? ""));
            st.LatestVersion = latest;
            st.HasUpdate = LocalizationPatchService.IsNewer(st.Version, latest);
            _st = st;
            Render();

            if (showDialog)
            {
                if (latest is null)
                    _host.ShowNotice("没有查到最新版本", true);
                else if (!st.Installed)
                    _host.ShowNotice($"汉化未安装；最新版本 v{latest}");
                else if (st.HasUpdate)
                    _host.ShowNotice($"发现新版本 v{latest}（已装 v{st.Version ?? "?"}），点「更新汉化」");
                else
                    _host.ShowNotice($"汉化已是最新（v{st.Version ?? latest}）");
            }
        }
        catch (Exception ex)
        {
            if (showDialog) ShowError("检查更新失败：" + ex.Message);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = !_busy;
            CheckUpdateButtonText.Text = "检查更新";
        }
    }

    // -----------------------------------------------------------------------
    // 安装 / 更新
    // -----------------------------------------------------------------------

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        var gameDir = _state.GameDir;
        if (string.IsNullOrWhiteSpace(gameDir) || !System.IO.Directory.Exists(gameDir))
        {
            ShowError("尚未检测到游戏目录，请先到「已安装 Mod」页检测游戏。");
            return;
        }
        if (DefiladeRunning())
        {
            ShowError("游戏正在运行：请先关闭 Defilade 再安装汉化。");
            return;
        }
        await RunOperationAsync(uninstall: false);
    }

    // -----------------------------------------------------------------------
    // 卸载
    // -----------------------------------------------------------------------

    private async void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        var st = _st;
        if (st is null || !st.Installed) return;
        if (DefiladeRunning())
        {
            ShowError("游戏正在运行：请先关闭 Defilade 再卸载汉化。");
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "卸载汉化",
            Content = "将删除游戏目录下的 hid.dll 与 defilade_zh\\ 文件夹，游戏恢复原版界面。\n\n" +
                      "已安装的 Mod 与存档不受影响。",
            PrimaryButtonText = "卸载",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await RunOperationAsync(uninstall: true);
    }

    private async Task RunOperationAsync(bool uninstall)
    {
        var gameDir = _state.GameDir;
        if (string.IsNullOrWhiteSpace(gameDir)) return;

        _busy = true;
        Render();
        InstallButtonText.Text = uninstall ? "卸载中…" : "安装中…";
        PageInfoBar.IsOpen = false;

        try
        {
            var lang = SelectedLang();
            var res = await Task.Run(() => LocalizationPatchService.RunInstallAsync(gameDir, lang, uninstall));
            var st = await Task.Run(() => LocalizationPatchService.Check(gameDir));
            st.LatestVersion = _remoteVersion;
            st.HasUpdate = LocalizationPatchService.IsNewer(st.Version, _remoteVersion);
            _st = st;

            if (res.Ok)
            {
                if (uninstall)
                {
                    ShowOk("卸载完成", "已删除 hid.dll 与 defilade_zh\\，游戏恢复原版。");
                    _host.ShowNotice("已卸载汉化");
                }
                else
                {
                    ShowOk("安装完成", $"已安装 v{st.Version ?? "?"}（{LangName(st.Lang)}）。重新启动游戏即可生效。");
                    _host.ShowNotice($"汉化已安装：v{st.Version ?? "?"}");
                }
            }
            else
            {
                ShowError((uninstall ? "卸载失败：" : "安装失败：") + ExplainFailure(res));
            }
        }
        catch (Exception ex)
        {
            ShowError((uninstall ? "卸载失败：" : "安装失败：") + ex.Message);
        }
        finally
        {
            _busy = false;
            Render();
            _host.RefreshPatchStatus();
        }
    }

    /// <summary>把安装脚本的失败结果翻译成用户能看懂的一句话（+ 原始输出，便于排查）。</summary>
    private static string ExplainFailure(LocalizationPatchService.RunResult res)
    {
        var raw = res.Output;
        // 5 = Access Denied：Windows 最容易遇到的是 hid.dll 被占用（游戏/反作弊或安全软件锁着文件）
        // 或目标目录只读；这里给出可操作的建议而不是干巴巴的退出码。
        if (res.ExitCode == 5)
        {
            return "拒绝访问（退出码 5）：游戏文件 hid.dll 可能正被占用，或被安全软件拦截。" +
                   "请完全退出 Steam / 游戏后重试，或先关闭安全软件的实时防护。" +
                   (string.IsNullOrWhiteSpace(raw) ? "" : "\n输出：" + raw);
        }
        if (string.IsNullOrWhiteSpace(raw)) return $"退出码 {res.ExitCode}";
        return raw + $"\n（退出码 {res.ExitCode}）";
    }

    private static bool DefiladeRunning()
    {
        try
        {
            return System.Diagnostics.Process.GetProcessesByName("Defilade").Length > 0
                || System.Diagnostics.Process.GetProcessesByName("Defilade.exe").Length > 0;
        }
        catch { return false; }
    }
}
