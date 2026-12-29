using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using DefiladeModManager.Models;
using DefiladeModManager.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace DefiladeModManager.Pages;

public sealed partial class ModsPage : Page
{
    private readonly MainWindow _host;
    private readonly AppState _state;
    private readonly ObservableCollection<ModRow> _mods = new();
    private List<ModRow> _allMods = new();
    private int _suspendToggle;
    private int _suspendGroup;
    private List<ModGroup> _groups = new();
    private string? _activeGroupId;
    private bool _importingDrop;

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
        };
    }

    public async Task ReloadAsync(bool detectGame = false)
    {
        try
        {
            DetectedGame? g = _game;
            if (detectGame)
                g = await Task.Run(() => _state.DetectGame());
            if (g is null)
                g = TryKnownGame();
            ApplyGame(g);
            ReplaceMods(_state.ListMods());
            RefreshGroups();
        }
        catch (Exception ex)
        {
            _host.ShowNotice("刷新失败：" + ex.Message, true);
        }
    }

    private void ReplaceMods(IEnumerable<ModRow> rows)
    {
        _allMods = rows.ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = FilterBox?.Text?.Trim() ?? "";
        int status = StatusFilterBox?.SelectedIndex ?? 0;

        IEnumerable<ModRow> filtered = _allMods;
        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(m =>
                m.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || m.DirName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (m.Author?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || m.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        filtered = status switch
        {
            1 => filtered.Where(m => m.Enabled),
            2 => filtered.Where(m => !m.Enabled),
            3 => filtered.Where(m => m.HasUpdate),
            _ => filtered,
        };

        var result = filtered.ToList();
        _suspendToggle = 1;
        try
        {
            _mods.Clear();
            foreach (var r in result) _mods.Add(r);
        }
        finally
        {
            DispatcherQueue.TryEnqueue(() => _suspendToggle = 0);
        }
        UpdateEmptyState();
        UpdateSubtitle();
    }

    private void FilterBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            ApplyFilter();
    }

    private void StatusFilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyFilter();
    }

    private void UpdateSubtitle()
    {
        if (_game is null)
        {
            SubtitleText.Text = "尚未检测到 Defilade，请指定游戏目录";
            return;
        }
        int enabled = _allMods.Count(m => m.Enabled);
        int total = _allMods.Count;
        var filterSuffix = _mods.Count != total ? $" · 筛选显示 {_mods.Count}" : "";
        SubtitleText.Text = $"已启用 {enabled} / 共 {total} 个 Mod{filterSuffix} · {_game.InstallDir}";
    }

    // -----------------------------------------------------------------------
    // 过滤 / 批量启停 / 拖拽导入
    // -----------------------------------------------------------------------

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "松开以导入 Mod 压缩包 (.zip)";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsGlyphVisible = true;
            e.DragUIOverride.IsContentVisible = false;
        }
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        if (_importingDrop) return;
        if (_game is null)
        {
            _host.ShowNotice("请先检测或指定 Defilade 游戏目录，再拖入压缩包导入", true);
            return;
        }
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var zips = items.OfType<StorageFile>()
                .Where(f => f.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (zips.Count == 0)
            {
                _host.ShowNotice("未发现 .zip 压缩包，请拖入 Defilade Mod 压缩包", true);
                return;
            }

            _importingDrop = true;
            _host.ShowNotice(zips.Count == 1 ? $"正在导入 {zips[0].Name} …" : $"正在导入 {zips.Count} 个压缩包…");
            var ok = 0;
            var errors = new List<string>();
            foreach (var file in zips)
            {
                try
                {
                    var path = file.Path;
                    var name = file.Name;
                    var res = await Task.Run(() => _state.ImportMod(path, name));
                    ok++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{file.Name}: {ex.Message}");
                }
            }
            ReplaceMods(_state.ListMods());
            RefreshGroups();
            if (errors.Count == 0)
                _host.ShowNotice(ok == 1 ? $"已导入「{zips[0].Name}」" : $"已成功导入 {ok} 个 Mod");
            else if (ok > 0)
                _host.ShowNotice($"已导入 {ok} 个，{errors.Count} 个失败：{errors[0]}", true);
            else
                _host.ShowNotice("导入失败：" + errors[0], true);
        }
        catch (Exception ex)
        {
            _host.ShowNotice("拖拽导入失败：" + ex.Message, true);
        }
        finally
        {
            _importingDrop = false;
        }
    }

    private async void EnableAllMods_Click(object sender, RoutedEventArgs e) => await SetAllModsEnabledAsync(true);
    private async void DisableAllMods_Click(object sender, RoutedEventArgs e) => await SetAllModsEnabledAsync(false);

    private async Task SetAllModsEnabledAsync(bool enabled)
    {
        if (_allMods.Count == 0) return;
        try
        {
            await Task.Run(() =>
            {
                var mods = _state.ListMods();
                var sync = new List<(string SeModId, bool Enabled)>();
                foreach (var m in mods)
                {
                    _state.Store.SetModEnabled(m.Id, enabled);
                    sync.Add((GameService.GetSeModId(m), enabled));
                }
                if (sync.Count > 0) GameService.SetSeModsEnabled(sync);
            });
            ReplaceMods(_state.ListMods());
            RefreshGroups();
            _host.ShowNotice(enabled ? $"已启用全部 {_allMods.Count} 个 Mod" : $"已停用全部 {_allMods.Count} 个 Mod");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("批量切换失败：" + ex.Message, true);
        }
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

        bool hasMods = _allMods.Count > 0;
        SaveGroupButton.IsEnabled = hasMods;
        UpdateGroupButton.IsEnabled = hasMods && GroupBox.SelectedIndex >= 0;
        RenameGroupButton.IsEnabled = GroupBox.SelectedIndex >= 0;
        DeleteGroupButton.IsEnabled = GroupBox.SelectedIndex >= 0;
    }

    private string? SelectedGroupId =>
        GroupBox.SelectedItem is ComboBoxItem { Tag: string id } ? id : null;

    private void GroupBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspendGroup > 0) return;
        var id = SelectedGroupId;
        UpdateGroupButton.IsEnabled = !string.IsNullOrEmpty(id) && _allMods.Count > 0;
        RenameGroupButton.IsEnabled = !string.IsNullOrEmpty(id);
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
        ReplaceMods(_state.ListMods());
    }

    private async void SaveGroupButton_Click(object sender, RoutedEventArgs e)
    {
        if (_allMods.Count == 0)
        {
            _host.ShowNotice("当前没有 Mod，先检测游戏并扫描 mods 目录", true);
            return;
        }

        var name = await PromptGroupNameAsync("新增配组", "把当前所有 Mod 的启用状态保存为一个新配组", $"配组 {_groups.Count + 1}");
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            var g = _state.CreateGroupFromCurrent(name);
            _state.SetUserSetting("active_group", g.Id);
            _host.ShowNotice($"已新增配组「{g.Name}」（{g.Items.Count} 个 Mod）");
            RefreshGroups();
        }
        catch (Exception ex)
        {
            _host.ShowNotice("保存配组失败：" + ex.Message, true);
        }
    }

    private async void RenameGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var id = SelectedGroupId;
        if (string.IsNullOrEmpty(id)) return;
        var g = _groups.FirstOrDefault(x => x.Id == id);
        if (g is null) return;
        var name = await PromptGroupNameAsync("重命名配组", "输入新的配组名称", g.Name);
        if (string.IsNullOrWhiteSpace(name) || name == g.Name) return;
        try
        {
            _state.RenameGroup(id, name);
            _host.ShowNotice($"已重命名配组为「{name}」");
            RefreshGroups();
        }
        catch (Exception ex)
        {
            _host.ShowNotice("重命名配组失败：" + ex.Message, true);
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

    // -----------------------------------------------------------------------
    // 游戏检测 / 启动 / 目录
    // -----------------------------------------------------------------------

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
            ManualPanel.Visibility = Visibility.Visible;
            ImportButton.IsEnabled = false;
            LaunchButton.Visibility = Visibility.Collapsed;
            DetectButton.Visibility = Visibility.Visible;
            SubtitleText.Text = "尚未检测到 Defilade，请在下方指定游戏目录";
            _host.UpdateGameStatus(null);
            return;
        }
        ManualPanel.Visibility = Visibility.Collapsed;
        ImportButton.IsEnabled = true;
        LaunchButton.Visibility = Visibility.Visible;
        DetectButton.Visibility = Visibility.Collapsed;
        _host.UpdateGameStatus(g);
        UpdateSubtitle();
    }

    private void UpdateEmptyState()
    {
        bool empty = _mods.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ModList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty)
        {
            if (_allMods.Count > 0)
            {
                EmptyStateTitle.Text = "没有匹配筛选条件的 Mod";
                EmptyStateHint.Text = "尝试清空上方搜索框或切换状态筛选";
            }
            else
            {
                EmptyStateTitle.Text = "暂无 Mod";
                EmptyStateHint.Text = "把 .zip 压缩包拖入窗口，或点击右上角「导入 Mod」按钮";
            }
        }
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
                ReplaceMods(rows);
                ApplyGame(g);
                RefreshGroups();
                _host.RefreshPrereqStatus();
                _host.RefreshPatchStatus();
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
                ReplaceMods(rows);
                ApplyGame(g);
                RefreshGroups();
                _host.RefreshPrereqStatus();
                _host.RefreshPatchStatus();
                _host.ShowNotice($"已检测：{g.InstallDir}（{rows.Count} 个 Mod）");
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice("检测失败：" + ex.Message, true);
        }
    }

    private void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_game is null) return;
        try
        {
            if (GameService.IsGameRunning())
            {
                _host.ShowNotice("Defilade 已经在运行中", true);
                return;
            }
            GameService.LaunchGame(_game.InstallDir);
            _host.ShowNotice("已启动 Defilade");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("启动游戏失败：" + ex.Message, true);
        }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false;
        ScanButtonText.Text = "扫描中…";
        try
        {
            var rows = await Task.Run(() => _state.ScanMods());
            ReplaceMods(rows);
            if (_game is not null)
            {
                var g = GameService.Inspect(_game.InstallDir);
                ApplyGame(g);
            }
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

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_state.NexusConfigured)
        {
            _host.ShowNotice("未配置 Nexus API Key，无法检查更新。请先到「设置」填写 API Key。", true);
            return;
        }
        CheckUpdatesButton.IsEnabled = false;
        CheckUpdatesButtonText.Text = "检查中…";
        try
        {
            var (newlyLinked, checkedCount, updatableCount) = await _state.CheckModsUpdatesAsync();
            ReplaceMods(_state.ListMods());
            RefreshGroups();
            _host.UpdateModsBadge(updatableCount);
            _host.RefreshModsAfterInstall();
            var parts = new List<string>();
            if (newlyLinked > 0) parts.Add($"新关联 {newlyLinked} 个");
            if (checkedCount == 0 && newlyLinked == 0)
                parts.Add("当前没有可以自动匹配的 Nexus Mod，可点行尾菜单手动关联 ID");
            else if (updatableCount > 0)
                parts.Add($"检查 {checkedCount} 个，发现 {updatableCount} 个可更新");
            else
                parts.Add($"检查 {checkedCount} 个，全部为最新版本");
            _host.ShowNotice(string.Join("；", parts));
        }
        catch (Exception ex)
        {
            _host.ShowNotice("检查更新失败：" + ex.Message, true);
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
            CheckUpdatesButtonText.Text = "检查更新";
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

    private void OpenGameRootButton_Click(object sender, RoutedEventArgs e)
    {
        var dir = _game?.InstallDir ?? _state.GameDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            _host.ShowNotice("尚未检测到游戏目录", true);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _host.ShowNotice("打开游戏根目录失败：" + ex.Message, true);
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
            var name = file.Name;
            _host.ShowNotice("正在导入 " + name + " …");
            var result = await Task.Run(() => _state.ImportMod(path, name));
            ReplaceMods(_state.ListMods());
            RefreshGroups();
            _host.ShowNotice($"已导入「{result.ModRow.Name}」（{result.Imported.FileCount} 个文件，{TextUtil.FmtBytes(result.Imported.TotalBytes)}）");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("导入失败：" + ex.Message, true);
        }
    }

    // -----------------------------------------------------------------------
    // 单 Mod 操作：启停开关 / 更新徽标 / 更多菜单
    // -----------------------------------------------------------------------

    private void ModToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suspendToggle > 0) return;
        if (sender is not ToggleSwitch ts) return;
        var row = (ts.DataContext as ModRow) ?? (ts.Tag as ModRow);
        if (row is null) return;
        if (ts.IsOn == row.Enabled) return;
        var target = ts.IsOn;
        try
        {
            _state.SetModEnabled(row.Id, target);
            row.Enabled = target;
            UpdateSubtitle();
            RefreshGroups();
        }
        catch (Exception ex)
        {
            _suspendToggle = 1;
            try { ts.IsOn = row.Enabled; }
            finally { DispatcherQueue.TryEnqueue(() => _suspendToggle = 0); }
            _host.ShowNotice("切换启用状态失败：" + ex.Message, true);
        }
    }

    private void ModUpdateBadge_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ModRow row) return;
        if (!row.HasNexusId)
        {
            _host.ShowNotice("该 Mod 未关联 Nexus ID，无法自动打开更新页", true);
            return;
        }
        _host.OpenNexusModInBrowser(row.NexusModId!.Value, "files");
    }

    private async void ModMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ModRow row) return;
        var flyout = new MenuFlyout();

        var detailsItem = new MenuFlyoutItem { Text = "查看 Mod 详情" };
        detailsItem.Icon = new FontIcon { Glyph = "\uE946" };
        detailsItem.Click += async (_, _) => await ShowModDetailsAsync(row);
        flyout.Items.Add(detailsItem);

        var folderItem = new MenuFlyoutItem { Text = "打开所在目录" };
        folderItem.Icon = new FontIcon { Glyph = "\uE838" };
        folderItem.Click += (_, _) => OpenModFolder(row);
        flyout.Items.Add(folderItem);

        if (row.HasNexusId)
        {
            var nexusItem = new MenuFlyoutItem { Text = "在内置浏览器查看 Nexus 页面" };
            nexusItem.Icon = new FontIcon { Glyph = "\uE774" };
            nexusItem.Click += (_, _) => _host.OpenNexusModInBrowser(row.NexusModId!.Value);
            flyout.Items.Add(nexusItem);
        }

        var linkItem = new MenuFlyoutItem { Text = row.HasNexusId ? "修改 Nexus 关联…" : "关联 Nexus Mod…" };
        linkItem.Icon = new FontIcon { Glyph = "\uE71B" };
        linkItem.Click += async (_, _) => await EditNexusLinkAsync(row);
        flyout.Items.Add(linkItem);

        if (!row.HasNexusId)
        {
            var searchItem = new MenuFlyoutItem { Text = "在 Nexus 搜索此 Mod" };
            searchItem.Icon = new FontIcon { Glyph = "\uE721" };
            searchItem.Click += (_, _) => _host.OpenNexusSearch(row.Name);
            flyout.Items.Add(searchItem);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var deleteItem = new MenuFlyoutItem { Text = "卸载 Mod" };
        deleteItem.Icon = new FontIcon { Glyph = "\uE74D" };
        deleteItem.Click += async (_, _) => await ConfirmAndUninstallModAsync(row);
        flyout.Items.Add(deleteItem);

        flyout.ShowAt(btn);
    }

    private async Task EditNexusLinkAsync(ModRow row)
    {
        var box = new TextBox
        {
            Header = "Nexus Mod ID 或链接",
            Text = row.NexusModId?.ToString() ?? "",
            PlaceholderText = "例如 57 或 https://www.nexusmods.com/defilade/mods/57（留空解除关联）",
        };
        var errText = new TextBlock
        {
            Style = Application.Current.Resources["MutedTextStyle"] as Style,
            Visibility = Visibility.Collapsed,
            Text = "格式无效：请输入纯数字 ID 或包含 /defilade/mods/<数字> 的 Nexus 链接",
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"关联 Nexus：{row.Name}",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    box,
                    errText,
                    new TextBlock
                    {
                        Style = Application.Current.Resources["MutedTextStyle"] as Style,
                        Text = "关联后即可在「检查更新」及启动时自动检测新版本，并从更新徽标直达 Nexus 页面。",
                    },
                },
            },
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var parsed = ParseNexusIdInput(box.Text);
            if (parsed.Invalid)
            {
                errText.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var result = ParseNexusIdInput(box.Text);
        if (result.Invalid) return;
        try
        {
            _state.LinkModToNexus(row.Id, result.Id);
            _host.ShowNotice(result.Id is long id ? $"已关联「{row.Name}」到 Nexus #{id}" : $"已解除「{row.Name}」的 Nexus 关联");
            if (result.Id is > 0 && _state.NexusConfigured)
            {
                var (_, _, updatable) = await _state.CheckModsUpdatesAsync();
                _host.UpdateModsBadge(updatable);
            }
            ReplaceMods(_state.ListMods());
            RefreshGroups();
            _host.RefreshModsAfterInstall();
        }
        catch (Exception ex)
        {
            _host.ShowNotice("更新关联失败：" + ex.Message, true);
        }
    }

    private static (long? Id, bool Invalid) ParseNexusIdInput(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return (null, false);
        if (long.TryParse(t.TrimStart('#'), out var pure) && pure > 0)
            return (pure, false);
        var m = System.Text.RegularExpressions.Regex.Match(t,
            @"/defilade/mods/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var fromUrl) && fromUrl > 0)
            return (fromUrl, false);
        return (null, true);
    }

    private async Task ShowModDetailsAsync(ModRow row)
    {
        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        panel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(row.VersionText) ? row.Name : $"{row.Name}  {row.VersionText}",
            Style = Application.Current.Resources["SectionTitleStyle"] as Style,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = row.Subtitle,
            Style = Application.Current.Resources["MutedTextStyle"] as Style,
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"状态：{(row.Enabled ? "已启用" : "已停用")} · 来源：{(row.Source == "nexus" ? $"Nexus Mod #{row.NexusModId ?? 0}" : "本地导入")}",
            Style = Application.Current.Resources["MutedTextStyle"] as Style,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "目录路径",
            Style = Application.Current.Resources["MutedTextStyle"] as Style,
        });
        panel.Children.Add(new TextBlock
        {
            Text = row.Path,
            Style = Application.Current.Resources["MonoTextStyle"] as Style,
        });
        var desc = row.Description;
        if (!string.IsNullOrWhiteSpace(desc))
        {
            panel.Children.Add(new TextBlock
            {
                Text = "简介",
                Style = Application.Current.Resources["MutedTextStyle"] as Style,
            });
            panel.Children.Add(new TextBlock
            {
                Text = desc,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
            });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Mod 详情",
            Content = new ScrollViewer
            {
                MaxHeight = 360,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = panel,
            },
            CloseButtonText = "关闭",
        };
        await dialog.ShowAsync();
    }

    private void OpenModFolder(ModRow row)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(row.Path) && Directory.Exists(row.Path))
                Process.Start(new ProcessStartInfo { FileName = row.Path, UseShellExecute = true });
            else
                _host.ShowNotice("Mod 目录不存在：可能已被手动删除", true);
        }
        catch (Exception ex)
        {
            _host.ShowNotice("打开 Mod 目录失败：" + ex.Message, true);
        }
    }

    private async Task ConfirmAndUninstallModAsync(ModRow row)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "卸载 Mod",
            Content = $"将从磁盘删除 Mod「{row.Name}」及整个目录：\n{row.Path}\n\n此操作不可撤销。",
            PrimaryButtonText = "卸载",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            await Task.Run(() => _state.UninstallMod(row.Id));
            ReplaceMods(_state.ListMods());
            RefreshGroups();
            _host.ShowNotice($"已卸载「{row.Name}」");
        }
        catch (Exception ex)
        {
            _host.ShowNotice("卸载失败：" + ex.Message, true);
        }
    }

    // 列表恒为单列：行宽跟随列表宽度。
}
