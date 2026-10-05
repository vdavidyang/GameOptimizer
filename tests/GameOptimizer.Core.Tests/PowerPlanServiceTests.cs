using GameOptimizer.Core.Domain;
using GameOptimizer.Core.PowerPlan;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>电源计划用例（P3-4）：幂等创建/更新、原活动方案记录与恢复、退出码失败处理。</summary>
public sealed class PowerPlanServiceTests
{
    private sealed class FakeAdapter : IPowerPlanAdapter
    {
        public List<PowerPlanScheme> Schemes { get; set; } = [];
        public string? ActiveGuid { get; set; }
        public bool FailOnSetActive { get; set; }
        public List<string> Commands { get; } = [];

        public PowerPlanListResult ListSchemes() => new(true, schemes: Schemes);

        public PowerPlanGuidResult GetActiveScheme() => ActiveGuid is null
            ? new PowerPlanGuidResult(false, Error: "无法解析活动方案")
            : new PowerPlanGuidResult(true, Guid: ActiveGuid);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null)
        {
            Commands.Add("duplicatescheme");
            Assert.Equal(KnownIdentifiers.HighPerformancePlanTemplateGuid, templateGuid);
            Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, newSchemeGuid);
            var guid = newSchemeGuid ?? Guid.NewGuid().ToString();
            Schemes.Add(new PowerPlanScheme(guid, "高性能", false));
            return new PowerPlanGuidResult(true, Guid: guid);
        }

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name)
        {
            Commands.Add("changename");
            var index = Schemes.FindIndex(s => string.Equals(s.Guid, schemeGuid, StringComparison.OrdinalIgnoreCase));
            Schemes[index] = Schemes[index] with { Name = name };
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanStepResult SetActiveScheme(string schemeGuid)
        {
            Commands.Add("setactive");
            if (FailOnSetActive)
            {
                return PowerPlanStepResult.Fail("powercfg /setactive", 1);
            }

            ActiveGuid = schemeGuid;
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanStepResult DeleteScheme(string schemeGuid)
        {
            Commands.Add("delete");
            Schemes.RemoveAll(s => string.Equals(s.Guid, schemeGuid, StringComparison.OrdinalIgnoreCase));
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid)
        {
            Commands.Add("applysettings");
            return PowerPlanSettingsApplyResult.Ok;
        }
    }

    private sealed class FakeStateStore : IPowerPlanStateStore
    {
        public string? Recorded { get; set; }
        public int ClearCalls { get; private set; }

        public string? GetPreviousActiveSchemeGuid() => Recorded;

        public void SavePreviousActiveSchemeGuid(string guid) => Recorded = guid;

        public void ClearPreviousActiveSchemeGuid() => ClearCalls++;
    }

    [Fact]
    public void CreateOrUpdate_NotExisting_CreatesRenamesAppliesAndActivates()
    {
        var adapter = new FakeAdapter { ActiveGuid = "user-plan" };
        var state = new FakeStateStore();
        var service = new PowerPlanService(adapter, state);

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["duplicatescheme", "changename", "applysettings", "setactive"], adapter.Commands);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, adapter.ActiveGuid);
        // 激活前记录了用户的原活动方案。
        Assert.Equal("user-plan", state.Recorded);
    }

    /// <summary>当前活动方案已是本工具方案时不覆盖记录（保留最初原方案）。</summary>
    [Fact]
    public void CreateOrUpdate_AlreadyActive_KeepsPreviousRecord()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, true)],
            ActiveGuid = KnownIdentifiers.GamePowerPlanGuid,
        };
        var state = new FakeStateStore { Recorded = "user-plan" };
        var service = new PowerPlanService(adapter, state);

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("user-plan", state.Recorded);
        Assert.DoesNotContain("duplicatescheme", adapter.Commands);
    }

    /// <summary>已存在同名方案：幂等更新（不再复制新方案），重新应用设置并激活。</summary>
    [Fact]
    public void CreateOrUpdate_ExistingPlan_UpdatesWithoutDuplicate()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme("existing-guid", KnownIdentifiers.PowerPlanName, false)],
            ActiveGuid = "user-plan",
        };
        var state = new FakeStateStore();
        var service = new PowerPlanService(adapter, state);

        var result = service.CreateOrUpdate();

        Assert.True(result.Succeeded, result.Error);
        Assert.DoesNotContain("duplicatescheme", adapter.Commands);
        Assert.Contains("applysettings", adapter.Commands);
        Assert.Contains("setactive", adapter.Commands);
    }

    [Fact]
    public void CreateOrUpdate_SetActiveFails_ReportsFailure()
    {
        var adapter = new FakeAdapter { FailOnSetActive = true, ActiveGuid = "user-plan" };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.CreateOrUpdate();

        Assert.False(result.Succeeded);
        Assert.Contains("激活电源方案失败", result.Error);
    }

    [Fact]
    public void Remove_PlanMissing_IdempotentSuccess()
    {
        var adapter = new FakeAdapter();
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(adapter.Commands);
    }

    [Fact]
    public void Remove_PlanActive_RestoresRecordedPlanThenDeletes()
    {
        var adapter = new FakeAdapter
        {
            // 列表中须包含记录的原方案（服务仅在记录方案仍存在时恢复）。
            Schemes =
            [
                new PowerPlanScheme("game-guid", KnownIdentifiers.PowerPlanName, true),
                new PowerPlanScheme("user-plan", "用户方案", false),
            ],
            ActiveGuid = "game-guid",
        };
        var state = new FakeStateStore { Recorded = "user-plan" };
        var service = new PowerPlanService(adapter, state);

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("user-plan", result.RestoredSchemeGuid);
        Assert.Equal("user-plan", adapter.ActiveGuid);
        Assert.DoesNotContain(adapter.Schemes, s => s.Guid == "game-guid");
        Assert.Equal(1, state.ClearCalls);
    }

    /// <summary>记录的原方案已不存在 → 回退内置"平衡"。</summary>
    [Fact]
    public void Remove_RecordedPlanGone_FallsBackToBalanced()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme("game-guid", KnownIdentifiers.PowerPlanName, true)],
            ActiveGuid = "game-guid",
        };
        var state = new FakeStateStore { Recorded = "deleted-plan" };
        var service = new PowerPlanService(adapter, state);

        var result = service.Remove();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, result.RestoredSchemeGuid);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, adapter.ActiveGuid);
    }

    [Fact]
    public void Remove_CannotReadActiveScheme_CancelsDelete()
    {
        var adapter = new FakeAdapter
        {
            Schemes = [new PowerPlanScheme("game-guid", KnownIdentifiers.PowerPlanName, true)],
            ActiveGuid = null,
        };
        var service = new PowerPlanService(adapter, new FakeStateStore());

        var result = service.Remove();

        Assert.False(result.Succeeded);
        Assert.Contains("无法确认当前活动方案", result.Error);
        Assert.NotEmpty(adapter.Schemes);
    }
}
