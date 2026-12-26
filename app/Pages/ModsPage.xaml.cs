using System.Collections.ObjectModel;
using System.Diagnostics;
using DefiladeModManager.Models;
using DefiladeModManager.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace DefiladeModManager.Pages;

public sealed partial class ModsPage : Page
{
    private readonly MainWindow _host;
    private readonly AppState _state;
    private readonly ObservableCollection<ModRow> _mods = new();
    private int _suspendToggle;
    private int _suspendGroup;
    private List<ModGroup> _groups = new();
    private string? _activeGroupId;

    public ModsPage(MainWindow host, AppState state)
    {
        _host = host;
        _state = state;
        InitializeComponent();
        ModList.ItemsSource = _mods;
        _suspendToggle = 1;
        _suspendGroup = 1;
        Loaded += (_, _) =>
        {
            // 首帧绑定完成后恢复 Toggle 事件处理
            DispatcherQueue.TryEnqueue(() => _suspendToggle = 0);
            // 响应式多列（docs/UI_CHARTER.md §5）：按内容区宽度 1~3 列
            SizeChanged += (_, e) => UpdateListColumns(e.NewSize.Width);
        };
    }

    public async Task ReloadAsync()
    {
        try
        {
            var g = _state.DetectGame();
            ApplyGame(g);
            var rows = _state.ListMods();
            _mods.Clear();
            foreach (var r in rows) _mods.Add(r);
            UpdateEmptyState();
            RefreshGroups();
        }
        catch (Exception ex)
        {
            _host.ShowNotice("刷新失败：" + ex.Message, true);
        }
        await Task.CompletedTask;
    }

    // -----------------------------------------------------------------------
    // 配组（一组 Mod 启用状态的快照）
    // -----------------------------------------------------------------------

    /// <summary>重新读库并刷新配组下拉框（保持当前选中项不变）。</summary>
    private void RefreshGroups()
    {
        try
        {
            _groups = _state.ListGroups();
            _activeGroupId = _state.GetUserSetting("active_group");
        }
        catch
        {
            _groups = new List<ModGroup>();
        }

        _suspendGroup = 1;
        try
        {
            GroupBox.Items.Clear();
            var selected = -1;
            for (int i = 0; i < _groups.Count; i++)
            {
                var gi = _groups[i];
                GroupBox.Items.Add(new ComboBoxItem { Content = gi.Name, Tag = gi.Id });
                if (gi.Id == _activeGroupId) selected = i;
            }
            if (_groups.Count == 0)
            {
                GroupBox.PlaceholderText = "（尚无配组，先保存一个）";
                GroupBox.SelectedIndex = -1;
            }
            else
            {
                GroupBox.SelectedIndex = selected;
            }
        }
        finally
        {
            _suspendGroup = 0;
        }

        // 列表为空或还没有配组时，按钮不可用
        bool hasMods = _mods.Count > 0;
        SaveGroupButton.IsEnabled = hasMods;
        UpdateGroupButton.IsEnabled = hasMods && GroupBox.SelectedIndex >= 0;
        DeleteGroupButton.IsEnabled = GroupBox.SelectedIndex >= 0;
    }

    private string? SelectedGroupId =>
        GroupBox.SelectedItem is ComboBoxItem { Tag: string id } ? id : null;

    private void GroupBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspendGroup > 0) return;
        var id = SelectedGroupId;
        UpdateGroupButton.IsEnabled = !string.IsNullOrEmpty(id) && _mods.Count > 0;
        DeleteGroupButton.IsEnabled = !string.IsNullOrEmpty(id);
        if (string.IsNullOrEmpty(id)) return;

        try
        {
            var changed = _state.ApplyGroup(id);
            _host.ShowNotice($"已应用配组「{_groups.FirstOrDefault(g => g.Id == id)?.Name}」，切换了 {changed} 个 Mod");
            ReloadAfterGroupChange();
        }
        catch (Exception ex)
        {
            _host.ShowNotice("应用配组失败：" + ex.Message, true);
        }
    }

    private void ReloadAfterGroupChange()
    {
        var rows = _state.ListMods();
        _suspendToggle = 1;
        try
        {
            _mods.Clear();
            foreach (var r in rows) _mods.Add(r);
        }
        finally
        {
            DispatcherQueue.TryEnqueue(() => _suspendToggle = 0);
        }
        UpdateEmptyState();
    }

    private async void SaveGroupButton_Click(object sender, RoutedEventArgs e)
    {
        if (_mods.Count == 0)
        {
            _host.ShowNotice("当前没有 Mod，先检测游戏并扫描 mods 目录", true);
            return;
        }

        var name = await PromptGroupNameAsync("保存为配组", "把当前所有 Mod 的启用状态保存为一个新配组", $"配组 {_groups.Count + 1}");
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            var g = _state.CreateGroupFromCurrent(name);
            _host.ShowNotice($"已保存配组「{g.Name}」（{g.Items.Count} 个 Mod）");
            RefreshGroups();
        }
        catch (Exception ex)
        {
            _host.ShowNotice("保存配组失败：" + ex.Message, true);
        }
    }

    private void UpdateGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var id = SelectedGroupId;
        if (string.IsNullOrEmpty(id)) return;
        try
        {
            var g = _state.UpdateGroupFromCurrent(id);
            _host.ShowNotice($"已用当前状态更新配组「{g.Name}」");
            RefreshGroups();
        }
        catch (Exception ex)
        {
            _host.ShowNotice("更新配组失败：" + ex.Message, true);
        }
    }

    private async void DeleteGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var id = SelectedGroupId;
        if (string.IsNullOrEmpty(id)) return;
        var g = _groups.FirstOrDefault(x => x.Id == id);
        if (g is null) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "删除配组",
            Content = $"确定要删除配组「{g.Name}」吗？\n配组只记录 Mod 的启用状态，不会删除 Mod 文件。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            _state.DeleteGroup(id);
            if (_state.GetUserSetting("active_group") == id) _state.SetUserSetting("active_group", "");
            _host.ShowNotice($"已删除配组「{g.Name}」");
            RefreshGroups();
        }
        catch (Exception ex)
        {
            _host.ShowNotice("删除配组失败：" + ex.Message, true);
        }
    }

    /// <summary>用标准 ContentDialog + TextBox 取一个配组名；取消返回 null。</summary>
    private async Task<string?> PromptGroupNameAsync(string title, string message, string initial)
    {
        var box = new TextBox
        {
            Header = "配组名称",
            Text = initial,
            PlaceholderText = "例如：性能档 / 高清档",
            MaxLength = 60,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    box,
                },
            },
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        // 名称为空时禁用保存按钮
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        dialog.Opened += (_, _) =>
        {
            box.SelectAll();
            box.Focus(FocusState.Programmatic);
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    private DetectedGame? _game;

    private DetectedGame? TryKnownGame()
    {
        try
        {
            var dir = _state.GameDir;
            if (string.IsNullOrWhiteSpace(dir) || !System.IO.Directory.Exists(dir)) return null;
            return GameService.Inspect(dir);
        }
        catch { return null; }
    }

    private void ApplyGame(DetectedGame? g)
    {
        _game = g;
        if (g is null)
        {
            // 检测不到时：若 DB/内存里还记着上次的游戏目录且目录仍在，按已知目录展示，不要误报「未检测到游戏」
            var known = TryKnownGame();
            if (known is not null)
            {
                ApplyGame(known);
                return;
            }
            GamePanel.Visibility = Visibility.Collapsed;
            ManualPanel.Visibility = Visibility.Visible;
            ImportButton.IsEnabled = false;
            SubtitleText.Text = "尚未检测到 Defilade，请在下方指定游戏目录";
            _host.UpdateGameStatus(null);
            return;
        }
        GamePanel.Visibility = Visibility.Visible;
        ManualPanel.Visibility = Visibility.Collapsed;
        ImportButton.IsEnabled = true;
        EngineBadge.Text = "引擎 · " + g.Engine;
        NexusBadge.Text = "Nexus 域 · " + g.NexusDomain;
        ModsBadge.Text = "mods 目录 · " + (g.ModsDirExists ? "已创建" : "尚未创建");
        ModsDirBox.Text = g.ModsDir;
        SubtitleText.Text = $"共 {_mods.Count} 个 Mod · {g.InstallDir}";
        _host.UpdateGameStatus(g);
    }

    private void UpdateEmptyState()
    {
        bool empty = _mods.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ModList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (_game is not null) SubtitleText.Text = $"共 {_mods.Count} 个 Mod · {_game.InstallDir}";
    }

    private async void DetectButton_Click(object sender, RoutedEventArgs e)
    {
        DetectButton.IsEnabled = false;
        DetectButtonText.Text = "检测中…";
        try
        {
            var g = await Task.Run(() => _state.DetectGame());
            if (g is null)
            {
                ApplyGame(null);
                _host.ShowNotice("未检测到 Defilade（找不到 Defilade.exe）。请手动指定游戏根目录后再检测。", true);
            }
            else
            {
                var rows = await Task.Run(() => _state.ScanMods());
                _mods.Clear();
                foreach (var r in rows) _mods.Add(r);
                ApplyGame(g);
                UpdateEmptyState();
                RefreshGroups();
                _host.RefreshPrereqStatus();
                _host.ShowNotice($"已检测：{g.InstallDir}（{rows.Count} 个 Mod）");
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice("检测失败：" + ex.Message, true);
        }
        finally
        {
            DetectButton.IsEnabled = true;
            DetectButtonText.Text = "检测游戏";
        }
    }

    private async void ManualDetect_Click(object sender, RoutedEventArgs e)
    {
        var dir = ManualDirBox.Text.Trim();
        if (dir.Length == 0)
        {
            _host.ShowNotice("请填写游戏根目录路径", true);
            return;
        }
        try
        {
            var g = await Task.Run(() => _state.DetectGame(dir));
            if (g is null)
            {
                ApplyGame(null);
                _host.ShowNotice($"目录中没有 Defilade.exe：{dir}", true);
            }
            else
            {
                var rows = await Task.Run(() => _state.ScanMods());
                _mods.Clear();
                foreach (var r in rows) _mods.Add(r);
                ApplyGame(g);
                UpdateEmptyState();
                RefreshGroups();
                _host.RefreshPrereqStatus();
                _host.ShowNotice($"已检测：{g.InstallDir}（{rows.Count} 个 Mod）");
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice("检测失败：" + ex.Message, true);
        }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false;
        ScanButtonText.Text = "扫描中…";
        try
        {
            var rows = await Task.Run(() => _state.ScanMods());
            _mods.Clear();
            foreach (var r in rows) _mods.Add(r);
            if (_game is not null)
            {
                var g = GameService.Inspect(_game.InstallDir);
                ApplyGame(g);
            }
            UpdateEmptyState();
            RefreshGroups();
            _host.ShowNotice("已重新扫描 mods 目录");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("扫描失败：" + ex.Message, true);
        }
        finally
        {
            ScanButton.IsEnabled = true;
            ScanButtonText.Text = "重新扫描";
        }
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_game is null) return;
        try
        {
            Directory.CreateDirectory(_game.ModsDir);
            Process.Start(new ProcessStartInfo { FileName = _game.ModsDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _host.ShowNotice("打开目录失败：" + ex.Message, true);
        }
    }

    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".zip");
            picker.SuggestedStartLocation = PickerLocationId.Downloads;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_host);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            var path = file.Path;
            _host.ShowNotice("正在导入 " + file.Name + " …");
            var result = await Task.Run(() => _state.ImportMod(path));
            var rows = _state.ListMods();
            _mods.Clear();
            foreach (var r in rows) _mods.Add(r);
            UpdateEmptyState();
            RefreshGroups();
            _host.ShowNotice($"已导入「{result.ModRow.Name}」（{result.Imported.FileCount} 个文件，{TextUtil.FmtBytes(result.Imported.TotalBytes)}）");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("导入失败：" + ex.Message, true);
        }
    }

    private void ModToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suspendToggle > 0) return;
        if (sender is not ToggleSwitch ts || ts.Tag is not ModRow row) return;
        if (ts.IsOn == row.Enabled) return;
        try
        {
            _state.SetModEnabled(row.Id, ts.IsOn);
        }
        catch (Exception ex)
        {
            _host.ShowNotice("切换启用状态失败：" + ex.Message, true);
        }
    }

    private void ModDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ModRow row) return;
        try
        {
            _state.DeleteMod(row.Id);
            _mods.Remove(row);
            UpdateEmptyState();
            RefreshGroups();
            _host.ShowNotice($"已从列表移除「{row.Name}」");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("移除失败：" + ex.Message, true);
        }
    }

    // -----------------------------------------------------------------------
    // 响应式多列（docs/UI_CHARTER.md §5）：<680 单列；≥680 两列；≥1200 三列
    // -----------------------------------------------------------------------

    private int _columns = 1;

    private void UpdateListColumns(double width)
    {
        if (width <= 0) return;
        var cols = width >= 1200 ? 3 : width >= 680 ? 2 : 1;
        if (cols == _columns) return;
        _columns = cols;
        var itemWidth = cols switch { 2 => 320, 3 => 300, _ => 0 };
        var itemHeight = cols > 1 ? 96 : 0;
        var xaml = $@"<ItemsPanelTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
            <ItemsWrapGrid Orientation=""Horizontal"" MaximumRowsOrColumns=""{cols}"" ItemWidth=""{itemWidth}"" ItemHeight=""{itemHeight}"" />
        </ItemsPanelTemplate>";
        try
        {
            ModList.ItemsPanel = (ItemsPanelTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(xaml);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("ModsPage ItemsPanel switch failed: " + ex.Message);
        }
    }
}
