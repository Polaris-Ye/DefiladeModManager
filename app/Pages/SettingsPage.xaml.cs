using System.Diagnostics;
using DefiladeModManager.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DefiladeModManager.Pages;

public sealed partial class SettingsPage : Page
{
    private readonly MainWindow _host;
    private readonly AppState _state;
    private AppUpdateService.AppUpdateInfo? _latestAppUpdate;

    public SettingsPage(MainWindow host, AppState state)
    {
        _host = host;
        _state = state;
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        bool configured = _state.NexusConfigured;
        KeyBadgeText.Text = configured ? "已配置" : "未配置";
        // 自动翻译
        TrBadgeText.Text = TranslateService.Configured ? "已配置" : "未配置";
        TrBaseUrlBox.Text = _state.GetUserSetting(TranslateService.KeyBaseUrl) ?? TranslateService.DefaultBaseUrl;
        TrModelBox.Text = _state.GetUserSetting(TranslateService.KeyModel) ?? TranslateService.DefaultModel;
        TrKeyBox.Password = "";
        TrKeyBox.PlaceholderText = TranslateService.Configured
            ? "已配置（留空保持不变，输入新值可覆盖）"
            : "sk-…";
        RestoreBackdropBox();
        RestoreThemeBox();
        DataDirBox.Text = _state.DataDir;
        CacheDirBox.Text = _state.NexusCacheDir;
        RefreshCacheStats();
        AboutText.Text =
            $"Defilade Mod Manager · v{_state.AppVersion}\n" +
            "WinUI 3 · .NET 8 · Windows App SDK 1.8 · 系统背景材质\n" +
            $"数据目录：{_state.DbPath}（SQLite）\n" +
            $"系统：{Environment.OSVersion.VersionString}";
        RenderAppUpdateState(_host.LatestAppUpdate);
    }

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var key = KeyBox.Password;
            if (string.IsNullOrWhiteSpace(key))
            {
                KeyResultBar.Severity = InfoBarSeverity.Warning;
                KeyResultBar.Title = "请输入有效的 API Key";
                KeyResultBar.IsOpen = true;
                return;
            }
            _state.SetNexusApiKey(key);
            KeyBox.Password = "";
            Refresh();
            KeyResultBar.Severity = InfoBarSeverity.Success;
            KeyResultBar.Title = "已保存";
            KeyResultBar.IsOpen = true;
            _host.ShowNotice("Nexus API Key 已保存");
        }
        catch (Exception ex)
        {
            KeyResultBar.Severity = InfoBarSeverity.Error;
            KeyResultBar.Title = "保存失败：" + ex.Message;
            KeyResultBar.IsOpen = true;
        }
    }

    private void SaveTranslate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var baseUrl = TrBaseUrlBox.Text?.Trim() ?? "";
            var key = TrKeyBox.Password?.Trim() ?? "";
            var model = TrModelBox.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(key) && !TranslateService.Configured)
            {
                TrResultBar.Severity = InfoBarSeverity.Warning;
                TrResultBar.Title = "请输入翻译接口的 API Key";
                TrResultBar.IsOpen = true;
                return;
            }
            TranslateService.Save(baseUrl, key, model);
            Refresh();
            TrResultBar.Severity = InfoBarSeverity.Success;
            TrResultBar.Title = "已保存";
            TrResultBar.IsOpen = true;
            _host.ShowNotice("翻译设置已保存");
        }
        catch (Exception ex)
        {
            TrResultBar.Severity = InfoBarSeverity.Error;
            TrResultBar.Title = "保存失败：" + ex.Message;
            TrResultBar.IsOpen = true;
        }
    }

    private async void TestTranslate_Click(object sender, RoutedEventArgs e)
    {
        // 随机取一句内置例句
        var samples = TranslateService.Samples;
        var pick = samples[Random.Shared.Next(samples.Length)];
        TrSampleText.Text = pick.En;
        TrSampleSource.Text = pick.Source;
        TrTranslatedText.Text = "";
        TrTestPanel.Visibility = Visibility.Visible;

        TrTestButton.IsEnabled = false;
        TrTestButton.Content = "测试中…";
        TrResultBar.IsOpen = false;
        try
        {
            var translated = await TranslateService.TranslateAsync(pick.En);
            TrTranslatedText.Text = translated;
            TrResultBar.Severity = InfoBarSeverity.Success;
            TrResultBar.Title = "连接正常，翻译成功";
            TrResultBar.Message = $"模型：{TranslateService.Model}";
            TrResultBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            TrResultBar.Severity = InfoBarSeverity.Error;
            TrResultBar.Title = "测试失败";
            TrResultBar.Message = ex.Message;
            TrResultBar.IsOpen = true;
        }
        finally
        {
            TrTestButton.IsEnabled = true;
            TrTestButton.Content = "测试";
        }
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_state.DataDir);
            Process.Start(new ProcessStartInfo { FileName = _state.DataDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _host.ShowNotice("打开目录失败：" + ex.Message, true);
        }
    }

    private async void ChangeDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add("*");
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_host);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            var (_, msg) = _state.SetCustomDataDir(folder.Path);
            Refresh();
            _host.ShowNotice(msg);
        }
        catch (Exception ex)
        {
            _host.ShowNotice("更改数据目录失败：" + ex.Message, true);
        }
    }

    private async void ChangeCacheDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add("*");
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_host);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            _state.SetCustomCacheDir(folder.Path);
            Refresh();
            _host.ShowNotice("已更改 Nexus 缓存目录（立即生效）");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("更改缓存目录失败：" + ex.Message, true);
        }
    }

    private void ResetPaths_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var msg = _state.ResetPathsToDefault();
            Refresh();
            _host.ShowNotice(msg);
        }
        catch (Exception ex)
        {
            _host.ShowNotice("恢复默认路径失败：" + ex.Message, true);
        }
    }

    // -----------------------------------------------------------------------
    // 软件本体更新检查与自动更新
    // -----------------------------------------------------------------------

    private void RenderAppUpdateState(AppUpdateService.AppUpdateInfo? info)
    {
        _latestAppUpdate = info;
        if (info is null)
        {
            AppUpdateStatusText.Text = "点击「检查软件更新」获取 GitHub 上的最新版本。";
            ApplyAppUpdateButton.Visibility = Visibility.Collapsed;
            return;
        }
        if (!info.HasUpdate)
        {
            AppUpdateButtonReset();
            AppUpdateStatusText.Text = string.IsNullOrEmpty(info.LatestVersion)
                ? $"当前已是最新版本（v{_state.AppVersion}）。"
                : $"当前已是最新版本（v{info.LatestVersion}）。";
            ApplyAppUpdateButton.Visibility = Visibility.Collapsed;
            return;
        }
        AppUpdateButtonReset();
        var notes = (info.ReleaseNotes ?? "").Trim();
        var shortNotes = notes.Length > 180 ? notes[..180].Replace('\n', ' ') + "…" : notes.Replace('\n', ' ');
        AppUpdateStatusText.Text = string.IsNullOrWhiteSpace(shortNotes)
            ? $"发现新版本 v{info.LatestVersion}（当前 v{info.CurrentVersion}）。"
            : $"发现新版本 v{info.LatestVersion}（当前 v{info.CurrentVersion}）：{shortNotes}";
        ApplyAppUpdateButtonText.Text = $"立即更新到 v{info.LatestVersion}";
        ApplyAppUpdateButton.Visibility = Visibility.Visible;
        ApplyAppUpdateButton.IsEnabled = true;
    }

    private void AppUpdateButtonReset()
    {
        AppUpdateProgress.Visibility = Visibility.Collapsed;
        AppUpdateProgress.Value = 0;
        CheckAppUpdateButton.IsEnabled = true;
        CheckAppUpdateButtonText.Text = "检查软件更新";
        ApplyAppUpdateButton.IsEnabled = true;
    }

    private async void CheckAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckAppUpdateButton.IsEnabled = false;
        CheckAppUpdateButtonText.Text = "检查中…";
        ApplyAppUpdateButton.IsEnabled = false;
        try
        {
            var info = await AppUpdateService.CheckLatestAsync(_state.AppVersion);
            _host.LatestAppUpdate = info;
            _host.UpdateAppUpdateBadge(info.HasUpdate, info.LatestVersion);
            RenderAppUpdateState(info);
            _host.ShowNotice(info.HasUpdate
                ? $"发现新版本 v{info.LatestVersion}（当前 v{info.CurrentVersion}）"
                : $"当前已是最新版本（v{_state.AppVersion}）");
        }
        catch (Exception ex)
        {
            AppUpdateButtonReset();
            AppUpdateStatusText.Text = "检查更新失败：" + ex.Message;
            _host.ShowNotice("检查软件更新失败：" + ex.Message, true);
        }
    }

    private async void ApplyAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        var info = _latestAppUpdate;
        if (info is null || !info.HasUpdate) return;
        var assetDesc = string.IsNullOrEmpty(info.AssetName) ? "GitHub Releases 页面" : info.AssetName;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"更新到 v{info.LatestVersion}",
            Content = (info.IsInstallerAsset && File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "unins000.exe")))
                ? $"将自动下载 {assetDesc}，并自动关闭当前软件、完成覆盖安装后重新打开。\n\n您的 Mod、配组与设置均会保留。"
                : $"将自动下载 {assetDesc}，退出当前软件替换文件后重新启动。\n\n您的 Mod、配组与设置均会保留。",
            PrimaryButtonText = "立即更新",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        CheckAppUpdateButton.IsEnabled = false;
        ApplyAppUpdateButton.IsEnabled = false;
        AppUpdateProgress.Visibility = Visibility.Visible;
        AppUpdateProgress.IsIndeterminate = false;
        AppUpdateProgress.Value = 0;
        AppUpdateStatusText.Text = $"正在下载 {assetDesc} …";
        try
        {
            var progress = new Progress<double>(p =>
            {
                AppUpdateProgress.Value = p;
                AppUpdateStatusText.Text = $"正在下载 {assetDesc} … {p:0}%";
            });
            var (shouldExit, msg) = await AppUpdateService.DownloadAndApplyAsync(info, progress);
            AppUpdateStatusText.Text = msg;
            _host.ShowNotice(msg);
            if (shouldExit)
            {
                await Task.Delay(900);
                Application.Current.Exit();
            }
            else
            {
                AppUpdateButtonReset();
            }
        }
        catch (Exception ex)
        {
            AppUpdateButtonReset();
            AppUpdateStatusText.Text = "自动更新失败：" + ex.Message;
            _host.ShowNotice("自动更新失败：" + ex.Message, true);
        }
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var n = 0;
            if (Directory.Exists(_state.NexusCacheDir))
            {
                foreach (var f in Directory.EnumerateFiles(_state.NexusCacheDir, "*", SearchOption.AllDirectories))
                {
                    try { File.Delete(f); n++; } catch { /* ignore */ }
                }
            }
            RefreshCacheStats();
            _host.ShowNotice($"已清空 Nexus 缓存（{n} 个文件）");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("清空缓存失败：" + ex.Message, true);
        }
    }

    private void RefreshCacheStats()
    {
        try
        {
            if (!Directory.Exists(_state.NexusCacheDir))
            {
                CacheStatsText.Text = "当前缓存：0 个文件（0 B）";
                return;
            }
            int count = 0;
            long bytes = 0;
            foreach (var fi in Directory.EnumerateFiles(_state.NexusCacheDir, "*", SearchOption.AllDirectories))
            {
                count++;
                try { bytes += new FileInfo(fi).Length; } catch { /* ignore */ }
            }
            CacheStatsText.Text = $"当前缓存：{count} 个文件（{Models.TextUtil.FmtBytes(bytes)}）";
        }
        catch
        {
            CacheStatsText.Text = "";
        }
    }

    // -----------------------------------------------------------------------
    // 外观：窗口背景材质与主题模式
    // -----------------------------------------------------------------------

    private bool _backdropUiReady;
    private bool _themeUiReady;

    private void RestoreThemeBox()
    {
        _themeUiReady = false;
        ThemeBox.Items.Clear();
        var current = _host.ThemeKey;
        foreach (var (key, label) in MainWindow.ThemeOptions)
        {
            var item = new ComboBoxItem { Content = label, Tag = key };
            ThemeBox.Items.Add(item);
            if (key == current) ThemeBox.SelectedItem = item;
        }
        if (ThemeBox.SelectedItem is null && ThemeBox.Items.Count > 0)
            ThemeBox.SelectedIndex = 0;
        _themeUiReady = true;
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_themeUiReady) return;
        if (ThemeBox.SelectedItem is not ComboBoxItem item) return;
        var key = item.Tag as string ?? "system";
        _host.SetTheme(key);
        _host.ShowNotice("已切换主题：" + item.Content);
    }

    private void RestoreBackdropBox()
    {
        _backdropUiReady = false;
        BackdropBox.Items.Clear();
        var current = _host.BackdropKey;
        foreach (var (key, label, hint) in MainWindow.BackdropOptions)
        {
            var supported = MainWindow.SupportsBackdrop(key);
            var item = new ComboBoxItem
            {
                Content = label,
                Tag = key,
                IsEnabled = supported,
            };
            BackdropBox.Items.Add(item);
            if (key == current && supported)
            {
                BackdropBox.SelectedItem = item;
                BackdropHintText.Text = hint;
            }
        }
        if (BackdropBox.SelectedItem is null && BackdropBox.Items.Count > 0)
        {
            // 当前设置在本机不受支持（例如 Win10 上选了 mica）：落到第一个可用项
            var first = BackdropBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.IsEnabled);
            if (first is not null) BackdropBox.SelectedItem = first;
        }
        _backdropUiReady = true;
    }

    private void BackdropBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_backdropUiReady) return;
        if (BackdropBox.SelectedItem is not ComboBoxItem item) return;
        var key = item.Tag as string ?? "mica";
        _host.SetBackdrop(key);
        foreach (var (k, _, hint) in MainWindow.BackdropOptions)
            if (k == key) BackdropHintText.Text = hint;
        _host.ShowNotice("已应用背景材质：" + item.Content);
    }
}
