using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 一键全开用例（P5）：步骤组成与顺序对齐旧版实现的一键全开步骤；
/// 失败不谎报成功、不阻断后续步骤；取消只在步骤之间生效；撤销只针对可撤销步骤。
/// </summary>
public sealed class OneClickOptimizationServiceTests
{
    private sealed class FakeWmiManager : IWmiSubscriptionManager
    {
        public List<string> CreatedFilters { get; } = [];
        public List<string> RemovedFilters { get; } = [];
        public Dictionary<string, WmiSubscriptionRequest> CreatedByFilter { get; } = [];
        public Func<WmiSubscriptionRequest, WmiOperationResult> OnCreate { get; set; } = _ => WmiOperationResult.Ok;
        public Func<string, string, WmiOperationResult> OnRemove { get; set; } = (_, _) => WmiOperationResult.Ok;

        public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
            new() { FilterName = filterName, ConsumerName = consumerName };

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreatedFilters.Add(request.FilterName);
            CreatedByFilter[request.FilterName] = request;
            return OnCreate(request);
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemovedFilters.Add(filterName);
            return OnRemove(filterName, consumerName);
        }
    }

    private sealed class FakePriorityStore : IProcessPriorityStore
    {
        public Func<string, OperationResult> OnSet { get; set; } = _ => OperationResult.Ok;
        public List<string> SetCalls { get; } = [];
        public List<string> RemoveCalls { get; } = [];

        public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io)
        {
            SetCalls.Add(processName);
            return OnSet(processName);
        }

        public PriorityRemovalResult RemovePriority(string processName)
        {
            RemoveCalls.Add(processName);
            return PriorityRemovalResult.Removed;
        }

        public GamePriorityStatus GetPriorityState(string processName) => new() { Process = processName };

        public IReadOnlyList<string> GetBackedUpProcessNames() => [];
    }

    private sealed class FakePowerPlanAdapter : IPowerPlanAdapter
    {
        public Func<PowerPlanListResult> OnList { get; set; } = () => new PowerPlanListResult(true, null, []);

        public PowerPlanListResult ListSchemes() => OnList();

        public PowerPlanGuidResult GetActiveScheme() => new(true, 0, KnownIdentifiers.BalancedPowerPlanGuid);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null) =>
            new(true, 0, newSchemeGuid ?? Guid.NewGuid().ToString());

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult SetActiveScheme(string schemeGuid) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult DeleteScheme(string schemeGuid) => PowerPlanStepResult.Ok;

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid) => PowerPlanSettingsApplyResult.Ok;
    }

    private sealed class FakePowerPlanStateStore : IPowerPlanStateStore
    {
        public string? Saved { get; private set; }
        public int Cleared { get; private set; }

        public string? GetPreviousActiveSchemeGuid() => null;
        public void SavePreviousActiveSchemeGuid(string guid) => Saved = guid;
        public void ClearPreviousActiveSchemeGuid() => Cleared++;
    }

    private sealed class FakeProcessController : IProcessController
    {
        /// <summary>非空时进程枚举按该异常失败（ERR-01 枚举失败分支）。</summary>
        public Exception? OnFindFailure { get; set; }

        public IReadOnlyList<RunningProcess> FindByName(string processName) =>
            OnFindFailure is { } failure ? throw failure : [];

        public void SetPriority(int processId, ProcessPriorityClass priority) { }

        public long GetAffinityMask(int processId) => 0;

        public void SetAffinityMask(int processId, long mask) { }
    }

    private sealed class FakeSystemInformation : ISystemInformation
    {
        public Func<int> OnCount { get; set; } = () => 8;

        public int GetLogicalProcessorCount() => OnCount();
    }

    private static readonly GameDefinition[] Games =
    [
        new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new() { Name = "游戏二", Process = "game2.exe", Cpu = CpuPriority.Idle, Io = IoPriority.VeryLow },
    ];

    private static readonly AntiCheatDefinition[] Targets =
    [
        new() { Name = "SGuard", Process = "SGuard.exe", Priority = AntiCheatPriority.Idle },
    ];

    private static OneClickRequest Request() => new()
    {
        Games = Games,
        AntiCheat = Targets,
        AntiCheatCallback = WorkerCallbackCommand.Create(
            @"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe",
            KnownIdentifiers.WorkerCommandOptimizeAntiCheat),
        GameAffinityCallback = WorkerCallbackCommand.Create(
            @"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe",
            KnownIdentifiers.WorkerCommandOptimizeGameAffinity),
    };

    private static OneClickOptimizationService CreateService(
        FakeWmiManager? manager = null,
        FakePriorityStore? store = null,
        FakePowerPlanAdapter? adapter = null)
    {
        var wmi = manager ?? new FakeWmiManager();
        var priorityStore = store ?? new FakePriorityStore();
        var powerAdapter = adapter ?? new FakePowerPlanAdapter();
        return new OneClickOptimizationService(
            new AntiCheatSubscriptionService(wmi),
            new GameAffinitySubscriptionService(wmi),
            new GamePriorityService(priorityStore),
            new PowerPlanService(powerAdapter, new FakePowerPlanStateStore()),
            new RuntimeOptimizationService(new FakeProcessController(), new FakeSystemInformation()));
    }

    [Fact]
    public void Enable_AllSucceed_StepsInPsOrderAllSucceeded()
    {
        var service = CreateService();

        var result = service.Enable(Request());

        Assert.False(result.HasFailures);
        Assert.Equal(
            [
                OneClickStepIds.AntiCheatSubscription,
                OneClickStepIds.AntiCheatImmediate,
                OneClickStepIds.GamePriority,
                OneClickStepIds.GameAffinitySubscription,
                OneClickStepIds.PowerPlan,
            ],
            result.Steps.Select(s => s.Id));
        // 未运行目标进程的"立即优化"为跳过（沿用旧版实现语义），其余步骤全部成功。
        Assert.Equal(OperationStatus.Skipped, result.Steps.Single(s => s.Id == OneClickStepIds.AntiCheatImmediate).Status);
        Assert.All(result.Steps.Where(s => s.Id != OneClickStepIds.AntiCheatImmediate), s =>
            Assert.Equal(OperationStatus.Succeeded, s.Status));
    }

    [Fact]
    public void Enable_RegistersPerSubscriptionWorkerCommands()
    {
        var manager = new FakeWmiManager();
        var service = CreateService(manager);

        var result = service.Enable(Request());

        Assert.False(result.HasFailures);
        // 两条订阅的回调命令行必须各自指向对应的 Worker 命令（与 P4 迁移器语义一致）。
        var antiCheat = manager.CreatedByFilter[KnownIdentifiers.AntiCheatWmiFilterName];
        Assert.EndsWith(KnownIdentifiers.WorkerCommandOptimizeAntiCheat, antiCheat.ConsumerCommandLineTemplate, StringComparison.Ordinal);
        var affinity = manager.CreatedByFilter[KnownIdentifiers.GameAffinityWmiFilterName];
        Assert.EndsWith(KnownIdentifiers.WorkerCommandOptimizeGameAffinity, affinity.ConsumerCommandLineTemplate, StringComparison.Ordinal);
    }

    [Fact]
    public void Enable_NoRunningAntiCheat_ImmediateStepSkippedNotFailed()
    {
        var service = CreateService();

        var result = service.Enable(Request());

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.AntiCheatImmediate);
        Assert.Equal(OperationStatus.Skipped, step.Status);
        Assert.False(result.HasFailures);
    }

    /// <summary>
    /// ERR-01：进程枚举失败时"当前无运行中的反作弊进程"无从判定，该步骤如实失败而非跳过
    /// （旧实现吞枚举异常后只能报"未找到"，一键步骤把它折算成了跳过）。
    /// </summary>
    [Fact]
    public void Enable_AntiCheatEnumerationFailure_ImmediateStepFailedNotSkipped()
    {
        var controller = new FakeProcessController { OnFindFailure = new InvalidOperationException("拒绝访问。") };
        var service = new OneClickOptimizationService(
            new AntiCheatSubscriptionService(new FakeWmiManager()),
            new GameAffinitySubscriptionService(new FakeWmiManager()),
            new GamePriorityService(new FakePriorityStore()),
            new PowerPlanService(new FakePowerPlanAdapter(), new FakePowerPlanStateStore()),
            new RuntimeOptimizationService(controller, new FakeSystemInformation()));

        var result = service.Enable(Request());

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.AntiCheatImmediate);
        Assert.Equal(OperationStatus.Failed, step.Status);
        Assert.Contains("进程枚举失败", step.Detail);
        Assert.DoesNotContain("无运行中", step.Detail);
        Assert.True(result.HasFailures);
        // 单步失败不阻断：其余步骤照常成功。
        Assert.Equal(OperationStatus.Succeeded, result.Steps.Single(s => s.Id == OneClickStepIds.PowerPlan).Status);
    }

    [Fact]
    public void Enable_UnsupportedEnvironment_ImmediateStepFailed()
    {
        var service = CreateService();
        var controller = new FakeProcessController();
        var unsupported = new RuntimeOptimizationService(
            controller,
            new FakeSystemInformation { OnCount = () => RuntimeOptimizationService.MaxSupportedLogicalProcessors + 1 });
        var failing = new OneClickOptimizationService(
            new AntiCheatSubscriptionService(new FakeWmiManager()),
            new GameAffinitySubscriptionService(new FakeWmiManager()),
            new GamePriorityService(new FakePriorityStore()),
            new PowerPlanService(new FakePowerPlanAdapter(), new FakePowerPlanStateStore()),
            unsupported);

        var result = failing.Enable(Request());

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.AntiCheatImmediate);
        Assert.Equal(OperationStatus.Failed, step.Status);
        Assert.True(result.HasFailures);
    }

    [Fact]
    public void Enable_SubscriptionFailure_DoesNotBlockFollowingSteps()
    {
        var manager = new FakeWmiManager { OnCreate = _ => WmiOperationResult.Fail("创建 filter 失败") };
        var store = new FakePriorityStore();
        var service = CreateService(manager, store);

        var result = service.Enable(Request());

        Assert.True(result.HasFailures);
        Assert.Equal(OperationStatus.Failed, result.Steps[0].Status);
        Assert.Equal("创建 filter 失败", result.Steps[0].Detail);
        // 后续步骤照常执行：IFEO 写入与电源计划创建均未被阻断。
        Assert.Equal(OperationStatus.Succeeded, result.Steps.Single(s => s.Id == OneClickStepIds.GamePriority).Status);
        Assert.Equal(OperationStatus.Succeeded, result.Steps.Single(s => s.Id == OneClickStepIds.PowerPlan).Status);
        Assert.Equal(Games.Length, store.SetCalls.Count);
    }

    /// <summary>
    /// WMI-02：目标列表为空是合法配置而不是失败 —— 订阅步骤记为跳过（空列表拼不出合法 WQL，
    /// 也不创建监控空集合的订阅），不阻断后续步骤，也不计入失败。
    /// </summary>
    [Fact]
    public void Enable_EmptyTargetLists_SubscriptionStepsSkippedWithoutCreate()
    {
        var manager = new FakeWmiManager();
        var service = CreateService(manager);
        var request = Request() with { Games = [], AntiCheat = [] };

        var result = service.Enable(request);

        Assert.False(result.HasFailures);
        Assert.Empty(manager.CreatedFilters);
        var affinity = result.Steps.Single(s => s.Id == OneClickStepIds.GameAffinitySubscription);
        Assert.Equal(OperationStatus.Skipped, affinity.Status);
        Assert.Contains("列表为空", affinity.Detail);
        var antiCheat = result.Steps.Single(s => s.Id == OneClickStepIds.AntiCheatSubscription);
        Assert.Equal(OperationStatus.Skipped, antiCheat.Status);
        Assert.Contains("列表为空", antiCheat.Detail);
    }

    [Fact]
    public void Enable_PartialPriorityFailure_StepFailedWithPerGameDetail()
    {
        var store = new FakePriorityStore { OnSet = p => p == "game2.exe" ? OperationResult.Fail("拒绝访问") : OperationResult.Ok };
        var service = CreateService(store: store);

        var result = service.Enable(Request());

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.GamePriority);
        Assert.Equal(OperationStatus.Failed, step.Status);
        // 逐项明细使用游戏显示名与失败原因（与 GamePriorityService 的条目语义一致）。
        Assert.Contains("游戏二：拒绝访问", step.Detail);
    }

    [Fact]
    public void Enable_CancellationBeforeStart_PendingStepsSkipped()
    {
        var service = CreateService();

        var result = service.Enable(Request(), new CancellationToken(canceled: true));

        Assert.All(result.Steps, s => Assert.Equal(OperationStatus.Skipped, s.Status));
        Assert.False(result.HasFailures);
        Assert.Empty(result.AppliedRevertableSteps);
    }

    [Fact]
    public void AppliedRevertableSteps_ExcludesImmediateAndFailedSteps()
    {
        var manager = new FakeWmiManager { OnCreate = r =>
            r.FilterName == KnownIdentifiers.GameAffinityWmiFilterName
                ? WmiOperationResult.Fail("失败")
                : WmiOperationResult.Ok };
        var service = CreateService(manager);

        var result = service.Enable(Request());

        Assert.Equal(
            [OneClickStepIds.AntiCheatSubscription, OneClickStepIds.GamePriority, OneClickStepIds.PowerPlan],
            result.AppliedRevertableSteps);
    }

    [Fact]
    public void Revert_DisablesSubscriptionsRemovesPrioritiesAndPowerPlan()
    {
        var manager = new FakeWmiManager();
        var store = new FakePriorityStore();
        var service = CreateService(manager, store);

        var result = service.Revert(
            [OneClickStepIds.AntiCheatSubscription, OneClickStepIds.GamePriority, OneClickStepIds.GameAffinitySubscription, OneClickStepIds.PowerPlan],
            Games);

        Assert.Equal(0, result.FailedCount);
        Assert.Contains(KnownIdentifiers.AntiCheatWmiFilterName, manager.RemovedFilters);
        Assert.Contains(KnownIdentifiers.GameAffinityWmiFilterName, manager.RemovedFilters);
        Assert.Equal(Games.Select(g => g.Process), store.RemoveCalls);
    }

    [Fact]
    public void Revert_UnknownStepId_SkippedNotFailed()
    {
        var service = CreateService();

        var result = service.Revert([OneClickStepIds.AntiCheatImmediate, "unknown"], Games);

        Assert.Equal(2, result.SkippedCount);
        Assert.Equal(0, result.FailedCount);
    }

    [Fact]
    public void Revert_RemoveFailure_ReportsFailure()
    {
        var manager = new FakeWmiManager { OnRemove = (_, _) => WmiOperationResult.Fail("移除订阅失败") };
        var service = CreateService(manager);

        var result = service.Revert([OneClickStepIds.AntiCheatSubscription], Games);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Failed, item.Status);
        Assert.Equal("移除订阅失败", item.Message);
    }
}
