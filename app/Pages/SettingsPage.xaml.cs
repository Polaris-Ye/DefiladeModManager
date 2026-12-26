using System.Diagnostics;
using DefiladeModManager.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DefiladeModManager.Pages;

public sealed partial class SettingsPage : Page
{
    private readonly MainWindow _host;
    private readonly AppState _state;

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
        if (string.IsNullOrEmpty(TrKeyBox.Password))
            TrKeyBox.Password = _state.GetUserSetting(TranslateService.KeyApiKey) ?? "";
        RestoreBackdropBox();
        DataDirBox.Text = _state.DataDir;
        CacheDirBox.Text = _state.NexusCacheDir;
        AboutText.Text =
            $"Defilade Mod Manager · v{_state.AppVersion}\n" +
            "WinUI 3 · .NET 8 · Windows App SDK 1.8 · 系统背景材质\n" +
            $"数据目录：{_state.DbPath}（SQLite）\n" +
            $"当前用户：{Environment.UserName} · {Environment.OSVersion.VersionString}";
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
            if (string.IsNullOrWhiteSpace(key))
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

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var n = 0;
            if (Directory.Exists(_state.NexusCacheDir))
            {
                foreach (var f in Directory.EnumerateFiles(_state.NexusCacheDir))
                {
                    try { File.Delete(f); n++; } catch { /* ignore */ }
                }
            }
            _host.ShowNotice($"已清空 Nexus 缓存（{n} 个文件）");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("清空缓存失败：" + ex.Message, true);
        }
    }

    // -----------------------------------------------------------------------
    // 外观：窗口背景材质
    // -----------------------------------------------------------------------

    private bool _backdropUiReady;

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
