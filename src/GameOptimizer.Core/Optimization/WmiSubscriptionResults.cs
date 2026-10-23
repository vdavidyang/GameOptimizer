namespace GameOptimizer.Core.Optimization;

/// <summary>订阅启用请求的结构化结局（WMI-02 定案）。</summary>
public enum WmiSubscriptionEnableOutcome
{
    /// <summary>三要素已按当前列表写入（现网内容本就一致时为幂等零写入）。</summary>
    Enabled,

    /// <summary>
    /// 目标列表为空：订阅不应存在，调用方应改为禁用（本次**没有**写系统）。
    /// 空列表不能拼出合法 WQL，也不该留下一个监控空集合的订阅。
    /// </summary>
    DisableRequired,

    /// <summary>写入失败（<see cref="WmiSubscriptionEnableResult.Error"/> 说明步骤与恢复结论）。</summary>
    Failed,
}

/// <summary>
/// 启用订阅的结果（替代布尔结果，让"列表为空 → 应禁用"成为可判定的结局而不是一条失败文案）。
/// </summary>
public sealed record WmiSubscriptionEnableResult(WmiSubscriptionEnableOutcome Outcome, string? Message = null, string? Error = null)
{
    /// <summary>三要素已按请求落地（含幂等零写入）。"应禁用"不算成功：调用的意图是开启。</summary>
    public bool Succeeded => Outcome == WmiSubscriptionEnableOutcome.Enabled;

    /// <summary>目标列表为空：调用方应禁用订阅（按需收敛可能残留的旧订阅）。</summary>
    public bool RequiresDisable => Outcome == WmiSubscriptionEnableOutcome.DisableRequired;

    public static WmiSubscriptionEnableResult Success(string? message = null) =>
        new(WmiSubscriptionEnableOutcome.Enabled, message);

    public static WmiSubscriptionEnableResult DisableRequired(string message) =>
        new(WmiSubscriptionEnableOutcome.DisableRequired, message);

    public static WmiSubscriptionEnableResult Fail(string error) =>
        new(WmiSubscriptionEnableOutcome.Failed, Error: error);
}

/// <summary>订阅核对（与当前配置收敛）的结构化结局（WMI-02 定案）。</summary>
public enum WmiSubscriptionRefreshOutcome
{
    /// <summary>零写入：订阅未开启（<see cref="Status.WmiSubscriptionCompleteness.Absent"/>），或现网已与配置一致。</summary>
    Unchanged,

    /// <summary>结构不完整（<see cref="Status.WmiSubscriptionCompleteness.Partial"/>）：已按当前配置补齐三要素。</summary>
    Repaired,

    /// <summary>三要素齐全但内容非当前配置（<see cref="Status.WmiSubscriptionCompleteness.Foreign"/>）：已按当前配置重建。</summary>
    Rebuilt,

    /// <summary>目标列表为空：订阅已禁用，不再监控任何进程。</summary>
    Disabled,

    /// <summary>核对失败（查询 / 写入 / 禁用失败），系统可能仍处于原状态，错误文本说明原因。</summary>
    Failed,
}

/// <summary>
/// 核对结果：<see cref="ChangedSystem"/> 区分"零写入"和"真的改了系统"，供界面只在有变化时提示用户。
/// </summary>
public sealed record WmiSubscriptionRefreshResult(WmiSubscriptionRefreshOutcome Outcome, string? Message = null, string? Error = null)
{
    /// <summary>核对过程没有失败（未开启 / 一致 / 修复 / 重建 / 按空列表禁用都算完成）。</summary>
    public bool Succeeded => Outcome != WmiSubscriptionRefreshOutcome.Failed;

    /// <summary>本次核对是否改动了系统状态（修复 / 重建 / 禁用）。</summary>
    public bool ChangedSystem => Outcome is WmiSubscriptionRefreshOutcome.Repaired
        or WmiSubscriptionRefreshOutcome.Rebuilt
        or WmiSubscriptionRefreshOutcome.Disabled;

    public static WmiSubscriptionRefreshResult Unchanged(string message) =>
        new(WmiSubscriptionRefreshOutcome.Unchanged, message);

    public static WmiSubscriptionRefreshResult Repaired(string message) =>
        new(WmiSubscriptionRefreshOutcome.Repaired, message);

    public static WmiSubscriptionRefreshResult Rebuilt(string message) =>
        new(WmiSubscriptionRefreshOutcome.Rebuilt, message);

    public static WmiSubscriptionRefreshResult Disabled(string message) =>
        new(WmiSubscriptionRefreshOutcome.Disabled, message);

    public static WmiSubscriptionRefreshResult Fail(string error) =>
        new(WmiSubscriptionRefreshOutcome.Failed, Error: error);
}
