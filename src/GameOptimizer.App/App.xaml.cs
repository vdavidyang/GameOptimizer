using System.Diagnostics;
using System.Runtime.InteropServices;

using GameOptimizer.App.ViewModels;

using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Logging;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using GameOptimizer.Core.Updates;
using GameOptimizer.Windows.CrossClean;
using GameOptimizer.Windows.Discovery;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;
using GameOptimizer.Windows.Updates;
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

    /// <summary>
    /// 单实例互斥量的持有者（LIFECYCLE-01）。必须保持引用到进程退出：句柄一旦被回收，
    /// 第二个实例就会认为自己才是唯一实例（托管对象被 GC 时同样会释放句柄）。
    /// </summary>
    private SingleInstanceGuard? _singleInstance;

    /// <summary>单实例互斥量不可用时的原因（无单实例保证，须在日志里留痕）。</summary>
    private string? _singleInstanceFailure;

    /// <summary>DI 容器是否已随窗口关闭释放（RES-01）：释放后的迟到异常处理不再触碰已释放容器。</summary>
    private volatile bool _servicesDisposed;

    /// <summary>UI 未处理异常的分类策略（ERR-03）：纯逻辑，可在 App.Tests 中直接锁定。</summary>
    private readonly UnhandledExceptionPolicy _exceptionPolicy = new();

    /// <summary>
    /// 异常恢复对话框是否已打开（ERR-03）：MessageBox 是系统模态并会泵消息，
    /// 弹窗期间到达的重复异常只记录、不叠加对话框。
    /// </summary>
    private int _exceptionDialogActive;

    public IServiceProvider Services { get; private set; } = default!;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 单实例必须是第一件事（LIFECYCLE-01）：此后的一切都会经由同一份 games.json 与同一批
        // WMI 订阅写机器级状态，第二个实例没有可以安全降级的形态。
        if (!TryBecomeSingleInstance())
        {
            return;
        }

        Services = BuildServices();

        // 旧配置导入在窗口出现前同步完成（只读旧文件 + 一次原子写入，耗时毫秒级）：
        // 否则"页面读到的列表"可能与"稍后写入的导入结果"竞争，用户抢先编辑会把旧列表覆盖掉。
        var logger = Services.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");
        if (_singleInstanceFailure is not null)
        {
            logger?.LogWarning("单实例保护未生效，本次运行可能与另一实例并发写系统状态：{Reason}",
                _singleInstanceFailure);
        }

        ImportLegacyUserSettings(Services, logger);

        _mainWindow = Services.GetRequiredService<MainWindow>();
        _mainWindow.Activate();

        // FEAT-10：启动时一次更新检查（偏好默认关）。只读 GET，失败已折算为"无法检查"；
        // 不登记 UiBusyTracker（网络检查不得阻塞关窗），调用方也不等待结果。
        _ = Services.GetRequiredService<AboutViewModel>().RunStartupCheckIfEnabledAsync();

        // FEAT-25：新会话通知（偏好默认关）—— 开启时后台启动监视（NET-01 先例：不登记在途、
        // 不延迟关窗；失败只留痕，通知静默停用，不影响其他功能）。
        StartEventNotificationWatcherIfEnabled(Services, logger);

        // 窗口关闭即进程退出（RES-01）：释放 DI 容器（连带其中已解析的 ILoggerFactory →
        // FileLoggerProvider），退出路径不再只靠进程终结回收托管资源。窗口关闭由
        // UiBusyTracker 门控，Closed 触发时启动维护与页面操作都已在途归零。
        _mainWindow.Closed += (_, _) => DisposeServices();

        // WMI 迁移与订阅核对涉及系统查询，放后台执行，不阻塞窗口显示；但必须先登记在途，
        // 让"启动后立刻关窗"延迟到维护结束而不是把 WMI 替换截断在中间（LIFECYCLE-01）。
        RunStartupMaintenanceInBackground();
    }

    /// <summary>
    /// 释放 DI 容器（RES-01）：ServiceProvider 会释放其中已解析的 IDisposable 单例（本组合根里
    /// 即 ILoggerFactory 及其 FileLoggerProvider，均为内存资源，不会抛出）。此后异常处理器不再
    /// 访问容器（<see cref="_servicesDisposed"/> 门控）。
    /// </summary>
    private void DisposeServices()
    {
        _servicesDisposed = true;
        (Services as IDisposable)?.Dispose();
    }

    /// <summary>
    /// FEAT-25：按偏好后台启动新会话通知监视（默认关 = 零监视，FEAT-25 验收面）。
    /// NET-01 先例：后台通知不登记 UiBusyTracker、不延迟关窗；启动失败只留痕。
    /// </summary>
    private static void StartEventNotificationWatcherIfEnabled(IServiceProvider services, ILogger? logger)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var preferences = services.GetRequiredService<Core.Events.IEventNotificationPreferences>();
                if (!preferences.GetEnabled())
                {
                    return;
                }

                services.GetRequiredService<EventNotifications.IEventNotificationWatcher>().Start();
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "新会话通知监视启动失败（通知静默停用，不影响其他功能）");
            }
        });
    }

    /// <summary>
    /// 取得（或确认拿不到）单实例权。<see cref="SingleInstanceStatus.AlreadyRunning"/> 时提示并退出：
    /// 两个实例会各自保存同一份 <c>games.json</c>、各跑一次启动维护并并发替换同一批 WMI 订阅。
    /// 互斥量不可用（权限 / 内核对象异常）时不阻断用户 —— 但要留痕，不能假装有保护。
    /// </summary>
    private bool TryBecomeSingleInstance()
    {
        _singleInstance = SingleInstanceGuard.TryAcquire(
            KnownIdentifiers.AppSingleInstanceMutexName, TimeSpan.FromSeconds(3));

        switch (_singleInstance.Status)
        {
            case SingleInstanceStatus.Primary:
                return true;

            case SingleInstanceStatus.AlreadyRunning:
                MessageBoxW(
                    IntPtr.Zero,
                    "GameOptimizer 已在运行。请在已打开的窗口中操作（同一台机器只允许一个实例，"
                    + "以免两次启动同时改写系统状态）。",
                    "GameOptimizer",
                    MbIconInformation | MbSystemModal);
                // 没有窗口的 WinUI 进程不能靠 return 退出：显式结束，避免留下一个无界面的空进程。
                Environment.Exit(0);
                return false;

            default:
                _singleInstanceFailure = _singleInstance.Reason;
                return true;
        }
    }

    /// <summary>
    /// 启动维护（LIFECYCLE-01）：旧配置导入之后的 WMI 迁移与订阅核对按 MIG-01 的冻结顺序
    /// "迁移 → 核对"在后台执行，并**先**登记为在途工作 —— 窗口关闭会被
    /// <see cref="UiBusyTracker"/> 延迟到维护结束。两步都是幂等空操作直到发现旧数据 / 差异；
    /// 失败只记录、不修改系统。结果写入 gui.log。
    /// </summary>
    private void RunStartupMaintenanceInBackground()
    {
        // 捕获到局部量供后台任务使用
        // （避免对 Services 混用 ?. 与直接访问触发可空流分析警告）。
        var services = Services;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");
        var tracker = services.GetRequiredService<UiBusyTracker>();

        _ = TrackedBackgroundWork.Run(
            tracker,
            "启动维护（旧 WMI 订阅迁移 + 按当前配置核对）",
            () =>
            {
                MigrateLegacyWmiSubscriptions(services, logger);
                RefreshSubscriptionsFromCurrentSettings(services, logger);
            },
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    }

    private static void ImportLegacyUserSettings(IServiceProvider services, ILogger? logger)
    {
        try
        {
            // SEC-02：跨用户来源只做**元数据探测**并在导入器里保持"待确认"，绝不合并 ——
            // 其他本地用户可以在管理员首次运行前放置 games.json，写入机器级配置即等于把该用户的
            // 进程名 / 优先级交给 SYSTEM Worker 与 IFEO 写入。需要导入其他用户的配置时，
            // 走游戏列表页的"导入配置"（用户选文件 + 差异预览 + 逐条确认）。
            var result = services.GetRequiredService<LegacyUserSettingsImporter>()
                .Import(
                    services.GetRequiredService<LegacyUserSettingsLocator>()
                        .FindCandidates(
                            installDirectory: AppContext.BaseDirectory,
                            includeOtherUserProfiles: true),
                    allowOtherUserProfiles: false);

            if (result.Performed)
            {
                logger?.LogInformation(
                    "旧版用户配置导入完成：游戏 {Games} 项，反作弊 {AntiCheat} 项，原文件备份 {Backups} 份",
                    result.GamesImported, result.AntiCheatImported, result.Backups.Count);
            }
            else
            {
                logger?.LogInformation("旧版用户配置导入跳过：{Reason}", result.Reason);
            }

            foreach (var origin in result.Origins)
            {
                logger?.LogInformation(
                    "旧配置条目来源：{Kind} {Process} ← {Owner}（{Source}）",
                    origin.Kind, origin.Process, origin.Owner,
                    LegacySettingsImportPolicy.Describe(origin.Source));
            }

            foreach (var rejected in result.RejectedProcesses)
            {
                logger?.LogWarning("旧配置中的关键系统进程条目已拒绝：{Process}", rejected);
            }

            foreach (var pending in result.PendingOtherUserProfiles)
            {
                logger?.LogWarning(
                    "其他用户的旧配置未导入（跨用户来源需显式确认，内容未读取）：{Owner} —— {Path}",
                    pending.Owner, pending.FilePath);
            }

            foreach (var note in result.Notes)
            {
                logger?.LogWarning("旧配置导入备注：{Note}", note);
            }

            foreach (var backup in result.Backups)
            {
                logger?.LogInformation("旧配置文件已备份保留：{Backup}", backup);
            }
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "旧版用户配置导入未执行（旧配置保持不变，不影响应用其余功能）");
        }
    }

    private static void MigrateLegacyWmiSubscriptions(IServiceProvider services, ILogger? logger)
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
    }

    /// <summary>
    /// 按机器级最终配置核对已开启订阅（MIG-01 定案）：安装程序执行 migrate-wmi 时机器级配置可能
    /// 尚不存在（查询或基于内置默认生成），导入旧配置后的列表与之不同；核对发现 WQL 或回调命令行
    /// 与当前配置不一致时幂等重建，保证"订阅监控的进程"与"配置页展示的列表"一致。
    /// 每次启动都执行：一致时只读跳过（无 WMI 写入），上次启动核对失败也会在本次重试收敛。
    /// 未开启的订阅保持现状。经 RECON-01 的订阅核对协调器执行（与页面保存 / 批量添加 / 配置导入
    /// 同一条路径）。配置存在但读不到 / 损坏时（CFG-01）协调器统一拒绝、零写入 —— 订阅保持原样，
    /// 日志里给出结局与原因。
    /// </summary>
    private static void RefreshSubscriptionsFromCurrentSettings(IServiceProvider services, ILogger? logger)
    {
        try
        {
            var settings = services.GetRequiredService<IGameSettingsStore>().Load();
            var reconciliation = services.GetRequiredService<SubscriptionReconciliationCoordinator>()
                .ReconcileAfterSettingsChange(
                    settings,
                    SettingsChangeSections.Games | SettingsChangeSections.AntiCheat);

            foreach (var item in reconciliation.Items)
            {
                LogSubscriptionRefresh(logger, $"{item.Subject}订阅", item.Result);
            }

            if (reconciliation.GateError is not null)
            {
                logger?.LogError("订阅与当前配置核对未执行：{Error}", reconciliation.GateError);
            }
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "按当前配置核对订阅未执行（订阅保持原样，可在自动优化页手动重开）");
        }
    }

    /// <summary>核对结局留痕（WMI-02）：零写入 / 修复 / 重建 / 按空列表禁用 / 失败都要能区分。</summary>
    private static void LogSubscriptionRefresh(ILogger? logger, string subject, WmiSubscriptionRefreshResult result)
    {
        var outcome = result.Outcome switch
        {
            WmiSubscriptionRefreshOutcome.Unchanged => "完成（未修改）",
            WmiSubscriptionRefreshOutcome.Repaired => "完成（已修复不完整订阅）",
            WmiSubscriptionRefreshOutcome.Rebuilt => "完成（已按当前配置重建）",
            WmiSubscriptionRefreshOutcome.ForeignReported => "完成（Foreign 订阅按“只报告”策略未重建）",
            WmiSubscriptionRefreshOutcome.Disabled => "完成（列表为空，已禁用）",
            _ => "失败",
        };
        var detail = result.Succeeded ? result.Message : result.Error;
        logger?.LogInformation("{Subject}与当前配置核对：{Outcome}{Detail}",
            subject, outcome, string.IsNullOrEmpty(detail) ? string.Empty : $" —— {detail}");
        // FEAT-14：补齐 / 重建属于系统写入，可能顺带触发首次基线快照（或其失败），随核对结局留痕。
        if (result.Baseline is { } baseline && (baseline.Created || baseline.Failed))
        {
            logger?.LogInformation("{Subject}核对触发自动基线快照：{Note}", subject, ViewModelText.BaselineNote(baseline));
        }
    }

    private IServiceProvider BuildServices()
    {
        var locations = new ProgramDataLocations();
        // 数据目录供应（ACL-01）：首次运行创建时即带加固 ACL；已存在时校验并在漂移时按基线修复
        // （安装器 icacls 失败的机器由此收敛），日志在 loggerFactory 建立后补写。
        var provisioning = new DataDirectoryProvisioner().EnsureDataDirectory(locations);

        var services = new ServiceCollection();
        services.AddSingleton<IGameDataLocations>(locations);
        var settingsStore = new JsonGameSettingsStore(locations.GamesJsonPath);
        services.AddSingleton<IGameSettingsStore>(settingsStore);
        // P6：旧版用户级配置 → 机器级配置目录的一次性导入（仅机器级配置不存在时执行）。
        services.AddSingleton(new LegacyUserSettingsImporter(locations.GamesJsonPath, settingsStore));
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
        services.AddSingleton<LegacyUserSettingsLocator>();
        // P4：订阅回调指向安装布局内的 Worker（NSIS 安装到 <App 目录>\Worker）；
        // 迁移在首次启动时后台执行。卸载清理不在 App 注册（由安装程序调用 Worker uninstall 命令）。
        services.AddSingleton(WorkerInstallation.FromAppBase());
        services.AddSingleton<IPowerPlanAdapter, PowerPlanAdapter>();
        services.AddSingleton<IPowerPlanStateStore, PowerPlanStateStore>();
        services.AddSingleton<ILoLPathProber, LoLPathProber>();
        services.AddSingleton<IRunningProcessScanner, RunningProcessScanner>();
        services.AddSingleton<GameSettingsService>();
        // FEAT-03：配置导出 / 导入用例（读写机器级 games.json；导入写盘前先备份，成功后经订阅核对协调器
        // 按变更分节核对订阅，与页面保存同一条收敛路径）。构造点在协调器注册之后解析，故用工厂注册。
        services.AddSingleton(sp => new SettingsTransferService(
            settingsStore,
            sp.GetRequiredService<SubscriptionReconciliationCoordinator>()));
        services.AddSingleton<GamePriorityService>();
        // FEAT-18：运行时"立即优化"与 Worker 回调同一套身份约束核验（条目带安装目录约束时查映像路径）。
        services.AddSingleton<IProcessIdentityVerifier, WindowsProcessIdentityVerifier>();
        services.AddSingleton<RuntimeOptimizationService>();
        services.AddSingleton<GameAffinityService>();
        services.AddSingleton<GameAffinitySubscriptionService>();
        services.AddSingleton<GameAffinitySubscriptionRefresher>();
        services.AddSingleton<AntiCheatSubscriptionRefresher>();
        // FEAT-08：游戏退出还原订阅（独立、默认关；开启后才写 __InstanceDeletionEvent 订阅）。
        services.AddSingleton<GameExitSubscriptionService>();
        services.AddSingleton<GameExitSubscriptionRefresher>();
        // FEAT-13：游戏启动自动激活订阅（独立、默认关；开启后才写 __InstanceCreationEvent 订阅，
        // 回调经 Worker activate-power-plan 激活游戏电源计划）。
        services.AddSingleton<GameLaunchSubscriptionService>();
        services.AddSingleton<GameLaunchSubscriptionRefresher>();
        // RECON-01：配置变更后的订阅核对协调器 —— 手工保存 / 批量添加 / 配置导入 / 启动核对共用
        // 同一条"按变更分节收敛四条订阅"的路径，ViewModel 与导入用例不再各自拼装逐条核对。
        services.AddSingleton<SubscriptionReconciliationCoordinator>();
        services.AddSingleton<PowerPlanService>();
        // FEAT-12：全量状态快照的 GUI 入口（复用 FEAT-06 的捕获 / 核对 / 恢复服务与文件存储；
        // 不在 UI 里重新实现恢复语义，也不调用 Worker 进程执行快照逻辑）。
        services.AddSingleton(sp => new StateSnapshotService(
            settingsStore,
            sp.GetRequiredService<IProcessPriorityStore>(),
            sp.GetRequiredService<IWmiSubscriptionManager>(),
            sp.GetRequiredService<PowerPlanService>(),
            sp.GetRequiredService<IPowerPlanAdapter>(),
            sp.GetRequiredService<IGameDataLocations>(),
            sp.GetRequiredService<WorkerInstallation>()));
        services.AddSingleton(new StateSnapshotFileStore(
            Path.Combine(locations.DataDirectory, StateSnapshotFileStore.DefaultDirectoryName)));
        services.AddSingleton<StateSnapshotLibraryService>();
        // FEAT-14：首次系统写入前的基线快照闸 —— 复用 FEAT-06 的捕获管线与快照文件存储，不新增写语义。
        // 各写入用例（订阅 Enable / IFEO 写入 / 电源计划创建）经可选参数注入，此处注册后全部自动生效。
        services.AddSingleton(sp => new StateSnapshotCapture(
            settingsStore,
            sp.GetRequiredService<IProcessPriorityStore>(),
            sp.GetRequiredService<IWmiSubscriptionManager>(),
            sp.GetRequiredService<IPowerPlanAdapter>()));
        services.AddSingleton<BaselineSnapshotGuard>();
        // FEAT-11：场景配置档（profiles.json 是 games.json 之上的薄层；切换经上面这些既有开关路径应用）。
        services.AddSingleton<IScenarioProfileStore>(new JsonScenarioProfileStore(locations.ProfilesJsonPath));
        services.AddSingleton(sp => new ScenarioProfileService(
            sp.GetRequiredService<IScenarioProfileStore>(),
            settingsStore,
            sp.GetRequiredService<AntiCheatSubscriptionService>(),
            sp.GetRequiredService<GameAffinitySubscriptionService>(),
            sp.GetRequiredService<GameExitSubscriptionService>(),
            sp.GetRequiredService<GameLaunchSubscriptionService>(),
            sp.GetRequiredService<PowerPlanService>(),
            sp.GetRequiredService<WorkerInstallation>()));
        services.AddSingleton<CrossCacheService>();
        // FEAT-16：本机游戏只读扫描（卸载注册表 + 常见启动器目录），经 ProcessTargetPolicy 准入与进程名去重；
        // 加入列表仍走 GameSettingsService 的既有批量入口（预览 → 确认），扫描本身零系统写入。
        services.AddSingleton<IGameInstallationScanner, WindowsGameInstallationScanner>();
        services.AddSingleton<GameDiscoveryService>();
        // P5：一键全开编排（步骤进度 + 撤销）与 UI 在途操作计数（延迟窗口关闭）。
        services.AddSingleton<OneClickOptimizationService>();
        services.AddSingleton<UiBusyTracker>();
        // 状态查询链路（P2）：IProcessPriorityInspector 由 IfeoPriorityStore 同一单例实现。
        services.AddSingleton<IWmiSubscriptionInspector, WmiSubscriptionInspector>();
        services.AddSingleton<IPowerPlanInspector, PowerPlanInspector>();
        services.AddSingleton<IProcessPriorityInspector>(sp => sp.GetRequiredService<IProcessPriorityStore>());
        // PWR-04：只读供电状态与处理器拓扑探针（状态页 / 诊断报告呈现，不参与核心选择）。
        services.AddSingleton<ISystemHardwareInspector, WindowsSystemHardwareInspector>();
        services.AddSingleton<IOptimizerStatusService, OptimizerStatusService>();
        // FEAT-04：只读诊断聚合（与状态查询同一批只读检查器 + 新的 ACL 只读检查适配器）。
        // Worker selfcheck 与工具页「生成报告」共用同一用例。
        services.AddSingleton<IDataDirectoryAclInspector, DataDirectoryAclInspector>();
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        // FEAT-17：诊断报告文件导出（UTF-8 无 BOM，内容 = 页面所见；写用户自选路径，非系统写入）。
        services.AddSingleton<DiagnosticsReportExporter>();
        // FEAT-05：健康中心一键修复（诊断 → 修复计划 → 逐项确认 → 执行 → 复检）。WMI 修复复用两条
        // 订阅 Refresher 的核对收敛，ACL 修复经适配器走供应器的"校验 → 修复 → 复核"。
        services.AddSingleton<IDataDirectoryAclRepairer, DataDirectoryAclRepairer>();
        services.AddSingleton<HealthRepairService>();
        // FEAT-01：优化事件面板的数据源。写入方是 Worker 回调（机器级事件记录），界面侧只读取最近若干条；
        // 与 JsonGameSettingsStore 同一形态 —— 格式与文件读写在 Core，路径来自机器级数据目录。
        services.AddSingleton<IOptimizationEventLog>(new JsonOptimizationEventLog(locations.OptimizationEventsPath));
        // FEAT-10：只读更新检查（查询 GitHub Releases 最新发布）与启动检查偏好（默认关）。
        // 检查只发一个公开 API GET、不携带本机标识；偏好存 HKLM\SOFTWARE\GameOptimizer\UpdateCheck，
        // 属于本工具机器级设置，不参与 IFEO / WMI / 电源计划等系统调度写入。
        services.AddSingleton<IReleaseFeed, GitHubReleaseFeed>();
        services.AddSingleton<UpdateCheckService>();
        services.AddSingleton<IUpdateCheckPreferences, RegistryUpdateCheckPreferences>();
        // FEAT-15：亲和性策略偏好（HKLM\SOFTWARE\GameOptimizer\AffinityPolicy，默认现行冻结规则）。
        // 只影响即时优化的掩码选择逻辑，不参与 IFEO / WMI / 电源计划等系统调度写入。
        services.AddSingleton<IAffinityPolicyPreferences, RegistryAffinityPolicyPreferences>();
        // FEAT-21：Foreign 订阅"只报告不接管"策略（机器级 HKLM 偏好，默认关）—— 四条核对 Refresher
        // 经可选构造参数自动获得同一端口，手工修复路径显式旁路（见 HealthRepairService）。
        services.AddSingleton<IWmiForeignSubscriptionPreferences, RegistryWmiForeignSubscriptionPreferences>();
        // FEAT-24：健康提醒卡的机器级关闭标记（HKLM\SOFTWARE\GameOptimizer\HealthReminder，
        // UpdateCheck 先例 —— 提醒推导零写入，写入只发生在用户显式点击关闭时）。
        services.AddSingleton<IHealthReminderPreferences, RegistryHealthReminderPreferences>();
        // FEAT-25：新会话通知（opt-in 默认关）—— 偏好存 HKLM 机器级键；App 内通知条形态
        //（开工评审定案，不走系统 toast：unpackaged 应用通知需要身份注册，与零系统写入验收面冲突）。
        // 监视器为单例，主窗口与事件页开关共用；不注册 UiBusyTracker（NET-01 先例）。
        services.AddSingleton<Core.Events.IEventNotificationPreferences, Windows.IO.RegistryEventNotificationPreferences>();
        services.AddSingleton<EventNotifications.EventNotificationWatcher>();
        services.AddSingleton<EventNotifications.IEventNotificationWatcher>(sp => sp.GetRequiredService<EventNotifications.EventNotificationWatcher>());
        // P5 页面与 ViewModel（页面单例：页面状态在导航间保留；系统访问全部经 Core 用例）。
        services.AddSingleton<StatusViewModel>();
        services.AddSingleton<AutoOptimizeViewModel>();
        services.AddSingleton<EventsViewModel>();
        services.AddSingleton<GamePriorityViewModel>();
        services.AddSingleton<ToolsViewModel>();
        services.AddSingleton<LogViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<StatusPage>();
        services.AddSingleton<AutoOptimizePage>();
        services.AddSingleton<EventsPage>();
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
        // ACL-01：供应器每次启动都校验并修复数据目录 ACL（含关键配置文件），修复动作与失败在此留痕。
        DataDirectoryProvisioner.LogResult(logger, provisioning, locations);
        logger.LogInformation("GameOptimizer App 启动，版本 {Version}", typeof(App).Assembly.GetName().Version?.ToString(3));

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// UI 线程未处理异常的最后一道兜底（ERR-03）。处置由 <see cref="UnhandledExceptionPolicy"/> 分类：
    /// 启动期（主窗口尚未创建）沿用既有可见报错 + 退出码 1；已知可恢复异常只记 Warning 并继续；
    /// 未知异常给出可见错误对话框，由用户选择“退出并重启”或“重新加载当前页继续”；
    /// 同一签名的未知异常在重复窗口内达到上限后只提示退出，避免异常循环。
    /// 处理器自身不得抛出：恢复流程另有独立兜底。
    /// </summary>
    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        var logger = _servicesDisposed
            ? null
            : Services?.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");

        args.Handled = true;

        UiExceptionDecision decision;
        try
        {
            decision = _exceptionPolicy.Classify(args.Exception, _mainWindow is not null);
        }
        catch (Exception policyFailure)
        {
            // 分类本身失败时不假设状态安全：按“未知”处理，至少给用户一条可见出口。
            logger?.LogCritical(policyFailure, "UI 异常分类失败，按未知异常处理：{Message}", args.Message);
            decision = new UiExceptionDecision(UiExceptionDisposition.Unknown, "unclassified", 1);
        }

        switch (decision.Disposition)
        {
            case UiExceptionDisposition.StartupFatal:
                // 主窗口尚未创建 = 启动期异常：只标记 Handled 会留下一个无窗口、静默退出的进程
                // （用户视角“双击无反应”，1.0.0 的 MainWindow XamlParseException 即如此）。
                logger?.LogCritical(args.Exception, "UI 未处理异常（启动期致命）：{Message}", args.Message);
                ShowStartupFailure(args);
                break;

            case UiExceptionDisposition.Recoverable:
                logger?.LogWarning(args.Exception, "UI 已知可恢复异常（继续运行）：{Message}", args.Message);
                break;

            default:
                logger?.LogCritical(args.Exception,
                    "UI 未处理异常（{Disposition}，同签名第 {RepeatCount} 次）：{Message}",
                    decision.Disposition, decision.RepeatCount, args.Message);
                HandleUnknownUiException(decision, args.Exception, logger);
                break;
        }
    }

    /// <summary>
    /// 启动期致命错误的可见报错（与 ERR-03 前逐字一致）：此时 ContentDialog 不可用（没有窗口），
    /// 用 Win32 MessageBox 给出可见报错后退出 1，绝不静默退出。
    /// </summary>
    private void ShowStartupFailure(Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        var logPath = Services?.GetService<IGameDataLocations>()?.GuiLogPath;
        var message = "GameOptimizer 启动失败：" + args.Message
            + (string.IsNullOrEmpty(logPath) ? string.Empty : $"{Environment.NewLine}{Environment.NewLine}详细信息见日志：{logPath}");
        MessageBoxW(IntPtr.Zero, message, "GameOptimizer", MbIconError | MbSystemModal);
        Environment.Exit(1);
    }

    /// <summary>
    /// 未知 / 状态不确定异常的可见恢复入口（ERR-03）：用户选“是”则退出并重启，选“否”则重新加载
    /// 当前页面后继续；重复次数达到上限或页面重载失败时只提供退出。任何一步失败都必须留下
    /// 可见提示或日志，不在无窗口 / 损坏状态下静默继续。
    /// </summary>
    private void HandleUnknownUiException(UiExceptionDecision decision, Exception exception, ILogger? logger)
    {
        if (Interlocked.Exchange(ref _exceptionDialogActive, 1) == 1)
        {
            logger?.LogWarning("异常恢复对话框已打开，本次异常只记录不重复弹窗：{Message}", exception.Message);
            return;
        }

        try
        {
            var logPath = _servicesDisposed ? null : Services?.GetService<IGameDataLocations>()?.GuiLogPath;
            var detail = exception.Message
                + (string.IsNullOrEmpty(logPath)
                    ? string.Empty
                    : $"{Environment.NewLine}{Environment.NewLine}详细信息见日志：{logPath}");

            if (decision.Disposition == UiExceptionDisposition.ExitRequired)
            {
                MessageBoxW(IntPtr.Zero,
                    $"同一界面错误在短时间内已出现 {decision.RepeatCount} 次，继续运行可能反复失败。"
                    + Environment.NewLine + Environment.NewLine + detail
                    + Environment.NewLine + Environment.NewLine + "点击“确定”退出程序，请重新启动。",
                    "GameOptimizer", MbIconError | MbSystemModal);
                Environment.Exit(1);
                return;
            }

            var choice = MessageBoxW(IntPtr.Zero,
                "GameOptimizer 界面遇到未预期错误，当前页面状态可能已不一致。"
                + Environment.NewLine + Environment.NewLine + detail
                + Environment.NewLine + Environment.NewLine
                + "选择“是”：退出并重启程序。"
                + Environment.NewLine
                + "选择“否”：重新加载当前页面后继续使用。",
                "GameOptimizer", MbIconError | MbSystemModal | MbYesNo);

            if (choice == MessageBoxResultYes)
            {
                // 新实例靠既有的 3 秒单实例等待接管互斥量：本进程随后立即退出，不会留下第二个常驻实例。
                if (!TryRestartApplication(logger))
                {
                    MessageBoxW(IntPtr.Zero,
                        "无法自动重启 GameOptimizer，请手动重新打开程序。",
                        "GameOptimizer", MbIconError | MbSystemModal);
                }

                Environment.Exit(1);
                return;
            }

            if (_mainWindow?.TryReloadCurrentPage() == true)
            {
                logger?.LogInformation("已按用户选择重新加载当前页面，界面继续运行");
                return;
            }

            MessageBoxW(IntPtr.Zero,
                "重新加载当前页面失败，请重新启动 GameOptimizer。",
                "GameOptimizer", MbIconError | MbSystemModal);
            Environment.Exit(1);
        }
        catch (Exception recoveryFailure)
        {
            // 恢复流程本身失败时不再假装可继续：记录后结束进程。
            logger?.LogCritical(recoveryFailure, "异常恢复流程本身失败，退出程序");
            Environment.Exit(1);
        }
        finally
        {
            Interlocked.Exchange(ref _exceptionDialogActive, 0);
        }
    }

    /// <summary>
    /// “退出并重启”的具体动作：以当前可执行文件启动一个新实例（同权限、无命令行参数）。
    /// 启动失败只返回 false，由调用方给出可见提示；不在此处吞掉失败。
    /// </summary>
    private static bool TryRestartApplication(ILogger? logger)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            logger?.LogError("无法自动重启：当前进程的可执行文件路径不可用");
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
            logger?.LogInformation("已请求重新启动：{Executable}", executable);
            return true;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "自动重启失败：{Executable}", executable);
            return false;
        }
    }

    private const uint MbIconError = 0x10;       // MB_ICONERROR
    private const uint MbIconInformation = 0x40; // MB_ICONINFORMATION（"已在运行"提示）
    private const uint MbSystemModal = 0x1000;   // MB_SYSTEMMODAL：置顶显示，避免被其他窗口遮挡而再次"看不到报错"
    private const uint MbYesNo = 0x04;           // MB_YESNO（ERR-03 未知异常：是 = 退出并重启，否 = 重新加载当前页）
    private const int MessageBoxResultYes = 6;   // IDYES

    /// <summary>
    /// 启动期致命错误的可见报错（无窗口时 ContentDialog 不可用）。源生成 UTF-16 封送 + 只从 System32
    /// 解析依赖（SEC-04：进程以 requireAdministrator 运行，默认 DLL 搜索顺序构成劫持面）。
    /// </summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        var logger = _servicesDisposed
            ? null
            : Services?.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");
        logger?.LogCritical(args.Exception, "未观察的任务异常");
        args.SetObserved();
    }
}
