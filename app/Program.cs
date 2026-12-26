using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DefiladeModManager;

/// <summary>
/// 自定义程序入口（替代 WinUI 自动生成的 Main）。
/// 用于确保在 Application 启动前完成 COM/DispatcherQueue 初始化，
/// 并给窗口初始化留出可控时机（见 MainWindow 中的尺寸设置）。
/// </summary>
public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var ctx = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(ctx);
            new App();
        });
    }
}
