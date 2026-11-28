using GameOptimizer.Core.Events;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 游戏启动自动激活电源计划用例（FEAT-13）：方案存在且当前不是活动方案才记录原方案并激活；
/// 方案不存在 / 已是活动方案零写入跳过，方案枚举失败与活动方案读不到不做盲切，
/// 记录原方案失败降级为警告但继续激活（与 PowerPlanService 激活路径同一口径），激活失败保持现状。
/// </summary>
public sealed class GameLaunchPowerPlanServiceTests
{
    private const string UserPlanGuid = "11111111-2222-3333-4444-555555555555";

    private sealed class FakeAdapter : IPowerPlanAdapter
    {
        public List<PowerPlanScheme> Schemes { get; } =
        [
            new(KnownIdentifiers.BalancedPowerPlanGuid, "平衡", false),
            new(UserPlanGuid, "用户方案", false),
        ];

        public string? ActiveGuid { get; set; } = KnownIdentifiers.BalancedPowerPlanGuid;
        public bool IncludeGamePlan { get; set; } = true;
        public string? ListError { get; set; }
        public string? ActiveError { get; set; }
        public bool FailOnSetActive { get; set; }
        public List<string> SetActiveCalls { get; } = [];

        public PowerPlanListResult ListSchemes()
        {
            if (ListError is not null)
            {
                return PowerPlanListResult.Fail(ListError);
            }

            var schemes = new List<PowerPlanScheme>(Schemes);
            if (IncludeGamePlan)
            {
                schemes.Add(new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, "游戏专用", false));
            }

            return new PowerPlanListResult(true, schemes: schemes);
        }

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
        public bool ThrowOnSave { get; set; }
        public int SaveCalls { get; private set; }

        public string? GetPreviousActiveSchemeGuid() => Recorded;

        public void SavePreviousActiveSchemeGuid(string guid)
        {
            SaveCalls++;
            if (ThrowOnSave)
            {
                throw new InvalidOperationException("写入记录崩溃");
            }

            Recorded = guid;
        }

        public void ClearPreviousActiveSchemeGuid() => Recorded = null;
    }

    private static (GameLaunchPowerPlanService Service, FakeAdapter Adapter, FakeStateStore Store) Build()
    {
        var adapter = new FakeAdapter();
        var store = new FakeStateStore();
        return (new GameLaunchPowerPlanService(adapter, store), adapter, store);
    }

    // ---------- 跳过：零写入 ----------

    [Fact]
    public void PlanMissing_SkipsWithoutWrites()
    {
        var (service, adapter, store) = Build();
        adapter.IncludeGamePlan = false;

        var result = service.ActivateForGameLaunch();

        Assert.Equal(GameLaunchPowerPlanOutcome.SkippedPlanMissing, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.Empty(adapter.SetActiveCalls);
        Assert.Equal(0, store.SaveCalls);
    }

    [Fact]
    public void PlanAlreadyActive_SkipsWithoutWritesAndKeepsRecordedScheme()
    {
        var (service, adapter, store) = Build();
        store.Recorded = UserPlanGuid;
        adapter.ActiveGuid = KnownIdentifiers.GamePowerPlanGuid;

        var result = service.ActivateForGameLaunch();

        Assert.Equal(GameLaunchPowerPlanOutcome.SkippedPlanAlreadyActive, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.Empty(adapter.SetActiveCalls);
        Assert.Equal(0, store.SaveCalls);
        // 不覆盖既有记录：退出还原仍指向游戏前的方案。
        Assert.Equal(UserPlanGuid, store.Recorded);
    }

    // ---------- 失败：零写入 ----------

    [Fact]
    public void SchemeEnumerationFails_FailsWithoutWrites()
    {
        var (service, adapter, store) = Build();
        adapter.ListError = "powercfg 退出码 1";

        var result = service.ActivateForGameLaunch();

        Assert.Equal(GameLaunchPowerPlanOutcome.Failed, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Contains("枚举电源方案失败", result.Message);
        Assert.Equal(OptimizationReason.ReadFailed, result.Reason);
        Assert.Empty(adapter.SetActiveCalls);
        Assert.Equal(0, store.SaveCalls);
    }

    [Fact]
    public void ActiveSchemeUnreadable_FailsWithoutWrites()
    {
        var (service, adapter, store) = Build();
        adapter.ActiveError = "注入的 getactivescheme 失败";

        var result = service.ActivateForGameLaunch();

        Assert.Equal(GameLaunchPowerPlanOutcome.Failed, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Contains("无法确认当前活动电源方案", result.Message);
        Assert.Equal(OptimizationReason.ReadFailed, result.Reason);
        Assert.Empty(adapter.SetActiveCalls);
        Assert.Equal(0, store.SaveCalls);
    }

    [Fact]
    public void ActivationFails_FailsAndKeepsRecordedScheme()
    {
        var (service, adapter, store) = Build();
        adapter.FailOnSetActive = true;

        var result = service.ActivateForGameLaunch();

        Assert.Equal(GameLaunchPowerPlanOutcome.Failed, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Contains("激活游戏电源计划失败", result.Message);
        Assert.Equal(OptimizationReason.WriteFailed, result.Reason);
        // 记录已经写下：退出还原届时按记录恢复（不因激活失败而清掉）。
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, store.Recorded);
    }

    // ---------- 激活成功 ----------

    [Fact]
    public void PlanExistsAndInactive_RecordsPreviousAndActivates()
    {
        var (service, adapter, store) = Build();
        adapter.ActiveGuid = UserPlanGuid;

        var result = service.ActivateForGameLaunch();

        Assert.Equal(GameLaunchPowerPlanOutcome.Activated, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.True(result.ChangedSystem);
        Assert.Equal(UserPlanGuid, store.Recorded);
        Assert.Equal([KnownIdentifiers.GamePowerPlanGuid], adapter.SetActiveCalls);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, result.ActivatedSchemeGuid);
    }

    [Fact]
    public void RecordSaveFails_WarnsAndStillActivates()
    {
        var (service, adapter, store) = Build();
        store.ThrowOnSave = true;

        var result = service.ActivateForGameLaunch();

        Assert.Equal(GameLaunchPowerPlanOutcome.Activated, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.Single(result.WarningList, w => w.Contains("记录原活动方案失败"));
        Assert.Equal([KnownIdentifiers.GamePowerPlanGuid], adapter.SetActiveCalls);
    }
}
