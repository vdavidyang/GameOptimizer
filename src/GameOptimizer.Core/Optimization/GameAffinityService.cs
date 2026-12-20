using System.Diagnostics;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏进程 CPU 相关性即时优化用例（P3-3，系统行为与旧版实现一致）：
/// 按亲和性策略处理游戏列表中正在运行的进程 ——
/// 现行冻结规则（默认）读取当前亲和性掩码并仅清除 bit 0（首核位），
/// 其余核心保持系统默认分配不变（取消首核绑定，而非强制重绑其他核心）；
/// FEAT-15 的混合架构感知策略（可选）把掩码限制到"当前掩码 ∩ 性能核掩码"的交集 ——
/// 写回值始终是系统已授予掩码的严格子集，绝不授予进程原本没有的核心。
/// 处理器组策略（工程评审 SYS-01 定案 + FEAT-15 再评审）：本用例不按逻辑处理器总数拒绝——
/// 掩码由系统报告、按主处理器组解释；混合策略的 P / E 掩码来自拓扑探针、只在单处理器组内选核，
/// 拓扑未知 / 非混合 / 多组时由 <see cref="AffinityPolicyResolver"/> 回退现行规则并携带原因，不跨组构造掩码；
/// 读取失败（Win10 线程跨组 / Win11 显式钉核出主组时 Win32 API 失败）与写入失败逐进程如实报告。
/// 按核心数构造掩码的反作弊末核绑定不在本例外内，超 64 逻辑处理器仍保守拒绝，
/// 见 <see cref="RuntimeOptimizationService"/>。
/// 当前仅绑定首核的进程跳过（移除后将无可用核心；混合策略下与性能核无交集同理跳过）；
/// 进程退出 / 权限拒绝逐进程报告；
/// 进程枚举失败记为 <see cref="Operations.OperationStatus.EnumerationFailed"/>（不是"未找到"，ERR-01）。
/// FEAT-19：亲和性策略按"条目覆盖 → 全局默认"逐条目解析（<see cref="GameAffinityPolicyOverride"/>），
/// 拓扑探针每次调用至多查询一次（全部混合请求共用同一解析结局，回退说明一致）；
/// 结果级 <see cref="RuntimeOptimizationResult.AppliedPolicy"/> 是"任一条目实际生效混合策略"的聚合口径，
/// <see cref="RuntimeOptimizationResult.PolicyNote"/> 携带混合请求的回退说明（无回退为 null）。
/// </summary>
public sealed class GameAffinityService
{
    private readonly IProcessController _processes;
    private readonly IAffinityPolicyPreferences? _affinityPolicy;
    private readonly ISystemHardwareInspector? _hardware;
    private readonly IProcessIdentityVerifier? _identityVerifier;
    private readonly IProcessorGroupAffinityController? _processorGroups;

    public GameAffinityService(
        IProcessController processes,
        IAffinityPolicyPreferences? affinityPolicy = null,
        ISystemHardwareInspector? hardware = null,
        IProcessIdentityVerifier? identityVerifier = null,
        IProcessorGroupAffinityController? processorGroups = null)
    {
        _processes = processes;
        _affinityPolicy = affinityPolicy;
        _hardware = hardware;
        _identityVerifier = identityVerifier;
        _processorGroups = processorGroups;
    }

    public RuntimeOptimizationResult OptimizeRunningGames(IReadOnlyList<GameDefinition> games)
    {
        // FEAT-15：全局策略读取一次；FEAT-19：每游戏按"条目覆盖 → 全局默认"解析。
        // 拓扑探针每次调用至多查询一次（首个请求混合策略的条目触发），全部条目共用同一探针事实，
        // 因此所有混合请求的解析结局与回退说明一致（一次探针只能有一种解析）。
        var globalPolicy = _affinityPolicy?.GetPolicy() ?? AffinityPolicy.Standard;
        var items = new List<ProcessOptimizationResult>();
        AffinityPolicyResolution? hybridResolution = null;
        string? hybridFallbackNote = null;
        var anyHybridApplied = false;

        foreach (var game in games)
        {
            var started = Stopwatch.GetTimestamp();
            // SEC-05 纵深防御：手工编辑 games.json 留下的受保护进程 / 路径形态进程名，也绝不调整其亲和性。
            if (ProcessTargetPolicy.DescribeRejection(game.Process) is { } rejection)
            {
                items.Add(new ProcessOptimizationResult(game.Name, 0, Operations.OperationStatus.Failed, rejection)
                    .Explain(OptimizationAction.LocateProcess, OptimizationReason.TargetRejected, started));
                continue;
            }

            var (resolution, hybridMasks) = ResolvePolicyForGame(game, globalPolicy, ref hybridResolution, ref hybridFallbackNote);
            if (hybridMasks)
            {
                anyHybridApplied = true;
            }

            var processName = RuntimeOptimizationService.StripExeSuffix(game.Process);
            var running = FindRunningProcesses(game, processName, items);
            if (running is null)
            {
                continue;
            }

            foreach (var process in running)
            {
                // FEAT-18：条目带安装目录约束时先核验映像路径 —— 不匹配 / 不可读跳过该进程，绝不按名优化。
                if (!ProcessIdentityGate.AllowsOptimization(
                        _identityVerifier, game.InstallRoot, process.Id, game.Name, items))
                {
                    continue;
                }

                ApplyMaskToProcess(game, process, resolution, items);
            }
        }

        return new RuntimeOptimizationResult(
            EnvironmentSupported: true,
            UnsupportedReason: null,
            items,
            anyHybridApplied ? AffinityPolicy.HybridAware : AffinityPolicy.Standard,
            hybridFallbackNote);
    }

    /// <summary>
    /// 单游戏策略解析（FEAT-19：条目覆盖 → 全局默认，Inherit 时与 FEAT-19 之前逐字节一致；
    /// 覆盖只选择既有策略）。混合解析的探针事实跨游戏缓存（<paramref name="hybridResolution"/> /
    /// <paramref name="hybridFallbackNote"/> 由调用方持有，整个调用至多查询一次拓扑）。
    /// 返回的第二值为"混合掩码路径"标记（resolution.Applied == HybridAware）。
    /// </summary>
    private (AffinityPolicyResolution Resolution, bool HybridMasks) ResolvePolicyForGame(
        GameDefinition game,
        AffinityPolicy globalPolicy,
        ref AffinityPolicyResolution? hybridResolution,
        ref string? hybridFallbackNote)
    {
        var requested = game.AffinityPolicyOverride switch
        {
            GameAffinityPolicyOverride.Standard => AffinityPolicy.Standard,
            GameAffinityPolicyOverride.HybridAware => AffinityPolicy.HybridAware,
            _ => globalPolicy,
        };
        AffinityPolicyResolution resolution;
        if (requested == AffinityPolicy.HybridAware)
        {
            hybridResolution ??= ProcessorGroupAffinityResolver.ResolvePolicy(_hardware?.GetProcessorTopology());
            hybridFallbackNote ??= RuntimeOptimizationService.DescribeFallback(hybridResolution);
            resolution = hybridResolution;
        }
        else
        {
            resolution = AffinityPolicyResolution.Standard;
        }

        return (resolution, resolution.Applied == AffinityPolicy.HybridAware);
    }

    /// <summary>
    /// 进程枚举：访问失败不能折算成"进程不存在"（ERR-01，与反作弊分支同一状态语义），
    /// 空结果按跳过记录 —— 两种情形都已记入 <paramref name="items"/> 并返回 null（调用方直接跳过该游戏）。
    /// </summary>
    private IReadOnlyList<RunningProcess>? FindRunningProcesses(
        GameDefinition game,
        string processName,
        List<ProcessOptimizationResult> items)
    {
        var started = Stopwatch.GetTimestamp();
        IReadOnlyList<RunningProcess> running;
        try
        {
            running = _processes.FindByName(processName);
        }
        catch (Exception ex)
        {
            items.Add(new ProcessOptimizationResult(
                game.Name, 0, Operations.OperationStatus.EnumerationFailed, $"进程枚举失败：{ex.Message}")
                .Explain(OptimizationAction.LocateProcess, OptimizationReason.EnumerationFailed, started));
            return null;
        }

        if (running.Count == 0)
        {
            items.Add(new ProcessOptimizationResult(game.Name, 0, Operations.OperationStatus.Skipped, $"未找到运行中的进程 {processName}")
                .Explain(OptimizationAction.LocateProcess, OptimizationReason.ProcessNotRunning, started));
            return null;
        }

        return running;
    }

    /// <summary>对单个运行中进程应用亲和性掩码（混合策略取"已授予掩码 ∩ 性能核"，标准策略清核心 0 位）；逐进程异常折算为失败项。</summary>
    private void ApplyMaskToProcess(
        GameDefinition game,
        RunningProcess process,
        AffinityPolicyResolution resolution,
        List<ProcessOptimizationResult> items)
    {
        var started = Stopwatch.GetTimestamp();
        var source = game.AffinityPolicyOverride == GameAffinityPolicyOverride.Inherit
            ? OptimizationPolicySource.Inherited : OptimizationPolicySource.Override;
        var hybridMasks = resolution.Applied == AffinityPolicy.HybridAware;
        try
        {
            var currentMask = _processes.GetAffinityMask(process.Id);
            long newMask;
            string successMessage;
            string emptyMessage;
            if (hybridMasks && resolution.ProcessorGroupAware)
            {
                if (_processorGroups is null || resolution.Topology is null)
                {
                    items.Add(new ProcessOptimizationResult(
                        game.Name, process.Id, Operations.OperationStatus.Failed, "处理器组亲和性控制器不可用")
                        .Explain(OptimizationAction.Affinity, OptimizationReason.Unsupported, started, resolution, source));
                    return;
                }

                var current = _processorGroups.Read(process.Id);
                if (!current.Succeeded)
                {
                    items.Add(new ProcessOptimizationResult(game.Name, process.Id, Operations.OperationStatus.Failed,
                        current.Error ?? "读取进程处理器组亲和性失败")
                        .Explain(OptimizationAction.Affinity, OptimizationReason.AccessFailed, started, resolution, source));
                    return;
                }

                var target = ProcessorGroupAffinityResolver.Select(resolution.Topology, current.Group, efficiencyCores: false);
                if (!target.Succeeded)
                {
                    items.Add(new ProcessOptimizationResult(game.Name, process.Id, Operations.OperationStatus.Failed,
                        target.Error ?? "选择处理器组性能核失败")
                        .Explain(OptimizationAction.Affinity, OptimizationReason.Unsupported, started, resolution, source));
                    return;
                }

                newMask = current.Mask & target.Mask;
                emptyMessage = "当前主处理器组掩码与性能核无交集，保持不变";
                successMessage = "已限制到当前主处理器组的性能核（处理器组感知策略）";
                if (newMask == 0)
                {
                    items.Add(new ProcessOptimizationResult(game.Name, process.Id, Operations.OperationStatus.Skipped, emptyMessage)
                        .Explain(OptimizationAction.Affinity, OptimizationReason.EmptyAffinity, started, resolution, source));
                    return;
                }

                var written = _processorGroups.Write(process.Id, current.Group, newMask);
                if (!written.Succeeded)
                {
                    items.Add(new ProcessOptimizationResult(game.Name, process.Id, Operations.OperationStatus.Failed,
                        written.Error ?? "写入进程处理器组亲和性失败")
                        .Explain(OptimizationAction.Affinity, OptimizationReason.AccessFailed, started, resolution, source));
                    return;
                }

                items.Add(new ProcessOptimizationResult(game.Name, process.Id, Operations.OperationStatus.Succeeded, successMessage)
                    .Explain(OptimizationAction.Affinity, OptimizationReason.Applied, started, resolution, source,
                        OptimizationExplanation.StartupToAction(process.StartTime, DateTimeOffset.Now)));
                return;
            }

            if (hybridMasks)
            {
                // 混合架构感知（FEAT-15）：只保留系统已授予掩码与性能核的交集（严格子集，绝不授予新核心）。
                newMask = currentMask & resolution.PerformanceCoreMask;
                emptyMessage = "当前掩码与性能核无交集，保持不变（进程可能已被限定在能效核上）";
                successMessage = "已限制到性能核（混合架构感知策略，保留系统已授予掩码的子集）";
            }
            else
            {
                newMask = currentMask & ~1L;
                emptyMessage = "当前仅绑定核心0，移除后将无可用核心";
                successMessage = "已取消核心0绑定（保留其余核心）";
            }

            if (newMask == 0)
            {
                items.Add(new ProcessOptimizationResult(
                    game.Name, process.Id, Operations.OperationStatus.Skipped, emptyMessage)
                    .Explain(OptimizationAction.Affinity, OptimizationReason.EmptyAffinity, started, resolution, source));
                return;
            }

            _processes.SetAffinityMask(process.Id, newMask);
            items.Add(new ProcessOptimizationResult(
                game.Name, process.Id, Operations.OperationStatus.Succeeded, successMessage)
                .Explain(OptimizationAction.Affinity, resolution.FallbackCode is null ? OptimizationReason.Applied : OptimizationReason.AffinityFallback, started, resolution, source,
                    OptimizationExplanation.StartupToAction(process.StartTime, DateTimeOffset.Now)));
        }
        catch (Exception ex)
        {
            items.Add(new ProcessOptimizationResult(game.Name, process.Id, Operations.OperationStatus.Failed, ex.Message)
                .Explain(OptimizationAction.Affinity, OptimizationReason.AccessFailed, started, resolution, source));
        }
    }
}
