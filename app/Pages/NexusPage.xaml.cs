using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using DefiladeModManager.Controls;
using DefiladeModManager.Models;
using DefiladeModManager.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DefiladeModManager.Pages;

public sealed partial class NexusPage : Page
{
    private readonly MainWindow _host;
    private readonly AppState _state;
    private readonly ObservableCollection<NexusModCardVm> _cards = new();
    private readonly List<NexusModCardVm> _allCards = new();
    private CancellationTokenSource? _cts;
    private bool _loaded;
    private bool _initialized;
    private int _total;
    private string _grep = "";
    private bool _moreHooked;

    // 分页：GraphQL 一次只取一页，滚动到底再取下一页（不需要用户点「刷新」）
    private const int PageSize = 40;
    private int _loadedCount;
    private bool _loadingMore;
    private long _detailModId;

    // 缩略图下载限流与浏览器 UA/Referer（Nexus staticdelivery CDN 拒绝无 UA 请求）
    private static readonly SemaphoreSlim ThumbGate = new(4);
    private static readonly System.Net.Http.HttpClient ThumbHttp = CreateThumbHttp();

    private static System.Net.Http.HttpClient CreateThumbHttp()
    {
        var c = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://www.nexusmods.com/");
        return c;
    }

    public NexusPage(MainWindow host, AppState state)
    {
        _host = host;
        _state = state;
        InitializeComponent();
        ModList.ItemsSource = _cards;
        Loaded += (_, _) => { AttachScroll(); EnsureInit(); LayoutUpdated += LayoutUpdatedLowLevel; };
        Unloaded += (_, _) => { LayoutUpdated -= LayoutUpdatedLowLevel; };
        Browser.DownloadCompleted += OnBrowserDownloadCompleted;
        Browser.DownloadFailed += (_, msg) => _host.ShowNotice(msg, true);
        Browser.BrowserCloseRequested += (_, _) => CloseBrowser();
        Browser.NavigationFinished += (_, ok) => { if (!ok) _host.ShowNotice("内置浏览器页面加载失败", true); };
        Browser.PatchRequested += (_, _) => _host.NavigateTo("patch");
        // 下载落盘路径：downloads/nexus-{id}/{原始文件名}
        Browser.DownloadPathResolver = (url, originalFileName) => ResolveDownloadPath(url, originalFileName);
    }

    private ScrollViewer? _view;
    private ScrollViewer? View => _view ??= FindDescendant<ScrollViewer>(ModList);

    private void AttachScroll()
    {
        var v = View;
        if (v is null || _moreHooked) return;
        _moreHooked = true;
        v.ViewChanged += OnListViewScroll;
    }

    private void LayoutUpdatedLowLevel(object? sender, object e)
    {
        if (!_moreHooked) AttachScroll();
        CheckNearBottom();
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var deeper = FindDescendant<T>(child);
            if (deeper is not null) return deeper;
        }
        return null;
    }

    private void EnsureInit()
    {
        if (_initialized) return;
        _initialized = true;
        CheckKeyStatus();
        if (_state.NexusConfigured) _ = LoadListAsync();
    }

    private void CheckKeyStatus()
    {
        bool configured = _state.NexusConfigured;
        NeedKeyPanel.Visibility = configured ? Visibility.Collapsed : Visibility.Visible;
        RefreshButton.IsEnabled = configured;
        SortBox.IsEnabled = configured;
        SearchBox.IsEnabled = configured;
        if (!configured)
        {
            SubtitleText.Text = "需要先在「设置」中配置 Nexus API Key";
            EmptyState.Visibility = Visibility.Collapsed;
        }
        else if (!_loaded)
        {
            EmptyState.Visibility = Visibility.Visible;
            SubtitleText.Text = "从 Nexus Mods 上的 Defilade 板块浏览";
        }
    }

    private string CurrentSort()
    {
        if (SortBox.SelectedItem is ComboBoxItem item && item.Tag is string tag) return tag;
        return "downloads";
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await LoadListAsync();

    private async void SortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (_state.NexusConfigured) await LoadListAsync();
    }

    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _grep = (args.QueryText ?? "").Trim();
        if (_state.NexusConfigured) await LoadListAsync();
    }

    private void OnListViewScroll(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!e.IsIntermediate) CheckNearBottom();
    }

    private void CheckNearBottom()
    {
        if (!_state.NexusConfigured || _loadingMore) return;
        if (_cards.Count == 0 || _loadedCount >= _total) return;
        var v = View;
        if (v is null) return;
        if (v.ScrollableHeight <= 0) return;
        if (v.ScrollableHeight - v.VerticalOffset < 240)
            _ = LoadMoreAsync();
    }

    private string ScopeText => string.IsNullOrEmpty(_grep) ? "" : $"匹配「{_grep}」 ";

    private async Task LoadListAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        RefreshButton.IsEnabled = false;
        RefreshButtonText.Text = "加载中…";
        LoadingRing.IsActive = true;
        EmptyState.Visibility = Visibility.Collapsed;
        try
        {
            var (total, rows) = await _state.NexusSearchModsAsync(
                string.IsNullOrEmpty(_grep) ? null : _grep, CurrentSort(), 0, PageSize, ct);
            _total = total;
            _view = null;
            _moreHooked = false;
            _allCards.Clear();
            _cards.Clear();
            foreach (var r in rows)
            {
                var vm = new NexusModCardVm(r, DispatcherQueue, _state.NexusCacheDir);
                _allCards.Add(vm);
                _cards.Add(vm);
            }
            _loadedCount = rows.Count;
            _loaded = true;
            RefreshInstalledBadges();
            TryAutoLinkFromCatalog(rows);
            StartThumbnailLoads(rows);

            long totalDownloads = rows.Sum(r => r.Downloads);
            SubtitleText.Text = $"{ScopeText}{total} 个 Mod · 已加载 {_loadedCount} · 已加载项的下载 {totalDownloads:N0}";
            if (rows.Count == 0)
            {
                EmptyState.Visibility = Visibility.Visible;
                EmptyStateHint.Text = string.IsNullOrEmpty(_grep) ? "Nexus 板块暂时没有返回 Mod" : $"没有名称包含「{_grep}」的 Mod";
            }
            else
            {
                EmptyStateHint.Text = "点击右上角「刷新列表」";
            }
        }
        catch (OperationCanceledException)
        {
            // 被新的请求取消，忽略
        }
        catch (Exception ex)
        {
            _host.ShowNotice("加载 Nexus 列表失败：" + ex.Message, true);
            EmptyState.Visibility = Visibility.Visible;
        }
        finally
        {
            LoadingRing.IsActive = false;
            RefreshButton.IsEnabled = _state.NexusConfigured;
            RefreshButtonText.Text = "刷新列表";
            UpdateMorePanel();
        }
    }

    private async void StartThumbnailLoads(List<NexusModListItem> rows)
    {
        var cts = _cts ?? new CancellationTokenSource();
        var ct = cts.Token;
        var tasks = _allCards
            .Where(vm => !string.IsNullOrWhiteSpace(vm.PictureUrl))
            .Select(vm => vm.EnsureThumbnailAsync(ThumbHttp, ThumbGate, ct))
            .ToList();
        try { await Task.WhenAll(tasks); }
        catch { /* 单张缩略图失败不影响列表 */ }
    }

    private async Task LoadMoreAsync()
    {
        if (_loadingMore || _loadedCount >= _total) return;
        _loadingMore = true;
        try
        {
            var ct = _cts?.Token ?? CancellationToken.None;
            var (total, rows) = await _state.NexusSearchModsAsync(
                string.IsNullOrEmpty(_grep) ? null : _grep, CurrentSort(), _cards.Count, PageSize, ct);
            _total = total;
            var added = new List<NexusModCardVm>();
            foreach (var r in rows)
            {
                var vm = new NexusModCardVm(r, DispatcherQueue, _state.NexusCacheDir);
                _allCards.Add(vm);
                _cards.Add(vm);
                added.Add(vm);
            }
            _loadedCount = _cards.Count;
            RefreshInstalledBadges();
            TryAutoLinkFromCatalog(rows);
            _ = LoadThumbsForAsync(added);
            SubtitleText.Text = $"{ScopeText}{total} 个 Mod · 已加载 {_loadedCount}";
        }
        catch (OperationCanceledException) { /* ignore */ }
        catch (Exception ex)
        {
            _host.ShowNotice("加载更多失败：" + ex.Message, true);
        }
        finally
        {
            _loadingMore = false;
            UpdateMorePanel();
        }
    }

    private async Task LoadThumbsForAsync(List<NexusModCardVm> cards)
    {
        var ct = _cts?.Token ?? CancellationToken.None;
        try
        {
            await Task.WhenAll(cards
                .Where(vm => !string.IsNullOrWhiteSpace(vm.PictureUrl))
                .Select(vm => vm.EnsureThumbnailAsync(ThumbHttp, ThumbGate, ct)));
        }
        catch { /* ignore */ }
    }

    /// <summary>刷新列表中各 Mod 的「已安装 / 可更新」徽标。</summary>
    public void RefreshInstalledBadges()
    {
        Dictionary<long, ModRow> localById = new();
        try
        {
            foreach (var m in _state.ListMods())
            {
                if (m.NexusModId is long id && id > 0)
                    localById[id] = m;
            }
        }
        catch { /* ignore */ }

        foreach (var vm in _allCards)
        {
            if (localById.TryGetValue(vm.ModId, out var local))
            {
                vm.SetLocalState(installed: true, hasUpdate: PrereqService.IsNewer(vm.Version, local.Version));
            }
            else
            {
                vm.SetLocalState(installed: false, hasUpdate: false);
            }
        }
    }

    private void UpdateMorePanel()
    {
        bool more = _loadedCount < _total && _loadedCount > 0;
        MorePanel.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
        if (more)
        {
            MoreRing.IsActive = _loadingMore;
            MoreText.Text = _loadingMore ? "加载更多…" : $"已加载 {_loadedCount} / {_total}，继续向下滚动加载更多";
        }
    }

    private void ModList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not NexusModCardVm vm) return;
        _detailModId = vm.ModId;
        OpenBrowserForMod(vm.ModId);
    }

    private void GoSettings_Click(object sender, RoutedEventArgs e)
    {
        _host.NavigateTo("settings");
    }

    // -----------------------------------------------------------------------
    // 内置 Nexus 浏览器（docs/NEXUS_BROWSER.md）
    // -----------------------------------------------------------------------

    /// <summary>供外部页（如已安装 Mod 的更新徽标）直达打开指定 Mod 的内置浏览器页面。</summary>
    public void OpenMod(long modId, string? tab = null)
    {
        _detailModId = modId;
        OpenBrowserForMod(modId, tab);
    }

    /// <summary>供外部页跳转搜索指定 Mod 名称。</summary>
    public async void SearchFor(string query)
    {
        CloseBrowser();
        _grep = (query ?? "").Trim();
        SearchBox.Text = _grep;
        _initialized = true;
        CheckKeyStatus();
        if (_state.NexusConfigured) await LoadListAsync();
    }

    private void TryAutoLinkFromCatalog(List<NexusModListItem> rows)
    {
        try
        {
            var linked = _state.AutoLinkModsFromCatalog(rows);
            if (linked > 0)
            {
                RefreshInstalledBadges();
                _host.RefreshModsAfterInstall();
            }
        }
        catch { /* ignore */ }
    }

    private static string ModPageUrl(long modId, string? tab = null) =>
        tab is null
            ? $"https://www.nexusmods.com/defilade/mods/{modId}"
            : $"https://www.nexusmods.com/defilade/mods/{modId}?tab={tab}";

    private void OpenBrowserForMod(long modId, string? tab = null)
    {
        // Browser 是 Grid 层的 overlay（RowSpan=3 盖住整页），本身有确定高度，无需再切列
        Browser.Visibility = Visibility.Visible;
        Browser.Navigate(ModPageUrl(modId, tab));
    }

    private void CloseBrowser()
    {
        Browser.Visibility = Visibility.Collapsed;
    }

    private void ListItemBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not NexusModCardVm vm) return;
        OpenBrowserForMod(vm.ModId);
    }

    private string downloadsDirForMod(long modId)
    {
        var dir = Path.Combine(_state.DataDir, "downloads", $"nexus-{modId}");
        try { Directory.CreateDirectory(dir); } catch { /* ignore */ }
        return dir;
    }

    private string? ResolveDownloadPath(string url, string originalFileName)
    {
        long? id = ParseNexusModId(url) ?? (_detailModId > 0 ? _detailModId : null);
        if (id is not long mid) return null;
        var safe = string.IsNullOrWhiteSpace(originalFileName)
            ? ""
            : Path.GetFileName(originalFileName).Replace('/', '_').Replace('\\', '_').Trim();
        if (string.IsNullOrWhiteSpace(safe) || !safe.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            safe = $"nexus-{mid}.zip";
        return Path.Combine(downloadsDirForMod(mid), safe);
    }

    private static long? ParseNexusModId(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(url,
            @"/defilade/mods/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success && long.TryParse(m.Groups[1].Value, out var id) ? id : null;
    }

    private async void OnBrowserDownloadCompleted(object? sender, string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            long? modId = null;
            var parentName = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
            if (!string.IsNullOrEmpty(parentName)
                && parentName.StartsWith("nexus-", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(parentName["nexus-".Length..], out var fromDir))
            {
                modId = fromDir;
            }
            if (modId is null)
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (name.StartsWith("nexus-", StringComparison.OrdinalIgnoreCase)
                    && long.TryParse(name["nexus-".Length..], out var parsed))
                {
                    modId = parsed;
                }
            }
            if (modId is null && _detailModId > 0) modId = _detailModId;
            await InstallDownloadedZipAsync(path, modId);
        }
        catch (Exception ex)
        {
            _host.ShowNotice("安装下载的 zip 失败：" + ex.Message, true);
        }
    }

    private async Task InstallDownloadedZipAsync(string zipPath, long? modId)
    {
        try
        {
            _host.ShowNotice("正在安装：" + Path.GetFileName(zipPath));
            var result = await Task.Run(() => _state.ImportMod(zipPath, Path.GetFileName(zipPath)));
            if (modId is long id)
            {
                result.ModRow.Source = "nexus";
                result.ModRow.NexusModId = id;
                _state.Store.UpsertMod(result.ModRow);
            }
            _host.ShowNotice($"已安装 {result.ModRow.Name}（{result.Imported.DirName}）");
            CloseBrowser();
            try { _host.RefreshModsAfterInstall(); } catch { /* ignore */ }
        }
        catch (Exception ex)
        {
            _host.ShowNotice("安装失败：" + ex.Message, true);
        }
    }

    // -----------------------------------------------------------------------
    // 列表项 ViewModel：缩略图懒加载（带磁盘缓存）+ 已安装/可更新状态
    // -----------------------------------------------------------------------

    private sealed class NexusModCardVm : INotifyPropertyChanged
    {
        private readonly NexusModListItem _item;
        private readonly DispatcherQueue _dispatcher;
        private readonly string _cacheDir;
        private BitmapImage? _thumbnail;
        private bool _thumbLoaded;
        private bool _installed;
        private bool _hasLocalUpdate;

        public event PropertyChangedEventHandler? PropertyChanged;

        public NexusModCardVm(NexusModListItem item, DispatcherQueue dispatcher, string cacheDir)
        {
            _item = item;
            _dispatcher = dispatcher;
            _cacheDir = System.IO.Path.Combine(cacheDir, "thumbs");
        }

        public long ModId => _item.ModId;
        public string Name => _item.Name;
        public string Version => _item.Version;
        public string? PictureUrl => _item.PictureUrl;
        public string BadgeId => _item.BadgeId;
        public string MetaText => _item.MetaText;
        public string SummaryText => _item.SummaryText;
        public string DownloadsText => _item.DownloadsText;
        public string EndorsementsText => _item.EndorsementsText;

        public BitmapImage? Thumbnail
        {
            get => _thumbnail;
            private set { _thumbnail = value; OnPropertyChanged(); }
        }

        public Visibility InstalledVisibility => _installed ? Visibility.Visible : Visibility.Collapsed;
        public Visibility UpdateVisibility => _hasLocalUpdate ? Visibility.Visible : Visibility.Collapsed;

        public void SetLocalState(bool installed, bool hasUpdate)
        {
            if (_installed == installed && _hasLocalUpdate == hasUpdate) return;
            _installed = installed;
            _hasLocalUpdate = hasUpdate;
            OnPropertyChanged(nameof(InstalledVisibility));
            OnPropertyChanged(nameof(UpdateVisibility));
        }

        public async Task EnsureThumbnailAsync(System.Net.Http.HttpClient http, SemaphoreSlim gate, CancellationToken ct)
        {
            if (_thumbLoaded || string.IsNullOrWhiteSpace(_item.PictureUrl)) return;
            _thumbLoaded = true;
            byte[]? bytes = null;
            var url = _item.PictureUrl!;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)), 0, 8).ToLowerInvariant();
            var cacheFile = System.IO.Path.Combine(_cacheDir, hash + ".img");

            // 先尝试读本地缓存
            try
            {
                if (File.Exists(cacheFile))
                {
                    var cached = await File.ReadAllBytesAsync(cacheFile, ct);
                    if (cached.Length > 0 && await SetBitmapAsync(cached))
                        return;
                    try { File.Delete(cacheFile); } catch { /* ignore */ }
                }
            }
            catch { /* 缓存坏了走网络 */ }

            // 网络下载（限流）
            await gate.WaitAsync(ct);
            try
            {
                bytes = await http.GetByteArrayAsync(url, ct);
            }
            catch
            {
                return;
            }
            finally
            {
                gate.Release();
            }

            if (bytes is null || bytes.Length == 0) return;
            if (await SetBitmapAsync(bytes))
            {
                try
                {
                    Directory.CreateDirectory(_cacheDir);
                    await File.WriteAllBytesAsync(cacheFile, bytes, ct);
                }
                catch { /* ignore */ }
            }
        }

        /// <summary>在 UI 线程创建 BitmapImage 并 SetSourceAsync。</summary>
        private Task<bool> SetBitmapAsync(byte[] bytes)
        {
            var tcs = new TaskCompletionSource<bool>();
            _dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    var bmp = new BitmapImage();
                    using (var ms = new MemoryStream(bytes))
                    {
                        await bmp.SetSourceAsync(ms.AsRandomAccessStream());
                    }
                    Thumbnail = bmp;
                    tcs.TrySetResult(true);
                }
                catch
                {
                    tcs.TrySetResult(false);
                }
            });
            return tcs.Task;
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
