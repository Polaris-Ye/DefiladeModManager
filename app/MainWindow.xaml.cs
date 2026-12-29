using DefiladeModManager.Models;
using DefiladeModManager.Pages;
using DefiladeModManager.Services;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using WinRT.Interop;

namespace DefiladeModManager;

public sealed partial class MainWindow : Window
{
    // ---- Win32：让系统标题栏跟随深色/浅色（非客户区由 DWM 绘制，不受 WinUI RequestedTheme 影响）----
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;

    /// <summary>让窗口框架（标题栏、边框）与系统主题一致。</summary>
    private static void ApplyImmersiveDarkMode(IntPtr hwnd, bool dark)
    {
        try
        {
            int v = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref v, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref v, sizeof(int));
        }
        catch { /* 旧系统忽略 */ }
    }

    /// <summary>读系统「应用模式」是浅色还是深色。读不到时按浅色处理。</summary>
    private static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int i) return i != 0;
        }
        catch { /* ignore */ }
        return true;
    }

    private AppState _state = null!; // XAML 初始化完成后再取（App 提供程序集需先加载）
    private ModsPage? _modsPage;
    private NexusPage? _nexusPage;
    private SettingsPage? _settingsPage;
    private PrereqPage? _prereqPage;
    private PatchPage? _patchPage;
    private bool _navReady;
    private bool _windowConfigured;
    private IntPtr _hwnd;

    // 供各页面回调的通知
    /// <summary>最近一条通知（各页面切换后重放一次，避免通知只留在已被卸载的页面上）。</summary>
    private string? _lastNoticeMessage;
    private bool _lastNoticeIsError;
    private DateTime _lastNoticeAt;
    private DispatcherQueueTimer? _noticeTimer;

    public void ShowNotice(string message, bool isError = false)
    {
        _lastNoticeMessage = message;
        _lastNoticeIsError = isError;
        _lastNoticeAt = DateTime.Now;
        NoticeBar.Severity = isError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        NoticeBar.Title = isError ? "出错了" : "完成";
        NoticeBar.Message = message;
        NoticeBar.IsOpen = true;
        ScheduleNoticeClose(isError);
    }

    private void ScheduleNoticeClose(bool isError)
    {
        if (_noticeTimer is null) return;
        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(isError ? 12 : 5);
        _noticeTimer.Start();
    }

    /// <summary>切页后重放最近 8 秒内的通知（跨页面操作的结果不应被淹没）。</summary>
    private void ReplayNotice()
    {
        if (_lastNoticeMessage is null) return;
        if ((DateTime.Now - _lastNoticeAt).TotalSeconds > 8) return;
        NoticeBar.Severity = _lastNoticeIsError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        NoticeBar.Title = _lastNoticeIsError ? "出错了" : "完成";
        NoticeBar.Message = _lastNoticeMessage;
        NoticeBar.IsOpen = true;
        ScheduleNoticeClose(_lastNoticeIsError);
    }

    /// <summary>
    /// 导入/安装完成后刷新「已安装 Mod」页（Nexus 内置浏览器下载接管后调用）。
    /// </summary>
    public void RefreshModsAfterInstall()
    {
        if (_modsPage is not null) _ = _modsPage.ReloadAsync();
        if (_nexusPage is not null) _nexusPage.RefreshInstalledBadges();
    }

    /// <summary>从其他页直达 Nexus 内置浏览器打开指定 Mod 页面。</summary>
    public void OpenNexusModInBrowser(long modId, string? tab = null)
    {
        NavigateTo("nexus");
        _nexusPage?.OpenMod(modId, tab);
    }

    /// <summary>跳转到 Nexus 浏览页并按指定关键词搜索。</summary>
    public void OpenNexusSearch(string query)
    {
        NavigateTo("nexus");
        _nexusPage?.SearchFor(query);
    }

    /// <summary>更新侧栏「已安装 Mod」导航项的更新角标。</summary>
    public void UpdateModsBadge(int updatableCount)
    {
        try
        {
            ModsUpdateBadge.Value = updatableCount;
            ModsUpdateBadge.Visibility = updatableCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { /* ignore */ }
    }

    /// <summary>最近一次检查到的软件本体更新信息（由 SettingsPage 读取）。</summary>
    public AppUpdateService.AppUpdateInfo? LatestAppUpdate { get; set; }

    /// <summary>更新侧栏「设置」导航项的软件新版本角标与版本号提示。</summary>
    public void UpdateAppUpdateBadge(bool hasUpdate, string? latestVersion)
    {
        try
        {
            SettingsUpdateBadge.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
            if (VersionText is not null)
            {
                VersionText.Text = hasUpdate && !string.IsNullOrWhiteSpace(latestVersion)
                    ? $"v{_state.AppVersion} · 有新版 v{latestVersion}"
                    : $"v{_state.AppVersion}";
            }
        }
        catch { /* ignore */ }
    }

    /// <summary>后台检测汉化补丁状态并同步侧栏入口的提示与文案。</summary>
    public void RefreshPatchStatus()
    {
        var gameDir = _state.GameDir;
        _ = Task.Run(() =>
        {
            try
            {
                var st = LocalizationPatchService.Check(gameDir);
                DispatcherQueue.TryEnqueue(() => ApplyPatchStatus(st));
            }
            catch { /* 保持现状 */ }
        });
    }

    private void ApplyPatchStatus(LocalizationPatchService.PatchState st)
    {
        try
        {
            if (st.Installed)
            {
                var lang = st.Lang switch { "zh_TW" => "繁体中文", "zh_CN" => "简体中文", "en" => "已停用", _ => "自动" };
                var verText = string.IsNullOrEmpty(st.Version) ? "已安装" : $"已安装 v{st.Version}";
                PatchLabel.Text = "汉化管理";
                ToolTipService.SetToolTip(InstallPatchItem, $"Defilade_zh 汉化：{verText}（{lang}）");
            }
            else
            {
                PatchLabel.Text = "汉化管理";
                ToolTipService.SetToolTip(InstallPatchItem, "Defilade_zh 汉化：未安装");
            }
        }
        catch { /* ignore */ }
    }

    public void UpdateGameStatus(DetectedGame? game)
    {
        if (game is not null && !string.IsNullOrEmpty(game.InstallDir) && System.IO.Directory.Exists(game.InstallDir))
        {
            // 标准控件：状态用 FontIcon 的 CheckMark/Warning glyph 表示（不自己画色块）
            GameStatusIcon.Glyph = "\uE73E"; // CheckMark
            GameStatusText.Text = "已检测到游戏";
            GamePathText.Text = game.InstallDir;
            ToolTipService.SetToolTip(GamePathText, game.InstallDir);
            RefreshPrereqStatus();
        }
        else
        {
            GameStatusIcon.Glyph = "\uE783"; // Warning
            GameStatusText.Text = "未检测到游戏";
            GamePathText.Text = "请先指定游戏目录";
            RefreshPrereqStatus();
        }
    }

    // ---- 前置（DefiladeSE）状态圆点：绿=已装且最新 / 红=未安装 / 橙=待更新或未知 ----

    /// <summary>
    /// 刷新前置状态（后台线程检测 + 回 UI 线程设置圆点）。
    /// 扫描 mods/DefiladeSE 与读文件指纹可能要几十毫秒，不能跑在 UI 线程上；
    /// 所有入口（启动、切页、检测游戏、检测完成）统一走这里。
    /// </summary>
    public void RefreshPrereqStatus()
    {
        var gameDir = _state.GameDir;
        var remote = _remoteLatestVersion;
        _ = Task.Run(() =>
        {
            try
            {
                var st = PrereqService.Check(gameDir ?? "");
                st.NeedsUpdate = PrereqService.ResolveNeedsUpdate(_state, st, remote);
                var installed = st.Installed;
                var needsUpdate = st.NeedsUpdate;
                DispatcherQueue.TryEnqueue(() => ApplyPrereqStatus(installed, needsUpdate));
            }
            catch { /* 读取失败时保持现状 */ }
        });
    }

    public void ApplyPrereqStatus(bool installed, bool needsUpdate)
    {
        try
        {
            if (!installed)
            {
                PrereqDot.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
                PrereqLabel.Text = "安装 Mod 前置";
                ToolTipService.SetToolTip(InstallPrereqItem, "DefiladeSE 未安装");
            }
            else if (needsUpdate)
            {
                PrereqDot.Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
                PrereqLabel.Text = "更新 Mod 前置";
                ToolTipService.SetToolTip(InstallPrereqItem, "DefiladeSE 有待安装的更新");
            }
            else
            {
                PrereqDot.Foreground = (Brush)Application.Current.Resources["SystemFillColorSuccessBrush"];
                PrereqLabel.Text = "Mod 前置已就绪";
                ToolTipService.SetToolTip(InstallPrereqItem, "DefiladeSE 已安装且是最新版本");
            }
        }
        catch
        {
            // 主题资源缺失时忽略
        }
    }

    /// <summary>最近一次从 Nexus 拿到的最新版本号（null 表示还没拿到）。</summary>
    private string? _remoteLatestVersion;

    /// <summary>异步从 Nexus 拉 DefiladeSE 最新版本并刷新状态圆点（待更新=橙）。失败保持本地状态。</summary>
    private async Task RefreshPrereqRemoteAsync()
    {
        try
        {
            if (!_state.NexusConfigured) return;
            var remote = await PrereqService.GetRemoteReleaseAsync(_state);
            _remoteLatestVersion = remote.Version;
            var (installed, needsUpdate) = await Task.Run(() =>
            {
                var st = PrereqService.Check(_state.GameDir ?? "");
                PrereqService.ApplyRemote(st, remote);
                PrereqService.ResolveNeedsUpdate(_state, st, remote.Version);
                return (st.Installed, st.NeedsUpdate);
            });
            ApplyPrereqStatus(installed, needsUpdate);
        }
        catch
        {
            // 网络/鉴权失败：保持本地状态（缓存/指纹兜底）
            RefreshPrereqStatus();
        }
    }

    // -----------------------------------------------------------------------
    // 主题模式（跟随系统 / 浅色 / 深色）
    // -----------------------------------------------------------------------

    public static readonly (string Key, string Label)[] ThemeOptions =
    {
        ("system", "跟随系统"),
        ("light", "浅色"),
        ("dark", "深色"),
    };

    private string _themeKey = "system";
    public string ThemeKey => _themeKey;

    private string LoadThemeSetting()
    {
        try
        {
            var v = _state.Store.GetSetting("ui_theme");
            if (!string.IsNullOrEmpty(v) && ThemeOptions.Any(o => o.Key == v))
                _themeKey = v;
        }
        catch { /* ignore */ }
        return _themeKey;
    }

    public void ApplyTheme(string key)
    {
        _themeKey = key;
        bool isDark = key switch
        {
            "dark" => true,
            "light" => false,
            _ => !IsSystemLightTheme(),
        };
        try
        {
            if (RootGrid is not null)
                RootGrid.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
            if (_hwnd != IntPtr.Zero)
                ApplyImmersiveDarkMode(_hwnd, isDark);
        }
        catch { /* ignore */ }
    }

    public void SetTheme(string key)
    {
        try { _state.Store.SetSetting("ui_theme", key); } catch { /* ignore */ }
        ApplyTheme(key);
    }

    public MainWindow()
    {
        InitializeComponent();
        _noticeTimer = DispatcherQueue.CreateTimer();
        _noticeTimer.IsRepeating = false;
        _noticeTimer.Tick += (_, _) => NoticeBar.IsOpen = false;
        Title = "Defilade Mod Manager";
        _state = AppState.Instance;

        // 窗口背景材质：默认 Mica（Win11），Win10 / 不支持时回退桌面亚克力，
        // 再不行才用系统主题纯色（docs/UI_CHARTER.md §2、§7）。
        // 没有 SystemBackdrop 时窗口底是 #000 纯黑，NavigationView 侧栏的透明 pane 就会透出死黑。
        ApplyBackdrop(LoadBackdropSetting());
        LoadThemeSetting();
        ApplyTheme(_themeKey);

        Activated += MainWindow_Activated;
    }

    // -----------------------------------------------------------------------
    // 背景材质（Mica / Mica Alt / Acrylic / 纯色）
    // -----------------------------------------------------------------------

    /// <summary>可选的窗口材质（设置 → 界面 → 背景材质）。值写入 settings 表 ui_backdrop。</summary>
    public static readonly (string Key, string Label, string Hint)[] BackdropOptions =
    {
        ("mica", "云母（Mica）", "Windows 11 推荐。半透明带微噪，跟随桌面壁纸取色。"),
        ("mica_alt", "云母 Alt（Mica Alt）", "标签页式分层，略深一层。仅 Windows 11 支持。"),
        ("acrylic", "亚克力（Acrylic）", "更强的磨砂半透明。Windows 10 上的默认回退。"),
        ("solid", "纯色", "只用系统主题底色，性能最好。"),
    };

    private string _backdropKey = "mica";
    public string BackdropKey => _backdropKey;

    private string LoadBackdropSetting()
    {
        try
        {
            var v = _state.Store.GetSetting("ui_backdrop");
            if (!string.IsNullOrEmpty(v) && BackdropOptions.Any(o => o.Key == v))
                _backdropKey = v;
        }
        catch { /* ignore */ }
        return _backdropKey;
    }

    /// <summary>按设置应用窗口背景材质；不支持时自动回退。</summary>
    public void ApplyBackdrop(string key)
    {
        _backdropKey = key;
        try
        {
            SystemBackdrop? backdrop = key switch
            {
                "mica_alt" when MicaController.IsSupported() => new MicaBackdrop { Kind = MicaKind.BaseAlt },
                "mica" when MicaController.IsSupported() => new MicaBackdrop { Kind = MicaKind.Base },
                "acrylic" when DesktopAcrylicController.IsSupported() => new DesktopAcrylicBackdrop(),
                "solid" => null,
                // 非 Win11：按顺序回退 亚克力 → 纯色
                _ when DesktopAcrylicController.IsSupported() => new DesktopAcrylicBackdrop(),
                _ => null,
            };
            SystemBackdrop = backdrop;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("SystemBackdrop failed: " + ex.Message);
            try { SystemBackdrop = null; } catch { }
        }
    }

    /// <summary>由设置页调用：保存并立即应用材质。</summary>
    public void SetBackdrop(string key)
    {
        try { _state.Store.SetSetting("ui_backdrop", key); } catch { /* ignore */ }
        ApplyBackdrop(key);
    }

    /// <summary>当前平台实际支持的材质选项（用于设置页隐藏不可用项）。</summary>
    public static bool SupportsBackdrop(string key) => key switch
    {
        "mica" or "mica_alt" => MicaController.IsSupported(),
        "acrylic" => DesktopAcrylicController.IsSupported(),
        "solid" => true,
        _ => false,
    };

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (_windowConfigured) return;
        _windowConfigured = true;

        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            _hwnd = hwnd;
            var appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd));
            appWindow.Title = "Defilade Mod Manager";

            // 标题栏与内容区主题同步
            ApplyTheme(_themeKey);

            // 图标（exe 同目录的 app.ico，可选）
            var ico = System.IO.Path.Combine(AppContext.BaseDirectory, "app.ico");
            if (System.IO.File.Exists(ico)) appWindow.SetIcon(ico);

            // 窗口最小尺寸：只阻止被压成「一条」。页面本身已经改为响应式（docs/UI_CHARTER.md §5
            // 断点 640 以下进 compact），所以下限放到 480，不再用 760 卡住窄窗。
            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                try
                {
                    presenter.PreferredMinimumWidth = 480;
                    presenter.PreferredMinimumHeight = 420;
                }
                catch { /* 旧系统忽略 */ }
            }

            // 只设置一次目标尺寸。
            // 注意：不要在之后反复 SetWindowPos 纠偏——那会覆盖 WinUI 缓存的"还原尺寸"，
            // 导致用户重新调整窗口大小时被系统拉回固定值。
            var (w, h, x, y) = ComputeTargetRect(hwnd);
            appWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, w, h));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Window configure failed: " + ex.Message);
        }
    }

    /// <summary>
    /// 目标窗口矩形（物理像素）：按工作区的 72% 取"舒适大窗"，
    /// 同时保证不小于 960×640（小屏兜底）、不大于工作区的 92%（不贴满）。
    /// 这样在 4K/2K/1080p、不同缩放比例下默认窗口都是「占屏幕约七成」的观感。
    /// </summary>
    private static (int w, int h, int x, int y) ComputeTargetRect(IntPtr hwnd)
    {
        var id = Win32Interop.GetWindowIdFromWindow(hwnd);
        var area = DisplayArea.GetFromWindowId(id, DisplayAreaFallback.Primary);
        if (area is not null)
        {
            var wa = area.WorkArea;

            // 按比例取目标尺寸，再夹在合理区间内
            double wRatio = 0.72, hRatio = 0.78;
            int w = (int)Math.Round(wa.Width * wRatio);
            int h = (int)Math.Round(wa.Height * hRatio);

            int minW = Math.Min(960, (int)(wa.Width * 0.78));
            int minH = Math.Min(640, (int)(wa.Height * 0.78));
            int maxW = (int)(wa.Width * 0.92);
            int maxH = (int)(wa.Height * 0.92);

            w = Math.Clamp(w, minW, maxW);
            h = Math.Clamp(h, minH, maxH);

            int x = wa.X + (wa.Width - w) / 2;
            int y = wa.Y + (wa.Height - h) / 2;
            return (w, h, x, y);
        }
        return (1280, 860, 0, 0);
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        VersionText.Text = "v" + _state.AppVersion;

        // 先使用数据库/内存中已恢复的已知目录秒开首屏，不在 UI 线程阻塞扫盘。
        var known = TryBuildDetectedFromKnownDir();
        if (known is not null) UpdateGameStatus(known);
        else UpdateGameStatus(null);

        if (!_navReady)
        {
            _navReady = true;
            NavView.SelectedItem = NavMods;
            Navigate("mods");
            if (_modsPage is not null) _ = _modsPage.ReloadAsync(detectGame: false);
        }

        // 后台统一扫盘检测一次，再刷新状态、Mod 列表与远程前置版本。
        DetectedGame? detected = null;
        try
        {
            detected = await Task.Run(() =>
            {
                var g = _state.DetectGame();
                if (g is not null)
                {
                    try { _state.ScanMods(); } catch { /* 扫描失败不阻断检测 */ }
                }
                return g;
            });
        }
        catch (Exception ex)
        {
            ShowNotice("初始化失败：" + ex.Message, true);
        }

        if (detected is not null)
        {
            UpdateGameStatus(detected);
        }
        else if (TryBuildDetectedFromKnownDir() is { } fallback)
        {
            UpdateGameStatus(fallback);
        }
        else
        {
            UpdateGameStatus(null);
        }

        RefreshPrereqStatus();
        RefreshPatchStatus();
        _ = RefreshPrereqRemoteAsync();

        if (_modsPage is not null) _ = _modsPage.ReloadAsync(detectGame: false);
        if (_state.NexusConfigured) _ = AutoCheckModsUpdatesAsync();
        _ = CheckAppUpdateSilentAsync();
    }

    private async Task CheckAppUpdateSilentAsync()
    {
        try
        {
            var info = await AppUpdateService.CheckLatestAsync(_state.AppVersion);
            LatestAppUpdate = info;
            UpdateAppUpdateBadge(info.HasUpdate, info.LatestVersion);
            if (info.HasUpdate)
                ShowNotice($"发现软件新版本 v{info.LatestVersion}，可到「设置 → 关于」一键更新");
        }
        catch { /* 静默忽略离线或未发布情形 */ }
    }

    private async Task AutoCheckModsUpdatesAsync()
    {
        try
        {
            var (newlyLinked, _, updatableCount) = await _state.CheckModsUpdatesAsync();
            UpdateModsBadge(updatableCount);
            if (_modsPage is not null) _ = _modsPage.ReloadAsync(detectGame: false);
            if (_nexusPage is not null) _nexusPage.RefreshInstalledBadges();
            if (updatableCount > 0)
                ShowNotice($"发现 {updatableCount} 个 Mod 有新版本可更新");
            else if (newlyLinked > 0)
                ShowNotice($"已自动关联 {newlyLinked} 个本地 Mod 到 Nexus");
        }
        catch { /* 静默忽略网络/未配置 Key */ }
    }

    /// <summary>游戏检测失败（如 exe 被改名）时，用 DB/内存里已知的目录构造一个展示用的检测结果，避免误报「未检测到游戏」。</summary>
    private DetectedGame? TryBuildDetectedFromKnownDir()
    {
        try
        {
            var dir = _state.GameDir;
            if (string.IsNullOrWhiteSpace(dir) || !System.IO.Directory.Exists(dir)) return null;
            return GameService.Inspect(dir);
        }
        catch { return null; }
    }

    private void NavView_Loaded(object sender, RoutedEventArgs e)
    {
        // 占位：保留事件绑定
    }

    // ---- 安装 Mod 前置（DefiladeSE 运行时）：左下角入口 → 进入独立前置页面 ----

    private void InstallPrereqButton_Click(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        // footer 里的入口项只是按钮：不要改它的 IsSelected / NavView.SelectedItem
        // （它不是 NavigationView 的 MenuItems/FooterMenuItems 成员，选中会抛 ArgumentOutOfRangeException）。
        // 手动进入前置页即可；侧栏选中态保持原样（或后续 NavigateTo 时会修正）。
        OpenPrereqPage();
        e.Handled = true;
    }

    private void GameStatusItem_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        var dir = _state.GameDir;
        if (!string.IsNullOrWhiteSpace(dir) && System.IO.Directory.Exists(dir))
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = dir, UseShellExecute = true }); }
            catch (Exception ex) { ShowNotice("打开游戏目录失败：" + ex.Message, true); }
        }
        else
        {
            NavigateTo("mods");
            ShowNotice("请先点击「检测游戏」或在下方指定游戏根目录", true);
        }
        e.Handled = true;
    }

    // ---- 汉化管理（Defilade_zh）：左下角入口 → 进入独立汉化页面 ----

    private void InstallPatchButton_Click(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        OpenPatchPage();
        e.Handled = true;
    }

    private void OpenPatchPage()
    {
        if (!ReferenceEquals(NavView.SelectedItem, null))
        {
            NavView.SelectedItem = null;
        }
        if (ContentFrame.Content is not PatchPage)
        {
            _patchPage ??= new PatchPage(this, _state);
            ContentFrame.Content = _patchPage;
        }
        _ = _patchPage!.ReloadAsync();
        ReplayNotice();
    }

    private void OpenPrereqPage()
    {
        // 关键：不要再写 NavView.SelectedItem = InstallPrereqItem —— 那会抛 ArgumentOutOfRangeException 并闪退。
        // 这里只切换内容区，并同步清掉侧栏选中态，避免「前置页显示着、侧栏却高亮着已安装 Mod」的错位。
        if (!ReferenceEquals(NavView.SelectedItem, null))
        {
            // 仅在当前确有选中项时才清空，防止无谓的 SelectionChanged 震荡
            NavView.SelectedItem = null;
        }
        if (ContentFrame.Content is not PrereqPage)
        {
            _prereqPage ??= new PrereqPage(this, _state);
            ContentFrame.Content = _prereqPage;
        }
        _ = _prereqPage!.ReloadAsync();
        ReplayNotice();
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        // 只有正式的导航项（MenuItems / FooterMenuItems）能作为 SelectedItem；
        // 这时 args.SelectedItem 必是其中之一。footer 入口项（prereq）不经这里。
        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag && tag != "prereq" && tag != "patch")
        {
            Navigate(tag);
        }
    }

    public void NavigateTo(string tag)
    {
        if (tag == "prereq")
        {
            OpenPrereqPage();
            return;
        }
        if (tag == "patch")
        {
            OpenPatchPage();
            return;
        }
        foreach (var obj in NavView.MenuItems)
        {
            if (obj is NavigationViewItem item && item.Tag is string t && t == tag)
            {
                NavView.SelectedItem = item;
                break;
            }
        }
        Navigate(tag);
    }

    private void Navigate(string tag)
    {
        switch (tag)
        {
            case "mods":
                _modsPage ??= new ModsPage(this, _state);
                ContentFrame.Content = _modsPage;
                break;
            case "nexus":
                _nexusPage ??= new NexusPage(this, _state);
                ContentFrame.Content = _nexusPage;
                break;
            case "settings":
                _settingsPage ??= new SettingsPage(this, _state);
                ContentFrame.Content = _settingsPage;
                break;
            case "prereq":
                // 不在此处理：footer 入口项不走选中态（见 OpenPrereqPage）
                OpenPrereqPage();
                return;
        }
        ReplayNotice();
    }
}
