using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using DefiladeModManager.Models;
using DefiladeModManager.Services;
using DefiladeModManager.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace DefiladeModManager.Pages;

public sealed partial class NexusPage : Page
{
    private readonly MainWindow _host;
    private readonly AppState _state;
    private readonly ObservableCollection<NexusModListItem> _items = new();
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

    // 详情预览图：公开 CDN，用共享的 HttpClient 下载字节 → BitmapImage。
    // Nexus 的 staticdelivery CDN 会 403 拒绝无 UA 的请求，必须带浏览器 UA + Referer。
    private static readonly System.Net.Http.HttpClient Http = CreateImageHttp();
    private string _originalDescription = "";
    private string _originalBb = "";
    private bool _translated;
    private static System.Net.Http.HttpClient CreateImageHttp()
    {
        var c = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://www.nexusmods.com/");
        return c;
    }
    private long _detailModId;

    public NexusPage(MainWindow host, AppState state)
    {
        _host = host;
        _state = state;
        InitializeComponent();
        ModList.ItemsSource = _items;
        Loaded += (_, _) => { AttachScroll(); EnsureInit(); LayoutUpdated += LayoutUpdatedLowLevel; };
        Unloaded += (_, _) => { LayoutUpdated -= LayoutUpdatedLowLevel; };
        // 响应式布局：按内容区宽度切 分栏 / 窄屏全屏详情（docs/UI_CHARTER.md §5 断点）
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        Browser.DownloadCompleted += OnBrowserDownloadCompleted;
        Browser.BrowserCloseRequested += (_, _) => CloseBrowser();
        Browser.NavigationFinished += (_, ok) => { if (!ok) _host.ShowNotice("内置浏览器页面加载失败", true); };
        // 下载落盘路径：优先按 URL 里的 mod id 命名（nexus-{id}.zip）
        Browser.DownloadPathResolver = url => ResolveDownloadPath(url);
    }

    private ScrollViewer? _view;
    // ListView 的 ScrollViewer 在 Loaded 时可能还没进可视树（模板未展开），
    // 因此每次需要时重新查找，找到后再挂 ViewChanged；挂上之前用 LayoutUpdated 兜底。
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
        // 配置了 key 就自动拉第一页（用户不需要再点「刷新列表」）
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

    /// <summary>接近底部（最后 3 行之内）就取下一页。</summary>
    private void CheckNearBottom()
    {
        if (!_state.NexusConfigured || _loadingMore) return;
        if (_items.Count == 0 || _items.Count >= _total) return;
        var v = View;
        if (v is null) return;
        if (v.ScrollableHeight <= 0) return;
        if (v.ScrollableHeight - v.VerticalOffset < 240)
        {
            _ = LoadMoreAsync();
        }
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
            // 新的一页：重新挂钩子（ScrollViewer 可能被 ListView 模板重建过，旧引用失效）
            _view = null;
            _moreHooked = false;
            _items.Clear();
            foreach (var r in rows) _items.Add(r);
            _loadedCount = rows.Count;
            _loaded = true;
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

    private async Task LoadMoreAsync()
    {
        if (_loadingMore || _items.Count >= _total) return;
        _loadingMore = true;
        try
        {
            var ct = _cts?.Token ?? CancellationToken.None;
            var (total, rows) = await _state.NexusSearchModsAsync(
                string.IsNullOrEmpty(_grep) ? null : _grep, CurrentSort(), _items.Count, PageSize, ct);
            _total = total;
            foreach (var r in rows) _items.Add(r);
            _loadedCount = _items.Count;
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

    private async void ModList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not NexusModListItem item) return;
        await ShowDetailAsync(item.ModId);
    }

    private async Task ShowDetailAsync(long modId)
    {
        DetailPanel.Visibility = Visibility.Visible;
        ApplyResponsiveLayout(ActualWidth, forceDetailMode: true);
        UpdateListColumns(ActualWidth);
        _detailModId = modId;
        DetailName.Text = "加载中…";
        DetailId.Text = "#" + modId;
        DetailVersion.Text = "v—";
        DetailAuthor.Text = "作者 —";
        DetailCategory.Text = "分类 —";
        DetailUpdated.Text = "";
        DetailDescription.Blocks.Clear();
        _originalDescription = "";
        _originalBb = "";
        _translated = false;
        TranslateButton.Content = "翻译成中文";
        TranslateButton.IsEnabled = false;
        DetailFilesTitle.Text = "文件（0）";
        DetailFiles.ItemsSource = null;
        DetailOldFiles.ItemsSource = null;
        DetailOldFilesExpander.IsExpanded = false;
        DetailOldFilesExpander.Visibility = Visibility.Collapsed;
        DetailImage.Source = null;
        DetailImageBorder.Visibility = Visibility.Collapsed;
        DetailOpenLink.NavigateUri = new Uri($"https://www.nexusmods.com/defilade/mods/{modId}");

        try
        {
            var detail = await _state.NexusGetModAsync(modId);
            List<NexusFile> files;
            try
            {
                files = await _state.NexusGetFilesAsync(modId);
            }
            catch
            {
                files = new List<NexusFile>();
            }
            DetailName.Text = detail.Name;
            DetailId.Text = "#" + detail.ModId;
            DetailVersion.Text = "v" + (string.IsNullOrEmpty(detail.Version) ? "—" : detail.Version);
            DetailAuthor.Text = "作者 " + (string.IsNullOrEmpty(detail.Author) ? "—" : detail.Author);
            DetailCategory.Text = "分类 " + (string.IsNullOrEmpty(detail.Category) ? "—" : detail.Category);
            DetailUpdated.Text = "更新于 " + TextUtil.FmtTimestamp(detail.UpdatedTimestamp);
            // 描述是 BBCode 格式（[b] [size] [color] [list] …），渲染成富文本
            _originalBb = string.IsNullOrWhiteSpace(detail.Description) ? detail.Summary : detail.Description;
            RenderBbDescription(_originalBb);
            // 翻译只吃纯文本：把 BBCode 压平，避免把标签喂给模型
            var plain = BbCodeParser.ToPlainText(string.IsNullOrWhiteSpace(detail.Description) ? detail.Summary : detail.Description);
            _originalDescription = plain.Length > 1200 ? plain[..1200] + "…" : plain;
            TranslateButton.IsEnabled = !string.IsNullOrWhiteSpace(_originalDescription)
                                        && TranslateService.Configured;
            DetailFilesTitle.Text = $"文件（{files.Count}）";
            // 安装按钮：仅当内置浏览器已把 zip 下载到 downloads/ 时可用
            var zipReady = File.Exists(zipPathForMod(modId));
            DetailInstallButton.Visibility = Visibility.Visible;
            DetailInstallButton.IsEnabled = zipReady;
            DetailInstallButtonText.Text = zipReady ? "从已下载的 zip 安装" : "从 zip 安装此 Mod…（先下载）";
            ToolTipService.SetToolTip(DetailInstallButton, zipReady
                ? zipPathForMod(modId)
                : "先用「用内置浏览器打开」在 Nexus 页面点 Manual download，zip 会被接管并自动安装");
            // 旧文件（categoryId=4，OLD）默认折叠进 Expander，其余正常列出
            var oldFiles = files.Where(f => f.CategoryId == 4).ToList();
            var currentFiles = files.Where(f => f.CategoryId != 4).ToList();
            DetailFiles.ItemsSource = currentFiles;
            DetailOldFilesExpander.Visibility = oldFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DetailOldFilesHeader.Text = $"旧文件（{oldFiles.Count}）";
            DetailOldFiles.ItemsSource = oldFiles;
            DetailOldFilesExpander.IsExpanded = false;

            // 预览图：公开 CDN 图片，异步下载到内存流；失败就保持隐藏
            if (!string.IsNullOrWhiteSpace(detail.PictureUrl))
            {
                try
                {
                    var bytes = await Http.GetByteArrayAsync(detail.PictureUrl);
                    if (bytes.Length > 0)
                    {
                        var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                        using (var ms = new MemoryStream(bytes))
                        {
                            // 用 SetSourceAsync 才能从一个已完成下载的流加载（避免 UriSource 的 401/跨域问题）
                            await bmp.SetSourceAsync(ms.AsRandomAccessStream());
                        }
                        // 用户可能已经点了别的 mod：只有当前选中的仍是这个才显示
                        if (_detailModId == modId)
                        {
                            DetailImage.Source = bmp;
                            DetailImageBorder.Visibility = Visibility.Visible;
                        }
                    }
                }
                catch { /* 图片加载失败不影响其余信息 */ }
            }
        }
        catch (Exception ex)
        {
            DetailName.Text = "加载失败";
            RenderPlainDescription(ex.Message);
            TranslateButton.IsEnabled = false;
            DetailInstallButton.Visibility = Visibility.Collapsed;
        }
    }

    private async void TranslateButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_originalDescription)) return;
        if (_translated)
        {
            // 再次点击：切回原文（BBCode 富文本）
            RenderBbDescription(_originalBb);
            _translated = false;
            TranslateButton.Content = "翻译成中文";
            return;
        }
        TranslateButton.IsEnabled = false;
        TranslateButton.Content = "翻译中…";
        try
        {
            var translated = await TranslateService.TranslateAsync(_originalDescription);
            if (!string.IsNullOrWhiteSpace(translated))
            {
                RenderPlainDescription(translated);
                _translated = true;
                TranslateButton.Content = "查看原文";
            }
            else
            {
                TranslateButton.Content = "翻译成中文";
                _host.ShowNotice("翻译返回为空", true);
            }
        }
        catch (Exception ex)
        {
            TranslateButton.Content = "翻译成中文";
            _host.ShowNotice(ex.Message, true);
        }
        finally
        {
            TranslateButton.IsEnabled = !string.IsNullOrWhiteSpace(_originalDescription) && TranslateService.Configured;
        }
    }

    private void GoSettings_Click(object sender, RoutedEventArgs e)
    {
        _host.NavigateTo("settings");
    }

    /// <summary>把纯文本（译文 / 错误信息）渲染进同一 RichTextBlock（按换行分段）。</summary>
    private void RenderPlainDescription(string? text)
    {
        DetailDescription.Blocks.Clear();
        var t = (text ?? "").Replace("\r", "");
        foreach (var line in t.Split('\n'))
        {
            var p = new Paragraph { Margin = new Thickness(0, 1, 0, 6) };
            p.Inlines.Add(new Run { Text = line });
            DetailDescription.Blocks.Add(p);
        }
        if (DetailDescription.Blocks.Count == 0)
            DetailDescription.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
    }

    /// <summary>
    /// 把 Nexus 的 BBCode 描述渲染进 RichTextBlock（[b]/[i]/[u]/[size]/[color]/[url]/[quote]/
    /// [code]/[list]/[*]/[img]/[line]/[center]）。
    /// </summary>
    private void RenderBbDescription(string? bbcode)
    {
        DetailDescription.Blocks.Clear();
        foreach (var block in BbCodeParser.Parse(bbcode))
        {
            var para = new Paragraph
            {
                TextAlignment = block.Centered ? TextAlignment.Center : TextAlignment.Left,
                Margin = new Thickness(block.IsQuote ? 12 : 0, 1, 0, 6),
            };
            if (block.IsListItem)
            {
                var first = new Run { Text = "• " };
                para.Inlines.Add(first);
            }
            foreach (var span in block.Spans)
            {
                var run = new Run { Text = span.Text };
                if (span.Style.HasFlag(BbStyle.Bold)) run.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                if (span.Style.HasFlag(BbStyle.Italic)) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
                if (span.Style.HasFlag(BbStyle.Underline)) run.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
                if (span.Style.HasFlag(BbStyle.Strike)) run.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
                if (span.Style.HasFlag(BbStyle.Code))
                {
                    run.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas, Courier New");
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
                    // Nexus 的 [size=n] 大致 1..7：12.5 为基准，向下向上偏移
                    run.FontSize = 12.5 + (span.Size - 3) * 1.8;
                    if (run.FontSize < 9) run.FontSize = 9;
                    if (run.FontSize > 22) run.FontSize = 22;
                }
                para.Inlines.Add(run);
            }
            DetailDescription.Blocks.Add(para);
        }
        // 空描述时兜一个空段落，避免 RichTextBlock 塌陷
        if (DetailDescription.Blocks.Count == 0)
            DetailDescription.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
    }

    // -----------------------------------------------------------------------
    // 响应式布局（docs/UI_CHARTER.md §5）
    //   wide/medium：左列表 + 右详情（380）；compact（<640）：详情全屏覆盖列表
    // -----------------------------------------------------------------------

    private const double CompactWidth = 640;
    private const double WideWidth = 1008;
    private const double DetailWidth = 380;
    private bool _isCompact;
    private bool _isWide;
    private int _columns = 1;

    /// <summary>窄屏：详情占满整行（列表被盖住），并显示返回按钮。</summary>
    private void ApplyResponsiveLayout(double width, bool forceDetailMode = false)
    {
        if (width <= 0) return;
        var compact = width < CompactWidth;
        var wide = width >= WideWidth;
        if (compact == _isCompact && wide == _isWide && !forceDetailMode) return;
        _isCompact = compact;
        _isWide = wide;
        if (compact)
        {
            ListCol.Width = new GridLength(1, GridUnitType.Star);
            DetailCol.Width = new GridLength(0);
            Grid.SetColumnSpan(DetailPanel, 2);
            if (DetailPanel.Visibility == Visibility.Visible)
                ModList.Visibility = Visibility.Collapsed;
            DetailBackButton.Visibility = Visibility.Visible;
        }
        else
        {
            ListCol.Width = new GridLength(1, GridUnitType.Star);
            DetailCol.Width = new GridLength(DetailWidth);
            Grid.SetColumnSpan(DetailPanel, 1);
            ModList.Visibility = Visibility.Visible;
            DetailBackButton.Visibility = Visibility.Collapsed;
        }
        UpdateListColumns(width);
    }

    /// <summary>列表响应式多列（docs/UI_CHARTER.md §5）：宽屏按可用宽度 2~4 列。</summary>
    private void UpdateListColumns(double width)
    {
        int cols;
        // 详情面板打开时 → 列表只剩一栏；关着才按宽度铺多列
        var detailOpen = DetailPanel.Visibility == Visibility.Visible;
        if (_isCompact || !_isWide || detailOpen) cols = 1;
        else
        {
            var listWidth = width - 48; // 只有列表在，整行可用
            cols = listWidth >= 1500 ? 3 : 2;
        }
        if (cols == _columns) return;
        _columns = cols;
        UpdateColumnsPanel();
    }

    /// <summary>ItemsWrapGrid 的列数只在模板重应用时生效：用 XamlReader 重建 ItemsPanel 强制刷新。</summary>
    private void UpdateColumnsPanel()
    {
        var itemWidth = _columns switch { 2 => 320, 3 => 300, _ => 0 };
        var itemHeight = _columns > 1 ? 96 : 0;
        var xaml = $@"<ItemsPanelTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
            <ItemsWrapGrid Orientation=""Horizontal"" MaximumRowsOrColumns=""{_columns}"" ItemWidth=""{itemWidth}"" ItemHeight=""{itemHeight}"" />
        </ItemsPanelTemplate>";
        try
        {
            ModList.ItemsPanel = (ItemsPanelTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(xaml);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("ItemsPanel switch failed: " + ex.Message);
        }
    }

    private void DetailBack_Click(object sender, RoutedEventArgs e)
    {
        DetailPanel.Visibility = Visibility.Collapsed;
        if (_isCompact) ModList.Visibility = Visibility.Visible;
        UpdateListColumns(ActualWidth);
    }

    // -----------------------------------------------------------------------
    // 内置 Nexus 浏览器（docs/NEXUS_BROWSER.md）
    //   浏览页提供目录 → 详情/列表可「用内置浏览器打开」→ Nexus 网页在自己的 WebView2 里跑
    //   → 点 Manual download 时 DownloadCompleted 接管 zip → 安装（ImportMod）
    // -----------------------------------------------------------------------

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
        // 关闭后恢复列表/详情的显示状态（窄屏时重新同步一次，避免脏状态）
        ApplyResponsiveLayout(ActualWidth, forceDetailMode: true);
    }

    private void ListItemBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not NexusModListItem item) return;
        OpenBrowserForMod(item.ModId);
    }

    private void DetailOpenInBrowserButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detailModId <= 0) return;
        OpenBrowserForMod(_detailModId);
    }

    private void DetailInstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detailModId <= 0) return;
        var zip = zipPathForMod(_detailModId);
        if (!File.Exists(zip))
        {
            _host.ShowNotice("还没有这个 Mod 的 zip：请先用内置浏览器下载（点「用内置浏览器打开」→ Manual download）。", true);
            return;
        }
        _ = InstallDownloadedZipAsync(zip, _detailModId);
    }

    /// <summary>下载的 zip 暂存位置：数据目录下的 downloads/。</summary>
    private string zipPathForMod(long modId)
    {
        var dir = Path.Combine(_state.DataDir, "downloads");
        try { Directory.CreateDirectory(dir); } catch { /* ignore */ }
        return Path.Combine(dir, $"nexus-{modId}.zip");
    }

    /// <summary>为 WebView2 发起的下载指定落盘路径（nexus-{modId}.zip），返回 null 表示按文件名自动。</summary>
    private string? ResolveDownloadPath(string url)
    {
        long? id = ParseNexusModId(url) ?? (_detailModId > 0 ? _detailModId : null);
        return id is long mid ? zipPathForMod(mid) : null;
    }

    /// <summary>从 Nexus 页面地址解析 mod id（/defilade/mods/123?...）。</summary>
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
            // 文件名能解析出 mod id 就用它（nexus-123.zip），否则按当前详情页的 mod 记账
            var name = Path.GetFileNameWithoutExtension(path);
            long? modId = null;
            if (name.StartsWith("nexus-", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(name["nexus-".Length..], out var parsed)) modId = parsed;
            if (modId is null && _detailModId > 0) modId = _detailModId;
            await InstallDownloadedZipAsync(path, modId);
        }
        catch (Exception ex)
        {
            _host.ShowNotice("安装下载的 zip 失败：" + ex.Message, true);
        }
    }

    /// <summary>把下载得到的 zip 安装成 Mod；modId 已知时把 source 记为 nexus。</summary>
    private async Task InstallDownloadedZipAsync(string zipPath, long? modId)
    {
        try
        {
            _host.ShowNotice("正在安装：" + Path.GetFileName(zipPath));
            var result = await Task.Run(() => _state.ImportMod(zipPath));
            if (modId is long id)
            {
                result.ModRow.Source = "nexus";
                result.ModRow.NexusModId = id;
                _state.Store.UpsertMod(result.ModRow);
            }
            _host.ShowNotice($"已安装 {result.ModRow.Name}（{result.Imported.DirName}）");
            // 关闭浏览器回到列表；若已安装了 Mod 页实例则刷新它（未创建过就无需刷新，进入时会自动扫描）
            CloseBrowser();
            try { _host.RefreshModsAfterInstall(); } catch { /* ignore */ }
        }
        catch (Exception ex)
        {
            _host.ShowNotice("安装失败：" + ex.Message, true);
        }
    }
}
