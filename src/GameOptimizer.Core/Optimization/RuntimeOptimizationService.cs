using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Optimization;

/// <summary>单个进程的即时优化结局。</summary>
public sealed record ProcessOptimizationResult(string Target, int ProcessId, Operations.OperationStatus Status, string? Message = null);

/// <summary>
/// 即时进程优化结果：环境不支持时 <see cref="EnvironmentSupported"/>=false 且不触碰任何进程；
/// 否则逐进程给出结局。<see cref="AppliedCount"/> 沿用旧版实现语义（是否至少成功优化一个进程）。
/// </summary>
public sealed record RuntimeOptimizationResult(
    bool EnvironmentSupported,
    string? UnsupportedReason,
    IReadOnlyList<ProcessOptimizationResult> Items)
{
    public int AppliedCount => Items.Count(i => i.Status == Operations.OperationStatus.Succeeded);

    public bool AnyProcessOptimized => AppliedCount > 0;
}

/// <summary>
/// 反作弊进程即时优化用例（P3-2，对齐 旧版实现 Optimize-RunningProcess 的系统行为）：
/// 逐个目标进程设置配置的优先级类，并绑定到最后一个 CPU 核心。
/// 超过 64 逻辑核心（需处理器组）时保守拒绝并报告：末核掩码由逻辑处理器总数构造
/// （1L &lt;&lt; (核心数-1)），单个 Int64 无法跨处理器组表达。游戏亲和性只清除现有掩码的
/// bit 0、不构造掩码，是已定案的例外（见 <see cref="GameAffinityService"/>）。
/// 进程退出 / 权限拒绝按进程捕获并如实报告；未运行的进程记为跳过；
/// 进程枚举失败记为 <see cref="Operations.OperationStatus.EnumerationFailed"/>（不是"未找到"，ERR-01）。
/// </summary>
public sealed class RuntimeOptimizationService
{
    /// <summary>单组掩码上限：超过 64 逻辑处理器需要处理器组支持，超出即保守拒绝（对齐 旧版实现行为）。</summary>
    public const int MaxSupportedLogicalProcessors = 64;

    private readonly IProcessController _processes;
    private readonly ISystemInformation _systemInformation;

    public RuntimeOptimizationService(IProcessController processes, ISystemInformation systemInformation)
    {
        _processes = processes;
        _systemInformation = systemInformation;
    }

    public RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets)
    {
        var cpuCount = _systemInformation.GetLogicalProcessorCount();
        if (cpuCount <= 0 || cpuCount > MaxSupportedLogicalProcessors)
        {
            return new RuntimeOptimizationResult(
                EnvironmentSupported: false,
                UnsupportedReason: $"当前逻辑核心数为 {cpuCount}（超过 {MaxSupportedLogicalProcessors} 核心需要处理器组支持，暂未支持）。",
                Items: []);
        }

        var lastCoreMask = 1L << (cpuCount - 1);
        var items = new List<ProcessOptimizationResult>();

        foreach (var target in targets)
        {
            // SEC-05 纵深防御：手工编辑 games.json 留下的受保护进程 / 路径形态进程名，也绝不调整其优先级与亲和性。
            if (ProcessTargetPolicy.DescribeRejection(target.Process) is { } rejection)
            {
                items.Add(new ProcessOptimizationResult(target.Name, 0, Operations.OperationStatus.Failed, rejection));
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
                    target.Name, 0, Operations.OperationStatus.EnumerationFailed, $"进程枚举失败：{ex.Message}"));
                continue;
            }

            if (running.Count == 0)
            {
                items.Add(new ProcessOptimizationResult(target.Name, 0, Operations.OperationStatus.Skipped, $"未找到进程 {processName}"));
                continue;
            }

            foreach (var process in running)
            {
                try
                {
                    _processes.SetPriority(process.Id, ToProcessPriorityClass(target.Priority));
                    _processes.SetAffinityMask(process.Id, lastCoreMask);
                    items.Add(new ProcessOptimizationResult(
                        target.Name, process.Id, Operations.OperationStatus.Succeeded,
                        $"优先级={PriorityNames.AntiCheat(target.Priority)}，CPU 相关性：最后一个核心"));
                }
                catch (Exception ex)
                {
                    items.Add(new ProcessOptimizationResult(target.Name, process.Id, Operations.OperationStatus.Failed, ex.Message));
                }
            }
        }

        return new RuntimeOptimizationResult(EnvironmentSupported: true, UnsupportedReason: null, items);
    }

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
