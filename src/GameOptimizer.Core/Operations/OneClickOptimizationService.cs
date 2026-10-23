using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;

namespace GameOptimizer.Core.Operations;

/// <summary>一键全开的步骤稳定标识（UI 进度展示与撤销定位共用，顺序对齐旧版实现的一键全开步骤）。</summary>
public static class OneClickStepIds
{
    /// <summary>开启反作弊自动优化（WMI 永久订阅）。</summary>
    public const string AntiCheatSubscription = "AntiCheatSubscription";

    /// <summary>立即优化运行中的反作弊进程（未找到目标属正常；不产生需要撤销的持久状态）。</summary>
    public const string AntiCheatImmediate = "AntiCheatImmediate";

    /// <summary>写入全部游戏 IFEO 优先级。</summary>
    public const string GamePriority = "GamePriority";

    /// <summary>开启游戏 CPU 相关性自动优化（WMI 永久订阅）。</summary>
    public const string GameAffinitySubscription = "GameAffinitySubscription";

    /// <summary>创建并激活游戏专用电源计划。</summary>
    public const string PowerPlan = "PowerPlan";
}

/// <summary>单个步骤的结局：成功 / 失败 / 跳过（跳过不是失败，不算谎报成功）。</summary>
public sealed record OneClickStepResult(string Id, string Name, OperationStatus Status, string? Detail = null)
{
    public bool Succeeded => Status == OperationStatus.Succeeded;
}

/// <summary>一键全开整体结果：逐步骤结局 + 汇总（供 UI 展示进度与恢复入口）。</summary>
public sealed record OneClickResult(IReadOnlyList<OneClickStepResult> Steps)
{
    public bool HasFailures => Steps.Any(s => s.Status == OperationStatus.Failed);

    /// <summary>已成功应用且可撤销的步骤（撤销入口只针对真正改动了系统状态的步骤）。</summary>
    public IReadOnlyList<string> AppliedRevertableSteps =>
        Steps
            .Where(s => s.Succeeded && s.Id != OneClickStepIds.AntiCheatImmediate)
            .Select(s => s.Id)
            .ToList();
}

/// <summary>一键全开的执行输入（游戏与反作弊配置 + 两条订阅各自的 Worker 回调命令）。</summary>
public sealed record OneClickRequest
{
    public required IReadOnlyList<GameDefinition> Games { get; init; }

    public required IReadOnlyList<AntiCheatDefinition> AntiCheat { get; init; }

    /// <summary>反作弊订阅回调命令（Worker "optimize-anticheat"）。</summary>
    public required WorkerCallbackCommand AntiCheatCallback { get; init; }

    /// <summary>游戏相关性订阅回调命令（Worker "optimize-game-affinity"）。</summary>
    public required WorkerCallbackCommand GameAffinityCallback { get; init; }
}

/// <summary>一键全开的单个步骤定义（稳定 ID + 展示名；供 UI 预先呈现进度列表）。</summary>
public sealed record OneClickStepDefinition(string Id, string Name);

/// <summary>
/// 一键全开优化（P5，步骤组成对齐旧版实现的一键全开步骤）：依次应用反作弊订阅、
/// 立即优化、游戏 IFEO 优先级、游戏相关性订阅、电源计划。
/// 单步失败如实报告且不阻断后续步骤（各步独立处理、互不阻断）；取消令牌只在
/// 步骤之间检查（步骤内部的系统写入不可分割），取消后未开始的步骤记为跳过。
/// </summary>
public sealed class OneClickOptimizationService
{
    /// <summary>计划步骤（与 Enable 的执行顺序一致）。</summary>
    public static IReadOnlyList<OneClickStepDefinition> PlannedSteps { get; } =
    [
        new(OneClickStepIds.AntiCheatSubscription, "开启反作弊自动优化（WMI 订阅）"),
        new(OneClickStepIds.AntiCheatImmediate, "立即优化运行中的反作弊进程"),
        new(OneClickStepIds.GamePriority, "写入游戏进程优先级（IFEO）"),
        new(OneClickStepIds.GameAffinitySubscription, "开启游戏 CPU 相关性自动优化（WMI 订阅）"),
        new(OneClickStepIds.PowerPlan, "创建并激活游戏专用电源计划"),
    ];

    private readonly AntiCheatSubscriptionService _antiCheatSubscriptions;
    private readonly GameAffinitySubscriptionService _gameAffinitySubscriptions;
    private readonly GamePriorityService _gamePriorities;
    private readonly PowerPlanService _powerPlans;
    private readonly RuntimeOptimizationService _runtimeOptimization;

    public OneClickOptimizationService(
        AntiCheatSubscriptionService antiCheatSubscriptions,
        GameAffinitySubscriptionService gameAffinitySubscriptions,
        GamePriorityService gamePriorities,
        PowerPlanService powerPlans,
        RuntimeOptimizationService runtimeOptimization)
    {
        _antiCheatSubscriptions = antiCheatSubscriptions;
        _gameAffinitySubscriptions = gameAffinitySubscriptions;
        _gamePriorities = gamePriorities;
        _powerPlans = powerPlans;
        _runtimeOptimization = runtimeOptimization;
    }

    /// <summary>
    /// 依次执行全部步骤；返回逐步骤结果（失败不阻断后续步骤）。
    /// <paramref name="progress"/> 在每个步骤完成后收到该步骤结果（供 UI 逐步展示进度）。
    /// </summary>
    public OneClickResult Enable(OneClickRequest request, CancellationToken cancellation = default, IProgress<OneClickStepResult>? progress = null)
    {
        var steps = new List<OneClickStepResult>();

        steps.Add(RunStep(OneClickStepIds.AntiCheatSubscription, StepName(OneClickStepIds.AntiCheatSubscription), cancellation, () =>
        {
            var result = _antiCheatSubscriptions.Enable(request.AntiCheat, request.AntiCheatCallback);
            return ToStepItem(OneClickStepIds.AntiCheatSubscription, result);
        }));
        progress?.Report(steps[^1]);

        steps.Add(RunStep(OneClickStepIds.AntiCheatImmediate, StepName(OneClickStepIds.AntiCheatImmediate), cancellation, () =>
        {
            var result = _runtimeOptimization.OptimizeAntiCheat(request.AntiCheat);
            if (!result.EnvironmentSupported)
            {
                return OperationItemResult.Failure(OneClickStepIds.AntiCheatImmediate, result.UnsupportedReason ?? "环境不支持");
            }

            if (result.AppliedCount > 0)
            {
                return OperationItemResult.Success(OneClickStepIds.AntiCheatImmediate, $"已优化 {result.AppliedCount} 个进程");
            }

            var enumerationErrors = result.Items
                .Where(i => i.Status == OperationStatus.EnumerationFailed)
                .Select(i => i.Message)
                .ToList();
            if (enumerationErrors.Count > 0)
            {
                // 枚举失败时"无运行中的反作弊进程"无从判定，不能折算为跳过（ERR-01）。
                return OperationItemResult.Failure(OneClickStepIds.AntiCheatImmediate,
                    $"进程枚举失败 {enumerationErrors.Count} 项，无法判定是否在运行：{string.Join("；", enumerationErrors)}");
            }

            return OperationItemResult.Skipped(OneClickStepIds.AntiCheatImmediate, "当前无运行中的反作弊进程");
        }));
        progress?.Report(steps[^1]);

        steps.Add(RunStep(OneClickStepIds.GamePriority, StepName(OneClickStepIds.GamePriority), cancellation, () =>
        {
            if (request.Games.Count == 0)
            {
                return OperationItemResult.Skipped(OneClickStepIds.GamePriority, "游戏列表为空");
            }

            var batch = _gamePriorities.SetAll(request.Games);
            return !batch.HasFailures
                ? OperationItemResult.Success(OneClickStepIds.GamePriority, $"已写入 {batch.SucceededCount} 项")
                : OperationItemResult.Failure(
                    OneClickStepIds.GamePriority,
                    $"成功 {batch.SucceededCount} 项，失败 {batch.FailedCount} 项：{string.Join("；", batch.Items.Where(i => i.Status == OperationStatus.Failed).Select(i => $"{i.Target}：{i.Message}"))}");
        }));
        progress?.Report(steps[^1]);

        steps.Add(RunStep(OneClickStepIds.GameAffinitySubscription, StepName(OneClickStepIds.GameAffinitySubscription), cancellation, () =>
        {
            var result = _gameAffinitySubscriptions.Enable(request.Games, request.GameAffinityCallback);
            return ToStepItem(OneClickStepIds.GameAffinitySubscription, result);
        }));
        progress?.Report(steps[^1]);

        steps.Add(RunStep(OneClickStepIds.PowerPlan, StepName(OneClickStepIds.PowerPlan), cancellation, () =>
        {
            var result = _powerPlans.CreateOrUpdate();
            return result.Succeeded
                ? OperationItemResult.Success(OneClickStepIds.PowerPlan, result.Message)
                : OperationItemResult.Failure(OneClickStepIds.PowerPlan, result.Error ?? "电源计划操作失败");
        }));
        progress?.Report(steps[^1]);

        return new OneClickResult(steps);
    }

    /// <summary>
    /// 撤销一键全开中已应用的步骤（UI 恢复入口）：关闭已开启的订阅、恢复 IFEO 优先级、
    /// 删除电源计划并恢复原活动方案。不可撤销 / 未知的步骤 ID 记为跳过；撤销失败如实报告。
    /// </summary>
    public BatchOperationResult Revert(IReadOnlyList<string> stepIds, IReadOnlyList<GameDefinition> games)
    {
        var items = new List<OperationItemResult>();
        foreach (var id in stepIds.Distinct())
        {
            items.Add(RevertStep(id, games));
        }

        return new BatchOperationResult(items);
    }

    private OperationItemResult RevertStep(string id, IReadOnlyList<GameDefinition> games)
    {
        try
        {
            switch (id)
            {
                case OneClickStepIds.AntiCheatSubscription:
                    return ToItem("反作弊自动优化订阅", _antiCheatSubscriptions.Disable());
                case OneClickStepIds.GameAffinitySubscription:
                    return ToItem("游戏相关性自动优化订阅", _gameAffinitySubscriptions.Disable());
                case OneClickStepIds.GamePriority:
                    var batch = _gamePriorities.RemoveAll(games);
                    return batch.HasFailures
                        ? OperationItemResult.Failure(OneClickStepIds.GamePriority, $"成功 {batch.SucceededCount} 项，失败 {batch.FailedCount} 项")
                        : OperationItemResult.Success(OneClickStepIds.GamePriority, $"已恢复 {batch.SucceededCount + batch.SkippedCount} 项（含未写入项）");
                case OneClickStepIds.PowerPlan:
                    var plan = _powerPlans.Remove();
                    return plan.Succeeded
                        ? OperationItemResult.Success(OneClickStepIds.PowerPlan, plan.Message)
                        : OperationItemResult.Failure(OneClickStepIds.PowerPlan, plan.Error ?? "删除电源计划失败");
                default:
                    return OperationItemResult.Skipped(id, "该步骤未产生可撤销的系统状态");
            }
        }
        catch (Exception ex)
        {
            return OperationItemResult.Failure(id, ex.Message);
        }
    }

    private static OperationItemResult ToItem(string displayName, WmiOperationResult result) =>
        result.Succeeded
            ? OperationItemResult.Success(displayName)
            : OperationItemResult.Failure(displayName, result.Error ?? "操作失败");

    /// <summary>
    /// 订阅启用步骤的结局折算（WMI-02）：目标列表为空是合法配置，不是失败 ——
    /// 记为跳过并说明"没有可监控的条目"，不创建空查询订阅。
    /// </summary>
    private static OperationItemResult ToStepItem(string stepId, WmiSubscriptionEnableResult result) =>
        result.RequiresDisable
            ? OperationItemResult.Skipped(stepId, result.Message ?? "目标列表为空：无需开启订阅")
            : result.Succeeded
                ? OperationItemResult.Success(stepId)
                : OperationItemResult.Failure(stepId, result.Error ?? "创建订阅失败");

    private static string StepName(string id) =>
        PlannedSteps.FirstOrDefault(s => s.Id == id)?.Name ?? id;

    private OneClickStepResult RunStep(string id, string name, CancellationToken cancellation, Func<OperationItemResult> action)
    {
        if (cancellation.IsCancellationRequested)
        {
            return new OneClickStepResult(id, name, OperationStatus.Skipped, "已取消");
        }

        try
        {
            var item = action();
            return new OneClickStepResult(id, name, item.Status, item.Message);
        }
        catch (Exception ex)
        {
            return new OneClickStepResult(id, name, OperationStatus.Failed, ex.Message);
        }
    }
}
