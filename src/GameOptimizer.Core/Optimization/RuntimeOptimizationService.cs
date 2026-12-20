using System.Diagnostics;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>单个进程的即时优化结局。</summary>
public sealed record ProcessOptimizationResult(string Target, int ProcessId, Operations.OperationStatus Status, string? Message = null)
{
    public IReadOnlyList<OptimizationActionOutcome> Actions { get; init; } = [];

    internal ProcessOptimizationResult Explain(OptimizationAction action, OptimizationReason reason, long started,
        AffinityPolicyResolution? policy = null, OptimizationPolicySource? source = null, double? startupToActionMs = null) => this with
    {
        Actions = [new(Status, OptimizationExplanation.Measured(action, reason, started) with
        {
            PolicySource = source,
            RequestedPolicy = policy is null ? null : policy.FallbackCode is not null ? AffinityPolicy.HybridAware : policy.Applied,
            AppliedPolicy = policy?.Applied,
            Fallback = policy?.FallbackCode,
            StartupToActionMs = startupToActionMs,
        })],
    };
}

public sealed record OptimizationActionOutcome(Operations.OperationStatus Status, OptimizationExplanation Explanation);

/// <summary>
/// 即时进程优化结果：环境不支持时 <see cref="EnvironmentSupported"/>=false 且不触碰任何进程；
/// 否则逐进程给出结局。<see cref="AppliedCount"/> 沿用旧版实现语义（是否至少成功优化一个进程）。
/// <see cref="AppliedPolicy"/> / <see cref="PolicyNote"/>（FEAT-15）携带亲和性策略的实际生效情况：
/// 请求混合架构感知策略但拓扑不满足回退现行规则时，<see cref="PolicyNote"/> 说明回退原因（非空即有需要呈现的说明）。
/// FEAT-19：游戏相关性用例按"条目覆盖 → 全局默认"逐条目解析（探针只读一次，全部混合请求共用同一解析结局），
/// <see cref="AppliedPolicy"/> 是"任一条目实际生效混合策略"的聚合口径，<see cref="PolicyNote"/> 携带混合请求的回退说明。
/// FEAT-31：<see cref="SchedulingHints"/> 携带调度提示（电源节流关断 / 内存优先级）的逐进程结局 ——
/// 由 Worker 装配层按机器级策略在生产后附加（Core 优化用例本体不生产它，App 的"立即优化"路径零变化），
/// 是建议性提示的留痕，不改变 <see cref="Items"/> 的任何结局。
/// </summary>
public sealed record RuntimeOptimizationResult(
    bool EnvironmentSupported,
    string? UnsupportedReason,
    IReadOnlyList<ProcessOptimizationResult> Items,
    AffinityPolicy AppliedPolicy = AffinityPolicy.Standard,
    string? PolicyNote = null)
{
    public int AppliedCount => Items.Count(i => i.Status == Operations.OperationStatus.Succeeded);

    public bool AnyProcessOptimized => AppliedCount > 0;

    /// <summary>调度提示的逐进程结局（FEAT-31）：默认空 —— 只有 Worker 装配层按策略附加后才非空。</summary>
    public IReadOnlyList<ProcessSchedulingHintItem> SchedulingHints { get; init; } = [];
    public OptimizationReason? SchedulingPolicyReason { get; init; }
}

/// <summary>
/// 反作弊进程即时优化用例（P3-2，对齐 旧版实现 Optimize-RunningProcess 的系统行为）：
/// 逐个目标进程设置配置的优先级类，并按亲和性策略绑定核心 ——
/// 现行冻结规则（默认）绑定到最后一个核心（掩码由逻辑处理器总数构造，1L &lt;&lt; (核心数-1)），
/// 超过 64 逻辑核心（需处理器组）时保守拒绝并报告；FEAT-15 的混合架构感知策略（可选）绑定到
/// 拓扑报告的能效核掩码 —— 只在单处理器组内选核、不按逻辑处理器总数构造掩码，
/// 拓扑未知 / 非混合 / 多组时由 <see cref="AffinityPolicyResolver"/> 回退现行规则并携带原因。
/// 游戏亲和性只清除现有掩码的 bit 0、不构造掩码，是已定案的例外（见 <see cref="GameAffinityService"/>）。
/// 进程退出 / 权限拒绝按进程捕获并如实报告；未运行的进程记为跳过；
/// 进程枚举失败记为 <see cref="Operations.OperationStatus.EnumerationFailed"/>（不是"未找到"，ERR-01）。
/// </summary>
public sealed class RuntimeOptimizationService
{
    /// <summary>单组掩码上限：超过 64 逻辑处理器需要处理器组支持，超出即保守拒绝（对齐 旧版实现行为）。
    /// 与 Windows 拓扑呈现面的 WindowsSystemHardwareInspector.MaxProcessorsPerGroup（同为 64，处理器组上限）
    /// 数值巧合、语义独立（MAINT-13：交叉引用声明，不合并抽象 —— 冻结拒绝线与拓扑呈现各自演化，
    /// 一方修正不得静默改动另一方）。</summary>
    public const int MaxSupportedLogicalProcessors = 64;

    private readonly IProcessController _processes;
    private readonly ISystemInformation _systemInformation;
    private readonly IAffinityPolicyPreferences? _affinityPolicy;
    private readonly ISystemHardwareInspector? _hardware;
    private readonly IProcessIdentityVerifier? _identityVerifier;
    private readonly IProcessorGroupAffinityController? _processorGroups;

    public RuntimeOptimizationService(
        IProcessController processes,
        ISystemInformation systemInformation,
        IAffinityPolicyPreferences? affinityPolicy = null,
        ISystemHardwareInspector? hardware = null,
        IProcessIdentityVerifier? identityVerifier = null,
        IProcessorGroupAffinityController? processorGroups = null)
    {
        _processes = processes;
        _systemInformation = systemInformation;
        _affinityPolicy = affinityPolicy;
        _hardware = hardware;
        _identityVerifier = identityVerifier;
        _processorGroups = processorGroups;
    }

    public RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets)
    {
        // FEAT-15：策略解析每次调用一次（拓扑探针只读一次），全部进程共用同一解析结局。
        var resolution = ResolvePolicy();
        var policyNote = DescribeFallback(resolution);

        var cpuCount = _systemInformation.GetLogicalProcessorCount();
        if (cpuCount <= 0 || (cpuCount > MaxSupportedLogicalProcessors && !resolution.ProcessorGroupAware))
        {
            return new RuntimeOptimizationResult(
                EnvironmentSupported: false,
                UnsupportedReason: $"当前逻辑核心数为 {cpuCount}（超过 {MaxSupportedLogicalProcessors} 核心需要处理器组支持，暂未支持）。",
                Items: [],
                resolution.Applied,
                policyNote);
        }

        var lastCoreMask = resolution.ProcessorGroupAware ? 0 : 1L << (cpuCount - 1);
        var hybridMasks = resolution.Applied == AffinityPolicy.HybridAware;
        var items = new List<ProcessOptimizationResult>();

        foreach (var target in targets)
        {
            var locateStarted = Stopwatch.GetTimestamp();
            // SEC-05 纵深防御：手工编辑 games.json 留下的受保护进程 / 路径形态进程名，也绝不调整其优先级与亲和性。
            if (ProcessTargetPolicy.DescribeRejection(target.Process) is { } rejection)
            {
                items.Add(new ProcessOptimizationResult(target.Name, 0, Operations.OperationStatus.Failed, rejection)
                    .Explain(OptimizationAction.LocateProcess, OptimizationReason.TargetRejected, locateStarted));
                continue;
            }

            var processName = StripExeSuffix(target.Process);
            IReadOnlyList<RunningProcess> running;
            try
            {
                running = _processes.FindByName(processName);
            }
            catch (Exception ex)
            {
                // 访问失败不能折算成"进程不存在"（ERR-01）。
                items.Add(new ProcessOptimizationResult(
                    target.Name, 0, Operations.OperationStatus.EnumerationFailed, $"进程枚举失败：{ex.Message}")
                    .Explain(OptimizationAction.LocateProcess, OptimizationReason.EnumerationFailed, locateStarted));
                continue;
            }

            if (running.Count == 0)
            {
                items.Add(new ProcessOptimizationResult(target.Name, 0, Operations.OperationStatus.Skipped, $"未找到进程 {processName}")
                    .Explain(OptimizationAction.LocateProcess, OptimizationReason.ProcessNotRunning, locateStarted));
                continue;
            }

            foreach (var process in running)
            {
                // FEAT-18：条目带安装目录约束时先核验映像路径 —— 不匹配 / 不可读跳过该进程，绝不按名优化。
                if (!ProcessIdentityGate.AllowsOptimization(
                        _identityVerifier, target.InstallRoot, process.Id, target.Name, items))
                {
                    continue;
                }

                var actions = new List<OptimizationActionOutcome>(2);
                var action = OptimizationAction.Priority;
                var started = Stopwatch.GetTimestamp();
                try
                {
                    _processes.SetPriority(process.Id, ToProcessPriorityClass(target.Priority));
                    actions.Add(new(Operations.OperationStatus.Succeeded,
                        OptimizationExplanation.Measured(action, OptimizationReason.Applied, started) with
                        {
                            // FEAT-37：启动时间不可读时如实缺席（null），不影响动作结局。
                            StartupToActionMs = OptimizationExplanation.StartupToAction(process.StartTime, DateTimeOffset.Now),
                        }));
                    action = OptimizationAction.Affinity;
                    started = Stopwatch.GetTimestamp();
                    if (hybridMasks && resolution.ProcessorGroupAware)
                    {
                        if (_processorGroups is null || resolution.Topology is null)
                        {
                            throw new InvalidOperationException("处理器组亲和性控制器不可用");
                        }

                        var current = _processorGroups.Read(process.Id);
                        if (!current.Succeeded)
                        {
                            throw new InvalidOperationException(current.Error ?? "读取进程处理器组亲和性失败");
                        }

                        var groupTarget = ProcessorGroupAffinityResolver.Select(resolution.Topology, current.Group, efficiencyCores: true);
                        if (!groupTarget.Succeeded)
                        {
                            throw new InvalidOperationException(groupTarget.Error ?? "选择处理器组能效核失败");
                        }

                        var written = _processorGroups.Write(process.Id, current.Group, groupTarget.Mask);
                        if (!written.Succeeded)
                        {
                            throw new InvalidOperationException(written.Error ?? "写入进程处理器组亲和性失败");
                        }
                    }
                    else
                    {
                        _processes.SetAffinityMask(process.Id, hybridMasks ? resolution.EfficiencyCoreMask : lastCoreMask);
                    }
                    var affinity = new ProcessOptimizationResult(target.Name, process.Id, Operations.OperationStatus.Succeeded)
                        .Explain(action, resolution.FallbackCode is null ? OptimizationReason.Applied : OptimizationReason.AffinityFallback,
                            started, resolution, OptimizationPolicySource.Global,
                            OptimizationExplanation.StartupToAction(process.StartTime, DateTimeOffset.Now));
                    actions.AddRange(affinity.Actions);
                    items.Add(new ProcessOptimizationResult(
                        target.Name, process.Id, Operations.OperationStatus.Succeeded,
                        hybridMasks
                            ? resolution.ProcessorGroupAware
                                ? $"优先级={PriorityNames.AntiCheat(target.Priority)}，CPU 相关性：当前处理器组能效核（混合架构感知策略）"
                                : $"优先级={PriorityNames.AntiCheat(target.Priority)}，CPU 相关性：能效核（混合架构感知策略）"
                            : $"优先级={PriorityNames.AntiCheat(target.Priority)}，CPU 相关性：最后一个核心") { Actions = actions });
                }
                catch (Exception ex)
                {
                    actions.AddRange(new ProcessOptimizationResult(target.Name, process.Id, Operations.OperationStatus.Failed)
                        .Explain(action, OptimizationReason.AccessFailed, started,
                            action == OptimizationAction.Affinity ? resolution : null,
                            action == OptimizationAction.Affinity ? OptimizationPolicySource.Global : null).Actions);
                    items.Add(new ProcessOptimizationResult(target.Name, process.Id, Operations.OperationStatus.Failed, ex.Message)
                        { Actions = actions });
                }
            }
        }

        return new RuntimeOptimizationResult(EnvironmentSupported: true, UnsupportedReason: null, items, resolution.Applied, policyNote);
    }

    /// <summary>读取偏好并解析实际策略：未接偏好端口 / 偏好为默认时零拓扑查询，行为与 FEAT-15 之前逐字节一致。</summary>
    private AffinityPolicyResolution ResolvePolicy() =>
        _affinityPolicy?.GetPolicy() == AffinityPolicy.HybridAware
            ? ProcessorGroupAffinityResolver.ResolvePolicy(_hardware?.GetProcessorTopology())
            : AffinityPolicyResolution.Standard;

    /// <summary>混合策略回退的说明（请求了混合策略但拓扑不满足时非空，呈现与留痕共用）。</summary>
    internal static string? DescribeFallback(AffinityPolicyResolution resolution) =>
        resolution.Applied == AffinityPolicy.HybridAware || resolution.FallbackReason is null
            ? null
            : $"已请求混合架构感知策略，但{resolution.FallbackReason}，已回退现行冻结规则。";

    internal static ProcessPriorityClass ToProcessPriorityClass(AntiCheatPriority priority) => priority switch
    {
        AntiCheatPriority.Idle => ProcessPriorityClass.Idle,
        AntiCheatPriority.BelowNormal => ProcessPriorityClass.BelowNormal,
        AntiCheatPriority.Normal => ProcessPriorityClass.Normal,
        AntiCheatPriority.AboveNormal => ProcessPriorityClass.AboveNormal,
        AntiCheatPriority.High => ProcessPriorityClass.High,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, null),
    };

    internal static string StripExeSuffix(string processName) =>
        processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;
}
