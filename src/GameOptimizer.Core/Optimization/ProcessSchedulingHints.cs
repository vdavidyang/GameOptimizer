namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 进程调度提示策略（FEAT-31）：机器级 opt-in（默认关）。开启后 Worker 回调对已定位的
/// 目标进程应用两类**建议性**调度提示 —— 关断电源节流（EcoQoS 规避）与把内存优先级
/// 提到 Normal（5，系统默认值）。这是对目标进程调度行为的提示，不是本工具的持久系统
/// 状态：进程退出即消失，没有还原对象。
/// </summary>
/// <param name="Enabled">总开关（默认关：关 = 回调对本特性零调用）。</param>
/// <param name="ApplyToAntiCheat">反作弊进程的显式子开关（默认关：反作弊进程保持现状，
/// 只有显式开启才应用——反作弊对调度提示更敏感，不随总开关连带生效）。</param>
public sealed record ProcessSchedulingPolicy(bool Enabled, bool ApplyToAntiCheat)
{
    /// <summary>默认策略（双关）：值缺失 / 读取失败 / 未知值都折算到这里。</summary>
    public static ProcessSchedulingPolicy Default { get; } = new(false, false);

    /// <summary>给定目标类别判断本回调是否应用提示（总开关 + 反作弊子开关的合并门）。</summary>
    public bool AppliesTo(ProcessSchedulingHintTarget target) =>
        Enabled && (target == ProcessSchedulingHintTarget.Game || ApplyToAntiCheat);
}

/// <summary>调度提示的目标类别（与回调命令一一对应：游戏相关性回调 / 反作弊优化回调）。</summary>
public enum ProcessSchedulingHintTarget
{
    Game,
    AntiCheat,
}

/// <summary>
/// 调度提示策略的机器级偏好端口（FEAT-31，FEAT-15 同型）：只决定回调是否发起调度提示调用，
/// 本身不是系统调度写入。实现位于 GameOptimizer.Windows（注册表）；读取失败 / 缺失按
/// <see cref="ProcessSchedulingPolicy.Default"/> 折算（保守方向：读不到偏好就零调用），
/// 写入失败如实抛给调用方（界面回退选择并说明）。
/// </summary>
public interface IProcessSchedulingPolicyPreferences
{
    /// <summary>读取当前策略（缺失 / 读取失败 / 未知值都折算为 <see cref="ProcessSchedulingPolicy.Default"/>）。</summary>
    ProcessSchedulingPolicy GetPolicy();

    /// <summary>保存策略；失败以异常表达，由调用方决定呈现与回退。</summary>
    void SavePolicy(ProcessSchedulingPolicy policy);
}

/// <summary>
/// 进程电源节流控制端口（FEAT-31）：实现位于 GameOptimizer.Windows（SetProcessInformation
/// P/Invoke）。适配器不抛出 —— 单进程失败以结构化结局返回，由用例层逐条报告。
/// </summary>
public interface IProcessPowerThrottlingController
{
    /// <summary>
    /// 能力探测：`ProcessPowerThrottling` 信息类不可用（如较旧的 Windows）返回 false。
    /// 该信息类不支持 GetProcessInformation，探测以自身进程的一次 opt-out 写完成
    /// （Worker 自身进程局部状态、退出即消失）。实现应独立缓存结果（每回调实例至多探测一次）；非能力缺失的探测错误由动作结果返回失败，不误报不支持。
    /// </summary>
    bool IsSupported();

    /// <summary>对指定进程关断电源节流（ControlMask = EXECUTION_SPEED，StateMask = 0）。</summary>
    ProcessThrottlingOutcome DisablePowerThrottling(int processId);
}

/// <summary>
/// 进程内存优先级控制端口（FEAT-31）：实现位于 GameOptimizer.Windows（SetProcessInformation
/// P/Invoke）。适配器不抛出 —— 单进程失败以结构化结局返回，由用例层逐条报告。
/// </summary>
public interface IProcessMemoryPriorityController
{
    /// <summary>
    /// 能力探测：`ProcessMemoryPriority` 信息类不可用返回 false。探测以自身进程的一次
    /// 纯读完成（GetProcessInformation）。实现应独立缓存结果（每回调实例至多探测一次）；非能力缺失的探测错误由动作结果返回失败，不误报不支持。
    /// </summary>
    bool IsSupported();

    /// <summary>
    /// 把指定进程的内存优先级提到 Normal（5）：先读当前值，**已是 5 则零写入跳过**
    /// （最小写入纪律）；低于 5 才写。
    /// </summary>
    ProcessMemoryPriorityOutcome RaiseToNormal(int processId);
}

/// <summary>单个进程的电源节流关断结局（FEAT-31）。</summary>
public enum ProcessThrottlingOutcomeKind
{
    /// <summary>关断写成功（该信息类无法读取确认"已关断"，每次应用都是一次写）。</summary>
    Disabled,

    /// <summary>写失败（进程已退出 / 权限拒绝等；原因进 <see cref="ProcessThrottlingOutcome.Error"/>）。</summary>
    Failed,
}

public sealed record ProcessThrottlingOutcome(ProcessThrottlingOutcomeKind Kind, string? Error = null)
{
    public static ProcessThrottlingOutcome Disabled { get; } = new(ProcessThrottlingOutcomeKind.Disabled);
    public static ProcessThrottlingOutcome Failure(string error) => new(ProcessThrottlingOutcomeKind.Failed, error);
}

/// <summary>单个进程的内存优先级提升结局（FEAT-31）。</summary>
public enum ProcessMemoryPriorityOutcomeKind
{
    /// <summary>写入成功（原值低于 Normal 5）。</summary>
    Raised,

    /// <summary>已是 Normal，零写入跳过（最小写入纪律）。</summary>
    AlreadyNormal,

    /// <summary>读或写失败（进程已退出 / 权限拒绝等；原因进 <see cref="ProcessMemoryPriorityOutcome.Error"/>）。</summary>
    Failed,
}

public sealed record ProcessMemoryPriorityOutcome(ProcessMemoryPriorityOutcomeKind Kind, string? Error = null)
{
    public static ProcessMemoryPriorityOutcome Raised { get; } = new(ProcessMemoryPriorityOutcomeKind.Raised);
    public static ProcessMemoryPriorityOutcome AlreadyNormal { get; } = new(ProcessMemoryPriorityOutcomeKind.AlreadyNormal);
    public static ProcessMemoryPriorityOutcome Failure(string error) => new(ProcessMemoryPriorityOutcomeKind.Failed, error);
}
