using GameOptimizer.Core.Events;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Profiles;

namespace GameOptimizer.Core.PowerPlan;

/// <summary>游戏退出还原的结构化结局（Worker 据此折算退出码与事件记录，不解析中文）。</summary>
public enum GameExitPowerPlanOutcome
{
    /// <summary>全部已配置游戏已退出且当前是游戏方案：已恢复到激活前记录的原方案。</summary>
    Restored,

    /// <summary>原方案记录缺失 / 无效 / 切换失败：已回退内置“平衡”方案（PWR-01 既有语义）。</summary>
    RestoredBalanced,

    /// <summary>仍有参与退出还原的游戏在运行（双开 / 多游戏会话）：本次不做任何写入。</summary>
    SkippedGameStillRunning,

    /// <summary>当前活动方案不是本工具的游戏方案（用户已手动切换 / 未激活）：本次不做任何写入。</summary>
    SkippedPlanNotActive,

    /// <summary>没有参与退出还原的游戏（配置为空或全部被条目排除，FEAT-19）：订阅不应存在，本次不做任何写入。</summary>
    SkippedNoConfiguredGames,

    /// <summary>安全检查或还原失败：保持现状（宁可留在游戏方案，不切到未知方案），错误文本说明原因。</summary>
    Failed,
}

/// <summary>
/// 游戏退出还原电源计划的结果。<see cref="Succeeded"/> 的"跳过"语义：跳过是**确认无事可做**，
/// 回调流程完成；安全检查失败与写入失败才是 <see cref="GameExitPowerPlanOutcome.Failed"/>。
/// </summary>
public sealed record GameExitPowerPlanResult(
    GameExitPowerPlanOutcome Outcome,
    string Message,
    string? RestoredSchemeGuid = null,
    IReadOnlyList<string>? Warnings = null)
{
    public OptimizationReason? FailureReason { get; init; }
    public OptimizationReason Reason => FailureReason ?? Outcome switch
    {
        GameExitPowerPlanOutcome.Restored => OptimizationReason.Applied,
        GameExitPowerPlanOutcome.RestoredBalanced => OptimizationReason.BalancedFallback,
        GameExitPowerPlanOutcome.SkippedGameStillRunning => OptimizationReason.GameStillRunning,
        GameExitPowerPlanOutcome.SkippedPlanNotActive => OptimizationReason.PlanNotActive,
        GameExitPowerPlanOutcome.SkippedNoConfiguredGames => OptimizationReason.NoEligibleTargets,
        _ => OptimizationReason.Unknown,
    };

    public IReadOnlyList<string> WarningList { get; init; } = Warnings ?? [];

    /// <summary>FEAT-45：若本次退出匹配了按游戏场景档，携带场景恢复结局。</summary>
    public GameScenarioAutomationResult? Scenario { get; init; }

    /// <summary>回调流程是否完成（恢复成功或确认无需处理）。仅 <see cref="GameExitPowerPlanOutcome.Failed"/> 为 false。</summary>
    public bool Succeeded => Outcome != GameExitPowerPlanOutcome.Failed;

    /// <summary>本次是否真的写入了电源方案（供事件记录区分"已还原"与"跳过"）。</summary>
    public bool ChangedSystem => Outcome is GameExitPowerPlanOutcome.Restored
        or GameExitPowerPlanOutcome.RestoredBalanced
        || Scenario?.ChangedSystem == true;
}

/// <summary>
/// 游戏退出自动还原电源计划用例（FEAT-08）：WMI 退出事件回调在 Session 0 触发，
/// 判定顺序为"参与退出还原的游戏进程全部退出（FEAT-19：被条目排除的游戏不阻塞判定）→ 当前活动方案 == 本工具固定 GUID → 恢复激活前记录的原方案"。
/// <para>安全边界：</para>
/// <list type="bullet">
/// <item>进程枚举失败不是"已退出"（ERR-01 同一口径）：无法确认时不做任何写入，宁可留在游戏方案。</item>
/// <item>原方案记录不可用（缺失 / 等于游戏方案 / 已被删除 / 切换失败）时回退内置“平衡”（PWR-01 既有语义）。</item>
/// <item>枚举电源方案失败时不做任何写入：无法验证记录的原方案是否存在，不把用户切到未知方案。</item>
/// <item>不做精确会话跟踪：崩溃 / 强杀造成的漏触发按"下次进程创建回调或手动关闭"收敛（FEAT-08 定案）。</item>
/// </list>
/// </summary>
public sealed class GameExitPowerPlanService
{
    private readonly IProcessController _processes;
    private readonly IPowerPlanAdapter _powerPlans;
    private readonly IPowerPlanStateStore _stateStore;

    public GameExitPowerPlanService(
        IProcessController processes, IPowerPlanAdapter powerPlans, IPowerPlanStateStore stateStore)
    {
        _processes = processes;
        _powerPlans = powerPlans;
        _stateStore = stateStore;
    }

    /// <summary>
    /// 全部**参与退出还原**的游戏（FEAT-19：<see cref="GamePowerPlanParticipationPolicy.ParticipatesInExitRestore"/>）
    /// 已退出且当前处于游戏方案时还原电源方案；否则零写入并如实报告跳过原因。
    /// 被条目排除的游戏不参与"全部已退出"判定 —— 否则一个被排除但仍在运行的游戏会永久阻止还原；
    /// 排除条目的运行状态只由它的启动 / 退出事件本身（若未排除启动参与）与下一次创建回调收敛。
    /// 本方法不修改原方案记录：记录指向的正是"游戏前的方案"，下次激活游戏方案时会被重新记录。
    /// </summary>
    public GameExitPowerPlanResult RestoreIfAllGamesExited(IReadOnlyList<GameDefinition> games)
    {
        var participating = games.Where(GamePowerPlanParticipationPolicy.ParticipatesInExitRestore).ToList();
        if (participating.Count == 0)
        {
            return new(
                GameExitPowerPlanOutcome.SkippedNoConfiguredGames,
                games.Count == 0
                    ? "配置里没有游戏：没有需要监控退出事件的进程，未做任何写入"
                    : "配置里的游戏都不参与游戏退出还原（已按条目排除）：订阅不应存在，未做任何写入");
        }

        var notAllExited = ConfirmAllGamesExited(participating);
        if (notAllExited is not null)
        {
            return notAllExited;
        }

        var active = _powerPlans.GetActiveScheme();
        if (!active.Succeeded || string.IsNullOrEmpty(active.Guid))
        {
            // 无法确认当前方案时不做任何写入：盲切可能把用户手动选择的方案替换掉。
            return new(
                GameExitPowerPlanOutcome.Failed,
                $"无法确认当前活动电源方案：{active.Error ?? "输出中没有方案 GUID"}；保持现状，未做任何写入") { FailureReason = OptimizationReason.ReadFailed };
        }

        if (!string.Equals(active.Guid, KnownIdentifiers.GamePowerPlanGuid, StringComparison.OrdinalIgnoreCase))
        {
            return new(
                GameExitPowerPlanOutcome.SkippedPlanNotActive,
                $"当前活动方案不是游戏专用电源计划（{active.Guid}）；无需还原");
        }

        return RestorePreviousSchemeOrFallback();
    }

    /// <summary>
    /// 逐个确认**参与**游戏都已退出；任一进程仍在运行（跳过）或进程枚举失败（失败，ERR-01：
    /// 枚举失败不能折算成"已退出"）时返回已折算的结果并保持现状、零写入，全部已退出返回 null。
    /// </summary>
    private GameExitPowerPlanResult? ConfirmAllGamesExited(List<GameDefinition> participating)
    {
        foreach (var game in participating)
        {
            var processName = RuntimeOptimizationService.StripExeSuffix(game.Process);
            IReadOnlyList<RunningProcess> running;
            try
            {
                running = _processes.FindByName(processName);
            }
            catch (Exception ex)
            {
                // 枚举失败不能折算成"已退出"：无法确认时保持现状，不做任何写入（ERR-01 同一口径）。
                return new(
                    GameExitPowerPlanOutcome.Failed,
                    $"无法确认游戏进程 {game.Process} 是否已退出：{ex.Message}；保持当前电源方案，未做任何写入") { FailureReason = OptimizationReason.EnumerationFailed };
            }

            if (running.Count > 0)
            {
                return new(
                    GameExitPowerPlanOutcome.SkippedGameStillRunning,
                    $"游戏进程仍在运行：{game.Process}（PID {running[0].Id}）；未还原电源方案");
            }
        }

        return null;
    }

    /// <summary>
    /// 还原记录的原活动方案（FEAT-08）：先枚举方案 —— 无法验证记录的原方案是否还存在时不做任何写入，
    /// 宁可留在游戏方案（FEAT-08 定案）；原方案记录读取失败降级为警告并回退内置"平衡"方案；
    /// 记录有效且还原失败同样回退"平衡"，回退也失败如实报失败并保持现状。
    /// </summary>
    private GameExitPowerPlanResult RestorePreviousSchemeOrFallback()
    {
        var schemes = _powerPlans.ListSchemes();
        if (!schemes.Succeeded)
        {
            return new(
                GameExitPowerPlanOutcome.Failed,
                $"枚举电源方案失败：{schemes.Error}；保持现状，未做任何写入") { FailureReason = OptimizationReason.ReadFailed };
        }

        var warnings = new List<string>();
        string? recorded = null;
        try
        {
            recorded = _stateStore.GetPreviousActiveSchemeGuid();
        }
        catch (Exception ex)
        {
            warnings.Add($"读取原活动方案记录失败：{ex.Message}（将回退内置“平衡”方案）");
        }

        if (!string.IsNullOrEmpty(recorded)
            && !string.Equals(recorded, KnownIdentifiers.GamePowerPlanGuid, StringComparison.OrdinalIgnoreCase)
            && schemes.ContainsGuid(recorded))
        {
            var restore = _powerPlans.SetActiveScheme(recorded);
            if (restore.Succeeded)
            {
                return new(
                    GameExitPowerPlanOutcome.Restored,
                    $"已还原到游戏前的电源方案（GUID：{recorded}）",
                    recorded,
                    warnings);
            }

            warnings.Add($"还原原活动方案 {recorded} 失败：{restore.Error}（将回退内置“平衡”方案）");
        }

        var fallback = _powerPlans.SetActiveScheme(KnownIdentifiers.BalancedPowerPlanGuid);
        return fallback.Succeeded
            ? new(
                GameExitPowerPlanOutcome.RestoredBalanced,
                "原活动方案记录不可用，已回退内置“平衡”方案",
                KnownIdentifiers.BalancedPowerPlanGuid,
                warnings)
            : new(
                GameExitPowerPlanOutcome.Failed,
                $"还原电源方案失败（记录 {recorded ?? "无"}，回退“平衡”也失败：{fallback.Error}）；保持现状",
                null,
                warnings) { FailureReason = OptimizationReason.WriteFailed };
    }
}
