using GameOptimizer.Core.Events;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 游戏退出自动还原电源计划用例（FEAT-08）：全部已配置游戏退出且当前是游戏方案才写入；
/// 进程枚举失败不是"已退出"（ERR-01）、方案枚举失败不做盲切、原方案记录不可用时回退“平衡”
/// （PWR-01 既有语义），恢复失败保持现状并留痕。
/// </summary>
public sealed class GameExitPowerPlanServiceTests
{
    private const string UserPlanGuid = "11111111-2222-3333-4444-555555555555";

    private sealed class FakeProcessController : IProcessController
    {
        public List<RunningProcess> Running { get; } = [];
        public HashSet<string> RunningNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> FindCalls { get; } = [];
        public Exception? OnFindFailure { get; set; }

        public IReadOnlyList<RunningProcess> FindByName(string processName)
        {
            FindCalls.Add(processName);
            if (OnFindFailure is not null)
            {
                throw OnFindFailure;
            }

            return RunningNames.Contains(processName)
                ? [new RunningProcess(4242, WmiQueryBuilder.NormalizeProcessName(processName))]
                : [];
        }

        public void SetPriority(int processId, System.Diagnostics.ProcessPriorityClass priority) =>
            throw new NotSupportedException("本用例不使用进程写入");

        public long GetAffinityMask(int processId) => throw new NotSupportedException("本用例不使用进程读写");

        public void SetAffinityMask(int processId, long mask) => throw new NotSupportedException("本用例不使用进程读写");
    }

    private sealed class FakeAdapter : IPowerPlanAdapter
    {
        public List<PowerPlanScheme> Schemes { get; } =
        [
            new(KnownIdentifiers.BalancedPowerPlanGuid, "平衡", false),
            new(KnownIdentifiers.GamePowerPlanGuid, "GameOptimizer 游戏专用", false),
            new(UserPlanGuid, "用户方案", false),
        ];

        public string? ActiveGuid { get; set; } = KnownIdentifiers.GamePowerPlanGuid;
        public string? ListError { get; set; }
        public string? ActiveError { get; set; }
        public bool FailOnSetActive { get; set; }
        public List<string> SetActiveCalls { get; } = [];

        public PowerPlanListResult ListSchemes() =>
            ListError is null
                ? new PowerPlanListResult(true, schemes: Schemes)
                : PowerPlanListResult.Fail(ListError);

        public PowerPlanGuidResult GetActiveScheme()
        {
            if (ActiveError is not null)
            {
                return new PowerPlanGuidResult(false, 1, Error: ActiveError);
            }

            return ActiveGuid is null
                ? new PowerPlanGuidResult(false, 1, Error: "无法解析活动方案")
                : new PowerPlanGuidResult(true, Guid: ActiveGuid);
        }

        public PowerPlanStepResult SetActiveScheme(string schemeGuid)
        {
            SetActiveCalls.Add(schemeGuid);
            if (FailOnSetActive)
            {
                return PowerPlanStepResult.Fail("setactive", 1, "注入的 setactive 失败");
            }

            ActiveGuid = schemeGuid;
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null) =>
            throw new NotSupportedException("本用例不创建方案");

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name) =>
            throw new NotSupportedException("本用例不改名");

        public PowerPlanStepResult DeleteScheme(string schemeGuid) =>
            throw new NotSupportedException("本用例不删除方案");

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid) =>
            throw new NotSupportedException("本用例不写设置");
    }

    private sealed class FakeStateStore : IPowerPlanStateStore
    {
        public string? Recorded { get; set; }
        public bool ThrowOnRead { get; set; }
        public int ClearCalls { get; private set; }

        public string? GetPreviousActiveSchemeGuid() =>
            ThrowOnRead ? throw new InvalidOperationException("读取记录崩溃") : Recorded;

        public void SavePreviousActiveSchemeGuid(string guid) => Recorded = guid;

        public void ClearPreviousActiveSchemeGuid()
        {
            ClearCalls++;
            Recorded = null;
        }
    }

    private static readonly GameDefinition[] Games =
    [
        new() { Name = "游戏一", Process = "game1.exe" },
    ];

    private static (GameExitPowerPlanService Service, FakeProcessController Processes, FakeAdapter Adapter, FakeStateStore Store) Build()
    {
        var processes = new FakeProcessController();
        var adapter = new FakeAdapter();
        var store = new FakeStateStore();
        return (new GameExitPowerPlanService(processes, adapter, store), processes, adapter, store);
    }

    // ---------- 跳过：零写入 ----------

    [Fact]
    public void NoConfiguredGames_SkipsWithoutWrites()
    {
        var (service, processes, adapter, _) = Build();

        var result = service.RestoreIfAllGamesExited([]);

        Assert.Equal(GameExitPowerPlanOutcome.SkippedNoConfiguredGames, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.Empty(processes.FindCalls);
        Assert.Empty(adapter.SetActiveCalls);
    }

    [Fact]
    public void GameStillRunning_SkipsWithoutWrite()
    {
        var (service, processes, adapter, _) = Build();
        processes.RunningNames.Add("game1");

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.SkippedGameStillRunning, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.Empty(adapter.SetActiveCalls);
        // 进程名按旧版口径去掉 .exe 再枚举（FindByName 接收不含后缀的名称）。
        Assert.Equal(["game1"], processes.FindCalls);
    }

    [Fact]
    public void OneOfMultipleGamesStillRunning_SkipsWithoutWrite()
    {
        var (service, processes, adapter, _) = Build();
        processes.RunningNames.Add("game2");

        var result = service.RestoreIfAllGamesExited(
        [
            new() { Name = "游戏一", Process = "game1.exe" },
            new() { Name = "游戏二", Process = "game2.exe" },
        ]);

        Assert.Equal(GameExitPowerPlanOutcome.SkippedGameStillRunning, result.Outcome);
        Assert.Equal(["game1", "game2"], processes.FindCalls);
        Assert.Empty(adapter.SetActiveCalls);
    }

    [Fact]
    public void ActiveSchemeIsNotGamePlan_SkipsWithoutWrite()
    {
        var (service, processes, adapter, store) = Build();
        adapter.ActiveGuid = UserPlanGuid;
        store.Recorded = KnownIdentifiers.BalancedPowerPlanGuid;

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.SkippedPlanNotActive, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.Empty(adapter.SetActiveCalls);
        Assert.Equal(UserPlanGuid, adapter.ActiveGuid);
    }

    // ---------- 安全检查失败：保持现状、零写入 ----------

    /// <summary>ERR-01 同一口径：枚举失败不是"没在运行"，无法确认时不许还原。</summary>
    [Fact]
    public void ProcessEnumerationFails_FailsWithoutWrite()
    {
        var (service, processes, adapter, _) = Build();
        processes.OnFindFailure = new InvalidOperationException("访问被拒绝");

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.Failed, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Equal(OptimizationReason.EnumerationFailed, result.Reason);
        Assert.Contains("访问被拒绝", result.Message);
        Assert.Contains("未做任何写入", result.Message);
        Assert.Empty(adapter.SetActiveCalls);
    }

    [Fact]
    public void ActiveSchemeQueryFails_FailsWithoutWrite()
    {
        var (service, _, adapter, _) = Build();
        adapter.ActiveError = "powercfg 不可用";

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.Failed, result.Outcome);
        Assert.Contains("powercfg 不可用", result.Message);
        Assert.Empty(adapter.SetActiveCalls);
    }

    [Fact]
    public void ListSchemesFails_FailsWithoutWrite()
    {
        var (service, _, adapter, store) = Build();
        adapter.ListError = "枚举失败";
        store.Recorded = UserPlanGuid;

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.Failed, result.Outcome);
        Assert.Contains("枚举电源方案失败", result.Message);
        Assert.Equal(OptimizationReason.ReadFailed, result.Reason);
        Assert.Contains("枚举失败", result.Message);
        Assert.Empty(adapter.SetActiveCalls);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
    }

    // ---------- 恢复：记录的原方案 ----------

    [Fact]
    public void AllGamesExitedAndGamePlanActive_RestoresRecordedScheme()
    {
        var (service, _, adapter, store) = Build();
        store.Recorded = UserPlanGuid;

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.Restored, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.True(result.ChangedSystem);
        Assert.Equal(UserPlanGuid, result.RestoredSchemeGuid);
        Assert.Equal(UserPlanGuid, adapter.ActiveGuid);
        Assert.Equal([UserPlanGuid], adapter.SetActiveCalls);
        Assert.Empty(result.WarningList);
        // 记录指向的正是"游戏前的方案"，保留以便下次激活时继续比对；还原不清理记录。
        Assert.Equal(UserPlanGuid, store.Recorded);
        Assert.Equal(0, store.ClearCalls);
    }

    [Fact]
    public void ProcessNameWithoutExeSuffix_IsLookedUpWithoutSuffix()
    {
        var (service, processes, adapter, store) = Build();
        store.Recorded = UserPlanGuid;

        var result = service.RestoreIfAllGamesExited([new() { Name = "游戏", Process = "Game1" }]);

        Assert.Equal(GameExitPowerPlanOutcome.Restored, result.Outcome);
        Assert.Equal(["Game1"], processes.FindCalls);
        Assert.Equal(UserPlanGuid, adapter.ActiveGuid);
    }

    // ---------- 回退“平衡”（PWR-01 既有语义） ----------

    [Fact]
    public void RecordedSchemeMissing_FallsBackToBalanced()
    {
        var (service, _, adapter, store) = Build();
        store.Recorded = null;

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.RestoredBalanced, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, result.RestoredSchemeGuid);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, adapter.ActiveGuid);
    }

    /// <summary>记录本身指向游戏方案（异常现场）：不能"还原成自己"，按不可用处理。</summary>
    [Fact]
    public void RecordedSchemeIsGamePlan_FallsBackToBalanced()
    {
        var (service, _, adapter, store) = Build();
        store.Recorded = KnownIdentifiers.GamePowerPlanGuid;

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.RestoredBalanced, result.Outcome);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, adapter.ActiveGuid);
        Assert.Equal([KnownIdentifiers.BalancedPowerPlanGuid], adapter.SetActiveCalls);
    }

    /// <summary>记录指向已删除的方案：不切到不存在的 GUID，回退“平衡”。</summary>
    [Fact]
    public void RecordedSchemeDeleted_FallsBackToBalanced()
    {
        var (service, _, adapter, store) = Build();
        store.Recorded = "99999999-0000-0000-0000-000000000000";

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.RestoredBalanced, result.Outcome);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, adapter.ActiveGuid);
    }

    [Fact]
    public void StateStoreReadThrows_WarnsAndFallsBackToBalanced()
    {
        var (service, _, adapter, store) = Build();
        store.ThrowOnRead = true;

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.RestoredBalanced, result.Outcome);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, adapter.ActiveGuid);
        Assert.Contains(result.WarningList, warning => warning.Contains("读取原活动方案记录失败"));
    }

    [Fact]
    public void RecordedSchemeActivationFails_FallsBackToBalancedWithWarning()
    {
        var (service, _, adapter, store) = Build();
        store.Recorded = UserPlanGuid;
        adapter.FailOnSetActive = true;

        var result = service.RestoreIfAllGamesExited(Games);

        // 第一次还原记录失败、回退“平衡”也失败 → 整体失败且保持现状（游戏方案仍在活动）。
        Assert.Equal(GameExitPowerPlanOutcome.Failed, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Contains(result.WarningList, warning => warning.Contains($"还原原活动方案 {UserPlanGuid} 失败"));
        Assert.Contains("回退“平衡”也失败", result.Message);
        Assert.Equal(2, adapter.SetActiveCalls.Count);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
    }

    [Fact]
    public void FallbackActivationFails_ReportsFailureAndKeepsCurrentPlan()
    {
        var (service, _, adapter, store) = Build();
        store.Recorded = null;
        adapter.FailOnSetActive = true;

        var result = service.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.Failed, result.Outcome);
        Assert.Contains("还原电源方案失败", result.Message);
        Assert.Equal(OptimizationReason.WriteFailed, result.Reason);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
    }

    /// <summary>记录方案切换失败但回退成功：结果是“已回退平衡”，并保留失败警告供留痕。</summary>
    [Fact]
    public void RecordedSchemeActivationFails_FallbackSucceeds_ReportsBalancedWithWarning()
    {
        var (_, _, adapter, store) = Build();
        store.Recorded = UserPlanGuid;
        var setCalls = 0;
        // 第一次（记录方案）失败，第二次（平衡）成功：用委托适配器包装更贴近现场。
        var flaky = new FlakyAdapter(adapter, _ => ++setCalls == 1);
        var serviceWithFlaky = new GameExitPowerPlanService(new FakeProcessController(), flaky, store);

        var result = serviceWithFlaky.RestoreIfAllGamesExited(Games);

        Assert.Equal(GameExitPowerPlanOutcome.RestoredBalanced, result.Outcome);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, flaky.ActiveGuid);
        Assert.Contains(result.WarningList, warning => warning.Contains("将回退内置“平衡”方案"));
    }

    /// <summary>包一层：SetActiveScheme 首次失败、后续交给底层适配器。</summary>
    private sealed class FlakyAdapter(IPowerPlanAdapter inner, Func<string, bool> shouldFail) : IPowerPlanAdapter
    {
        public string? ActiveGuid => inner.GetActiveScheme().Guid;

        public PowerPlanListResult ListSchemes() => inner.ListSchemes();

        public PowerPlanGuidResult GetActiveScheme() => inner.GetActiveScheme();

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null) =>
            inner.DuplicateScheme(templateGuid, newSchemeGuid);

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name) =>
            inner.RenameScheme(schemeGuid, name);

        public PowerPlanStepResult SetActiveScheme(string schemeGuid) =>
            shouldFail(schemeGuid)
                ? PowerPlanStepResult.Fail("setactive", 1, "注入的首次 setactive 失败")
                : inner.SetActiveScheme(schemeGuid);

        public PowerPlanStepResult DeleteScheme(string schemeGuid) => inner.DeleteScheme(schemeGuid);

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid) =>
            inner.ApplyOptimizationSettings(schemeGuid);
    }
}
