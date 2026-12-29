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

        /// <summary>按 filter 名预置的现网三要素状态（缺省为"全不存在"）；OC-01 pre-state 判定用。</summary>
        public Dictionary<string, WmiSubscriptionState> SeededStates { get; } = [];

        public Func<WmiSubscriptionRequest, WmiOperationResult> OnCreate { get; set; } = _ => WmiOperationResult.Ok;
        public Func<string, string, WmiOperationResult> OnRemove { get; set; } = (_, _) => WmiOperationResult.Ok;

        public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
            SeededStates.TryGetValue(filterName, out var seeded)
                ? seeded
                : new() { FilterName = filterName, ConsumerName = consumerName };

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

        /// <summary>按进程名预置的现网 IFEO 事实（缺省为"两值都不存在"）；OC-01 pre-state 判定用。</summary>
        public Dictionary<string, GamePriorityStatus> States { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>非 null 时读取现网事实抛出该异常（逐条隔离矩阵）。</summary>
        public Exception? InspectFailure { get; set; }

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

        public GamePriorityStatus GetPriorityState(string processName)
        {
            if (InspectFailure is not null)
            {
                throw InspectFailure;
            }

            return States.TryGetValue(processName, out var seeded)
                ? seeded
                : new() { Process = processName };
        }

        public IReadOnlyList<string> GetBackedUpProcessNames() => [];
    }

    /// <summary>本工具已写入（有快照备份）且现网两值与目标值一致的 IFEO 事实（Classify → Owned）。</summary>
    private static GamePriorityStatus OwnedState(GameDefinition game) => new()
    {
        Process = game.Process,
        CpuPresent = true,
        IoPresent = true,
        CpuValue = (int)game.Cpu,
        IoValue = (int)game.Io,
        OwnedBackup = true,
    };

    private sealed class FakePowerPlanAdapter : IPowerPlanAdapter
    {
        public Func<PowerPlanListResult> OnList { get; set; } = () => new PowerPlanListResult(true, null, []);

        /// <summary>删除调用记录（OC-01：撤销不得删除一键前已存在的计划）。</summary>
        public List<string> DeletedGuids { get; } = [];

        public PowerPlanListResult ListSchemes() => OnList();

        public PowerPlanGuidResult GetActiveScheme() => new(true, 0, KnownIdentifiers.BalancedPowerPlanGuid);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null) =>
            new(true, 0, newSchemeGuid ?? Guid.NewGuid().ToString());

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult SetActiveScheme(string schemeGuid) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult DeleteScheme(string schemeGuid)
        {
            DeletedGuids.Add(schemeGuid);
            return PowerPlanStepResult.Ok;
        }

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
        // CFG-05：合法空配置下 IFEO 步骤也跳过（不是失败），一键仍可正常完成。
        var priority = result.Steps.Single(s => s.Id == OneClickStepIds.GamePriority);
        Assert.Equal(OperationStatus.Skipped, priority.Status);
        Assert.Contains("游戏列表为空", priority.Detail);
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

        var plan = Assert.IsType<OneClickRevertPlan>(result.RevertPlan);
        Assert.Contains(OneClickStepIds.GamePriority, plan.StepIds);
        Assert.Equal(["game1.exe"], plan.Games.Select(game => game.Process));
        service.Revert(plan);
        Assert.Equal(["game1.exe"], store.RemoveCalls);
    }

    [Fact]
    public void Enable_CancellationBeforeStart_PendingStepsSkipped()
    {
        var service = CreateService();

        var result = service.Enable(Request(), new CancellationToken(canceled: true));

        Assert.All(result.Steps, s => Assert.Equal(OperationStatus.Skipped, s.Status));
        Assert.False(result.HasFailures);
        Assert.Null(result.RevertPlan);
    }

    /// <summary>
    /// OC-01：撤销计划只收"本次真正创建"的步骤 —— 跳过（立即优化 / 已取消）与失败步骤都不进；
    /// 计划携带一键当时的游戏列表，撤销不得看到之后的配置变化。
    /// </summary>
    [Fact]
    public void Enable_FailedAndSkippedSteps_NotInRevertPlan()
    {
        var manager = new FakeWmiManager { OnCreate = r =>
            r.FilterName == KnownIdentifiers.GameAffinityWmiFilterName
                ? WmiOperationResult.Fail("失败")
                : WmiOperationResult.Ok };
        var service = CreateService(manager);
        var request = Request();

        var result = service.Enable(request);

        var plan = result.RevertPlan;
        Assert.NotNull(plan);
        Assert.Equal(
            [OneClickStepIds.AntiCheatSubscription, OneClickStepIds.GamePriority, OneClickStepIds.PowerPlan],
            plan.StepIds);
        Assert.Equal(request.Games, plan.Games);
    }

    /// <summary>
    /// OC-01 验收：一键前已开启的订阅不进撤销集 —— 撤销只回滚本次创建的电源计划与 IFEO，
    /// 两条订阅保持开启（移除调用一次都不发生）。
    /// </summary>
    [Fact]
    public void Enable_PreExistingSubscriptions_NotReverted()
    {
        var manager = new FakeWmiManager();
        manager.SeededStates[KnownIdentifiers.AntiCheatWmiFilterName] = CompleteSubscriptionState(
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        manager.SeededStates[KnownIdentifiers.GameAffinityWmiFilterName] = CompleteSubscriptionState(
            KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        var service = CreateService(manager);

        var result = service.Enable(Request());

        Assert.Equal(
            OneClickStepChange.AlreadyApplied,
            result.Steps.Single(s => s.Id == OneClickStepIds.AntiCheatSubscription).Change);
        Assert.Equal(
            OneClickStepChange.AlreadyApplied,
            result.Steps.Single(s => s.Id == OneClickStepIds.GameAffinitySubscription).Change);
        Assert.Equal([OneClickStepIds.GamePriority, OneClickStepIds.PowerPlan], result.RevertPlan!.StepIds);

        service.Revert(result.RevertPlan);
        Assert.DoesNotContain(KnownIdentifiers.AntiCheatWmiFilterName, manager.RemovedFilters);
        Assert.DoesNotContain(KnownIdentifiers.GameAffinityWmiFilterName, manager.RemovedFilters);
    }

    /// <summary>
    /// ONECLICK-01：一键前全部游戏已处于本工具目标值（Owned）→ IFEO 步骤归类为已应用，
    /// 撤销计划不含该步骤、不携带任何游戏；其余步骤照常可撤销。
    /// </summary>
    [Fact]
    public void Enable_GamePrioritiesAlreadyOwned_NotReverted()
    {
        var store = new FakePriorityStore();
        foreach (var game in Games)
        {
            store.States[game.Process] = OwnedState(game);
        }

        var service = CreateService(store: store);
        var result = service.Enable(Request());

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.GamePriority);
        Assert.Equal(OperationStatus.Succeeded, step.Status);
        Assert.Equal(OneClickStepChange.AlreadyApplied, step.Change);
        // 写仍是幂等的（不改变状态），但撤销集不包含这部分。
        Assert.Equal(Games.Length, store.SetCalls.Count);

        Assert.NotNull(result.RevertPlan);
        Assert.DoesNotContain(OneClickStepIds.GamePriority, result.RevertPlan.StepIds);
        Assert.Empty(result.RevertPlan.Games);
        service.Revert(result.RevertPlan);
        Assert.Empty(store.RemoveCalls);
    }

    /// <summary>
    /// ONECLICK-01：部分游戏一键前已是目标值 → 撤销计划只携带本次真正改变的游戏子集，
    /// 撤销只对这些条目执行 IFEO 恢复。
    /// </summary>
    [Fact]
    public void Enable_PartialGamePreState_RevertPlanContainsOnlyChangedGames()
    {
        var store = new FakePriorityStore { States = { [Games[0].Process] = OwnedState(Games[0]) } };
        var service = CreateService(store: store);

        var result = service.Enable(Request());

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.GamePriority);
        Assert.Equal(OneClickStepChange.Changed, step.Change);
        var plan = Assert.IsType<OneClickRevertPlan>(result.RevertPlan);
        Assert.Contains(OneClickStepIds.GamePriority, plan.StepIds);
        var game = Assert.Single(plan.Games);
        Assert.Equal(Games[1].Process, game.Process);

        service.Revert(plan);
        Assert.Equal([Games[1].Process], store.RemoveCalls);
    }

    /// <summary>
    /// ONECLICK-01：现网读取失败的条目无法证明一键前状态，按订阅步骤同一保守口径不放进撤销集
    /// （读取失败不阻断写入步骤本身）。
    /// </summary>
    [Fact]
    public void Enable_GamePreStateReadFails_ConservativeNoRevert()
    {
        var store = new FakePriorityStore { InspectFailure = new InvalidOperationException("拒绝访问。") };
        var service = CreateService(store: store);

        var result = service.Enable(Request());

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.GamePriority);
        Assert.Equal(OperationStatus.Succeeded, step.Status);
        Assert.Equal(OneClickStepChange.AlreadyApplied, step.Change);
        Assert.NotNull(result.RevertPlan);
        Assert.DoesNotContain(OneClickStepIds.GamePriority, result.RevertPlan.StepIds);
        Assert.Empty(result.RevertPlan.Games);
    }

    /// <summary>
    /// OC-01 定案差异：一键前三要素齐全但内容是外部写入（旧脚本 / 旧版本）的订阅，同样不进撤销集 ——
    /// Enable 把它重建为当前配置是向配置的收敛（启动核对也做同样的事），撤销不得把已开启的订阅关掉。
    /// </summary>
    [Fact]
    public void Enable_PreExistingForeignContentSubscription_NotReverted()
    {
        var manager = new FakeWmiManager();
        manager.SeededStates[KnownIdentifiers.AntiCheatWmiFilterName] = new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
            FilterQuery = @"SELECT * FROM Win32_ProcessStartTrace WHERE (ProcessName = 'legacy.exe')",
            ConsumerCommandLine = @"powershell.exe -File C:\legacy\SetAntiCheatOptimizer.ps1",
        };
        var service = CreateService(manager);

        var result = service.Enable(Request());

        // Enable 已把内容重建为当前配置（创建调用发生），但步骤不进撤销集。
        Assert.Contains(KnownIdentifiers.AntiCheatWmiFilterName, manager.CreatedFilters);
        Assert.Equal(
            OneClickStepChange.AlreadyApplied,
            result.Steps.Single(s => s.Id == OneClickStepIds.AntiCheatSubscription).Change);

        service.Revert(result.RevertPlan!);
        Assert.DoesNotContain(KnownIdentifiers.AntiCheatWmiFilterName, manager.RemovedFilters);
    }

    /// <summary>
    /// OC-01 定案差异：一键前状态查询失败（Unknown，各项存在性不可信）按"可能已开启"保守处理 ——
    /// 无法证明订阅是本次创建的，撤销不得关闭它。
    /// </summary>
    [Fact]
    public void Enable_UnknownPreStateSubscription_NotReverted()
    {
        var manager = new FakeWmiManager();
        manager.SeededStates[KnownIdentifiers.AntiCheatWmiFilterName] = WmiSubscriptionState.Failed(
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName, "注入的查询失败");
        var service = CreateService(manager);

        var result = service.Enable(Request());

        Assert.Equal(
            OneClickStepChange.AlreadyApplied,
            result.Steps.Single(s => s.Id == OneClickStepIds.AntiCheatSubscription).Change);

        service.Revert(result.RevertPlan!);
        Assert.DoesNotContain(KnownIdentifiers.AntiCheatWmiFilterName, manager.RemovedFilters);
    }

    /// <summary>
    /// OC-01 验收：一键前已存在的电源计划（按固定 GUID 判定，改名 / 未激活都不影响）不进撤销集 ——
    /// 撤销不得删除它，即使本次一键把它重新激活了。
    /// </summary>
    [Fact]
    public void Enable_PreExistingPowerPlan_NotReverted()
    {
        var adapter = new FakePowerPlanAdapter
        {
            OnList = () => new PowerPlanListResult(
                true, null, [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, IsActive: false)]),
        };
        var service = CreateService(adapter: adapter);

        var result = service.Enable(Request());

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.PowerPlan);
        Assert.Equal(OperationStatus.Succeeded, step.Status);
        Assert.Equal(OneClickStepChange.AlreadyApplied, step.Change);
        Assert.Equal(
            [OneClickStepIds.AntiCheatSubscription, OneClickStepIds.GamePriority, OneClickStepIds.GameAffinitySubscription],
            result.RevertPlan!.StepIds);

        service.Revert(result.RevertPlan);
        Assert.DoesNotContain(KnownIdentifiers.GamePowerPlanGuid, adapter.DeletedGuids);
    }

    [Fact]
    public void Revert_DisablesSubscriptionsRemovesPrioritiesAndPowerPlan()
    {
        var manager = new FakeWmiManager();
        var store = new FakePriorityStore();
        var service = CreateService(manager, store);

        var result = service.Revert(new OneClickRevertPlan(
            [OneClickStepIds.AntiCheatSubscription, OneClickStepIds.GamePriority, OneClickStepIds.GameAffinitySubscription, OneClickStepIds.PowerPlan],
            Games));

        Assert.Equal(0, result.FailedCount);
        Assert.Contains(KnownIdentifiers.AntiCheatWmiFilterName, manager.RemovedFilters);
        Assert.Contains(KnownIdentifiers.GameAffinityWmiFilterName, manager.RemovedFilters);
        Assert.Equal(Games.Select(g => g.Process), store.RemoveCalls);
    }

    [Fact]
    public void Revert_UnknownStepId_SkippedNotFailed()
    {
        var service = CreateService();

        var result = service.Revert(new OneClickRevertPlan([OneClickStepIds.AntiCheatImmediate, "unknown"], Games));

        Assert.Equal(2, result.SkippedCount);
        Assert.Equal(0, result.FailedCount);
    }

    [Fact]
    public void Revert_RemoveFailure_ReportsFailure()
    {
        var manager = new FakeWmiManager { OnRemove = (_, _) => WmiOperationResult.Fail("移除订阅失败") };
        var service = CreateService(manager);

        var result = service.Revert(new OneClickRevertPlan([OneClickStepIds.AntiCheatSubscription], Games));

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Failed, item.Status);
        Assert.Equal("移除订阅失败", item.Message);
    }

    private static WmiSubscriptionState CompleteSubscriptionState(string filterName, string consumerName) => new()
    {
        FilterName = filterName,
        ConsumerName = consumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
    };
}
