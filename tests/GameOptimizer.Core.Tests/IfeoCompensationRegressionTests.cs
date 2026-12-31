using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// IFEO 部分写入补偿契约回归（Core 侧）：OneClick 不再只凭 Succeeded 判断是否需要回滚（对带
/// <see cref="IfeoCompensation.IncompleteMarker"/> 的失败立即补偿/纳入撤销集），StateSnapshotRestorer
/// 只在适配器确认回滚/未写入时声称"现网值保持原样"。
/// </summary>
public sealed class IfeoCompensationRegressionTests
{
    private static readonly GameDefinition Game1 = new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High };
    private static readonly GameDefinition Game2 = new() { Name = "游戏二", Process = "game2.exe", Cpu = CpuPriority.High, Io = IoPriority.Normal };

    [Fact]
    public void OneClick_IncompleteCompensationFailure_NonOwnedPreState_ImmediatelyCompensatesAndExcludesFromRevert()
    {
        var store = new CompensationPriorityStore
        {
            OnSet = p => p == "game2.exe"
                ? OperationResult.Fail($"{IfeoCompensation.IncompleteMarker} 模拟 Io 写入后 Cpu 回滚失败")
                : OperationResult.Ok,
        };
        var service = CreateOneClickService(store);

        var result = service.Enable(CreateRequest([Game1, Game2]));

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.GamePriority);
        Assert.Equal(OperationStatus.Failed, step.Status);
        Assert.Contains("部分写入已按写前快照补偿恢复", step.Detail);
        Assert.Equal(["game2.exe"], store.RemoveCalls); // 立即补偿发生在 Enable 内，而非等用户点撤销

        var plan = Assert.IsType<OneClickRevertPlan>(result.RevertPlan);
        Assert.Contains(OneClickStepIds.GamePriority, plan.StepIds);
        Assert.Equal(["game1.exe"], plan.Games.Select(g => g.Process)); // 已补偿的 game2 不重复进撤销集

        service.Revert(plan);
        Assert.Equal(["game2.exe", "game1.exe"], store.RemoveCalls);
    }

    [Fact]
    public void OneClick_IncompleteCompensationFailure_CompensationAlsoFails_KeepsGameInRevertPlanForRetry()
    {
        var store = new CompensationPriorityStore
        {
            OnSet = _ => OperationResult.Fail($"{IfeoCompensation.IncompleteMarker} 模拟部分写入"),
            OnRemove = _ => PriorityRemovalResult.Fail("模拟按备份恢复也被拒"),
        };
        var service = CreateOneClickService(store);

        var result = service.Enable(CreateRequest([Game1]));

        var step = result.Steps.Single(s => s.Id == OneClickStepIds.GamePriority);
        Assert.Equal(OperationStatus.Failed, step.Status);
        Assert.Contains("即时补偿恢复未成功", step.Detail);
        Assert.Contains("已保留在撤销计划中", step.Detail);
        Assert.Equal(["game1.exe"], store.RemoveCalls); // 补偿尝试过一次 RemovePriority

        var plan = Assert.IsType<OneClickRevertPlan>(result.RevertPlan);
        Assert.Contains(OneClickStepIds.GamePriority, plan.StepIds);
        Assert.Equal(["game1.exe"], plan.Games.Select(g => g.Process));

        service.Revert(plan);
        Assert.Equal(2, store.RemoveCalls.Count); // Revert 再次按备份尝试恢复
        Assert.Equal(["game1.exe", "game1.exe"], store.RemoveCalls);
    }

    [Fact]
    public void OneClick_PlainFailureWithoutMarker_DoesNotAssumePartialWrite()
    {
        var store = new CompensationPriorityStore
        {
            OnSet = p => p == "game2.exe" ? OperationResult.Fail("拒绝访问（未写任何值）") : OperationResult.Ok,
        };
        var service = CreateOneClickService(store);

        var result = service.Enable(CreateRequest([Game1, Game2]));

        Assert.Empty(store.RemoveCalls); // 普通零写入失败不触发 RemovePriority
        var plan = Assert.IsType<OneClickRevertPlan>(result.RevertPlan);
        Assert.Equal(["game1.exe"], plan.Games.Select(g => g.Process));
    }

    [Fact]
    public void StateSnapshotRestorer_WriteFailure_OnlyClaimsUnchangedWhenRollbackVerified()
    {
        // 适配器确认回滚 / 未写入（无 IncompleteMarker）→ 可如实声明现网值保持原样。
        var unchangedStore = new CompensationPriorityStore
        {
            OnSet = _ => OperationResult.Fail("模拟写入失败（已补偿回滚并验证）"),
        };
        var unchangedItem = RestoreSingleIfeoItem(unchangedStore);
        Assert.Equal(StateRestoreItemStatus.Failed, unchangedItem.Status);
        Assert.Contains("现网值保持原样", unchangedItem.Detail);

        // 适配器报告补偿回滚未完成 → 绝不声称保持原样，明确提示部分/未知状态与恢复/核对路径。
        var partialStore = new CompensationPriorityStore
        {
            OnSet = _ => OperationResult.Fail($"{IfeoCompensation.IncompleteMarker} 回滚验证不一致"),
        };
        var partialItem = RestoreSingleIfeoItem(partialStore);
        Assert.Equal(StateRestoreItemStatus.Failed, partialItem.Status);
        Assert.DoesNotContain("现网值保持原样", partialItem.Detail);
        Assert.Contains("部分写入或未知状态", partialItem.Detail);
        Assert.Contains("verify-state", partialItem.Detail);
    }

    private static StateRestoreItemResult RestoreSingleIfeoItem(CompensationPriorityStore store)
    {
        // 现网值为 Cpu=2 / Io=2（与快照 Cpu=3 / Io=3 不同 → 不判一致跳过，会真实进入 SetPriority）。
        store.LiveFacts = new GamePriorityStatus
        {
            Process = "gameA.exe",
            CpuPresent = true,
            IoPresent = true,
            CpuValue = 2,
            IoValue = 2,
            OwnedBackup = true,
        };

        var adapter = new StubPowerPlanAdapter();
        var restorer = new StateSnapshotRestorer(
            new StubSettingsStore(),
            store,
            new StubWmiManager(),
            new PowerPlanService(adapter, new StubPowerPlanStateStore()),
            adapter,
            new WorkerInstallation(Path.Combine(AppContext.BaseDirectory, "worker.exe")));

        var snapshot = new StateSnapshot
        {
            Settings = new SnapshotSettingsSection { Outcome = SettingsLoadOutcome.Missing },
            Ifeo =
            [
                new SnapshotIfeoEntry
                {
                    Process = "gameA.exe",
                    CpuPresent = true,
                    CpuValue = 3,
                    IoPresent = true,
                    IoValue = 3,
                    OwnedBackup = true,
                },
            ],
            WmiSubscriptions = [],
            PowerPlan = new SnapshotPowerPlan { QuerySucceeded = false },
        };

        var result = restorer.Restore(snapshot, new StateRestoreOptions());
        return result.Items.Single(i => i.Target == "gameA.exe");
    }

    private static OneClickOptimizationService CreateOneClickService(IProcessPriorityStore store)
    {
        var wmi = new StubWmiManager();
        var adapter = new StubPowerPlanAdapter();
        return new OneClickOptimizationService(
            new AntiCheatSubscriptionService(wmi),
            new GameAffinitySubscriptionService(wmi),
            new GamePriorityService(store),
            new PowerPlanService(adapter, new StubPowerPlanStateStore()),
            new RuntimeOptimizationService(new StubProcessController(), new StubSystemInformation()));
    }

    private static OneClickRequest CreateRequest(IReadOnlyList<GameDefinition> games)
    {
        var workerPath = Path.Combine(AppContext.BaseDirectory, "worker.exe");
        return new OneClickRequest
        {
            Games = games,
            AntiCheat = [],
            AntiCheatCallback = WorkerCallbackCommand.Create(workerPath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat),
            GameAffinityCallback = WorkerCallbackCommand.Create(workerPath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity),
        };
    }

    private sealed class CompensationPriorityStore : IProcessPriorityStore
    {
        public Func<string, OperationResult> OnSet { get; init; } = _ => OperationResult.Ok;

        public Func<string, PriorityRemovalResult> OnRemove { get; init; } = _ => PriorityRemovalResult.Removed;

        public GamePriorityStatus? LiveFacts { get; set; }

        public List<string> RemoveCalls { get; } = [];

        public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io) => OnSet(processName);

        public PriorityRemovalResult RemovePriority(string processName)
        {
            RemoveCalls.Add(processName);
            return OnRemove(processName);
        }

        public GamePriorityStatus GetPriorityState(string processName) =>
            LiveFacts ?? new GamePriorityStatus { Process = processName }; // 缺省两值不存在 → Missing（eligibleForRevert=true）

        public IReadOnlyList<string> GetBackedUpProcessNames() => [];
    }

    private sealed class StubWmiManager : IWmiSubscriptionManager
    {
        public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
            new() { FilterName = filterName, ConsumerName = consumerName };

        public WmiOperationResult Create(WmiSubscriptionRequest request) => WmiOperationResult.Ok;

        public WmiOperationResult Remove(string filterName, string consumerName) => WmiOperationResult.Ok;
    }

    private sealed class StubPowerPlanAdapter : IPowerPlanAdapter
    {
        public PowerPlanListResult ListSchemes() => new(true, null, []);

        public PowerPlanGuidResult GetActiveScheme() => new(true, 0, KnownIdentifiers.BalancedPowerPlanGuid);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null) =>
            new(true, 0, newSchemeGuid ?? Guid.NewGuid().ToString());

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult SetActiveScheme(string schemeGuid) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult DeleteScheme(string schemeGuid) => PowerPlanStepResult.Ok;

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid) => PowerPlanSettingsApplyResult.Ok;
    }

    private sealed class StubPowerPlanStateStore : IPowerPlanStateStore
    {
        public string? GetPreviousActiveSchemeGuid() => null;

        public void SavePreviousActiveSchemeGuid(string guid)
        {
        }

        public void ClearPreviousActiveSchemeGuid()
        {
        }
    }

    private sealed class StubProcessController : IProcessController
    {
        public IReadOnlyList<RunningProcess> FindByName(string processName) => [];

        public void SetPriority(int processId, ProcessPriorityClass priority)
        {
        }

        public long GetAffinityMask(int processId) => 0xF;

        public void SetAffinityMask(int processId, long mask)
        {
        }
    }

    private sealed class StubSystemInformation : ISystemInformation
    {
        public int GetLogicalProcessorCount() => 8;
    }

    private sealed class StubSettingsStore : IGameSettingsStore
    {
        public SettingsLoadResult Load() => new() { Settings = new OptimizerSettings(), Outcome = SettingsLoadOutcome.Missing };

        public SettingsSaveResult Save(OptimizerSettings settings) => SettingsSaveResult.Ok;

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => SettingsSaveResult.Ok;
    }
}
