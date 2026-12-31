using GameOptimizer.App.EventNotifications;
using GameOptimizer.App.ViewModels;

using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Compatibility;
using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Logging;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using GameOptimizer.Core.Support;
using GameOptimizer.Core.Updates;
using GameOptimizer.Windows.CrossClean;
using GameOptimizer.Windows.Discovery;
using GameOptimizer.Windows.Health;
using GameOptimizer.Windows.Broker;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;
using GameOptimizer.Windows.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App;

/// <summary>
/// 组合根的分域注册扩展（MAINT-15）：把原 <c>App.BuildServices</c> 单方法内的 83 处注册按层归位为
/// AddWindows（Core 接口的 Windows 适配器）→ AddCore（Core 用例与机器级数据）→ AddAppServices
/// （App 层编排与在途服务）→ AddViewModels → AddPages 五个扩展方法。注册内容与原单方法逐字一致
/// （注释随注册迁移）；ServiceCollection 的解析是惰性的，且原序列没有重复服务类型（接口转发都经
/// 工厂惰性解析到同一单例），按层归位不改变解析结果——由容器可解析性测试
/// （<c>App.Tests</c> 的 <c>ContainerResolvabilityTests</c>）与既有 ViewModel 矩阵锁定。
/// 页面仍是单例（页面状态在导航间保留）；系统访问全部经 Core 用例。
/// </summary>
internal static class AppComposition
{
    /// <summary>
    /// Core 接口的 Windows 适配器（约束 1：Windows 实现 Core 接口）。注册的实例
    /// （<paramref name="locations"/> / <paramref name="settingsStore"/>）由组合根创建，
    /// 与生产启动共用同一对象。
    /// </summary>
    internal static IServiceCollection AddWindows(this IServiceCollection services, ProgramDataLocations locations, JsonGameSettingsStore settingsStore)
    {
        services.AddSingleton<IGameDataLocations>(locations);
        services.AddSingleton<IPrivilegedBrokerClient>(sp =>
            new NamedPipeBrokerClient(sp.GetRequiredService<WorkerInstallation>().ExePath));
        services.AddSingleton<IProcessPriorityStore, IfeoPriorityStore>();
        services.AddSingleton<IProcessController, WindowsProcessController>();
        // FEAT-36：运行中进程的只读事实探针（优先级类 / 亲和性掩码 / 内存优先级 / 电源节流；
        // 一次 QUERY_LIMITED 句柄，字段级失败如实返回；不读映像路径，零写入）。
        services.AddSingleton<IRunningProcessInspector, WindowsRunningProcessInspector>();
        services.AddSingleton<ISystemInformation, WindowsSystemInformation>();
        services.AddSingleton<IWmiSubscriptionManager, WmiSubscriptionManager>();
        services.AddSingleton<LegacyWmiSubscriptionFinder>();
        services.AddSingleton<ILegacyWmiSubscriptionFinder>(sp => sp.GetRequiredService<LegacyWmiSubscriptionFinder>());
        services.AddSingleton<ILegacyWmiSubscriptionRemover>(sp => sp.GetRequiredService<LegacyWmiSubscriptionFinder>());
        services.AddSingleton<LegacyUserSettingsLocator>();
        services.AddSingleton<IPowerPlanAdapter, PowerPlanAdapter>();
        services.AddSingleton<IPowerPlanStateStore, PowerPlanStateStore>();
        services.AddSingleton<ILoLPathProber, LoLPathProber>();
        services.AddSingleton<IRunningProcessScanner, RunningProcessScanner>();
        services.AddSingleton<IProcessIdentityVerifier, WindowsProcessIdentityVerifier>();
        // FEAT-16：本机游戏只读扫描（卸载注册表 + 常见启动器目录），经 ProcessTargetPolicy 准入与进程名去重；
        // 加入列表仍走 GameSettingsService 的既有批量入口（预览 → 确认），扫描本身零系统写入。
        services.AddSingleton<IGameInstallationScanner, WindowsGameInstallationScanner>();
        // 状态查询链路（P2）：IProcessPriorityInspector 由 IfeoPriorityStore 同一单例实现。
        services.AddSingleton<IWmiSubscriptionInspector, WmiSubscriptionInspector>();
        services.AddSingleton<IWmiRecoveryInspector, WmiRecoveryInspector>();
        services.AddSingleton<IPowerPlanInspector, PowerPlanInspector>();
        services.AddSingleton<IProcessPriorityInspector>(sp => sp.GetRequiredService<IProcessPriorityStore>());
        // PWR-04：只读供电状态与处理器拓扑探针（状态页 / 诊断报告呈现，不参与核心选择）。
        services.AddSingleton<ISystemHardwareInspector, WindowsSystemHardwareInspector>();
        // FEAT-42：显式处理器组切片。默认优化路径不解析 / 调用该适配器；只有未来的
        // 组感知策略在确认拓扑与线程组一致后才可使用它。
        services.AddSingleton<IProcessorGroupAffinityController, WindowsProcessorGroupAffinityController>();
        // FEAT-29：只读系统体检探针（注册表 / powercfg /list / 拓扑的原始事实；零写入，
        // 归类在 Core 的 SystemHealthCheckService —— 与状态查询同一批只读检查器）。
        services.AddSingleton<ISystemHealthProbe, WindowsSystemHealthProbe>();
        // FEAT-04：只读诊断聚合（与状态查询同一批只读检查器 + 新的 ACL 只读检查适配器）。
        // Worker selfcheck 与工具页「生成报告」共用同一用例。
        services.AddSingleton<IDataDirectoryAclInspector, DataDirectoryAclInspector>();
        // FEAT-05：健康中心一键修复（诊断 → 修复计划 → 逐项确认 → 执行 → 复检）。WMI 修复复用两条
        // 订阅 Refresher 的核对收敛，ACL 修复经适配器走供应器的"校验 → 修复 → 复核"。
        services.AddSingleton<IDataDirectoryAclRepairer, DataDirectoryAclRepairer>();
        // FEAT-10：只读更新检查（查询 GitHub Releases 最新发布）与启动检查偏好（默认关）。
        // 检查只发一个公开 API GET、不携带本机标识；偏好存 HKLM\SOFTWARE\GameOptimizer\UpdateCheck，
        // 属于本工具机器级设置，不参与 IFEO / WMI / 电源计划等系统调度写入。
        services.AddSingleton<IReleaseFeed, GitHubReleaseFeed>();
        services.AddSingleton<IExplicitUpdateInstaller, GitHubExplicitUpdateInstaller>();
        services.AddSingleton<ExplicitUpdateService>();
        services.AddSingleton<IRulePackageSignatureVerifier, WindowsRulePackageSignatureVerifier>();
        services.AddSingleton<IUpdateCheckPreferences, RegistryUpdateCheckPreferences>();
        // FEAT-15：亲和性策略偏好（HKLM\SOFTWARE\GameOptimizer\AffinityPolicy，默认现行冻结规则）。
        // 只影响即时优化的掩码选择逻辑，不参与 IFEO / WMI / 电源计划等系统调度写入。
        services.AddSingleton<IAffinityPolicyPreferences, RegistryAffinityPolicyPreferences>();
        // FEAT-21：Foreign 订阅"只报告不接管"策略（机器级 HKLM 偏好，默认关）—— 四条核对 Refresher
        // 经可选构造参数自动获得同一端口，手工修复路径显式旁路（见 HealthRepairService）。
        services.AddSingleton<IWmiForeignSubscriptionPreferences, RegistryWmiForeignSubscriptionPreferences>();
        // FEAT-31：进程调度提示策略（机器级 HKLM 偏好，默认关 = 回调零调用）与两类调度提示控制器
        //（SetProcessInformation P/Invoke；App 只读写偏好与呈现，提示应用面在 Worker 回调）。
        services.AddSingleton<IProcessSchedulingPolicyPreferences, RegistryProcessSchedulingPolicyPreferences>();
        services.AddSingleton<WindowsProcessSchedulingController>();
        services.AddSingleton<IProcessPowerThrottlingController>(sp => sp.GetRequiredService<WindowsProcessSchedulingController>());
        services.AddSingleton<IProcessMemoryPriorityController>(sp => sp.GetRequiredService<WindowsProcessSchedulingController>());
        // FEAT-32：IFEO 漂移自愈偏好（机器级 HKLM 偏好，默认关 = 启动维护零查询零写入）；
        // 修复用例本体（Core）经既有快照 / 写入路径重写，Foreign 只报告不接管。
        services.AddSingleton<IIfeoDriftRepairPreferences, RegistryIfeoDriftRepairPreferences>();
        // FEAT-33：部署体检 —— 首次运行提示偏好（HKLM 机器级键）与演练的 Worker 试运行适配器
        //（启动一次真实 Worker 并等退出码，超时杀整棵树；输出只排空不解析）。
        services.AddSingleton<IDeploymentWizardPreferences, RegistryDeploymentWizardPreferences>();
        services.AddSingleton<IWorkerProcessRunner, WorkerProcessRunner>();
        // FEAT-24：健康提醒卡的机器级关闭标记（HKLM\SOFTWARE\GameOptimizer\HealthReminder，
        // UpdateCheck 先例 —— 提醒推导零写入，写入只发生在用户显式点击关闭时）。
        services.AddSingleton<IHealthReminderPreferences, RegistryHealthReminderPreferences>();
        // FEAT-37：回调心跳偏好（HKLM\SOFTWARE\GameOptimizer\Heartbeat，默认开、阈值 7 天）——
        // 关闭时状态页与健康提醒都不读事件记录（零查询）；时延来自事件记录派生，无第二写语义。
        services.AddSingleton<IHeartbeatPreferences, RegistryHeartbeatPreferences>();
        // FEAT-25：新会话通知（opt-in 默认关）—— 偏好存 HKLM 机器级键；App 内通知条形态
        //（产品决定不走系统 toast：unpackaged 应用通知需要身份注册，与零系统写入验收面冲突）。
        services.AddSingleton<Core.Events.IEventNotificationPreferences, RegistryEventNotificationPreferences>();
        return services;
    }

    /// <summary>
    /// Core 用例与机器级数据（Core 实现的接口与纯 Core 服务；捕获 <paramref name="settingsStore"/>
    /// 的工厂与原组合根逐字一致）。数据目录供应（ACL-01）不在此列——它先于容器运行
    /// （见 <c>App.BuildServices</c>）。
    /// </summary>
    internal static IServiceCollection AddCore(this IServiceCollection services, ProgramDataLocations locations, JsonGameSettingsStore settingsStore)
    {
        services.AddSingleton<IGameSettingsStore>(settingsStore);
        // FEAT-37：心跳判定基准时刻走 TimeProvider（与事件统计的注入时钟同口径），生产用系统时钟。
        services.AddSingleton(TimeProvider.System);
        // P6：旧版用户级配置 → 机器级配置目录的一次性导入（仅机器级配置不存在时执行）。
        services.AddSingleton(new LegacyUserSettingsImporter(locations.GamesJsonPath, settingsStore));
        // P3 优化功能用例（系统访问全部经 Core 接口 → Windows 适配器；P5 页面按需消费）。
        services.AddSingleton<AntiCheatSubscriptionService>();
        services.AddSingleton<WmiLegacySubscriptionMigrator>();
        // P4：订阅回调指向安装布局内的 Worker（NSIS 安装到 <App 目录>\Worker）；
        // 迁移在首次启动时后台执行。卸载清理不在 App 注册（由安装程序调用 Worker uninstall 命令）。
        services.AddSingleton(WorkerInstallation.FromAppBase());
        services.AddSingleton<GameSettingsService>();
        services.AddSingleton<RulePackageService>();
        // FEAT-03：配置导出 / 导入用例（读写机器级 games.json；导入写盘前先备份，成功后经订阅核对协调器
        // 按变更分节核对订阅，与页面保存同一条收敛路径）。构造点在协调器注册之后解析，故用工厂注册。
        services.AddSingleton(sp => new SettingsTransferService(
            settingsStore,
            sp.GetRequiredService<SubscriptionReconciliationCoordinator>()));
        services.AddSingleton<GamePriorityService>();
        // FEAT-18：运行时"立即优化"与 Worker 回调同一套身份约束核验（条目带安装目录约束时查映像路径）。
        services.AddSingleton<RuntimeOptimizationService>();
        // FEAT-36：运行态生效核对（只读；复用运行时优化的期望口径与身份约束，零写入、零事件记录、不轮询）。
        services.AddSingleton<RuntimeVerificationService>();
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
        // FEAT-35：配置急救与备份管理（games.json 备份清单 / 预览 / 恢复 / 清理；恢复走配置写入工作单元，
        // 只在 %ProgramData% 内做文件操作，零系统写入）。
        services.AddSingleton(sp => new SettingsBackupService(
            locations,
            settingsStore,
            sp.GetRequiredService<SubscriptionReconciliationCoordinator>()));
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
        services.AddSingleton<GameDiscoveryService>();
        // P5：一键全开编排（步骤进度 + 撤销）。
        services.AddSingleton<OneClickOptimizationService>();
        services.AddSingleton<IOptimizerStatusService, OptimizerStatusService>();
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        // FEAT-40：只读兼容性知识库映射，消费同一份结构化诊断，不新增系统查询或写入路径。
        services.AddSingleton<ICompatibilityReportService, CompatibilityReportService>();
        // FEAT-29：只读系统体检归类用例（事实 → 逐项结构化结论）；工具页卡片与诊断报告分节共用。
        services.AddSingleton<SystemHealthCheckService>();
        // FEAT-17：诊断报告文件导出（UTF-8 无 BOM，内容 = 页面所见；写用户自选路径，非系统写入）。
        services.AddSingleton<DiagnosticsReportExporter>();
        // FEAT-30：游戏会话报告文件导出（Markdown UTF-8 无 BOM / CSV UTF-8 带 BOM，内容 = 页面所见；
        // 写用户自选路径，非系统写入）。
        services.AddSingleton<SessionReportExporter>();
        // FEAT-39：支持包只读聚合与脱敏原子导出；预览文本与确认写入共用同一份 Core 内容。
        services.AddSingleton<SupportPackageService>();
        services.AddSingleton<HealthRepairService>();
        // FEAT-01：优化事件面板的数据源。写入方是 Worker 回调（机器级事件记录），界面侧只读取最近若干条；
        // 与 JsonGameSettingsStore 同一形态 —— 格式与文件读写在 Core，路径来自机器级数据目录。
        services.AddSingleton<IOptimizationEventLog>(new JsonOptimizationEventLog(locations.OptimizationEventsPath));
        // FEAT-32：IFEO 漂移可选自愈（启动维护最后一步；Worker 无此入口，避免回调写放大）。
        // 复用 IProcessPriorityStore 的既有快照 / 写入路径与 CFG-01 配置门；重写经同一份事件记录留痕。
        services.AddSingleton<IfeoDriftRepairService>();
        // FEAT-33：部署体检（复用只读诊断聚合折算部署视角的逐面结论）与受控自检演练
        //（临时订阅走既有 WMI-01 事务与全局互斥；WQL 永不触发，结束精确清理）。
        services.AddSingleton<DeploymentCheckService>();
        services.AddSingleton<CallbackDrillService>();
        services.AddSingleton<UpdateCheckService>();
        // FEAT-38：恢复中心复用四条既有订阅服务 / Refresher，不创建第二套 WMI 写入语义。
        services.AddSingleton<WmiRecoveryCenterService>();
        return services;
    }

    /// <summary>App 层编排与在途服务（启动维护、延迟关窗计数、新会话通知监视器）。</summary>
    internal static IServiceCollection AddAppServices(this IServiceCollection services, JsonGameSettingsStore settingsStore)
    {
        services.AddSingleton<IExternalLinkLauncher, ShellExternalLinkLauncher>();

        // MAINT-11：启动维护编排（导入 / 迁移 / 核对的折算与日志单源）；候选探测在组合根接线
        // （SEC-02 生产口径：当前用户 + 安装目录 + 其他用户仅元数据），导入器内保持信任边界。
        services.AddSingleton(sp => new StartupMaintenanceService(
            sp.GetRequiredService<LegacyUserSettingsImporter>(),
            sp.GetRequiredService<WmiLegacySubscriptionMigrator>(),
            sp.GetRequiredService<WorkerInstallation>(),
            settingsStore,
            sp.GetRequiredService<SubscriptionReconciliationCoordinator>(),
            sp.GetRequiredService<IfeoDriftRepairService>(),
            () => sp.GetRequiredService<LegacyUserSettingsLocator>().FindCandidates(
                installDirectory: AppContext.BaseDirectory,
                includeOtherUserProfiles: true)));
        // P5：UI 在途操作计数（延迟窗口关闭）；跨 ViewModel 系统写入串行协调（只读刷新不经此门）。
        services.AddSingleton<UiBusyTracker>();
        services.AddSingleton<SystemWriteCoordinator>();
        // FEAT-25：监视器为单例，主窗口与事件页开关共用；不注册 UiBusyTracker（NET-01 先例）。
        services.AddSingleton<EventNotificationWatcher>();
        services.AddSingleton<IEventNotificationWatcher>(sp => sp.GetRequiredService<EventNotificationWatcher>());
        return services;
    }

    /// <summary>页面 ViewModel（状态回填 / 忙碌门控 / 订阅开关等交互语义的全部消费面）。</summary>
    internal static IServiceCollection AddViewModels(this IServiceCollection services)
    {
        services.AddSingleton<StatusViewModel>();
        services.AddSingleton<AutoOptimizeViewModel>();
        services.AddSingleton<EventsViewModel>();
        services.AddSingleton<GamePriorityViewModel>();
        services.AddSingleton<ToolsViewModel>();
        services.AddSingleton<LogViewModel>();
        services.AddSingleton<AboutViewModel>();
        return services;
    }

    /// <summary>页面与主窗口（XAML 代码后置，根命名空间；页面单例，构造只装配 ViewModel）。</summary>
    internal static IServiceCollection AddPages(this IServiceCollection services)
    {
        services.AddSingleton<StatusPage>();
        services.AddSingleton<AutoOptimizePage>();
        services.AddSingleton<EventsPage>();
        services.AddSingleton<ToolsPage>();
        services.AddSingleton<ToolsChecksPage>();
        services.AddSingleton<ToolsReportsPage>();
        services.AddSingleton<ToolsRecoveryPage>();
        services.AddSingleton<ToolsCleanupPage>();
        services.AddSingleton<GamePriorityPage>();
        services.AddSingleton<LogPage>();
        services.AddSingleton<AboutPage>();
        services.AddSingleton<MainWindow>();
        return services;
    }
}
