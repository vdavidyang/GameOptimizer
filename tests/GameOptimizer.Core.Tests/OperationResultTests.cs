using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Maintenance;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 批量 / 一键结果词汇的汇总口径（ERR-02）：<see cref="OperationStatus.IsFailure"/> 是唯一呈现口径 ——
/// 汇总计数（FailedCount / HasFailures）必须与它一致，枚举失败不得被静默折算为成功。
/// </summary>
public sealed class OperationResultTests
{
    [Fact]
    public void FailedCount_IncludesEnumerationFailedPerIsFailureRule()
    {
        var batch = new BatchOperationResult(
        [
            new OperationItemResult("game1.exe", OperationStatus.Succeeded, "已写入"),
            new OperationItemResult("game2.exe", OperationStatus.Failed, "拒绝访问"),
            new OperationItemResult("sguard.exe", OperationStatus.EnumerationFailed, "进程枚举失败：拒绝访问。"),
        ]);

        Assert.Equal(1, batch.SucceededCount);
        Assert.Equal(2, batch.FailedCount);
        Assert.Equal(1, batch.EnumerationFailedCount);
        Assert.Equal(0, batch.SkippedCount);
        Assert.True(batch.HasFailures);
    }

    [Fact]
    public void FailedCount_SkippedStaysOutsideFailureRule()
    {
        var batch = new BatchOperationResult(
        [
            new OperationItemResult("game1.exe", OperationStatus.Skipped, "本工具未设置过该进程的优先级，未做修改"),
            new OperationItemResult("game2.exe", OperationStatus.Succeeded, "已写入"),
        ]);

        Assert.Equal(0, batch.FailedCount);
        Assert.Equal(0, batch.EnumerationFailedCount);
        Assert.False(batch.HasFailures);
    }

    [Fact]
    public void OneClickResult_HasFailures_CountsEnumerationFailedStepAsFailure()
    {
        var failed = new OneClickResult(
        [
            new OneClickStepResult(OneClickStepIds.GamePriority, "写入游戏进程优先级", OperationStatus.EnumerationFailed, "进程枚举失败"),
        ]);
        var skippedOnly = new OneClickResult(
        [
            new OneClickStepResult(OneClickStepIds.AntiCheatImmediate, "立即优化运行中的反作弊进程", OperationStatus.Skipped, "当前无运行中的反作弊进程"),
        ]);

        Assert.True(failed.HasFailures);
        Assert.False(skippedOnly.HasFailures);
    }

    [Fact]
    public void UninstallStep_ExposesStableReasonCodeAlongsideDetail()
    {
        var result = new UninstallStepResult("删除电源计划", false, "powercfg 失败（退出码 1）")
        {
            ReasonCode = UninstallStepReasonCode.PowerPlanRemovalFailed,
        };

        Assert.Equal(UninstallStepReasonCode.PowerPlanRemovalFailed, result.ReasonCode);
        Assert.Equal("powercfg 失败（退出码 1）", result.Detail);
    }
}
