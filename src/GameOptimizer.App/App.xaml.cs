using GameOptimizer.App.ViewModels;

using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Logging;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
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
        MigrateLegacyWmiSubscriptionsInBackground();
    }

    /// <summary>
    /// P4 首次启动迁移（计划 §3 P4"安装/首次启动迁移"）：仅在检测到指向旧 PowerShell 脚本的
    /// 订阅时才修改系统，否则为只读查询空操作；后台执行，结果写入 gui.log。
    /// Worker 路径按安装布局解析（&lt;App 目录&gt;\Worker）；开发运行等布局不存在时迁移如实失败，
    /// 不做任何修改，旧订阅保持不变。
    /// </summary>
    private void MigrateLegacyWmiSubscriptionsInBackground()
    {
        // OnLaunched 已先赋值 Services 再调用本方法；捕获到局部量供后台任务使用
        // （避免对 Services 混用 ?. 与直接访问触发可空流分析警告）。
        var services = Services;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");
        _ = Task.Run(() =>
        {
            try
            {
                var migrator = services.GetRequiredService<WmiLegacySubscriptionMigrator>();
                var worker = services.GetRequiredService<WorkerInstallation>();
                var result = migrator.Migrate(worker);

                foreach (var note in result.Notes)
                {
                    logger?.LogWarning("旧订阅迁移备注：{Note}", note);
                }

                foreach (var item in result.Items)
                {
                    logger?.LogInformation("旧订阅迁移[{Kind}]：{Outcome}{Detail}",
                        item.Kind, item.Outcome, string.IsNullOrEmpty(item.Detail) ? string.Empty : $" —— {item.Detail}");
                }

                if (result.StraysRemoved > 0)
                {
                    logger?.LogInformation("已精确清理散落旧订阅 {Count} 条", result.StraysRemoved);
                }

                if (!result.Succeeded)
                {
                    logger?.LogError("旧 WMI 订阅迁移失败：{Error}", result.Error);
                }
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "旧 WMI 订阅迁移未执行（旧订阅保持不变，不影响应用其余功能）");
            }
        });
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
        services.AddSingleton<AntiCheatSubscriptionService>();
        services.AddSingleton<LegacyWmiSubscriptionFinder>();
        services.AddSingleton<ILegacyWmiSubscriptionFinder>(sp => sp.GetRequiredService<LegacyWmiSubscriptionFinder>());
        services.AddSingleton<ILegacyWmiSubscriptionRemover>(sp => sp.GetRequiredService<LegacyWmiSubscriptionFinder>());
        services.AddSingleton<WmiLegacySubscriptionMigrator>();
        // P4：订阅回调指向安装布局内的 Worker（NSIS 安装到 <App 目录>\Worker）；
        // 迁移在首次启动时后台执行。卸载清理不在 App 注册（由安装程序调用 Worker uninstall 命令）。
        services.AddSingleton(WorkerInstallation.FromAppBase());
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
        services.AddSingleton<GameAffinitySubscriptionRefresher>();
        services.AddSingleton<PowerPlanService>();
        services.AddSingleton<CrossCacheService>();
        services.AddSingleton<DesktopShortcutService>();
        // P5：一键全开编排（步骤进度 + 撤销）与 UI 在途操作计数（延迟窗口关闭）。
        services.AddSingleton<OneClickOptimizationService>();
        services.AddSingleton<UiBusyTracker>();
        // 状态查询链路（P2）：IProcessPriorityInspector 由 IfeoPriorityStore 同一单例实现。
        services.AddSingleton<IWmiSubscriptionInspector, WmiSubscriptionInspector>();
        services.AddSingleton<IPowerPlanInspector, PowerPlanInspector>();
        services.AddSingleton<IProcessPriorityInspector>(sp => sp.GetRequiredService<IProcessPriorityStore>());
        services.AddSingleton<IOptimizerStatusService, OptimizerStatusService>();
        // P5 页面与 ViewModel（页面单例：页面状态在导航间保留；系统访问全部经 Core 用例）。
        services.AddSingleton<StatusViewModel>();
        services.AddSingleton<AutoOptimizeViewModel>();
        services.AddSingleton<GamePriorityViewModel>();
        services.AddSingleton<ToolsViewModel>();
        services.AddSingleton<LogViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<StatusPage>();
        services.AddSingleton<AutoOptimizePage>();
        services.AddSingleton<GamePriorityPage>();
        services.AddSingleton<ToolsPage>();
        services.AddSingleton<LogPage>();
        services.AddSingleton<AboutPage>();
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
