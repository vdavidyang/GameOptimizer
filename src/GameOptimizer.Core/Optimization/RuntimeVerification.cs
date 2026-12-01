using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>运行态核对的目标类别（与运行时优化回调的两类目标一一对应）。</summary>
public enum RuntimeVerificationKind
{
    Game,
    AntiCheat,
}

/// <summary>
/// 单个进程条目的核对结局：已生效 / 未生效 / 未运行 / 读取失败 / 不支持 / 跳过。
/// “读取失败”与“未生效”分列（ERR-01 口径）：读不到不能折算成没生效。
/// </summary>
public enum RuntimeVerificationOutcome
{
    Applied,
    NotApplied,
    NotRunning,
    ReadFailed,
    Unsupported,
    Skipped,
}

/// <summary>单项核对（优先级 / 亲和性 / 内存优先级 / 电源节流）的对照结局。</summary>
public enum RuntimeCheckOutcome
{
    Applied,
    NotApplied,
    Unknown,
    Unsupported,
    Skipped,
    NotRequested,
}

/// <summary>一项期望值与现网值的对照行（呈现层逐行渲染，不解析文本）。</summary>
/// <param name="Aspect">核对面（优先级 / 亲和性 / 内存优先级 / 电源节流）。</param>
/// <param name="Expected">配置期望（含策略说明）。</param>
/// <param name="Actual">现网读取值；读取失败时为失败原因。</param>
public sealed record RuntimeCheckRow(
    string Aspect,
    string Expected,
    string Actual,
    RuntimeCheckOutcome Outcome);

/// <summary>
/// 单个配置条目（一个进程）的运行态核对记录；同一进程名有多个实例时逐实例各一条。
/// </summary>
public sealed record RuntimeVerificationItem(
    RuntimeVerificationKind Kind,
    string Name,
    string Process,
    int ProcessId,
    RuntimeVerificationOutcome Outcome,
    string Detail)
{
    public IReadOnlyList<RuntimeCheckRow> Checks { get; init; } = [];
}

/// <summary>
/// 运行态核对报告（FEAT-36）：只读派生事实，不包含任何写入或事件记录。
/// <see cref="Note"/> 承载门禁拒绝与多处理器组的保守呈现说明；空配置时 <see cref="Items"/> 为空。
/// </summary>
public sealed record RuntimeVerificationReport(IReadOnlyList<RuntimeVerificationItem> Items, string? Note = null)
{
    public int AppliedCount => Items.Count(item => item.Outcome == RuntimeVerificationOutcome.Applied);

    public int NotAppliedCount => Items.Count(item => item.Outcome == RuntimeVerificationOutcome.NotApplied);

    public int NotRunningCount => Items.Count(item => item.Outcome == RuntimeVerificationOutcome.NotRunning);

    public int ReadFailedCount => Items.Count(item => item.Outcome == RuntimeVerificationOutcome.ReadFailed);

    public int UnsupportedCount => Items.Count(item => item.Outcome == RuntimeVerificationOutcome.Unsupported);

    public int SkippedCount => Items.Count(item => item.Outcome == RuntimeVerificationOutcome.Skipped);
}

/// <summary>
/// 单个进程的运行态事实（FEAT-36，只读端口）：各字段独立可空，读取失败携带原因。
/// 适配器不抛出 —— 进程退出 / 权限拒绝是常态，由用例层折算为“读取失败”。
/// </summary>
/// <param name="ProcessId">目标进程 ID。</param>
/// <param name="PriorityClass">优先级类；读取失败为 null。</param>
/// <param name="PriorityError">优先级读取失败原因。</param>
/// <param name="AffinityMask">主处理器组亲和性掩码；读取失败为 null。</param>
/// <param name="AffinityError">亲和性读取失败原因。</param>
/// <param name="MemoryPriority">内存优先级等级（1–5）；读取失败为 null。</param>
/// <param name="MemoryPriorityError">内存优先级读取失败原因。</param>
/// <param name="PowerThrottlingDisabled">执行速度节流是否已显式关断（ControlMask 置位且 StateMask 清零）；不可读为 null。</param>
/// <param name="PowerThrottlingError">电源节流状态读取失败原因。</param>
public sealed record ProcessRuntimeFacts(
    int ProcessId,
    ProcessPriorityClass? PriorityClass,
    string? PriorityError,
    long? AffinityMask,
    string? AffinityError,
    uint? MemoryPriority,
    string? MemoryPriorityError,
    bool? PowerThrottlingDisabled,
    string? PowerThrottlingError);

/// <summary>
/// 运行中进程的只读事实查询端口（FEAT-36）：实现位于 GameOptimizer.Windows
/// （Process 句柄 + GetPriorityClass / GetProcessAffinityMask / GetProcessInformation）。
/// 不读进程路径 / 命令行；失败以字段级原因返回，绝不抛出。
/// </summary>
public interface IRunningProcessInspector
{
    ProcessRuntimeFacts Inspect(int processId);
}

/// <summary>
/// 运行态生效核对用例（FEAT-36，只读）：按当前配置枚举运行中的游戏 / 反作弊进程，读取实时优先级类、
/// 主处理器组亲和性掩码、内存优先级与电源节流状态，与配置期望逐项对照。零写入、零事件记录、不轮询。
/// <para>期望口径复用既有运行时优化语义：游戏优先级 = 配置的 IFEO CPU 优先级（进程创建时生效，
/// 已运行进程可能早于写入）；游戏亲和性按条目覆盖 → 全局策略解析（标准 = 首核不在掩码内；
/// 混合 = 掩码位于性能核集合内）；反作弊优先级 / 亲和性 = 回调写入的目标值（末核或能效核掩码，
/// 超过 64 逻辑处理器时保守报告不支持）。调度提示关闭时对应行记“未请求”，不把未开启的特性报成未生效。</para>
/// <para>配置门禁（CFG-01）：配置损坏 / 暂不可读时整份报告只带说明、不枚举任何进程。</para>
/// </summary>
public sealed class RuntimeVerificationService
{
    /// <summary>与运行时优化一致的单组上限（SYS-01：超过 64 逻辑处理器不做末核绑定）。</summary>
    public const int MaxSupportedLogicalProcessors = 64;

    private readonly IGameSettingsStore _settingsStore;
    private readonly IProcessController _processes;
    private readonly IRunningProcessInspector _inspector;
    private readonly ISystemInformation _systemInformation;
    private readonly IAffinityPolicyPreferences? _affinityPolicy;
    private readonly ISystemHardwareInspector? _hardware;
    private readonly IProcessSchedulingPolicyPreferences? _schedulingPolicy;
    private readonly IProcessIdentityVerifier? _identityVerifier;

    public RuntimeVerificationService(
        IGameSettingsStore settingsStore,
        IProcessController processes,
        IRunningProcessInspector inspector,
        ISystemInformation systemInformation,
        IAffinityPolicyPreferences? affinityPolicy = null,
        ISystemHardwareInspector? hardware = null,
        IProcessSchedulingPolicyPreferences? schedulingPolicy = null,
        IProcessIdentityVerifier? identityVerifier = null)
    {
        _settingsStore = settingsStore;
        _processes = processes;
        _inspector = inspector;
        _systemInformation = systemInformation;
        _affinityPolicy = affinityPolicy;
        _hardware = hardware;
        _schedulingPolicy = schedulingPolicy;
        _identityVerifier = identityVerifier;
    }

    /// <summary>读取机器配置后核对；配置不可读时整份报告只带说明（零进程枚举）。</summary>
    public RuntimeVerificationReport Inspect()
    {
        var load = _settingsStore.Load();
        if (!load.CanApplyToSystem)
        {
            return new RuntimeVerificationReport(
                [],
                $"配置不可读（{load.Outcome.Describe()}），自动优化已暂停；未执行运行态核对。");
        }

        return Inspect(load.Settings);
    }

    /// <summary>以给定的权威配置核对（页面刚保存后的内存列表也可直接传入）。</summary>
    public RuntimeVerificationReport Inspect(OptimizerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var topology = _hardware?.GetProcessorTopology();
        var note = topology is { QuerySucceeded: true, ProcessorGroupCount: > 1 }
            ? $"系统有 {topology.ProcessorGroupCount} 个处理器组；亲和性只读取主处理器组掩码并按单组解释，"
              + "不构造跨组掩码（其余组未核对）。"
            : null;

        var scheduling = _schedulingPolicy?.GetPolicy() ?? ProcessSchedulingPolicy.Default;
        var globalPolicy = _affinityPolicy?.GetPolicy() ?? AffinityPolicy.Standard;
        var hybridResolution = globalPolicy == AffinityPolicy.HybridAware
            ? AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, topology)
            : null;
        var cpuCount = _systemInformation.GetLogicalProcessorCount();
        var items = new List<RuntimeVerificationItem>();

        foreach (var game in settings.Games)
        {
            var resolution = ResolveGamePolicy(game, globalPolicy, ref hybridResolution, topology);
            var schedulingApplies = scheduling.AppliesTo(ProcessSchedulingHintTarget.Game);
            items.AddRange(InspectTarget(
                RuntimeVerificationKind.Game, game.Name, game.Process, game.InstallRoot,
                new TargetExpectation(
                    PriorityClassOf(game.Cpu),
                    PriorityExpectationText(game.Cpu),
                    resolution,
                    schedulingApplies),
                cpuCount));
        }

        foreach (var antiCheat in settings.AntiCheat)
        {
            var resolution = globalPolicy == AffinityPolicy.HybridAware && hybridResolution is not null
                ? hybridResolution
                : AffinityPolicyResolution.Standard;
            var schedulingApplies = scheduling.AppliesTo(ProcessSchedulingHintTarget.AntiCheat);
            items.AddRange(InspectTarget(
                RuntimeVerificationKind.AntiCheat, antiCheat.Name, antiCheat.Process, antiCheat.InstallRoot,
                new TargetExpectation(
                    RuntimeOptimizationService.ToProcessPriorityClass(antiCheat.Priority),
                    PriorityNames.AntiCheat(antiCheat.Priority),
                    resolution,
                    schedulingApplies),
                cpuCount));
        }

        return new RuntimeVerificationReport(items, note);
    }

    private static AffinityPolicyResolution ResolveGamePolicy(
        GameDefinition game,
        AffinityPolicy globalPolicy,
        ref AffinityPolicyResolution? hybridResolution,
        ProcessorTopology? topology)
    {
        var requested = game.AffinityPolicyOverride switch
        {
            GameAffinityPolicyOverride.Standard => AffinityPolicy.Standard,
            GameAffinityPolicyOverride.HybridAware => AffinityPolicy.HybridAware,
            _ => globalPolicy,
        };
        if (requested != AffinityPolicy.HybridAware)
        {
            return AffinityPolicyResolution.Standard;
        }

        hybridResolution ??= AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, topology);
        return hybridResolution;
    }

    /// <summary>按目标的期望口径核对所有同名进程；枚举 / 单进程读取失败逐条结构化返回。</summary>
    private List<RuntimeVerificationItem> InspectTarget(
        RuntimeVerificationKind kind,
        string name,
        string configuredProcess,
        string? installRoot,
        TargetExpectation expectation,
        int cpuCount)
    {
        var items = new List<RuntimeVerificationItem>();
        if (ProcessTargetPolicy.DescribeRejection(configuredProcess) is { } rejection)
        {
            items.Add(new RuntimeVerificationItem(
                kind, name, configuredProcess, 0, RuntimeVerificationOutcome.Unsupported, rejection));
            return items;
        }

        var processName = RuntimeOptimizationService.StripExeSuffix(configuredProcess);
        IReadOnlyList<RunningProcess> running;
        try
        {
            running = _processes.FindByName(processName);
        }
        catch (Exception ex)
        {
            items.Add(new RuntimeVerificationItem(
                kind, name, configuredProcess, 0, RuntimeVerificationOutcome.ReadFailed,
                $"进程枚举失败：{ex.Message}"));
            return items;
        }

        if (running.Count == 0)
        {
            items.Add(new RuntimeVerificationItem(
                kind, name, configuredProcess, 0, RuntimeVerificationOutcome.NotRunning,
                $"未找到运行中的进程 {processName}"));
            return items;
        }

        foreach (var process in running)
        {
            if (!IdentityAllows(installRoot, process, out var skipDetail))
            {
                items.Add(new RuntimeVerificationItem(
                    kind, name, configuredProcess, process.Id, RuntimeVerificationOutcome.Skipped, skipDetail));
                continue;
            }

            items.Add(InspectProcess(kind, name, configuredProcess, process, expectation, cpuCount));
        }

        return items;
    }

    /// <summary>身份约束（FEAT-18）与运行时优化同一口径：不满足 / 读不到 / 无核验端口都按跳过处理。</summary>
    private bool IdentityAllows(string? installRoot, RunningProcess process, out string detail)
    {
        detail = string.Empty;
        if (string.IsNullOrWhiteSpace(installRoot))
        {
            return true;
        }

        if (_identityVerifier is null)
        {
            detail = "已配置安装目录约束，但当前环境无法核验进程映像路径；按约束保守跳过";
            return false;
        }

        var query = _identityVerifier.GetImagePath(process.Id);
        if (!query.Succeeded)
        {
            detail = $"无法读取进程映像路径（{query.Error}）；按安装目录约束保守跳过";
            return false;
        }

        if (ProcessIdentityPolicy.MatchesInstallRoot(installRoot, query.ImagePath))
        {
            return true;
        }

        detail = "进程映像路径不在配置的安装目录内（身份约束不匹配），运行时不会优化";
        return false;
    }

    private RuntimeVerificationItem InspectProcess(
        RuntimeVerificationKind kind,
        string name,
        string configuredProcess,
        RunningProcess process,
        TargetExpectation expectation,
        int cpuCount)
    {
        ProcessRuntimeFacts facts;
        try
        {
            facts = _inspector.Inspect(process.Id);
        }
        catch (Exception ex)
        {
            facts = new ProcessRuntimeFacts(
                process.Id, null, $"读取进程状态失败：{ex.Message}", null, null, null, null, null, null);
        }

        var checks = new List<RuntimeCheckRow>
        {
            PriorityCheck(expectation, facts),
            AffinityCheck(kind, expectation, facts, cpuCount),
            MemoryPriorityCheck(expectation, facts),
            PowerThrottlingCheck(expectation, facts),
        };

        var outcome = Summarize(checks);
        var detail = DescribeChecks(checks);
        return new RuntimeVerificationItem(
            kind, name, configuredProcess, process.Id, outcome, detail) { Checks = checks };
    }

    private static RuntimeCheckRow PriorityCheck(TargetExpectation expectation, ProcessRuntimeFacts facts)
    {
        var expected = expectation.PriorityText;
        if (facts.PriorityClass is not { } actual)
        {
            return new RuntimeCheckRow(
                "优先级", expected, $"无法读取（{facts.PriorityError ?? "未知原因"}）", RuntimeCheckOutcome.Unknown);
        }

        return new RuntimeCheckRow(
            "优先级",
            expected,
            actual.ToString(),
            actual == expectation.PriorityClass ? RuntimeCheckOutcome.Applied : RuntimeCheckOutcome.NotApplied);
    }

    private static RuntimeCheckRow AffinityCheck(
        RuntimeVerificationKind kind,
        TargetExpectation expectation,
        ProcessRuntimeFacts facts,
        int cpuCount)
    {
        var resolution = expectation.Affinity;
        var hybrid = resolution.Applied == AffinityPolicy.HybridAware;
        var expected = kind switch
        {
            RuntimeVerificationKind.Game when hybrid =>
                $"掩码位于性能核集合内（0x{resolution.PerformanceCoreMask:X}，保留系统已授予的子集）",
            RuntimeVerificationKind.Game => "首核（CPU 0）不在相关性掩码内",
            _ when hybrid => $"能效核掩码 0x{resolution.EfficiencyCoreMask:X}",
            _ => cpuCount is <= 0 or > MaxSupportedLogicalProcessors
                ? $"末核绑定（当前 {cpuCount} 个逻辑处理器，超过 {MaxSupportedLogicalProcessors} 时运行时会拒绝）"
                : $"末核掩码 0x{LastCoreMask(cpuCount):X}",
        };

        if (facts.AffinityMask is not { } mask)
        {
            return new RuntimeCheckRow(
                "亲和性", expected, $"无法读取（{facts.AffinityError ?? "未知原因"}）", RuntimeCheckOutcome.Unknown);
        }

        var actual = $"0x{mask:X}（主处理器组）";
        if (kind == RuntimeVerificationKind.AntiCheat)
        {
            if (!hybrid && cpuCount is <= 0 or > MaxSupportedLogicalProcessors)
            {
                return new RuntimeCheckRow("亲和性", expected, actual, RuntimeCheckOutcome.Unsupported);
            }

            var expectedMask = hybrid ? resolution.EfficiencyCoreMask : LastCoreMask(cpuCount);
            return new RuntimeCheckRow(
                "亲和性",
                expected,
                actual,
                mask == expectedMask ? RuntimeCheckOutcome.Applied : RuntimeCheckOutcome.NotApplied);
        }

        if (hybrid)
        {
            if ((mask & resolution.PerformanceCoreMask) == 0)
            {
                return new RuntimeCheckRow(
                    "亲和性", expected, actual, RuntimeCheckOutcome.Skipped);
            }

            return new RuntimeCheckRow(
                "亲和性",
                expected,
                actual,
                (mask & ~resolution.PerformanceCoreMask) == 0
                    ? RuntimeCheckOutcome.Applied
                    : RuntimeCheckOutcome.NotApplied);
        }

        if (mask == 1)
        {
            // 运行时优化对“仅绑定首核”的进程主动跳过（SYS-01 冻结例外），这里不能报成未生效。
            return new RuntimeCheckRow("亲和性", expected, actual, RuntimeCheckOutcome.Skipped);
        }

        return new RuntimeCheckRow(
            "亲和性",
            expected,
            actual,
            (mask & 1) == 0 ? RuntimeCheckOutcome.Applied : RuntimeCheckOutcome.NotApplied);
    }

    private static RuntimeCheckRow MemoryPriorityCheck(TargetExpectation expectation, ProcessRuntimeFacts facts)
    {
        if (!expectation.SchedulingHintsApply)
        {
            return new RuntimeCheckRow(
                "内存优先级",
                "未请求（调度提示关闭）",
                facts.MemoryPriority is { } offValue ? DescribeMemoryPriority(offValue) : "未请求",
                RuntimeCheckOutcome.NotRequested);
        }

        const string expected = "Normal（5）";
        if (facts.MemoryPriority is not { } value)
        {
            return new RuntimeCheckRow(
                "内存优先级", expected, $"无法读取（{facts.MemoryPriorityError ?? "未知原因"}）",
                RuntimeCheckOutcome.Unknown);
        }

        return new RuntimeCheckRow(
            "内存优先级",
            expected,
            DescribeMemoryPriority(value),
            value >= 5 ? RuntimeCheckOutcome.Applied : RuntimeCheckOutcome.NotApplied);
    }

    private static RuntimeCheckRow PowerThrottlingCheck(TargetExpectation expectation, ProcessRuntimeFacts facts)
    {
        if (!expectation.SchedulingHintsApply)
        {
            return new RuntimeCheckRow(
                "电源节流", "未请求（调度提示关闭）", "未请求", RuntimeCheckOutcome.NotRequested);
        }

        const string expected = "执行速度节流已显式关断";
        return facts.PowerThrottlingDisabled switch
        {
            true => new RuntimeCheckRow("电源节流", expected, "已显式关断", RuntimeCheckOutcome.Applied),
            false => new RuntimeCheckRow("电源节流", expected, "未关断（系统默认或仍启用）", RuntimeCheckOutcome.NotApplied),
            null => new RuntimeCheckRow(
                "电源节流", expected, $"无法读取（{facts.PowerThrottlingError ?? "未知原因"}）",
                RuntimeCheckOutcome.Unknown),
        };
    }

    private static RuntimeVerificationOutcome Summarize(IReadOnlyList<RuntimeCheckRow> checks)
    {
        if (checks.Any(check => check.Outcome == RuntimeCheckOutcome.NotApplied))
        {
            return RuntimeVerificationOutcome.NotApplied;
        }

        if (checks.Any(check => check.Outcome == RuntimeCheckOutcome.Unknown))
        {
            return RuntimeVerificationOutcome.ReadFailed;
        }

        if (checks.Any(check => check.Outcome == RuntimeCheckOutcome.Unsupported))
        {
            return RuntimeVerificationOutcome.Unsupported;
        }

        return checks.Any(check => check.Outcome == RuntimeCheckOutcome.Applied)
            ? RuntimeVerificationOutcome.Applied
            : RuntimeVerificationOutcome.Skipped;
    }

    private static string DescribeChecks(IReadOnlyList<RuntimeCheckRow> checks)
    {
        var parts = new List<string>();
        AddParts(RuntimeCheckOutcome.NotApplied, "未生效");
        AddParts(RuntimeCheckOutcome.Unknown, "无法读取");
        AddParts(RuntimeCheckOutcome.Skipped, "跳过");
        AddParts(RuntimeCheckOutcome.Unsupported, "不支持");
        return parts.Count == 0 ? "期望项均已生效" : string.Join("；", parts);

        void AddParts(RuntimeCheckOutcome outcome, string label)
        {
            var aspects = checks
                .Where(check => check.Outcome == outcome)
                .Select(check => check.Aspect)
                .ToList();
            if (aspects.Count > 0)
            {
                parts.Add($"{label}：{string.Join(" / ", aspects)}");
            }
        }
    }

    private static string DescribeMemoryPriority(uint value) => value switch
    {
        1 => "1（VeryLow）",
        2 => "2（Low）",
        3 => "3（Medium）",
        4 => "4（BelowNormal）",
        5 => "5（Normal）",
        _ => $"等级 {value}",
    };

    private static long LastCoreMask(int cpuCount) => 1L << (cpuCount - 1);

    private static ProcessPriorityClass PriorityClassOf(CpuPriority priority) => priority switch
    {
        CpuPriority.Idle => ProcessPriorityClass.Idle,
        CpuPriority.Normal => ProcessPriorityClass.Normal,
        CpuPriority.High => ProcessPriorityClass.High,
        CpuPriority.Realtime => ProcessPriorityClass.RealTime,
        CpuPriority.BelowNormal => ProcessPriorityClass.BelowNormal,
        CpuPriority.AboveNormal => ProcessPriorityClass.AboveNormal,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, null),
    };

    private static string PriorityExpectationText(CpuPriority priority) =>
        $"{PriorityNames.Cpu(priority)}（IFEO，进程创建时生效）";

    private sealed record TargetExpectation(
        ProcessPriorityClass PriorityClass,
        string PriorityText,
        AffinityPolicyResolution Affinity,
        bool SchedulingHintsApply);
}
