using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 卸载清理用例（P4 + INS-01）：WMI 订阅精确移除、IFEO 全量恢复、电源计划删除，
/// 并在收尾独立复核四条订阅确已不存在；任一步失败不谎报成功。
/// </summary>
public sealed class UninstallCleanupServiceTests
{
    private sealed class FakeManager : IWmiSubscriptionManager
    {
        private readonly HashSet<string> _failedRemovals = new(StringComparer.Ordinal);

        public Func<string, WmiOperationResult> OnRemove { get; set; } = _ => WmiOperationResult.Ok;

        /// <summary>按 filter 名注入现网查询结局（null = 用默认模型）；用于模拟"移除报成功但现网仍在"。</summary>
        public Func<string, WmiSubscriptionState?>? OnInspect { get; set; }

        public List<string> RemovedConsumers { get; } = new();
        public List<string> InspectedFilters { get; } = new();

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            InspectedFilters.Add(filterName);

            if (OnInspect?.Invoke(filterName) is { } forced)
            {
                return forced;
            }

            // 移除失败的订阅按"三要素仍在"回到现网，校验步骤必须如实报告残留。
            return _failedRemovals.Contains(consumerName)
                ? new WmiSubscriptionState
                {
                    FilterName = filterName,
                    ConsumerName = consumerName,
                    FilterExists = true,
                    ConsumerExists = true,
                    BindingExists = true,
                    FilterQuery = "SELECT * FROM __InstanceCreationEvent",
                    ConsumerCommandLine = "uninstall",
                }
                : new WmiSubscriptionState { FilterName = filterName, ConsumerName = consumerName };
        }

        public WmiOperationResult Create(WmiSubscriptionRequest request) => WmiOperationResult.Ok;

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemovedConsumers.Add(consumerName);
            var result = OnRemove(consumerName);
            if (!result.Succeeded)
            {
                _failedRemovals.Add(consumerName);
            }

            return result;
        }
    }

    private sealed class FakeIfeo : IProcessPriorityStore
    {
        public IReadOnlyList<string> BackedUp { get; set; } = [];
        public Func<string, PriorityRemovalResult> OnRemove { get; set; } = _ => PriorityRemovalResult.Removed;
        public List<string> RemoveCalls { get; } = new();

        public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io) => OperationResult.Ok;

        public PriorityRemovalResult RemovePriority(string processName)
        {
            RemoveCalls.Add(processName);
            return OnRemove(processName);
        }

        public IReadOnlyList<string> GetBackedUpProcessNames() => BackedUp;

        public GamePriorityStatus GetPriorityState(string processName) => new() { Process = processName };
    }

    private sealed class FakeAdapter : IPowerPlanAdapter
    {
        public PowerPlanListResult ListResult { get; set; } = new(true);

        public PowerPlanListResult ListSchemes() => ListResult;

        public PowerPlanGuidResult GetActiveScheme() => new(true);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null) => new(true);

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult SetActiveScheme(string schemeGuid) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult DeleteScheme(string schemeGuid) => PowerPlanStepResult.Ok;

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid) => PowerPlanSettingsApplyResult.Ok;
    }

    private sealed class FakeStateStore : IPowerPlanStateStore
    {
        public string? Saved { get; private set; }
        public void SavePreviousActiveSchemeGuid(string guid) => Saved = guid;
        public string? GetPreviousActiveSchemeGuid() => Saved;
        public void ClearPreviousActiveSchemeGuid() => Saved = null;
    }

    private static UninstallCleanupService CreateService(FakeManager manager, FakeIfeo ifeo, FakeAdapter adapter)
    {
        var stateStore = new FakeStateStore();
        return new UninstallCleanupService(manager, ifeo, new PowerPlanService(adapter, stateStore));
    }

    [Fact]
    public void Run_AllStepsSucceed_ReportsEachStepAndRestoresAllBackedUpProcesses()
    {
        var manager = new FakeManager();
        var ifeo = new FakeIfeo
        {
            BackedUp = ["game1.exe", "game2.exe"],
        };
        var adapter = new FakeAdapter();
        var service = CreateService(manager, ifeo, adapter);

        var result = service.Run();

        Assert.True(result.Succeeded);
        Assert.Equal(7, result.Steps.Count);
        // 四条稳定命名订阅均被精确移除。
        Assert.Equal(
            [
                KnownIdentifiers.AntiCheatWmiConsumerName,
                KnownIdentifiers.GameAffinityWmiConsumerName,
                KnownIdentifiers.GameExitWmiConsumerName,
                KnownIdentifiers.GameLaunchWmiConsumerName,
            ],
            manager.RemovedConsumers);
        // 每个备份记录过的进程都被恢复。
        Assert.Equal(["game1.exe", "game2.exe"], ifeo.RemoveCalls);
        // 电源计划：无同名方案 → 幂等成功。
        Assert.Equal("删除游戏电源计划并恢复原活动方案", result.Steps[5].Step);
        // 收尾校验：四条订阅各自被独立复核一次（INS-01）。
        Assert.Equal(
            [
                KnownIdentifiers.AntiCheatWmiFilterName,
                KnownIdentifiers.GameAffinityWmiFilterName,
                KnownIdentifiers.GameExitWmiFilterName,
                KnownIdentifiers.GameLaunchWmiFilterName,
            ],
            manager.InspectedFilters);
        Assert.Equal("校验四条 WMI 订阅已移除", result.Steps[6].Step);
        Assert.True(result.Steps[6].Succeeded);
        Assert.Equal("四条订阅均不存在", result.Steps[6].Detail);
    }

    [Fact]
    public void Run_WmiRemovalFails_ReportsFailureAndStillRunsRemainingSteps()
    {
        var manager = new FakeManager { OnRemove = name =>
            name == KnownIdentifiers.AntiCheatWmiConsumerName ? WmiOperationResult.Fail("拒绝访问") : WmiOperationResult.Ok };
        var ifeo = new FakeIfeo();
        var adapter = new FakeAdapter();
        var service = CreateService(manager, ifeo, adapter);

        var result = service.Run();

        Assert.False(result.Succeeded);
        Assert.False(result.Steps[0].Succeeded);
        Assert.Contains("拒绝访问", result.Steps[0].Detail);
        Assert.True(result.Steps[1].Succeeded);
        Assert.True(result.Steps[2].Succeeded);
        Assert.True(result.Steps[3].Succeeded);
        Assert.True(result.Steps[4].Succeeded);
        Assert.True(result.Steps[5].Succeeded);
        // 收尾校验不重复前一步的结论，但必须如实报告现网仍有残留（INS-01）。
        Assert.False(result.Steps[6].Succeeded);
        Assert.Contains("反作弊自动优化：仍然存在", result.Steps[6].Detail);
        Assert.Contains("filter=True", result.Steps[6].Detail);
    }

    [Fact]
    public void Run_IfeoPartialFailure_StepFailsWithPerProcessErrors()
    {
        var manager = new FakeManager();
        var ifeo = new FakeIfeo
        {
            BackedUp = ["ok-game.exe", "bad-game.exe"],
            OnRemove = name => name == "bad-game.exe"
                ? PriorityRemovalResult.Fail("恢复 IFEO 优先级失败：拒绝访问")
                : PriorityRemovalResult.Removed,
        };
        var adapter = new FakeAdapter();
        var service = CreateService(manager, ifeo, adapter);

        var result = service.Run();

        Assert.False(result.Succeeded);
        var ifeoStep = result.Steps[4];
        Assert.False(ifeoStep.Succeeded);
        Assert.Contains("bad-game.exe：恢复 IFEO 优先级失败：拒绝访问", ifeoStep.Detail);
        Assert.Contains("恢复 1 项", ifeoStep.Detail);
    }

    [Fact]
    public void Run_PowerPlanRemovalFails_OverallFails()
    {
        var manager = new FakeManager();
        var ifeo = new FakeIfeo();
        var adapter = new FakeAdapter { ListResult = PowerPlanListResult.Fail("powercfg 退出码 1") };
        var service = CreateService(manager, ifeo, adapter);

        var result = service.Run();

        Assert.False(result.Succeeded);
        Assert.False(result.Steps[5].Succeeded);
        Assert.Contains("枚举电源方案失败", result.Steps[5].Detail);
    }

    [Fact]
    public void Run_NoBackupsAndNoPlans_IdempotentSuccess()
    {
        var manager = new FakeManager();
        var ifeo = new FakeIfeo();
        var adapter = new FakeAdapter();
        var service = CreateService(manager, ifeo, adapter);

        var result = service.Run();

        Assert.True(result.Succeeded);
        Assert.Empty(ifeo.RemoveCalls);
        Assert.Contains("未找到游戏电源计划", result.Steps[5].Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// INS-01 核心断言：`Remove` 报告成功但现网订阅还在 → 收尾校验失败，整体失败。
    /// 安装器因此保留 Worker，不会删除回调目标、留下指向空路径的永久订阅。
    /// </summary>
    [Fact]
    public void Run_SubscriptionSurvivesRemoval_VerificationFailsAndOverallFails()
    {
        var manager = new FakeManager
        {
            OnInspect = filterName => filterName == KnownIdentifiers.GameAffinityWmiFilterName
                ? new WmiSubscriptionState
                {
                    FilterName = filterName,
                    ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
                    FilterExists = true,
                    ConsumerExists = true,
                    BindingExists = true,
                }
                : null,
        };
        var ifeo = new FakeIfeo();
        var adapter = new FakeAdapter();
        var service = CreateService(manager, ifeo, adapter);

        var result = service.Run();

        Assert.False(result.Succeeded);
        Assert.True(result.Steps[0].Succeeded);
        Assert.True(result.Steps[1].Succeeded);
        Assert.True(result.Steps[2].Succeeded);
        Assert.True(result.Steps[3].Succeeded);
        var verification = result.Steps[6];
        Assert.False(verification.Succeeded);
        Assert.Contains("游戏 CPU 相关性：仍然存在", verification.Detail);
        Assert.Contains("filter=True，consumer=True，binding=True", verification.Detail);
        // 残留只属于那一条订阅：另一条不参与失败文案。
        Assert.DoesNotContain("反作弊自动优化", verification.Detail);
    }

    /// <summary>
    /// INS-01 的第二条口径：查询失败是"无法确认"，不是"已移除"。
    /// 卸载不能在"不知道现网还有什么"的情况下宣称成功。
    /// </summary>
    [Fact]
    public void Run_SubscriptionInspectionFails_VerificationReportsUnknownInsteadOfSuccess()
    {
        var manager = new FakeManager
        {
            OnInspect = filterName => filterName == KnownIdentifiers.AntiCheatWmiFilterName
                ? WmiSubscriptionState.Failed(filterName, KnownIdentifiers.AntiCheatWmiConsumerName, "RPC 服务器不可用")
                : null,
        };
        var ifeo = new FakeIfeo();
        var adapter = new FakeAdapter();
        var service = CreateService(manager, ifeo, adapter);

        var result = service.Run();

        Assert.False(result.Succeeded);
        var verification = result.Steps[6];
        Assert.False(verification.Succeeded);
        Assert.Contains("反作弊自动优化：无法确认（RPC 服务器不可用）", verification.Detail);
        Assert.DoesNotContain("四条订阅均不存在", verification.Detail);
    }
}
