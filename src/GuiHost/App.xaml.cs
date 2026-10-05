using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace GameOptimizer.GuiHost;

public partial class App : Application
{
    public static string LogDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameOptimizer");

    public static string LogPath { get; } = Path.Combine(LogDir, "gui_crash.log");

    public static void Trace(string tag)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] {tag}\n");
        }
        catch { }
    }

    public App()
    {
        Directory.CreateDirectory(LogDir);
        Trace("App_Ctor");

        // Application.DispatcherUnhandledException 是实例事件（this.DispatcherUnhandledException）
        DispatcherUnhandledException += (_, e) =>
        {
            File.AppendAllText(LogPath, $"[DispatcherUnhandledException] {e.Exception}\n\n");
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            File.AppendAllText(LogPath, $"[UnhandledException] {e.ExceptionObject}\n\n");
        };
        // 未观察到的 Task / async void 异常会直接终止进程，这里兜底捕获并仅记录
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            File.AppendAllText(LogPath, $"[UnobservedTaskException] {e.Exception}\n\n");
            e.SetObserved();
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // 先创建窗口但不立即显示，待管理员与各项设置状态检测完成后再 Show，
        // 避免界面在状态未就绪时闪现。
        Trace("OnStartup_Enter");
        _ = StartupAsync();
        base.OnStartup(e);
    }

    private async Task StartupAsync()
    {
        MainWindow? w = null;
        try
        {
            Trace("StartupAsync_NewWindow");
            w = new MainWindow();
            MainWindow = w;
            // 先显示窗口（避免异步检测期间窗口句柄未创建导致“有进程无界面”）；
            // 检测期间仅禁用交互控件（Tabs），AdminBadge 显示“检测中…”。
            w.Show();
            w.Tabs.IsEnabled = false;
            Trace("StartupAsync_Shown");

            // 等待状态检测（刷新逻辑内部已通过 Dispatcher 回到 UI 线程）
            await w.RefreshStatusAsync();
            Trace("StartupAsync_DetectionDone");

            // 检测完成（无论成功或失败）后再开放交互
            w.Tabs.IsEnabled = true;
        }
        catch (Exception ex)
        {
            File.AppendAllText(LogPath, $"[OnStartup] {ex}\n\n");
            Trace("StartupAsync_Failed");
            MessageBox.Show("启动失败：\n" + ex.Message, "GameOptimizer", MessageBoxButton.OK, MessageBoxImage.Error);
            w?.Close();
        }
    }
}
