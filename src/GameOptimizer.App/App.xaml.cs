using GameOptimizer.App.ViewModels;

using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Logging;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Shortcuts;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.CrossClean;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.Shortcuts;
using GameOptimizer.Windows.SystemInterop;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace GameOptimizer.App;

/// <summary>
/// 依赖注入组合根（计划 §3 P2：注册表/WMI 操作不进入 ViewModel 或 XAML 事件处理器，
/// 一切系统访问经由 Core 用例与 Windows 适配器）。
/// </summary>
public partial class App : Application
{
    private MainWindow? _mainWindow;

    public IServiceProvider Services { get; private set; } = default!;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Services = BuildServices();
        _mainWindow = Services.GetRequiredService<MainWindow>();
        _mainWindow.Activate();
    }

    private IServiceProvider BuildServices()
    {
        var locations = new ProgramDataLocations();
        // 首次运行兜底供应数据目录（安装程序已加固 ACL 时此调用为空操作）。
        var provisioning = new DataDirectoryProvisioner().EnsureDataDirectory(locations);

        var services = new ServiceCollection();
        services.AddSingleton<IGameDataLocations>(locations);
        services.AddSingleton<IGameSettingsStore>(new JsonGameSettingsStore(locations.GamesJsonPath));
        // P3 优化功能用例（系统访问全部经 Core 接口 → Windows 适配器；P5 页面按需消费）。
        services.AddSingleton<IProcessPriorityStore, IfeoPriorityStore>();
        services.AddSingleton<IProcessController, WindowsProcessController>();
        services.AddSingleton<ISystemInformation, WindowsSystemInformation>();
        services.AddSingleton<IWmiSubscriptionManager, WmiSubscriptionManager>();
        services.AddSingleton<IPowerPlanAdapter, PowerPlanAdapter>();
        services.AddSingleton<IPowerPlanStateStore, PowerPlanStateStore>();
        services.AddSingleton<ILoLPathProber, LoLPathProber>();
        services.AddSingleton<IRunningProcessScanner, RunningProcessScanner>();
        services.AddSingleton<IShortcutService, WindowsShortcutService>();
        services.AddSingleton<GameSettingsService>();
        services.AddSingleton<GamePriorityService>();
        services.AddSingleton<RuntimeOptimizationService>();
        services.AddSingleton<GameAffinityService>();
        services.AddSingleton<GameAffinitySubscriptionService>();
        services.AddSingleton<PowerPlanService>();
        services.AddSingleton<CrossCacheService>();
        services.AddSingleton<DesktopShortcutService>();
        // 状态查询链路（P2）：IProcessPriorityInspector 由 IfeoPriorityStore 同一单例实现。
        services.AddSingleton<IWmiSubscriptionInspector, WmiSubscriptionInspector>();
        services.AddSingleton<IPowerPlanInspector, PowerPlanInspector>();
        services.AddSingleton<IProcessPriorityInspector>(sp => sp.GetRequiredService<IProcessPriorityStore>());
        services.AddSingleton<IOptimizerStatusService, OptimizerStatusService>();
        services.AddSingleton<StatusViewModel>();
        services.AddSingleton<MainWindow>();

        var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddFileLogger(new FileLoggerOptions { FilePath = locations.GuiLogPath });
        });
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));

        var logger = loggerFactory.CreateLogger("GameOptimizer.App");
        if (!provisioning.Succeeded)
        {
            logger.LogError("数据目录供应失败：{Error}", provisioning.Error);
        }
        logger.LogInformation("GameOptimizer App 启动，版本 {Version}", typeof(App).Assembly.GetName().Version?.ToString(3));

        return services.BuildServiceProvider();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        var logger = Services?.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");
        logger?.LogCritical(args.Exception, "UI 未处理异常：{Message}", args.Message);
        args.Handled = true;
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        var logger = Services?.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");
        logger?.LogCritical(args.Exception, "未观察的任务异常");
        args.SetObserved();
    }
}
