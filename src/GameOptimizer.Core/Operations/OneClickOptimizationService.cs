using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;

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

/// <summary>
/// 步骤对持久系统状态的改动分类（OC-01）：撤销集只收 <see cref="OneClickStepChange.Changed"/> ——
/// 撤销的语义是"回到一键前"，一键前就已处于目标状态的对象（订阅已开启 / 电源计划已存在）不能被撤销掉。
/// </summary>
public enum OneClickStepChange
{
    /// <summary>本次一键真正创建了持久状态（订阅创建、IFEO 写入、电源计划创建）：撤销时回滚。</summary>
    Changed,

    /// <summary>一键前该对象已处于目标状态，本次零写入或只是向当前配置收敛既有对象：撤销时保持不动。</summary>
    AlreadyApplied,

    /// <summary>该步骤没有产生需要撤销的持久状态（立即优化、跳过、失败）。</summary>
    None,
}

/// <summary>单个步骤的结局：成功 / 失败 / 跳过（跳过不是失败，不算谎报成功）+ 改动分类（OC-01）。</summary>
public sealed record OneClickStepResult(string Id, string Name, OperationStatus Status, string? Detail = null, OneClickStepChange Change = OneClickStepChange.None)
{
    public bool Succeeded => Status == OperationStatus.Succeeded;
}

/// <summary>
/// 撤销计划（OC-01）：一键开启时捕获的"本次真正创建的步骤"与"本次真正改变的游戏条目"快照。
/// 撤销只消费这份计划 —— 不重新读当前配置；一键之后新增的游戏与一键前已处于目标状态的游戏
/// 都不在恢复范围内（后者撤销时保持不动）。
/// </summary>
public sealed record OneClickRevertPlan(IReadOnlyList<string> StepIds, IReadOnlyList<GameDefinition> Games);

/// <summary>一键全开整体结果：逐步骤结局 + 汇总（供 UI 展示进度与恢复入口）。</summary>
public sealed record OneClickResult(IReadOnlyList<OneClickStepResult> Steps)
{
    /// <summary>失败口径与批量结果一致（ERR-02）：<see cref="OperationStatusExtensions.IsFailure"/>，枚举失败计入失败。</summary>
    public bool HasFailures => Steps.Any(s => s.Status.IsFailure());

    public int SucceededCount => Steps.Count(s => s.Status == OperationStatus.Succeeded);

    public int SkippedCount => Steps.Count(s => s.Status == OperationStatus.Skipped);

    public int FailedCount => Steps.Count(s => s.Status.IsFailure());

    /// <summary>取消只在步骤之间生效；只有实际因取消而跳过后续步骤时才报告已取消。</summary>
    public bool WasCancelled => Steps.Any(s => s.Status == OperationStatus.Skipped && s.Detail == "已取消");

    /// <summary>
    /// 撤销计划（OC-01）：只含一键前不存在、由本次一键创建的步骤（<see cref="OneClickStepChange.Changed"/>）；
    /// 没有可撤销步骤时为 null。
    /// </summary>
    public OneClickRevertPlan? RevertPlan { get; init; }

    /// <summary>FEAT-14：一键步骤开始前自动基线快照的结局（未接线基线闸或开始前已取消时为 null）。</summary>
    public BaselineSnapshotEnsureResult? Baseline { get; init; }
}

/// <summary>
/// IFEO 写入补偿契约标识：跨 Windows 适配器（<c>IfeoPriorityStore</c>）与 Core 编排共享的稳定错误标记，
/// 避免以自然语言文案判断"失败是否可能留下部分写入"。
/// </summary>
public static class IfeoCompensation
{
    /// <summary>出现在 IFEO 写入失败 Error / Message 中时，表示自动回滚未验证完成或补偿后状态仍不确定（现网可能部分写入）。</summary>
    public const string IncompleteMarker = "IFEO_COMPENSATION_INCOMPLETE";

    public static bool IsIncomplete(OperationResult? result) =>
        result is { Succeeded: false } && IsIncompleteMessage(result.Error);

    public static bool IsIncompleteMessage(string? message) =>
        message is not null && message.Contains(IncompleteMarker, StringComparison.Ordinal);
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
        new(OneClickStepIds.AntiCheatSubscription, "开启反作弊自动优化"),
        new(OneClickStepIds.AntiCheatImmediate, "立即优化运行中的反作弊进程"),
        new(OneClickStepIds.GamePriority, "写入游戏进程优先级"),
        new(OneClickStepIds.GameAffinitySubscription, "开启游戏 CPU 相关性自动优化"),
        new(OneClickStepIds.PowerPlan, "创建并激活游戏专用电源计划"),
    ];

    private readonly AntiCheatSubscriptionService _antiCheatSubscriptions;
    private readonly GameAffinitySubscriptionService _gameAffinitySubscriptions;
    private readonly GamePriorityService _gamePriorities;
    private readonly PowerPlanService _powerPlans;
    private readonly RuntimeOptimizationService _runtimeOptimization;
    private readonly BaselineSnapshotGuard? _baselineGuard;

    public OneClickOptimizationService(
        AntiCheatSubscriptionService antiCheatSubscriptions,
        GameAffinitySubscriptionService gameAffinitySubscriptions,
        GamePriorityService gamePriorities,
        PowerPlanService powerPlans,
        RuntimeOptimizationService runtimeOptimization,
        BaselineSnapshotGuard? baselineGuard = null)
    {
        _antiCheatSubscriptions = antiCheatSubscriptions;
        _gameAffinitySubscriptions = gameAffinitySubscriptions;
        _gamePriorities = gamePriorities;
        _powerPlans = powerPlans;
        _runtimeOptimization = runtimeOptimization;
        _baselineGuard = baselineGuard;
    }

    /// <summary>
    /// 依次执行全部步骤；返回逐步骤结果（失败不阻断后续步骤）。
    /// <paramref name="progress"/> 在每个步骤完成后收到该步骤结果（供 UI 逐步展示进度）。
    /// 每个持久步骤先读取 pre-state（OC-01）：一键前已开启的订阅 / 已存在的电源计划 /
    /// 已处于本工具目标值的 IFEO 条目归类为已应用，不进撤销集；撤销计划只携带本次真正改变的
    /// 游戏条目（IFEO 撤销范围）。
    /// </summary>
    public OneClickResult Enable(OneClickRequest request, CancellationToken cancellation = default, IProgress<OneClickStepResult>? progress = null)
    {
        // FEAT-14：第一个持久步骤之前先确保基线快照（已存在则零写入；创建失败不阻断任何步骤）。
        // 开始前就已取消的一键不做任何系统写入，也就不需要基线。
        var baseline = cancellation.IsCancellationRequested ? null : _baselineGuard?.Ensure();
        var steps = new List<OneClickStepResult>();

        steps.Add(RunStep(OneClickStepIds.AntiCheatSubscription, StepName(OneClickStepIds.AntiCheatSubscription), cancellation,
            () => RunAntiCheatSubscriptionStep(request)).Result);
        progress?.Report(steps[^1]);

        steps.Add(RunStep(OneClickStepIds.AntiCheatImmediate, StepName(OneClickStepIds.AntiCheatImmediate), cancellation,
            () => RunAntiCheatImmediateStep(request)).Result);
        progress?.Report(steps[^1]);

        var gamePriority = RunStep(OneClickStepIds.GamePriority, StepName(OneClickStepIds.GamePriority), cancellation,
            () => RunGamePriorityStep(request));
        steps.Add(gamePriority.Result);
        progress?.Report(steps[^1]);

        steps.Add(RunStep(OneClickStepIds.GameAffinitySubscription, StepName(OneClickStepIds.GameAffinitySubscription), cancellation,
            () => RunGameAffinitySubscriptionStep(request)).Result);
        progress?.Report(steps[^1]);

        steps.Add(RunStep(OneClickStepIds.PowerPlan, StepName(OneClickStepIds.PowerPlan), cancellation, RunPowerPlanStep).Result);
        progress?.Report(steps[^1]);

        var revertableSteps = steps
            .Where(s => s.Change == OneClickStepChange.Changed)
            .Select(s => s.Id)
            .ToList();
        var revertableGames = revertableSteps.Contains(OneClickStepIds.GamePriority)
            ? gamePriority.RevertGames ?? []
            : [];
        return new OneClickResult(steps)
        {
            // OC-01：只快照本次真正改变的游戏条目 —— 一键前已处于目标值的条目撤销时保持不动。
            RevertPlan = revertableSteps.Count > 0 ? new OneClickRevertPlan(revertableSteps, revertableGames) : null,
            Baseline = baseline,
        };
    }

    /// <summary>步骤一：开启反作弊订阅（pre-state 保留，OC-01：一键前已开启的不进撤销集）。</summary>
    private StepOutcome RunAntiCheatSubscriptionStep(OneClickRequest request)
    {
        var preState = _antiCheatSubscriptions.Inspect();
        var result = _antiCheatSubscriptions.Enable(request.AntiCheat, request.AntiCheatCallback);
        return new StepOutcome(
            ToStepItem(OneClickStepIds.AntiCheatSubscription, result),
            result.Succeeded && !result.RequiresDisable ? ClassifySubscriptionChange(preState) : OneClickStepChange.None);
    }

    /// <summary>步骤二：立即优化运行中的反作弊进程（环境 / 枚举失败 / 空运行集的折算，ERR-01 口径）。</summary>
    private StepOutcome RunAntiCheatImmediateStep(OneClickRequest request)
    {
        var result = _runtimeOptimization.OptimizeAntiCheat(request.AntiCheat);
        if (!result.EnvironmentSupported)
        {
            return new StepOutcome(OperationItemResult.Failure(OneClickStepIds.AntiCheatImmediate, result.UnsupportedReason ?? "环境不支持"));
        }

        if (result.AppliedCount > 0)
        {
            return new StepOutcome(OperationItemResult.Success(OneClickStepIds.AntiCheatImmediate, $"已优化 {result.AppliedCount} 个进程"));
        }

        var enumerationErrors = result.Items
            .Where(i => i.Status == OperationStatus.EnumerationFailed)
            .Select(i => i.Message)
            .ToList();
        if (enumerationErrors.Count > 0)
        {
            // 枚举失败时"无运行中的反作弊进程"无从判定，不能折算为跳过（ERR-01）。
            return new StepOutcome(OperationItemResult.Failure(OneClickStepIds.AntiCheatImmediate,
                $"进程枚举失败 {enumerationErrors.Count} 项，无法判定是否在运行：{string.Join("；", enumerationErrors)}"));
        }

        return new StepOutcome(OperationItemResult.Skipped(OneClickStepIds.AntiCheatImmediate, "当前无运行中的反作弊进程"));
    }

    /// <summary>
    /// 步骤三：写入全部游戏 IFEO 优先级（空列表跳过；失败明细与 FailedCount 同口径，ERR-02）。
    /// OC-01：先逐条读取现网事实并按该游戏目标值归类（IFEO-01 只读面）——只有本次真正改变的条目
    /// 进入撤销集；一键前已是本工具目标值（Owned）的条目归类为已应用，撤销时保持不动。
    /// </summary>
    private StepOutcome RunGamePriorityStep(OneClickRequest request)
    {
        if (request.Games.Count == 0)
        {
            return new StepOutcome(OperationItemResult.Skipped(OneClickStepIds.GamePriority, "游戏列表为空"));
        }

        var eligibleForRevert = request.Games.Select(game => !IsAlreadyApplied(game)).ToArray();
        var batch = _gamePriorities.SetAll(request.Games);
        var changedGames = new List<GameDefinition>();
        var compensationNotes = new List<string>();
        for (var index = 0; index < request.Games.Count; index++)
        {
            var game = request.Games[index];
            var itemResult = batch.Items[index];
            if (itemResult.Status == OperationStatus.Succeeded)
            {
                if (eligibleForRevert[index])
                {
                    changedGames.Add(game);
                }

                continue;
            }

            // 失败不再一律当作"未改现网"：写入适配器明确报告补偿回滚未完成（部分/未知状态）时立即尝试补偿。
            if (!IfeoCompensation.IsIncompleteMessage(itemResult.Message))
            {
                continue;
            }

            if (eligibleForRevert[index])
            {
                // 一键前非 Owned：按完整持久快照 RemovePriority 可还原到写前原值/原类型并清理本工具空壳与备份。
                var compensation = _gamePriorities.RemoveSingle(game.Process);
                if (compensation.Status is PriorityRemovalStatus.Removed or PriorityRemovalStatus.NotOwned)
                {
                    compensationNotes.Add($"{game.Name} 的部分写入已按写前快照补偿恢复");
                }
                else
                {
                    // 补偿也失败：保留进撤销集，让用户后续"撤销"再次按备份收敛，并在步骤详情如实说明。
                    changedGames.Add(game);
                    compensationNotes.Add($"{game.Name} 即时补偿恢复未成功（{compensation.Error}），已保留在撤销计划中可重试恢复");
                }
            }
            else
            {
                // 一键前已是目标值（或 pre-state 未知）：按 OC-01 不能用 RemoveAll 删掉原有 Owned 值，改为向目标值收敛重试一次。
                var retry = _gamePriorities.SetSingle(game);
                compensationNotes.Add(retry.Status == OperationStatus.Succeeded
                    ? $"{game.Name} 的部分写入已重新写入目标值收敛"
                    : $"{game.Name} 补偿收敛未成功（{retry.Message}），现网 IFEO 可能处于部分写入状态，请执行快照恢复或状态核对");
            }
        }

        var item = !batch.HasFailures
            ? OperationItemResult.Success(OneClickStepIds.GamePriority, $"已写入 {batch.SucceededCount} 项")
            : OperationItemResult.Failure(
                OneClickStepIds.GamePriority,
                // 明细与 FailedCount 同一口径（ERR-02）：枚举失败同样计入"失败 N 项"并列出。
                $"成功 {batch.SucceededCount} 项，失败 {batch.FailedCount} 项：{string.Join("；", batch.Items.Where(i => i.Status.IsFailure()).Select(i => $"{i.Target}：{i.Message}"))}"
                + (compensationNotes.Count > 0 ? $"。补偿处理：{string.Join("；", compensationNotes)}" : string.Empty));
        var change = changedGames.Count > 0 ? OneClickStepChange.Changed
            : batch.HasFailures ? OneClickStepChange.None : OneClickStepChange.AlreadyApplied;
        return new StepOutcome(item, change, changedGames);
    }

    /// <summary>
    /// IFEO pre-state 判定（OC-01）：本工具已写入（有快照备份）且现网两值与目标值一致的条目
    /// 属"一键前已处于目标状态"；读取失败（查询失败或异常）无法证明该条目不是本次写入的，
    /// 与订阅步骤的保守口径一致 —— 不放进撤销集。
    /// </summary>
    private bool IsAlreadyApplied(GameDefinition game)
    {
        try
        {
            var preState = _gamePriorities.InspectPriority(game);
            return !preState.QuerySucceeded || preState.Ownership == IfeoPriorityOwnership.Owned;
        }
        catch (Exception)
        {
            // 单条读取失败不阻断整步：该条目不进撤销集（无法证明一键前状态）。
            return true;
        }
    }

    /// <summary>步骤四：开启游戏相关性订阅（pre-state 保留，OC-01）。</summary>
    private StepOutcome RunGameAffinitySubscriptionStep(OneClickRequest request)
    {
        var preState = _gameAffinitySubscriptions.Inspect();
        var result = _gameAffinitySubscriptions.Enable(request.Games, request.GameAffinityCallback);
        return new StepOutcome(
            ToStepItem(OneClickStepIds.GameAffinitySubscription, result),
            result.Succeeded && !result.RequiresDisable ? ClassifySubscriptionChange(preState) : OneClickStepChange.None);
    }

    /// <summary>步骤五：创建 / 激活游戏专用电源计划（一键前已存在归类为已应用，OC-01：不进撤销集）。</summary>
    private StepOutcome RunPowerPlanStep()
    {
        var existedBefore = _powerPlans.GamePlanExists();
        var result = _powerPlans.CreateOrUpdate();
        return result.Succeeded
            ? new StepOutcome(
                OperationItemResult.Success(OneClickStepIds.PowerPlan, result.Message),
                existedBefore ? OneClickStepChange.AlreadyApplied : OneClickStepChange.Changed)
            : new StepOutcome(OperationItemResult.Failure(OneClickStepIds.PowerPlan, result.Error ?? "电源计划操作失败"));
    }

    /// <summary>
    /// 撤销一键全开中本次真正创建的步骤（UI 恢复入口，OC-01）：只回滚
    /// <see cref="OneClickRevertPlan.StepIds"/> —— 一键前已开启的订阅 / 已存在的电源计划不在其中；
    /// IFEO 只恢复 <see cref="OneClickRevertPlan.Games"/>（本次真正改变的条目），一键前已处于目标值的
    /// 条目保持不动。不可撤销 / 未知的步骤 ID 记为跳过；撤销失败如实报告。
    /// </summary>
    public BatchOperationResult Revert(OneClickRevertPlan plan)
    {
        var items = new List<OperationItemResult>();
        foreach (var id in plan.StepIds.Distinct())
        {
            items.Add(RevertStep(id, plan.Games));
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
    /// 订阅步骤的改动归类（OC-01）：一键前三要素齐全的订阅不进撤销集 —— 它一键前就已开启，
    /// 撤销不得关闭；内容与当前配置不一致时 Enable 的重建是向当前配置的收敛（每次启动的核对
    /// 同样会做），不改变"已开启"这一事实。查询失败（Unknown，各项存在性不可信）按"可能已开启"
    /// 保守处理：无法证明是本次创建的订阅，撤销不得关闭它。
    /// </summary>
    private static OneClickStepChange ClassifySubscriptionChange(WmiSubscriptionState preState) =>
        !preState.QuerySucceeded || preState.IsComplete
            ? OneClickStepChange.AlreadyApplied
            : OneClickStepChange.Changed;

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

    /// <summary>步骤动作的产出：条目结局 + 对持久系统状态的改动分类（撤销集只收 Changed，OC-01）+ 本次真正改变的游戏条目。</summary>
    private sealed record StepOutcome(
        OperationItemResult Item,
        OneClickStepChange Change = OneClickStepChange.None,
        IReadOnlyList<GameDefinition>? RevertGames = null);

    private (OneClickStepResult Result, IReadOnlyList<GameDefinition>? RevertGames) RunStep(
        string id, string name, CancellationToken cancellation, Func<StepOutcome> action)
    {
        if (cancellation.IsCancellationRequested)
        {
            return (new OneClickStepResult(id, name, OperationStatus.Skipped, "已取消"), null);
        }

        try
        {
            var outcome = action();
            return (
                new OneClickStepResult(id, name, outcome.Item.Status, outcome.Item.Message, outcome.Change),
                outcome.RevertGames);
        }
        catch (Exception ex)
        {
            return (new OneClickStepResult(id, name, OperationStatus.Failed, ex.Message), null);
        }
    }
}
