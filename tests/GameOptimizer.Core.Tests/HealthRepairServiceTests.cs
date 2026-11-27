using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 健康中心 / 一键修复用例（FEAT-05）：计划由诊断报告只读推导（不触碰 WMI / ACL 写路径），
/// 执行只跑用户勾选的条目并逐项如实报告 —— 订阅修复经 Refresher 核对收敛（WMI-01 / WMI-02 语义），
/// ACL 修复经端口委托供应器（ACL-01 语义）。重点锁定：不自动修复、CFG-01 门禁、失败不阻断其余条目。
/// </summary>
public sealed class HealthRepairServiceTests
{
    private const string WorkerPath = @"C:\App\Worker\GameOptimizer.Worker.exe";

    private static readonly OptimizerSettings Config = new()
    {
        Games = [new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
        AntiCheat = [new() { Name = "反作弊", Process = "SGuard64", Priority = AntiCheatPriority.Idle }],
    };

    private static WorkerCallbackCommand AntiCheatCallback() =>
        WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

    private static WorkerCallbackCommand GameAffinityCallback() =>
        WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity);

    private static WorkerCallbackCommand GameExitCallback() =>
        WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandRestorePowerPlan);

    private static WorkerCallbackCommand GameLaunchCallback() =>
        WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandActivatePowerPlan);

    private static string ExpectedAntiCheatQuery => AntiCheatSubscriptionService.BuildQuery(Config.AntiCheat);

    private static string ExpectedGameAffinityQuery => GameAffinitySubscriptionService.BuildQuery(Config.Games);

    private static string ExpectedGameExitQuery => GameExitSubscriptionService.BuildQuery(Config.Games);

    private static string ExpectedGameLaunchQuery => GameLaunchSubscriptionService.BuildQuery(Config.Games);

    [Fact]
    public void BuildPlan_PartialSubscriptions_OffersRepairItemsWithoutTouchingSystem()
    {
        var manager = new FakeManager();
        var service = CreateService(manager);
        var report = Report(ReportParts.PartialAntiCheat(), ReportParts.PartialGameAffinity());

        var plan = service.BuildPlan(report);

        Assert.Equal(2, plan.Items.Count);
        Assert.Empty(plan.Findings);
        var antiCheat = Assert.Single(plan.Items, i => i.Id == HealthRepairService.AntiCheatWmiItemId);
        Assert.Equal(SystemChangeKind.RepairAntiCheatSubscription, antiCheat.Kind);
        Assert.Equal(WmiSubscriptionCompleteness.Partial, antiCheat.SubscriptionCompleteness);
        Assert.Equal("filter=True，consumer=False，binding=False", antiCheat.SubscriptionParts);
        Assert.Equal(1, antiCheat.TargetCount);
        Assert.All(plan.Items, i => Assert.False(i.IsContentDrift));
        Assert.Equal(0, manager.InspectCalls);
        Assert.Empty(manager.CreateCalls);
    }

    [Fact]
    public void BuildPlan_ContentDriftedSubscription_OffersRepairItem()
    {
        var service = CreateService(new FakeManager());
        var report = Report(ReportParts.CompleteAntiCheat("OLD-QUERY", AntiCheatCallback().CommandLine));

        var plan = service.BuildPlan(report);

        var item = Assert.Single(plan.Items);
        Assert.Equal(HealthRepairService.AntiCheatWmiItemId, item.Id);
        Assert.True(item.IsContentDrift);
        Assert.Equal(WmiSubscriptionCompleteness.Complete, item.SubscriptionCompleteness);
        Assert.Equal(1, item.TargetCount);
        Assert.Empty(plan.Findings);
    }

    [Fact]
    public void BuildPlan_CompleteSubscriptionWithEmptyTargets_OffersDisableItem()
    {
        var emptyConfig = new OptimizerSettings { Games = [], AntiCheat = [] };
        var service = CreateService(new FakeManager(), settings: emptyConfig);
        var report = Report(ReportParts.CompleteAntiCheat(ExpectedAntiCheatQuery, AntiCheatCallback().CommandLine));

        var plan = service.BuildPlan(report);

        var item = Assert.Single(plan.Items);
        Assert.Equal(HealthRepairService.AntiCheatWmiItemId, item.Id);
        Assert.Equal(0, item.TargetCount);
        Assert.False(item.IsContentDrift);
    }

    /// <summary>
    /// FEAT-07：诊断报告的订阅分节携带生成时的内容归类结论（ContentCompleteness），
    /// 但计划一律按当前配置重新 <see cref="WmiSubscriptionState.Classify"/> —— 报告里
    /// "当时一致"而现网内容已漂移时，修复项仍然给出。
    /// </summary>
    [Fact]
    public void BuildPlan_StoredContentClassificationIsNotTrusted_ReclassifiesWithFreshConfig()
    {
        var service = CreateService(new FakeManager());
        var stale = ReportParts.CompleteAntiCheat("现网已漂移的 WQL", AntiCheatCallback().CommandLine)
            .WithContentClassification(ExpectedAntiCheatQuery, AntiCheatCallback().CommandLine);

        var plan = service.BuildPlan(Report(stale));

        var item = Assert.Single(plan.Items);
        Assert.Equal(HealthRepairService.AntiCheatWmiItemId, item.Id);
        Assert.True(item.IsContentDrift);
        Assert.Equal(1, item.TargetCount);
    }

    [Fact]
    public void BuildPlan_HealthyMachine_ProducesEmptyPlan()
    {
        var service = CreateService(new FakeManager());
        var report = Report(
            ReportParts.CompleteAntiCheat(ExpectedAntiCheatQuery, AntiCheatCallback().CommandLine),
            ReportParts.CompleteGameAffinity(ExpectedGameAffinityQuery, GameAffinityCallback().CommandLine));

        var plan = service.BuildPlan(report);

        Assert.Empty(plan.Items);
        Assert.Empty(plan.Findings);
    }

    [Fact]
    public void BuildPlan_AbsentSubscription_OffersNothing()
    {
        // 修复不负责启用：未开启的订阅是自动优化页开关的职责，健康中心不生成条目。
        var service = CreateService(new FakeManager());

        var plan = service.BuildPlan(Report());

        Assert.Empty(plan.Items);
        Assert.Empty(plan.Findings);
    }

    // ---- FEAT-27：退出还原 / 启动激活两条 opt-in 订阅纳入修复计划 ----

    [Fact]
    public void BuildPlan_DisabledOptInSubscriptionsAmongHealthyCreationSubs_OffersNothing()
    {
        // FEAT-27 定案：opt-in 订阅"未开启 + Absent"是正常态、不出修复项（修复不负责启用），
        // 即便两条创建订阅健康运行 —— Absent 完整度不落入修复项分支。
        var service = CreateService(new FakeManager());
        var report = Report(
            ReportParts.CompleteAntiCheat(ExpectedAntiCheatQuery, AntiCheatCallback().CommandLine),
            ReportParts.CompleteGameAffinity(ExpectedGameAffinityQuery, GameAffinityCallback().CommandLine));

        var plan = service.BuildPlan(report);

        Assert.Empty(plan.Items);
        Assert.Empty(plan.Findings);
    }

    [Fact]
    public void BuildPlan_PartialGameExitSubscription_OffersRepairItem()
    {
        // 订阅存在（用户已开启）但结构不完整 → 与创建订阅同一规则出修复项。
        var service = CreateService(new FakeManager());

        var plan = service.BuildPlan(Report(gameExit: ReportParts.PartialGameExit()));

        var item = Assert.Single(plan.Items);
        Assert.Equal(HealthRepairService.GameExitWmiItemId, item.Id);
        Assert.Equal(SystemChangeKind.RepairGameExitSubscription, item.Kind);
        Assert.Equal(WmiSubscriptionCompleteness.Partial, item.SubscriptionCompleteness);
        Assert.Equal(1, item.TargetCount);
        Assert.Empty(plan.Findings);
    }

    [Fact]
    public void BuildPlan_DriftedGameExitSubscription_OffersContentDriftItem()
    {
        // 订阅存在但内容与当前配置不一致（旧 WQL / 回调指向其他程序）→ 内容漂移修复项。
        var service = CreateService(new FakeManager());

        var plan = service.BuildPlan(Report(gameExit: ReportParts.CompleteGameExit("旧 WQL", GameExitCallback().CommandLine)));

        var item = Assert.Single(plan.Items);
        Assert.Equal(HealthRepairService.GameExitWmiItemId, item.Id);
        Assert.True(item.IsContentDrift);
        Assert.Equal(WmiSubscriptionCompleteness.Complete, item.SubscriptionCompleteness);
        Assert.Equal(1, item.TargetCount);
    }

    [Fact]
    public void BuildPlan_GameExitAllGamesExcluded_OffersDisableItem()
    {
        // FEAT-19：全部游戏被条目排除（不参与退出还原）→ 没有可监控目标，订阅应禁用
        //（执行按空列表分派，不是内容漂移）。
        var excluded = new OptimizerSettings
        {
            Games = [new()
            {
                Name = "游戏一",
                Process = "game1.exe",
                Cpu = CpuPriority.High,
                Io = IoPriority.High,
                ExitRestoreParticipation = GamePowerPlanParticipation.Exclude,
            }],
            AntiCheat = Config.AntiCheat,
        };
        var service = CreateService(new FakeManager(), settings: excluded);

        var plan = service.BuildPlan(Report(gameExit: ReportParts.CompleteGameExit("旧 WQL", GameExitCallback().CommandLine)));

        var item = Assert.Single(plan.Items);
        Assert.Equal(HealthRepairService.GameExitWmiItemId, item.Id);
        Assert.Equal(0, item.TargetCount);
        Assert.False(item.IsContentDrift);
    }

    [Fact]
    public void BuildPlan_PartialGameLaunchSubscription_OffersRepairItem()
    {
        var service = CreateService(new FakeManager());

        var plan = service.BuildPlan(Report(gameLaunch: ReportParts.PartialGameLaunch()));

        var item = Assert.Single(plan.Items);
        Assert.Equal(HealthRepairService.GameLaunchWmiItemId, item.Id);
        Assert.Equal(SystemChangeKind.RepairGameLaunchSubscription, item.Kind);
        Assert.Equal(WmiSubscriptionCompleteness.Partial, item.SubscriptionCompleteness);
        Assert.Equal(1, item.TargetCount);
        Assert.Empty(plan.Findings);
    }

    [Fact]
    public void Execute_GameExitRepair_ConvergesThroughRefresherWithRestoreCallback()
    {
        // 执行经退出还原 Refresher 的既有核对路径（WMI-01 / WMI-02），回调指向 restore-power-plan。
        var manager = new FakeManager();
        manager.Seed(ReportParts.PartialGameExit());
        var service = CreateService(manager);
        var plan = service.BuildPlan(Report(gameExit: ReportParts.PartialGameExit()));

        var result = service.Execute(plan, [HealthRepairService.GameExitWmiItemId]);

        var item = Assert.Single(result.Items);
        Assert.True(item.Succeeded);
        var request = Assert.Single(manager.CreateCalls);
        Assert.Equal(KnownIdentifiers.GameExitWmiFilterName, request.FilterName);
        Assert.Equal(ExpectedGameExitQuery, request.Query);
        Assert.Equal(GameExitCallback().CommandLine, request.ConsumerCommandLineTemplate);
    }

    [Fact]
    public void Execute_GameLaunchRepair_ConvergesThroughRefresherWithActivateCallback()
    {
        // 执行经启动激活 Refresher 的既有核对路径，回调指向 activate-power-plan。
        var manager = new FakeManager();
        manager.Seed(ReportParts.PartialGameLaunch());
        var service = CreateService(manager);
        var plan = service.BuildPlan(Report(gameLaunch: ReportParts.PartialGameLaunch()));

        var result = service.Execute(plan, [HealthRepairService.GameLaunchWmiItemId]);

        var item = Assert.Single(result.Items);
        Assert.True(item.Succeeded);
        var request = Assert.Single(manager.CreateCalls);
        Assert.Equal(KnownIdentifiers.GameLaunchWmiFilterName, request.FilterName);
        Assert.Equal(ExpectedGameLaunchQuery, request.Query);
        Assert.Equal(GameLaunchCallback().CommandLine, request.ConsumerCommandLineTemplate);
    }

    [Fact]
    public void BuildPlan_AclDrift_OffersSingleAclItem()
    {
        var service = CreateService(new FakeManager());
        var drifted = new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = false,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        };

        var plan = service.BuildPlan(Report(dataDirectoryAcl: drifted));

        var item = Assert.Single(plan.Items);
        Assert.Equal(HealthRepairService.DataDirectoryAclItemId, item.Id);
        Assert.Equal(SystemChangeKind.RepairDataDirectoryAcl, item.Kind);
        Assert.Same(drifted, item.DataDirectoryAcl);
    }

    [Fact]
    public void BuildPlan_UnreadableConfig_SuppressesWmiItemsAndReportsFinding()
    {
        // CFG-01：配置不可读时订阅保持原样 —— 不生成订阅修复项（按默认列表收敛会静默改写 WQL），
        // 但 ACL 修复不依赖配置内容，仍然可用。
        var store = new FakeStore(SettingsLoadOutcome.Corrupt);
        var service = CreateService(new FakeManager(), settingsStore: store);
        var report = Report(ReportParts.PartialAntiCheat(), dataDirectoryAcl: ReportParts.DriftedAcl());

        var plan = service.BuildPlan(report);

        Assert.DoesNotContain(plan.Items, i => i.Kind is SystemChangeKind.RepairAntiCheatSubscription
            or SystemChangeKind.RepairGameAffinitySubscription);
        var acl = Assert.Single(plan.Items);
        Assert.Equal(HealthRepairService.DataDirectoryAclItemId, acl.Id);
        Assert.Contains(plan.Findings, f => f.Kind == SystemHealthFindingKind.ConfigUnusable);
    }

    [Fact]
    public void BuildPlan_WorkerMissing_ReportsManualFinding()
    {
        var service = CreateService(new FakeManager());
        var report = Report(worker: new WorkerDiagnostics(WorkerPath, Exists: false));

        var plan = service.BuildPlan(report);

        Assert.Empty(plan.Items);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal(SystemHealthFindingKind.WorkerMissing, finding.Kind);
        Assert.Equal(WorkerPath, finding.Detail);
    }

    [Fact]
    public void BuildPlan_SubscriptionQueryFailed_ProducesFindingNotItem()
    {
        var service = CreateService(new FakeManager());
        var report = Report(ReportParts.FailedAntiCheat("WMI 不可用"));

        var plan = service.BuildPlan(report);

        Assert.Empty(plan.Items);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal(SystemHealthFindingKind.SubscriptionQueryFailed, finding.Kind);
        Assert.Equal("WMI 不可用", finding.Detail);
    }

    [Fact]
    public void BuildPlan_DataDirectoryMissing_ProducesFindingNotItem()
    {
        var service = CreateService(new FakeManager());
        var report = Report(dataDirectoryAcl: new DataDirectoryAclStatus { DirectoryExists = false });

        var plan = service.BuildPlan(report);

        Assert.Empty(plan.Items);
        Assert.Contains(plan.Findings, f => f.Kind == SystemHealthFindingKind.DataDirectoryMissing);
    }

    [Fact]
    public void BuildPlan_ForeignSameNamePowerPlan_ProducesFinding()
    {
        var service = CreateService(new FakeManager());
        var report = Report(powerPlan: new PowerPlanStatus
        {
            Exists = false,
            ForeignSameNameGuid = "00000000-0000-0000-0000-000000000001",
        });

        var plan = service.BuildPlan(report);

        Assert.Empty(plan.Items);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal(SystemHealthFindingKind.PowerPlanNameConflict, finding.Kind);
    }

    [Fact]
    public void Execute_RunsOnlySelectedItems()
    {
        var manager = new FakeManager();
        manager.Seed(ReportParts.PartialAntiCheat());
        var acl = new FakeAclRepairer();
        var service = CreateService(manager, aclRepairer: acl);
        var plan = service.BuildPlan(Report(ReportParts.PartialAntiCheat(), dataDirectoryAcl: ReportParts.DriftedAcl()));

        var result = service.Execute(plan, [HealthRepairService.AntiCheatWmiItemId]);

        var item = Assert.Single(result.Items);
        Assert.True(item.Succeeded);
        Assert.Equal(HealthRepairService.AntiCheatWmiItemId, item.Id);
        Assert.Single(manager.CreateCalls);
        Assert.Equal(0, acl.Calls);
    }

    [Fact]
    public void Execute_RebuildUsesCurrentConfigQueryAndCallback()
    {
        var manager = new FakeManager();
        manager.Seed(ReportParts.PartialAntiCheat());
        var service = CreateService(manager);
        var plan = service.BuildPlan(Report(ReportParts.PartialAntiCheat()));

        service.Execute(plan, [HealthRepairService.AntiCheatWmiItemId]);

        var request = Assert.Single(manager.CreateCalls);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, request.FilterName);
        Assert.Equal(ExpectedAntiCheatQuery, request.Query);
        Assert.Equal(AntiCheatCallback().CommandLine, request.ConsumerCommandLineTemplate);
    }

    [Fact]
    public void Execute_FailedSubscriptionRepair_ReportsFailureAndStillRunsAcl()
    {
        // 失败保留旧状态由 WMI-01 的快照恢复承担；本层锁定：失败如实上报、不阻断其余条目，
        // 且恢复结局以结构化字段透传（WMI-04，消费方不必解析中文）。
        var manager = new FakeManager
        {
            OnCreate = _ => WmiOperationResult.Fail(
                "WMI 写入失败；旧订阅恢复失败（需人工处理）",
                WmiSubscriptionRestoreOutcome.RestoreFailed),
        };
        manager.Seed(ReportParts.PartialAntiCheat());
        var acl = new FakeAclRepairer();
        var service = CreateService(manager, aclRepairer: acl);
        var plan = service.BuildPlan(Report(ReportParts.PartialAntiCheat(), dataDirectoryAcl: ReportParts.DriftedAcl()));

        var result = service.Execute(plan, [HealthRepairService.AntiCheatWmiItemId, HealthRepairService.DataDirectoryAclItemId]);

        Assert.True(result.HasFailures);
        Assert.Equal(2, result.Items.Count);
        var antiCheat = result.Items.Single(i => i.Id == HealthRepairService.AntiCheatWmiItemId);
        Assert.False(antiCheat.Succeeded);
        Assert.Contains("WMI 写入失败", antiCheat.Message);
        Assert.Equal(WmiSubscriptionRestoreOutcome.RestoreFailed, antiCheat.RestoreOutcome);
        Assert.Equal(1, acl.Calls);
    }

    [Fact]
    public void Execute_EmptyTargets_DisablesSubscriptionInsteadOfRebuilding()
    {
        var manager = new FakeManager();
        manager.Seed(ReportParts.CompleteAntiCheat(ExpectedAntiCheatQuery, AntiCheatCallback().CommandLine));
        var emptyConfig = new OptimizerSettings { Games = [], AntiCheat = [] };
        var service = CreateService(manager, settings: emptyConfig);
        var report = Report(ReportParts.CompleteAntiCheat(ExpectedAntiCheatQuery, AntiCheatCallback().CommandLine));
        var plan = service.BuildPlan(report);

        var result = service.Execute(plan, [HealthRepairService.AntiCheatWmiItemId]);

        var item = Assert.Single(result.Items);
        Assert.True(item.Succeeded);
        Assert.Empty(manager.CreateCalls);
        var removed = Assert.Single(manager.RemoveCalls);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, removed.FilterName);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiConsumerName, removed.ConsumerName);
    }

    [Fact]
    public void Execute_UnreadableConfig_AclRepairStillAvailable()
    {
        // CFG-01 的分层口径：配置不可读时计划层不生成订阅修复项（BuildPlan 用例锁定），
        // 执行层由 Refresher 自身拒绝写入；ACL 修复不依赖配置内容，不受该门禁影响。
        var manager = new FakeManager();
        var store = new FakeStore(SettingsLoadOutcome.Transient);
        var acl = new FakeAclRepairer();
        var service = CreateService(manager, aclRepairer: acl, settingsStore: store);
        var plan = service.BuildPlan(Report(ReportParts.PartialAntiCheat(), dataDirectoryAcl: ReportParts.DriftedAcl()));

        var result = service.Execute(plan, [HealthRepairService.DataDirectoryAclItemId]);

        var item = Assert.Single(result.Items);
        Assert.True(item.Succeeded);
        Assert.Equal(1, acl.Calls);
        Assert.Empty(manager.CreateCalls);
        Assert.Empty(manager.RemoveCalls);
    }

    [Fact]
    public void Execute_AclRepairFailure_ReportsFailure()
    {
        var acl = new FakeAclRepairer { Result = DataDirectoryRepairResult.Fail("拒绝访问") };
        var service = CreateService(new FakeManager(), aclRepairer: acl);
        var plan = service.BuildPlan(Report(dataDirectoryAcl: ReportParts.DriftedAcl()));

        var result = service.Execute(plan, [HealthRepairService.DataDirectoryAclItemId]);

        var item = Assert.Single(result.Items);
        Assert.False(item.Succeeded);
        Assert.Contains("拒绝访问", item.Message);
    }

    [Fact]
    public void Execute_AclRepairStillNotHardened_ReportsFailureNotSuccess()
    {
        var notHardened = new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = false,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        };
        var acl = new FakeAclRepairer
        {
            Result = new DataDirectoryRepairResult(true, false, true, false, [], [], notHardened, null),
        };
        var service = CreateService(new FakeManager(), aclRepairer: acl);
        var plan = service.BuildPlan(Report(dataDirectoryAcl: ReportParts.DriftedAcl()));

        var result = service.Execute(plan, [HealthRepairService.DataDirectoryAclItemId]);

        var item = Assert.Single(result.Items);
        Assert.False(item.Succeeded);
        Assert.Contains("仍未达标", item.Message);
    }

    [Fact]
    public void Execute_AclRepairAlreadyHardened_ReportsZeroWriteSuccess()
    {
        var acl = new FakeAclRepairer();
        var service = CreateService(new FakeManager(), aclRepairer: acl);
        var plan = service.BuildPlan(Report(dataDirectoryAcl: ReportParts.DriftedAcl()));

        var result = service.Execute(plan, [HealthRepairService.DataDirectoryAclItemId]);

        var item = Assert.Single(result.Items);
        Assert.True(item.Succeeded);
        Assert.Contains("零写入", item.Message);
    }

    [Fact]
    public void Execute_UnexpectedException_FoldsIntoFailedItem()
    {
        var manager = new FakeManager { OnInspect = new InvalidOperationException("WMI 崩溃") };
        var service = CreateService(manager);
        var plan = service.BuildPlan(Report(ReportParts.PartialAntiCheat()));

        var result = service.Execute(plan, [HealthRepairService.AntiCheatWmiItemId]);

        var item = Assert.Single(result.Items);
        Assert.False(item.Succeeded);
        Assert.Contains("WMI 崩溃", item.Message);
    }

    [Fact]
    public void Execute_NoSelection_ExecutesNothing()
    {
        var manager = new FakeManager();
        var service = CreateService(manager);
        var plan = service.BuildPlan(Report(ReportParts.PartialAntiCheat()));

        var result = service.Execute(plan, []);

        Assert.Empty(result.Items);
        Assert.False(result.HasFailures);
        Assert.Empty(manager.CreateCalls);
    }

    /// <summary>
    /// FEAT-21：手工修复是用户逐项确认的显式重建 —— 即使"Foreign 只报告"策略已开启，
    /// 修复仍按当前配置重建 Foreign 订阅（修复路径显式旁路策略位）。
    /// </summary>
    [Fact]
    public void Execute_ForeignPolicyOn_AntiCheatRepairStillRebuildsForeign()
    {
        var manager = new FakeManager();
        manager.Seed(ReportParts.CompleteAntiCheat("现网已漂移的 WQL", AntiCheatCallback().CommandLine));
        var policy = new FakeForeignPolicy { ReportForeignOnly = true };
        var service = CreateService(manager, foreignPolicy: policy);
        var plan = service.BuildPlan(Report(ReportParts.CompleteAntiCheat("现网已漂移的 WQL", AntiCheatCallback().CommandLine)));

        var result = service.Execute(plan, [HealthRepairService.AntiCheatWmiItemId]);

        var item = Assert.Single(result.Items);
        Assert.True(item.Succeeded, item.Message);
        Assert.Single(manager.CreateCalls);
        // 显式旁路连策略读取都不发生（&& 短路）：修复路径不依赖偏好状态。
        Assert.Equal(0, policy.ReadCalls);
    }

    /// <summary>FEAT-21 策略端口内存假件：开关回填与读取计数（读取失败降级在 Windows 适配器注释口径内）。</summary>
    private sealed class FakeForeignPolicy : IWmiForeignSubscriptionPreferences
    {
        public bool ReportForeignOnly { get; set; }

        public int ReadCalls { get; private set; }

        public bool GetReportForeignOnly()
        {
            ReadCalls++;
            return ReportForeignOnly;
        }

        public void SaveReportForeignOnly(bool reportForeignOnly) => ReportForeignOnly = reportForeignOnly;
    }

    private static HealthRepairService CreateService(
        FakeManager? manager = null,
        FakeAclRepairer? aclRepairer = null,
        OptimizerSettings? settings = null,
        FakeStore? settingsStore = null,
        IWmiForeignSubscriptionPreferences? foreignPolicy = null)
    {
        var store = settingsStore ?? new FakeStore(SettingsLoadOutcome.Ok, settings ?? Config);
        return new HealthRepairService(
            store,
            new WorkerInstallation(WorkerPath),
            new AntiCheatSubscriptionRefresher(manager ?? new FakeManager(), null, foreignPolicy),
            new GameAffinitySubscriptionRefresher(manager ?? new FakeManager(), null, foreignPolicy),
            new GameExitSubscriptionRefresher(manager ?? new FakeManager(), null, foreignPolicy),
            new GameLaunchSubscriptionRefresher(manager ?? new FakeManager(), null, foreignPolicy),
            aclRepairer ?? new FakeAclRepairer(),
            new FakeLocations());
    }

    /// <summary>报告分节的快捷构造（默认全部健康；未指定的订阅按"未开启"呈现）。</summary>
    private static DiagnosticsReport Report(
        WmiSubscriptionState? antiCheat = null,
        WmiSubscriptionState? gameAffinity = null,
        WmiSubscriptionState? gameExit = null,
        WmiSubscriptionState? gameLaunch = null,
        DataDirectoryAclStatus? dataDirectoryAcl = null,
        WorkerDiagnostics? worker = null,
        PowerPlanStatus? powerPlan = null)
    {
        return new DiagnosticsReport
        {
            Version = "1.0.0",
            GeneratedAt = DateTimeOffset.Now,
            UserName = "tester",
            IsElevated = true,
            DataDirectory = @"C:\ProgramData\GameOptimizer",
            System = DiagnosticsSection<SystemCapabilities>.Ok(new SystemCapabilities(16)),
            PowerSupply = DiagnosticsSection<PowerSupplyStatus>.Ok(new PowerSupplyStatus { State = PowerSupplyState.Ac }),
            ProcessorTopology = DiagnosticsSection<ProcessorTopology>.Ok(new ProcessorTopology()),
            AntiCheatWmi = antiCheat ?? new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
                ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            },
            GameAffinityWmi = gameAffinity ?? new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
                ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
            },
            GameExitWmi = gameExit ?? new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameExitWmiFilterName,
                ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
            },
            GameLaunchWmi = gameLaunch ?? new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameLaunchWmiFilterName,
                ConsumerName = KnownIdentifiers.GameLaunchWmiConsumerName,
            },
            PowerPlan = powerPlan ?? new PowerPlanStatus(),
            IfeoBackups = DiagnosticsSection<IReadOnlyList<string>>.Ok([]),
            IfeoOwnership = DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = true }),
            Worker = DiagnosticsSection<WorkerDiagnostics>.Ok(worker ?? new WorkerDiagnostics(WorkerPath, true)),
            DataDirectoryAcl = dataDirectoryAcl ?? ReportParts.HardenedAcl(),
            Settings = DiagnosticsSection<SettingsDiagnostics>.Ok(new SettingsDiagnostics(
                SettingsSource.File, null, [], Config.Games.Count, Config.AntiCheat.Count)),
            // FEAT-29：健康修复计划不消费体检分节，给空报告即可（修复项矩阵不依赖它）。
            SystemHealth = DiagnosticsSection<SystemHealthReport>.Ok(new SystemHealthReport([])),
        };
    }

    /// <summary>报告分节状态的预制形态。</summary>
    private static class ReportParts
    {
        public static WmiSubscriptionState PartialAntiCheat() => new()
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            FilterQuery = "OLD",
        };

        public static WmiSubscriptionState PartialGameAffinity() => new()
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
            ConsumerExists = true,
            ConsumerCommandLine = "OLD",
        };

        public static WmiSubscriptionState CompleteAntiCheat(string query, string commandLine) => new()
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
            FilterQuery = query,
            ConsumerCommandLine = commandLine,
        };

        public static WmiSubscriptionState CompleteGameAffinity(string query, string commandLine) => new()
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
            FilterQuery = query,
            ConsumerCommandLine = commandLine,
        };

        public static WmiSubscriptionState PartialGameExit() => new()
        {
            FilterName = KnownIdentifiers.GameExitWmiFilterName,
            ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
            ConsumerExists = true,
            ConsumerCommandLine = "OLD",
        };

        public static WmiSubscriptionState CompleteGameExit(string query, string commandLine) => new()
        {
            FilterName = KnownIdentifiers.GameExitWmiFilterName,
            ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
            FilterQuery = query,
            ConsumerCommandLine = commandLine,
        };

        public static WmiSubscriptionState PartialGameLaunch() => new()
        {
            FilterName = KnownIdentifiers.GameLaunchWmiFilterName,
            ConsumerName = KnownIdentifiers.GameLaunchWmiConsumerName,
            FilterExists = true,
            FilterQuery = "OLD",
        };

        public static WmiSubscriptionState FailedAntiCheat(string error) =>
            WmiSubscriptionState.Failed(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName, error);

        public static DataDirectoryAclStatus HardenedAcl() => new()
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        };

        public static DataDirectoryAclStatus DriftedAcl() => new()
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = false,
        };
    }

    private sealed class FakeStore : IGameSettingsStore
    {
        public FakeStore(SettingsLoadOutcome outcome, OptimizerSettings? settings = null)
        {
            var usable = outcome is SettingsLoadOutcome.Ok or SettingsLoadOutcome.Missing;
            LoadResult = new SettingsLoadResult
            {
                Settings = usable ? settings ?? Config : settings ?? DefaultSettings.Create(),
                Source = outcome == SettingsLoadOutcome.Ok ? SettingsSource.File : SettingsSource.Defaults,
                Outcome = outcome,
                FallbackReason = usable ? null : "注入的读取失败",
            };
        }

        public SettingsLoadResult LoadResult { get; set; }

        public SettingsLoadResult Load() => LoadResult;

        public SettingsSaveResult Save(OptimizerSettings settings) => SettingsSaveResult.Ok;

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => Save(settings);
    }

    private sealed class FakeManager : IWmiSubscriptionManager
    {
        private readonly Dictionary<(string Filter, string Consumer), WmiSubscriptionState> _states = [];

        public List<WmiSubscriptionRequest> CreateCalls { get; } = [];
        public List<(string FilterName, string ConsumerName)> RemoveCalls { get; } = [];
        public int InspectCalls { get; private set; }
        public Func<WmiSubscriptionRequest, WmiOperationResult>? OnCreate { get; set; }
        public Func<string, string, WmiOperationResult>? OnRemove { get; set; }
        public Exception? OnInspect { get; set; }

        /// <summary>预置现网订阅状态：执行路径会重新现场核对，与计划所用报告相互独立。</summary>
        public void Seed(WmiSubscriptionState state) => _states[(state.FilterName, state.ConsumerName)] = state;

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            InspectCalls++;
            if (OnInspect is not null)
            {
                throw OnInspect;
            }

            return _states.TryGetValue((filterName, consumerName), out var state)
                ? state
                : new WmiSubscriptionState { FilterName = filterName, ConsumerName = consumerName };
        }

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreateCalls.Add(request);
            return OnCreate?.Invoke(request) ?? WmiOperationResult.Ok;
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemoveCalls.Add((filterName, consumerName));
            return OnRemove?.Invoke(filterName, consumerName) ?? WmiOperationResult.Ok;
        }
    }

    private sealed class FakeAclRepairer : IDataDirectoryAclRepairer
    {
        public DataDirectoryRepairResult Result { get; set; } = new(
            true, false, false, false, [], [], HardenedStatus, null);

        public int Calls { get; private set; }

        public DataDirectoryRepairResult Repair(IGameDataLocations locations)
        {
            Calls++;
            return Result;
        }

        private static DataDirectoryAclStatus HardenedStatus => new()
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        };
    }

    private sealed class FakeLocations : IGameDataLocations
    {
        public string DataDirectory => @"C:\ProgramData\GameOptimizer";

        public string GamesJsonPath => Path.Combine(DataDirectory, "games.json");

        public string ProfilesJsonPath => Path.Combine(DataDirectory, "profiles.json");

        public string LogsDirectory => Path.Combine(DataDirectory, "logs");

        public string GuiLogPath => Path.Combine(LogsDirectory, "gui.log");

        public string WorkerLogPath => Path.Combine(LogsDirectory, "worker.log");

        public string OptimizationEventsPath => Path.Combine(LogsDirectory, "optimize-events.jsonl");
    }
}
