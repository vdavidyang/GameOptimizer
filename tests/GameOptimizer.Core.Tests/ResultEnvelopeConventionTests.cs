using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 单操作结果信封约定的直接用例（MAINT-10）：约定正文见 architecture.md「Core 用例与设计模式」，
/// 断言经 <see cref="ResultEnvelopeAssertions"/> 反射辅助逐类钉住 ——
/// 两要素（`Succeeded` / `Error`）不变量、警告的两种结构化携带形态（并入式 vs 列表式）、
/// "跳过不是失败"的结局语义，以及辅助对畸形信封的响亮失败。
/// 存量信封不批量迁移；本类是"新类型按约定挑用对应重载"的示范。
/// </summary>
public sealed class ResultEnvelopeConventionTests
{
    /// <summary>两要素族的成功信封：`Error` 恰为 null（四类代表性 `Ok` 工厂）。</summary>
    [Fact]
    public void SuccessEnvelopes_ErrorIsNull()
    {
        OperationResult.Ok.ShouldBeSuccess();
        SettingsSaveResult.Ok.ShouldBeSuccess();
        WmiOperationResult.Ok.ShouldBeSuccess();
        ScenarioProfileSaveResult.Ok.ShouldBeSuccess();
    }

    /// <summary>两要素族的失败信封：`Error` 非空且携带原因；WMI-04 的结构化恢复结局与中文文本并存。</summary>
    [Fact]
    public void FailureEnvelopes_ErrorCarriesReason()
    {
        OperationResult.Fail("枚举电源方案失败").ShouldBeFailure("枚举电源方案失败");
        SettingsSaveResult.Fail("写入失败：目标被独占").ShouldBeFailure("写入失败");
        ScenarioProfileSaveResult.Fail("目录不可写").ShouldBeFailure("目录不可写");
        CrossCleanResult.Fail("目标不是 League 安装").ShouldBeFailure("目标不是 League 安装");

        var wmi = WmiOperationResult.Fail("替换失败：绑定建不起来", WmiSubscriptionRestoreOutcome.RestoreFailed);
        wmi.ShouldBeFailure("替换失败");
        Assert.Equal(WmiSubscriptionRestoreOutcome.RestoreFailed, wmi.RestoreOutcome);
        Assert.Equal(WmiSubscriptionFailureReason.Unknown, wmi.ReasonCode);
        Assert.Equal(WmiOperationOutcomeCode.Failed, wmi.OutcomeCode);

        var classified = WmiOperationResult.Fail(
            "系统写入锁不可用",
            WmiSubscriptionFailureReason.SystemLockUnavailable);
        Assert.Equal(WmiSubscriptionFailureReason.SystemLockUnavailable, classified.ReasonCode);

        var enable = WmiSubscriptionEnableResult.Fail(
            "预创建失败",
            WmiSubscriptionRestoreOutcome.NotAttempted,
            WmiSubscriptionFailureReason.StagingValidationFailed);
        Assert.Equal(WmiSubscriptionFailureReason.StagingValidationFailed, enable.ReasonCode);

        var refresh = WmiSubscriptionRefreshResult.Fail(
            "无法读取状态",
            WmiSubscriptionFailureReason.SubscriptionStateQueryFailed);
        Assert.Equal(WmiSubscriptionFailureReason.SubscriptionStateQueryFailed, refresh.ReasonCode);
    }

    /// <summary>并入式警告形态（PowerPlanOperationResult）：列表结构化携带，且展示文本已并入 —— 只读展示文本的调用方不会漏看。</summary>
    [Fact]
    public void ComposedWarningsShape_WarningsInListAndDisplayText()
    {
        var ok = PowerPlanOperationResult.Ok("已创建游戏电源计划", warnings: ["设置项在当前 Windows 版本不存在"]);
        ok.ShouldBeSuccess();
        ok.ShouldCarryWarnings("设置项在当前 Windows 版本不存在");
        Assert.Contains("设置项在当前 Windows 版本不存在", ok.Message);

        var fail = PowerPlanOperationResult.Fail("激活失败", warnings: ["激活失败：拒绝访问"]);
        fail.ShouldBeFailure("激活失败");
        fail.ShouldCarryWarnings("激活失败：拒绝访问");
        Assert.Contains("激活失败：拒绝访问", fail.Error);
    }

    /// <summary>列表式警告形态（GameExitPowerPlanResult）：列表结构化携带、展示文本保持原文，由 Worker / UI 各自渲染。</summary>
    [Fact]
    public void ListOnlyWarningsShape_WarningsStayInList()
    {
        var restored = new GameExitPowerPlanResult(
            GameExitPowerPlanOutcome.Restored, "已还原到游戏前的电源方案", RestoredSchemeGuid: "recorded-guid",
            Warnings: ["读取原活动方案记录失败：拒绝访问（将回退内置“平衡”方案）"]);
        restored.ShouldBeSuccess();
        restored.ShouldCarryWarnings("读取原活动方案记录失败：拒绝访问（将回退内置“平衡”方案）");
        Assert.DoesNotContain("读取原活动方案记录失败", restored.Message);
    }

    /// <summary>跳过是结局枚举的独立值而非失败：两类电源计划回调的跳过结局都是成功信封。</summary>
    [Fact]
    public void SkipOutcomes_AreSuccessEnvelopes()
    {
        new GameExitPowerPlanResult(
            GameExitPowerPlanOutcome.SkippedGameStillRunning, "游戏进程仍在运行：game.exe（PID 4242）；未还原电源方案")
            .ShouldBeSuccess();
        new GameLaunchPowerPlanResult(
            GameLaunchPowerPlanOutcome.SkippedPlanAlreadyActive, "游戏电源计划已是活动方案")
            .ShouldBeSuccess();
    }

    /// <summary>辅助对畸形信封响亮失败：缺 `Succeeded` 属性 → 说明性异常而非静默通过。</summary>
    [Fact]
    public void Helper_MissingSucceededProperty_ThrowsDescriptively()
    {
        var probe = new NotAnEnvelope("只是个带 Error 的普通记录");

        var ex = Assert.Throws<InvalidOperationException>(() => probe.ShouldBeSuccess());
        Assert.Contains(nameof(NotAnEnvelope), ex.Message);
        Assert.Contains("Succeeded", ex.Message);
    }

    /// <summary>辅助对畸形信封响亮失败：失败信封的 `Error` 为 null（两要素被破坏）→ 断言失败。</summary>
    [Fact]
    public void Helper_FailureWithoutError_FailsLoudly()
    {
        var probe = new SilentFailure(Succeeded: false, Error: null);

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => probe.ShouldBeFailure());
    }

    /// <summary>场景切换结果三态契约：Ok 走两要素；Fail 前置失败走两要素；半切换刻意 Error 为 null 且以 HasFailures / IsPartialSwitch 标识。</summary>
    [Fact]
    public void ScenarioProfileSwitchResult_ExplicitThreeOutcomeContract()
    {
        var ok = new ScenarioProfileSwitchResult
        {
            Steps = [OperationItemResult.Success("当前档", "已切换"), OperationItemResult.Skipped("上一档", "未覆盖")],
        };
        ok.ShouldBeSuccess();
        Assert.True(ok.Succeeded);
        Assert.False(ok.HasFailures);
        Assert.False(ok.IsPartialSwitch);

        // Fail 工厂及带失败步骤的前置失败：Error 非空即表示“未开始系统改动”，不是半切换。
        ScenarioProfileSwitchResult.Fail("配置档不可用").ShouldBeFailure("配置档不可用");
        var preWriteWithStep = new ScenarioProfileSwitchResult
        {
            Error = "写入机器级配置失败，未应用其余步骤：磁盘只读",
            Steps =
            [
                OperationItemResult.Success("上一档", "已保存"),
                OperationItemResult.Failure("机器级配置（games.json）", "磁盘只读"),
            ],
        };
        preWriteWithStep.ShouldBeFailure("未应用其余步骤");
        Assert.True(preWriteWithStep.HasFailures);
        Assert.False(preWriteWithStep.IsPartialSwitch);

        var targetMissing = ScenarioProfileSwitchResult.Fail("未找到配置档：p-x") with { TargetMissing = true };
        targetMissing.ShouldBeFailure("p-x");
        Assert.True(targetMissing.TargetMissing);

        // 半切换：Succeeded=false 且 Error=null（不调 ShouldBeFailure，因为 Error 刻意留给“未改动系统”的前置失败），
        // 由 HasFailures / IsPartialSwitch 显式承载，调用方据此保留恢复依据并允许重试。
        var partial = new ScenarioProfileSwitchResult
        {
            Steps =
            [
                OperationItemResult.Success("机器级配置（games.json）", "已写入"),
                OperationItemResult.Failure("反作弊自动优化订阅", "WMI 创建失败"),
            ],
        };
        Assert.False(partial.Succeeded);
        Assert.Null(partial.Error);
        Assert.True(partial.HasFailures);
        Assert.True(partial.IsPartialSwitch);
        Assert.False(partial.TargetMissing);
    }

    /// <summary>ScenarioProfileSaveResult 的 Fail / CAS 冲突形态：失败原因非空，冲突标记不翻转成功语义。</summary>
    [Fact]
    public void ScenarioProfileSaveResult_ConflictIsExplicitFailure()
    {
        ScenarioProfileSaveResult.Ok.ShouldBeSuccess();
        Assert.False(ScenarioProfileSaveResult.Ok.Conflict);

        var conflict = ScenarioProfileSaveResult.Fail("profiles.json 在读取后已被其他操作修改") with { Conflict = true };
        conflict.ShouldBeFailure("已被其他操作修改");
        Assert.True(conflict.Conflict);
    }

    private sealed record NotAnEnvelope(string Error);

    private sealed record SilentFailure(bool Succeeded, string? Error);
}
