using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 健康中心修复计划 / 结果的呈现文本矩阵（FEAT-05，TEST-07 补齐）：计划与执行结果的结构化模型
/// → 逐类别的"目标 / 问题 / 将执行 / 影响 / 回滚"文案。未知枚举臂经显式越界值锁定兜底文案
/// （呈现层不猜未知状态）。纯函数测试，恒等脱敏（mask = 原样返回），不触碰系统状态。
/// </summary>
public sealed class RepairPlanTextTests
{
    private static string? Identity(string? detail) => detail;

    private static SystemChangeItem Item(
        SystemChangeKind kind,
        int targetCount = 3,
        WmiSubscriptionCompleteness? completeness = null,
        string? parts = null,
        bool drift = false) => new()
    {
        Id = "item-1",
        Kind = kind,
        SubscriptionCompleteness = completeness,
        SubscriptionParts = parts,
        IsContentDrift = drift,
        TargetCount = targetCount,
    };

    // ---- 手工处置建议：按 Kind 映射（含未知兜底臂） ----

    [Theory]
    [InlineData(SystemHealthFindingKind.WorkerMissing, "Worker 可执行文件缺失（细节）：WMI 回调会断链")]
    [InlineData(SystemHealthFindingKind.ConfigUnusable, "games.json当前不可作为系统写入依据（细节）：订阅修复与自动优化已暂停")]
    [InlineData(SystemHealthFindingKind.ConfigQueryFailed, "无法确认 games.json 的状态：细节")]
    [InlineData(SystemHealthFindingKind.SubscriptionQueryFailed, "无法确认games.json的状态：细节。为避免在未知状态上写入，未生成修复项")]
    [InlineData(SystemHealthFindingKind.AclQueryFailed, "无法确认games.json的状态：细节")]
    [InlineData(SystemHealthFindingKind.DataDirectoryMissing, "数据目录不存在：应用或 Worker 下次启动会自动创建并加固，无需处理")]
    [InlineData(SystemHealthFindingKind.WorkerQueryFailed, "无法确认 Worker 可达性：细节")]
    [InlineData(SystemHealthFindingKind.PowerPlanQueryFailed, "无法确认games.json的状态：细节")]
    [InlineData(SystemHealthFindingKind.PowerPlanNameConflict, "存在与游戏电源计划同名但 GUID 不同的方案（细节）：不属于本工具")]
    public void DescribeFinding_KnownKinds_MapTheirWording(SystemHealthFindingKind kind, string expectedPrefix)
    {
        var text = RepairPlanText.DescribeFinding(
            new SystemHealthFinding(kind, "games.json", "细节"), Identity);

        Assert.StartsWith(expectedPrefix, text);
    }

    [Fact]
    public void DescribeFinding_UnknownKind_FallsBackToManualConfirmation()
    {
        var text = RepairPlanText.DescribeFinding(
            new SystemHealthFinding((SystemHealthFindingKind)999, "未知分节", null), Identity);

        // Detail 为 null 时兜底文案补"需要人工确认"，不呈现空括号。
        Assert.Equal("未知分节：需要人工确认", text);
    }

    // ---- 修复项的多行呈现：目标 / 问题 / 将执行 / 影响 / 回滚 逐类别矩阵 ----

    [Fact]
    public void DescribeItem_SubscriptionPartial_RendersPartsAndFillAction()
    {
        var text = RepairPlanText.DescribeItem(
            Item(SystemChangeKind.RepairAntiCheatSubscription,
                completeness: WmiSubscriptionCompleteness.Partial, parts: "filter + consumer，binding 缺失"),
            Identity);

        Assert.Contains("反作弊自动优化订阅（WMI 永久订阅）", text);
        Assert.Contains("问题：订阅结构不完整（filter + consumer，binding 缺失），回调不会触发", text);
        Assert.Contains("将执行：按当前配置核对并收敛订阅三要素：结构不完整则补齐，内容漂移则事务化重建", text);
        Assert.Contains("影响：收敛期间订阅短暂不存在，进程恰在该窗口启动则该次不优化", text);
        Assert.Contains("回滚：失败时自动恢复修复前的三要素快照（事务化替换）", text);
    }

    [Fact]
    public void DescribeItem_GameExitWithoutTargets_RendersDisableSemantics()
    {
        var text = RepairPlanText.DescribeItem(
            Item(SystemChangeKind.RepairGameExitSubscription, targetCount: 0), Identity);

        Assert.Contains("游戏退出还原订阅（WMI 永久订阅）", text);
        Assert.Contains("问题：订阅存在，但当前配置没有任何参与对应功能的目标（列表为空或全部被条目排除），订阅应禁用", text);
        Assert.Contains("将执行：移除订阅三要素（filter / consumer / binding），禁用该自动优化", text);
        Assert.Contains("影响：订阅移除后，游戏退出不再触发电源计划还原", text);
    }

    [Fact]
    public void DescribeItem_GameLaunchWithoutTargets_RendersDisableSemantics()
    {
        var text = RepairPlanText.DescribeItem(
            Item(SystemChangeKind.RepairGameLaunchSubscription, targetCount: 0), Identity);

        Assert.Contains("游戏启动激活订阅（WMI 永久订阅）", text);
        Assert.Contains("问题：订阅存在，但当前配置没有任何参与对应功能的目标", text);
        Assert.Contains("影响：订阅移除后，游戏启动不再触发电源计划激活", text);
    }

    [Fact]
    public void DescribeItem_AntiCheatWithoutTargets_RendersRemovalImpact()
    {
        var text = RepairPlanText.DescribeItem(
            Item(SystemChangeKind.RepairAntiCheatSubscription, targetCount: 0), Identity);

        Assert.Contains("问题：当前配置列表为空，订阅仍在监控已删除的条目", text);
        Assert.Contains("影响：订阅移除后，对应进程启动不再触发自动优化", text);
    }

    [Fact]
    public void DescribeItem_GameAffinityWithTargets_RendersConvergenceSemantics()
    {
        var text = RepairPlanText.DescribeItem(
            Item(SystemChangeKind.RepairGameAffinitySubscription, targetCount: 5, drift: true), Identity);

        Assert.Contains("游戏相关性自动优化订阅（WMI 永久订阅）", text);
        Assert.Contains("问题：订阅内容与当前配置不一致（WQL 或回调命令行漂移，可能指向旧版本 / 旧脚本路径）", text);
        Assert.Contains("影响：收敛期间订阅短暂不存在，进程恰在该窗口启动则该次不优化；完成后回调指向当前 Worker 与当前配置", text);
    }

    [Fact]
    public void DescribeItem_GameExitWithTargets_RendersEventWindowSemantics()
    {
        var text = RepairPlanText.DescribeItem(
            Item(SystemChangeKind.RepairGameExitSubscription, targetCount: 2, drift: true), Identity);

        Assert.Contains("影响：收敛期间订阅短暂不存在，事件恰在该窗口发生则该次不处理", text);
    }

    [Fact]
    public void DescribeItem_AclKind_RendersAclWording()
    {
        var text = RepairPlanText.DescribeItem(
            Item(SystemChangeKind.RepairDataDirectoryAcl), Identity);

        Assert.Contains("数据目录 ACL（含 games.json 继承）", text);
        Assert.Contains("问题：ACL 状态未知", text);
        Assert.Contains("将执行：按基线重写目录 DACL（SYSTEM / Administrators 完全控制、Users 只读、禁用继承）", text);
        Assert.Contains("影响：基线外主体的授权会被移除（显式 Deny 规则保留）；修复前的 ACL 审计写入 gui.log", text);
        Assert.Contains("回滚：修复失败时旧 ACL 原样保留", text);
    }

    [Fact]
    public void DescribeItem_UnknownKind_RendersUnknownWordingOnEveryLine()
    {
        var text = RepairPlanText.DescribeItem(
            Item((SystemChangeKind)999), Identity);

        Assert.StartsWith("未知目标", text);
        Assert.Contains("问题：未知问题", text);
        Assert.Contains("将执行：未知动作", text);
        Assert.Contains("影响：未知影响", text);
        Assert.Contains("回滚：未知回滚方式", text);
    }

    // ---- 计划摘要与执行结果汇总 ----

    [Fact]
    public void BuildPlanSummary_NoItemsAndNoFindings_ShowsNothingToRepair()
    {
        var text = RepairPlanText.BuildPlanSummary(new SystemChangePlan
        {
            CreatedAt = DateTimeOffset.Now,
            Items = [],
            Findings = [],
        });

        Assert.Equal("未发现可自动修复的问题", text);
    }

    [Fact]
    public void BuildPlanSummary_ItemsAndFindings_ShowsBothCounts()
    {
        var text = RepairPlanText.BuildPlanSummary(new SystemChangePlan
        {
            CreatedAt = DateTimeOffset.Now,
            Items = [Item(SystemChangeKind.RepairDataDirectoryAcl)],
            Findings = [new SystemHealthFinding(SystemHealthFindingKind.WorkerMissing, "Worker", "细节")],
        });

        Assert.Contains("发现 1 项可自动修复的问题", text);
        Assert.Contains("另有 1 项需手工处置", text);
    }

    [Fact]
    public void BuildResultSummary_AllSucceeded_ShowsFullSuccess()
    {
        var text = RepairPlanText.BuildResultSummary(
            new SystemRepairExecutionResult(
                [SystemRepairItemResult.Success("item-1", SystemChangeKind.RepairDataDirectoryAcl, "已按基线重写")]),
            Identity);

        Assert.StartsWith("修复完成：1 项全部成功。已自动复检", text);
        Assert.Contains("[成功] 数据目录 ACL（含 games.json 继承）：已按基线重写", text);
    }

    [Fact]
    public void BuildResultSummary_FailuresWithConfirmedRestore_ShowsTargetsIntact()
    {
        var text = RepairPlanText.BuildResultSummary(
            new SystemRepairExecutionResult(
            [
                SystemRepairItemResult.Fail("item-1", SystemChangeKind.RepairAntiCheatSubscription, "写入失败",
                    WmiSubscriptionRestoreOutcome.Restored),
            ]),
            Identity);

        Assert.StartsWith("修复完成：成功 0 项，失败 1 项。失败项的目标保持原样；", text);
        Assert.Contains("[失败] 反作弊自动优化订阅（WMI 永久订阅）：写入失败", text);
    }

    [Fact]
    public void BuildResultSummary_FailuresWithUnconfirmedRestore_WarnsAboutBrokenChain()
    {
        var text = RepairPlanText.BuildResultSummary(
            new SystemRepairExecutionResult(
            [
                SystemRepairItemResult.Fail("item-1", SystemChangeKind.RepairGameAffinitySubscription, "写入失败",
                    WmiSubscriptionRestoreOutcome.VerifyMismatch),
            ]),
            Identity);

        // WMI-04：恢复未确认不得笼统宣称"目标保持原样"。
        Assert.StartsWith("修复完成：成功 0 项，失败 1 项。部分失败项的旧订阅恢复未确认（自动优化链路可能已断开，需人工处理）；", text);
    }
}
