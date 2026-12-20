using GameOptimizer.Core.Events;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Profiles;

namespace GameOptimizer.Core.PowerPlan;

/// <summary>游戏启动自动激活电源计划的结构化结局（Worker 据此折算退出码与事件记录，不解析中文）。</summary>
public enum GameLaunchPowerPlanOutcome
{
    /// <summary>游戏方案存在且当前不是活动方案：已记录原方案并激活游戏方案。</summary>
    Activated,

    /// <summary>游戏方案（按固定 GUID）不存在：本次不做任何写入（方案的创建 / 删除仍由电源计划开关负责）。</summary>
    SkippedPlanMissing,

    /// <summary>当前活动方案已是游戏方案：本次不做任何写入（重复启动 / 多游戏会话的常态）。</summary>
    SkippedPlanAlreadyActive,

    /// <summary>方案枚举失败 / 活动方案读不到 / 激活失败：保持现状，错误文本说明原因。</summary>
    Failed,
}

/// <summary>
/// 游戏启动自动激活电源计划的结果。<see cref="Succeeded"/> 的"跳过"语义：跳过是**确认无事可做**，
/// 回调流程完成；查询失败与激活失败才是 <see cref="GameLaunchPowerPlanOutcome.Failed"/>。
/// </summary>
public sealed record GameLaunchPowerPlanResult(
    GameLaunchPowerPlanOutcome Outcome,
    string Message,
    string? ActivatedSchemeGuid = null,
    IReadOnlyList<string>? Warnings = null)
{
    public OptimizationReason? FailureReason { get; init; }
    public OptimizationReason Reason => FailureReason ?? Outcome switch
    {
        GameLaunchPowerPlanOutcome.Activated => OptimizationReason.Applied,
        GameLaunchPowerPlanOutcome.SkippedPlanMissing => OptimizationReason.PlanMissing,
        GameLaunchPowerPlanOutcome.SkippedPlanAlreadyActive => OptimizationReason.AlreadyTarget,
        _ => OptimizationReason.Unknown,
    };

    public IReadOnlyList<string> WarningList { get; init; } = Warnings ?? [];

    /// <summary>FEAT-45：若本次启动匹配了按游戏场景档，携带场景切换结局。</summary>
    public GameScenarioAutomationResult? Scenario { get; init; }

    /// <summary>回调流程是否完成（激活成功或确认无需处理）。仅 <see cref="GameLaunchPowerPlanOutcome.Failed"/> 为 false。</summary>
    public bool Succeeded => Outcome != GameLaunchPowerPlanOutcome.Failed;

    /// <summary>本次是否真的写入了电源方案（供事件记录区分"已激活"与"跳过"）。</summary>
    public bool ChangedSystem => Outcome == GameLaunchPowerPlanOutcome.Activated;
}

/// <summary>
/// 游戏启动自动激活电源计划用例（FEAT-13）：WMI 创建事件回调在 Session 0 触发，
/// 判定顺序为"游戏方案存在（按固定 GUID）→ 读取当前活动方案 → 已是游戏方案则跳过 →
/// 记录原方案（<see cref="IPowerPlanStateStore"/>，与 FEAT-08 退出还原共用同一份记录）→ 激活"。
/// <para>安全边界：</para>
/// <list type="bullet">
/// <item>方案枚举失败时不做任何写入：无法确认方案是否存在，也不把用户切到未知状态。</item>
/// <item>当前活动方案读不到时不做任何写入：无法记录"游戏前的方案"，退出还原将失去依据（宁可保持现状）。</item>
/// <item>记录原方案失败只降级为警告并继续激活（与 <see cref="PowerPlanService"/> 激活路径同一口径）：
/// 退出还原届时回退内置"平衡"，如实留痕。</item>
/// <item>激活失败只记事件与日志，不重试、不阻塞游戏（FEAT-13 定案；下次启动事件重新收敛）。</item>
/// <item>只激活、不重建：改名 / 重应用设置是电源计划开关（CreateOrUpdate）的职责，
/// 每次游戏启动只做最小写入（记录原方案 + 激活）。</item>
/// </list>
/// 与 <see cref="GameExitPowerPlanService"/> 的竞态按"全部退出才还原、任一启动即激活"收敛：
/// 活动方案已是游戏方案时本用例零写入，不会覆盖退出还原刚记录的原方案。
/// </summary>
public sealed class GameLaunchPowerPlanService
{
    private readonly IPowerPlanAdapter _powerPlans;
    private readonly IPowerPlanStateStore _stateStore;

    public GameLaunchPowerPlanService(IPowerPlanAdapter powerPlans, IPowerPlanStateStore stateStore)
    {
        _powerPlans = powerPlans;
        _stateStore = stateStore;
    }

    /// <summary>
    /// 游戏方案存在且当前不是活动方案时记录原方案并激活；否则零写入并如实报告跳过原因。
    /// 记录语义与 <see cref="PowerPlanService"/> 一致：只在"当前活动方案 != 游戏方案"时覆盖记录，
    /// 因此不会抹掉游戏会话开始时记录的原方案。
    /// </summary>
    public GameLaunchPowerPlanResult ActivateForGameLaunch()
    {
        var schemes = _powerPlans.ListSchemes();
        if (!schemes.Succeeded)
        {
            return new(
                GameLaunchPowerPlanOutcome.Failed,
                $"枚举电源方案失败：{schemes.Error}；保持现状，未做任何写入") { FailureReason = OptimizationReason.ReadFailed };
        }

        var plan = schemes.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);
        if (plan is null)
        {
            return new(
                GameLaunchPowerPlanOutcome.SkippedPlanMissing,
                "游戏电源计划不存在（未创建或已删除）；未做任何写入");
        }

        var active = _powerPlans.GetActiveScheme();
        if (!active.Succeeded || string.IsNullOrEmpty(active.Guid))
        {
            // 无法确认当前方案时不做任何写入：无法记录"游戏前的方案"，退出还原将没有依据。
            return new(
                GameLaunchPowerPlanOutcome.Failed,
                $"无法确认当前活动电源方案：{active.Error ?? "输出中没有方案 GUID"}；保持现状，未做任何写入") { FailureReason = OptimizationReason.ReadFailed };
        }

        if (string.Equals(active.Guid, KnownIdentifiers.GamePowerPlanGuid, StringComparison.OrdinalIgnoreCase))
        {
            return new(
                GameLaunchPowerPlanOutcome.SkippedPlanAlreadyActive,
                "当前活动方案已是游戏专用电源计划；无需激活");
        }

        var warnings = new List<string>();
        try
        {
            _stateStore.SavePreviousActiveSchemeGuid(active.Guid);
        }
        catch (Exception ex)
        {
            warnings.Add($"记录原活动方案失败：{ex.Message}（游戏退出还原将回退内置“平衡”方案）");
        }

        var activate = _powerPlans.SetActiveScheme(KnownIdentifiers.GamePowerPlanGuid);
        return activate.Succeeded
            ? new(
                GameLaunchPowerPlanOutcome.Activated,
                $"已激活游戏专用电源计划（原方案 {active.Guid} 已记录）",
                KnownIdentifiers.GamePowerPlanGuid,
                warnings)
            : new(
                GameLaunchPowerPlanOutcome.Failed,
                $"激活游戏电源计划失败：{activate.Error}；保持现状",
                null,
                warnings) { FailureReason = OptimizationReason.WriteFailed };
    }
}
