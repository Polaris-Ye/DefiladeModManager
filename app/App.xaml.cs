using Microsoft.UI.Xaml;

namespace DefiladeModManager;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();

        // 未处理异常写日志（unpackaged 应用 UI 线程异常会直接终止进程，必须落盘才可诊断）
        UnhandledException += (_, e) =>
        {
            try { WriteCrashLog("UnhandledException", e.Exception); } catch { }
            e.Handled = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { WriteCrashLog("AppDomain.UnhandledException", e.ExceptionObject as Exception); } catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try { WriteCrashLog("UnobservedTaskException", e.Exception); } catch { }
        };

        // 跟随系统浅色/深色主题。
        // WinUI 的 Application.RequestedTheme 默认是 Light，必须在构造里设一次，
        // 否则整个应用（包括系统标题栏）会固定在浅色，深色系统下出现白色横条。
        try
        {
            var light = ReadAppsUseLightTheme();
            RequestedTheme = light ? ApplicationTheme.Light : ApplicationTheme.Dark;
        }
        catch { /* 读取失败时按系统默认 */ }
    }

    private static bool ReadAppsUseLightTheme()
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

    /// <summary>未处理异常落盘到 %APPDATA%\com.defilade.modmanager\crash.log（只留最近 64KB）。</summary>
    private static void WriteCrashLog(string kind, Exception? ex)
    {
        var dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Services.AppState.AppFolderName);
        System.IO.Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, "crash.log");
        var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {kind}\n{ex}\n\n";
        try
        {
            if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 64 * 1024)
                System.IO.File.Delete(path);
            System.IO.File.AppendAllText(path, text);
        }
        catch { /* 日志失败不影响主流程 */ }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
