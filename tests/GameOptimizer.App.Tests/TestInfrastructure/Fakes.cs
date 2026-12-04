using System.Diagnostics;
using GameOptimizer.App;
using GameOptimizer.App.EventNotifications;
using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using GameOptimizer.Core.Updates;

namespace GameOptimizer.App.Tests.TestInfrastructure;

/// <summary>内存版设置存储：加载返回当前状态，保存记录最近写入（不落盘、不触碰真实文件）。
/// <see cref="FilePath"/> 是"机器级配置所在路径"的声明（设置导出 / 导入用例的备份与存在性判定用它），
/// 需要真实落盘的用例指向用例自建的临时目录。</summary>
internal sealed class FakeSettingsStore : IGameSettingsStore
{
    private readonly object _lock = new();

    public OptimizerSettings Current { get; set; } = new();

    public SettingsSource Source { get; set; } = SettingsSource.File;

    /// <summary>CFG-01：注入加载结局（Corrupt / Transient 模拟"文件存在但读不到"，门禁必须拒绝系统写入）。</summary>
    public SettingsLoadOutcome Outcome { get; set; } = SettingsLoadOutcome.Ok;

    public string? FallbackReason { get; set; }

    public List<string> Warnings { get; } = [];

    public int SaveCalls { get; private set; }

    /// <summary>机器级配置文件的所在路径；文件实际存不存在由用例决定（默认不存在，模拟首次运行）。</summary>
    public string FilePath { get; set; } = Path.Combine(Path.GetTempPath(), $"GameOptimizer.FakeStore.{Guid.NewGuid():N}", "games.json");

    /// <summary>注入保存失败（返回值为保存结果；返回失败时内存状态不变）。</summary>
    public Func<OptimizerSettings, SettingsSaveResult>? OnSave { get; set; }

    /// <summary>非 null 时 Load 在此门上等待（确定性保持忙碌状态）；等待有上限，避免测试死锁。</summary>
    public ManualResetEventSlim? LoadGate { get; set; }

    public SettingsLoadResult Load()
    {
        LoadGate?.Wait(TimeSpan.FromSeconds(10));
        lock (_lock)
        {
            return new SettingsLoadResult
            {
                Settings = Current,
                Source = Source,
                Outcome = Outcome,
                FallbackReason = FallbackReason,
                Warnings = [.. Warnings],
            };
        }
    }

    public SettingsSaveResult Save(OptimizerSettings settings)
    {
        SaveCalls++;
        if (OnSave is not null)
        {
            return OnSave(settings);
        }

        lock (_lock)
        {
            Current = settings;
        }

        return SettingsSaveResult.Ok;
    }

    /// <summary>
    /// SET-03：替身同样模拟"写前备份在写入单元内完成"——按 <see cref="FilePath"/> 复制现文件，
    /// 备份失败返回 <see cref="SettingsSaveResult.BackupFailed"/> 且不改内存状态（与真实存储同语义）。
    /// </summary>
    public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options)
    {
        if (string.IsNullOrEmpty(options.BackupReason) || !File.Exists(FilePath))
        {
            return Save(settings);
        }

        try
        {
            var backupPath = $"{FilePath}.{options.BackupReason}-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Copy(FilePath, backupPath, overwrite: true);
            // 与真实存储一致：写入阶段失败时备份可能已写成，路径照样返回。
            return Save(settings) with { BackupPath = backupPath };
        }
        catch (Exception ex)
        {
            SaveCalls++;
            return SettingsSaveResult.Fail($"备份 games.json 失败：{ex.Message}") with { BackupFailed = true };
        }
    }
}

/// <summary>
/// 内存版 WMI 订阅管理器（同时实现只读检查器）：一套订阅就是一条内存记录，
/// filter/consumer/binding 三要素齐全才算开启；可注入查询/创建/移除失败与确定性门。
/// </summary>
internal sealed class FakeWmiSubscriptionManager : IWmiSubscriptionManager, IWmiSubscriptionInspector
{
    private sealed record Subscription(bool FilterExists, bool ConsumerExists, bool BindingExists, string Query, string CommandLine);

    private readonly object _lock = new();
    private readonly Dictionary<(string Filter, string Consumer), Subscription> _subscriptions = [];

    public string? InspectError { get; set; }
    public string? CreateError { get; set; }

    /// <summary>CreateError 非 null 时一并回灌的结构化恢复结局（WMI-04）。</summary>
    public WmiSubscriptionRestoreOutcome CreateRestoreOutcome { get; set; } = WmiSubscriptionRestoreOutcome.NotAttempted;

    public WmiSubscriptionFailureReason? CreateReasonCode { get; set; }

    public string? RemoveError { get; set; }

    /// <summary>非 null 时 Create 在此门上等待（确定性保持忙碌 / 挂起一键步骤供取消）。</summary>
    public ManualResetEventSlim? CreateGate { get; set; }

    /// <summary>非 null 时 Remove 在此门上等待。</summary>
    public ManualResetEventSlim? RemoveGate { get; set; }

    public List<WmiSubscriptionRequest> CreateCalls { get; } = [];
    public List<(string FilterName, string ConsumerName)> RemoveCalls { get; } = [];

    public WmiSubscriptionState Inspect(string filterName, string consumerName)
    {
        if (InspectError is not null)
        {
            return WmiSubscriptionState.Failed(filterName, consumerName, InspectError);
        }

        lock (_lock)
        {
            if (!_subscriptions.TryGetValue((filterName, consumerName), out var stored))
            {
                return new WmiSubscriptionState { FilterName = filterName, ConsumerName = consumerName };
            }

            return new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                FilterExists = stored.FilterExists,
                ConsumerExists = stored.ConsumerExists,
                BindingExists = stored.BindingExists,
                FilterQuery = stored.Query,
                ConsumerCommandLine = stored.CommandLine,
            };
        }
    }

    public WmiOperationResult Create(WmiSubscriptionRequest request)
    {
        CreateCalls.Add(request);
        CreateGate?.Wait(TimeSpan.FromSeconds(10));
        if (CreateError is not null)
        {
            return WmiOperationResult.Fail(
                CreateError,
                CreateRestoreOutcome,
                CreateReasonCode ?? WmiSubscriptionFailureReason.Unknown);
        }

        lock (_lock)
        {
            _subscriptions[(request.FilterName, request.ConsumerName)] =
                new(true, true, true, request.Query, request.ConsumerCommandLineTemplate);
        }

        return WmiOperationResult.Ok;
    }

    public WmiOperationResult Remove(string filterName, string consumerName)
    {
        RemoveCalls.Add((filterName, consumerName));
        RemoveGate?.Wait(TimeSpan.FromSeconds(10));
        if (RemoveError is not null)
        {
            return WmiOperationResult.Fail(RemoveError);
        }

        lock (_lock)
        {
            _subscriptions.Remove((filterName, consumerName));
        }

        return WmiOperationResult.Ok;
    }

    /// <summary>直接布置一条订阅记录（测试布景用：完整或残缺均可，模拟既有系统状态）。</summary>
    public void Seed(WmiSubscriptionState state)
    {
        lock (_lock)
        {
            _subscriptions[(state.FilterName, state.ConsumerName)] =
                new(state.FilterExists, state.ConsumerExists, state.BindingExists, state.FilterQuery ?? string.Empty, state.ConsumerCommandLine ?? string.Empty);
        }
    }

    /// <summary>FEAT-05：预置任意形态的订阅现场（如 Partial：filter 在、consumer / binding 不在），
    /// 供修复计划与执行用例在不经过 Create / Remove 的前提下摆放初始状态。</summary>
    public void Seed(
        string filterName,
        string consumerName,
        bool filterExists,
        bool consumerExists,
        bool bindingExists,
        string query,
        string commandLine)
    {
        lock (_lock)
        {
            _subscriptions[(filterName, consumerName)] =
                new(filterExists, consumerExists, bindingExists, query, commandLine);
        }
    }
}

/// <summary>
/// 内存版 IFEO 优先级存储（IFEO-01 事实模型）：分别记录本工具写入值与外部写入值；
/// 查询返回现网事实（两值存在性 / 实际值 / 备份存在性），移除按所有权语义返回三态
/// （Removed / NotOwned / Error）。接管（对外部值写入）会把外部原值记入备份，移除时还原 ——
/// 与真实实现的快照-恢复语义一致。
/// </summary>
internal sealed class FakeProcessPriorityStore : IProcessPriorityStore
{
    private sealed record WrittenValue(CpuPriority Cpu, IoPriority Io);

    private readonly object _lock = new();
    private readonly Dictionary<string, WrittenValue> _written = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WrittenValue> _foreign = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WrittenValue> _backedUpForeign = new(StringComparer.OrdinalIgnoreCase);

    public string? SetError { get; set; }
    public string? RemoveError { get; set; }

    /// <summary>对这些进程的优先级写入失败（批量写入的部分失败分支）。</summary>
    public HashSet<string> FailingSetProcesses { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>对这些进程的只读查询抛异常（状态页 / 游戏页"查询失败"分支；由状态用例逐进程捕获）。</summary>
    public HashSet<string> QueryThrowingProcesses { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<(string Process, CpuPriority Cpu, IoPriority Io)> SetCalls { get; } = [];
    public List<string> RemoveCalls { get; } = [];

    /// <summary>播种外部写入的现网值（无本工具备份 → Foreign；IFEO-01 场景）。</summary>
    public void SeedForeign(string processName, CpuPriority cpu = CpuPriority.Normal, IoPriority io = IoPriority.Normal)
    {
        lock (_lock)
        {
            _foreign[processName] = new WrittenValue(cpu, io);
        }
    }

    public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io)
    {
        SetCalls.Add((processName, cpu, io));
        if (SetError is not null || FailingSetProcesses.Contains(processName))
        {
            return OperationResult.Fail(SetError ?? $"注入的写入失败：{processName}");
        }

        lock (_lock)
        {
            // 接管：外部原值进备份（真实实现由 PerfOptionsBackup 记录，移除时精确还原）。
            if (_foreign.Remove(processName, out var foreign))
            {
                _backedUpForeign[processName] = foreign;
            }

            _written[processName] = new WrittenValue(cpu, io);
        }

        return OperationResult.Ok;
    }

    public PriorityRemovalResult RemovePriority(string processName)
    {
        RemoveCalls.Add(processName);
        if (RemoveError is not null)
        {
            return PriorityRemovalResult.Fail(RemoveError);
        }

        lock (_lock)
        {
            if (!_written.Remove(processName))
            {
                return PriorityRemovalResult.NotOwned;
            }

            // 接管后移除：把备份的外部原值还原为现网外部值（回到 Foreign）。
            if (_backedUpForeign.Remove(processName, out var foreign))
            {
                _foreign[processName] = foreign;
            }

            return PriorityRemovalResult.Removed;
        }
    }

    public GamePriorityStatus GetPriorityState(string processName)
    {
        if (QueryThrowingProcesses.Contains(processName))
        {
            throw new InvalidOperationException($"注入的查询失败：{processName}");
        }

        lock (_lock)
        {
            // 现网值：最后一次写入（无论归属）就是现网值——本工具写入会清掉外部值，反之亦然。
            var live = _foreign.TryGetValue(processName, out var foreign) ? foreign
                : _written.TryGetValue(processName, out var written) ? written
                : null;
            return new GamePriorityStatus
            {
                Process = processName,
                CpuPresent = live is not null,
                IoPresent = live is not null,
                CpuValue = live is null ? null : (int)live.Cpu,
                IoValue = live is null ? null : (int)live.Io,
                OwnedBackup = _written.ContainsKey(processName),
            };
        }
    }

    public IReadOnlyList<string> GetBackedUpProcessNames()
    {
        lock (_lock)
        {
            return _written.Keys.ToList();
        }
    }

    public bool IsWritten(string processName)
    {
        lock (_lock)
        {
            return _written.ContainsKey(processName);
        }
    }
}

/// <summary>内存版 powercfg 适配器：维护方案表与活动方案（足以驱动真实 PowerPlanService 的创建 / 删除全流程）。</summary>
internal sealed class FakePowerPlanAdapter : IPowerPlanAdapter
{
    public sealed class Scheme(string guid, string name)
    {
        public string Guid { get; set; } = guid;
        public string Name { get; set; } = name;
    }

    private readonly object _lock = new();

    public List<Scheme> Schemes { get; } = [];

    public string? ActiveGuid { get; set; }

    public string? ListError { get; set; }
    public string? GetActiveError { get; set; }

    public List<string> ApplySettingsCalls { get; } = [];
    public List<string> SetActiveCalls { get; } = [];
    public List<string> DeleteCalls { get; } = [];
    public List<(string TemplateGuid, string? NewSchemeGuid)> DuplicateCalls { get; } = [];

    public PowerPlanListResult ListSchemes()
    {
        if (ListError is not null)
        {
            return PowerPlanListResult.Fail(ListError);
        }

        lock (_lock)
        {
            var schemes = Schemes
                .Select(s => new PowerPlanScheme(s.Guid, s.Name, string.Equals(s.Guid, ActiveGuid, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            return new PowerPlanListResult(true, schemes: schemes);
        }
    }

    public PowerPlanGuidResult GetActiveScheme()
    {
        if (GetActiveError is not null)
        {
            return new PowerPlanGuidResult(false, 1, Error: GetActiveError);
        }

        // 与真实适配器同口径：解析不出 GUID 就是失败，不能返回"成功但没有 GUID"。
        return ActiveGuid is null
            ? new PowerPlanGuidResult(false, 1, Error: "无法从 /getactivescheme 输出解析方案 GUID")
            : new PowerPlanGuidResult(true, Guid: ActiveGuid);
    }

    public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null)
    {
        DuplicateCalls.Add((templateGuid, newSchemeGuid));
        var guid = newSchemeGuid ?? Guid.NewGuid().ToString();
        lock (_lock)
        {
            if (Find(guid) is not null)
            {
                return new PowerPlanGuidResult(false, 1, Error: $"方案 {guid} 已存在");
            }

            Schemes.Add(new Scheme(guid, templateGuid));
        }

        return new PowerPlanGuidResult(true, Guid: guid);
    }

    public PowerPlanStepResult RenameScheme(string schemeGuid, string name)
    {
        lock (_lock)
        {
            var scheme = Find(schemeGuid);
            if (scheme is null)
            {
                return PowerPlanStepResult.Fail("rename", 1, $"方案 {schemeGuid} 不存在");
            }

            scheme.Name = name;
        }

        return PowerPlanStepResult.Ok;
    }

    public PowerPlanStepResult SetActiveScheme(string schemeGuid)
    {
        lock (_lock)
        {
            var scheme = Find(schemeGuid);
            if (scheme is null)
            {
                return PowerPlanStepResult.Fail("setactive", 1, $"方案 {schemeGuid} 不存在");
            }

            ActiveGuid = scheme.Guid;
            SetActiveCalls.Add(scheme.Guid);
        }

        return PowerPlanStepResult.Ok;
    }

    public PowerPlanStepResult DeleteScheme(string schemeGuid)
    {
        lock (_lock)
        {
            var scheme = Find(schemeGuid);
            if (scheme is null)
            {
                return PowerPlanStepResult.Fail("delete", 1, $"方案 {schemeGuid} 不存在");
            }

            Schemes.Remove(scheme);
            if (string.Equals(ActiveGuid, scheme.Guid, StringComparison.OrdinalIgnoreCase))
            {
                ActiveGuid = null;
            }

            DeleteCalls.Add(scheme.Guid);
        }

        return PowerPlanStepResult.Ok;
    }

    public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid)
    {
        lock (_lock)
        {
            if (Find(schemeGuid) is null)
            {
                return new PowerPlanSettingsApplyResult(false, [$"方案 {schemeGuid} 不存在"]);
            }
        }

        ApplySettingsCalls.Add(schemeGuid);
        return PowerPlanSettingsApplyResult.Ok;
    }

    private Scheme? Find(string guid) =>
        Schemes.FirstOrDefault(s => string.Equals(s.Guid, guid, StringComparison.OrdinalIgnoreCase));
}

/// <summary>读取 <see cref="FakePowerPlanAdapter"/> 方案表的状态检查器（与适配器同源，状态天然一致）。</summary>
internal sealed class FakePowerPlanInspector(FakePowerPlanAdapter adapter) : IPowerPlanInspector
{
    /// <summary>注入查询失败（电源计划分节的 Error 分支）。</summary>
    public string? InspectError { get; set; }

    public PowerPlanStatus GetStatus()
    {
        if (InspectError is not null)
        {
            return PowerPlanStatus.Failed(InspectError);
        }

        // 与 PowerPlanInspector 同口径（PWR-01）：按固定 GUID 认领，名称只用于说明。
        var list = adapter.ListSchemes();
        var scheme = list.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);
        return scheme is null
            ? new PowerPlanStatus { Exists = false, ForeignSameNameGuid = list.FindByName(KnownIdentifiers.PowerPlanName)?.Guid }
            : new PowerPlanStatus { Exists = true, Guid = scheme.Guid, Name = scheme.Name, IsActive = scheme.IsActive };
    }
}

/// <summary>内存版电源计划状态存储（记录"激活游戏计划前的原活动方案"）。</summary>
internal sealed class FakePowerPlanStateStore : IPowerPlanStateStore
{
    public string? PreviousActiveSchemeGuid { get; private set; }
    public int SaveCalls { get; private set; }
    public int ClearCalls { get; private set; }

    public string? GetPreviousActiveSchemeGuid() => PreviousActiveSchemeGuid;

    public void SavePreviousActiveSchemeGuid(string guid)
    {
        SaveCalls++;
        PreviousActiveSchemeGuid = guid;
    }

    public void ClearPreviousActiveSchemeGuid()
    {
        ClearCalls++;
        PreviousActiveSchemeGuid = null;
    }
}

/// <summary>内存版进程控制器：固定进程表 + 可注入失败（即时优化用例全流程可跑）。</summary>
internal sealed class FakeProcessController : IProcessController
{
    public sealed class FakeProcess(int id, string name)
    {
        public int Id { get; } = id;
        public string Name { get; } = name;
        public ProcessPriorityClass Priority { get; set; } = ProcessPriorityClass.Normal;
        public long AffinityMask { get; set; } = 0xFF;
    }

    private readonly object _lock = new();

    public List<FakeProcess> Processes { get; } = [];

    /// <summary>对这些进程 ID 的优先级 / 亲和性读写抛异常（逐进程失败分支）。</summary>
    public HashSet<int> FailingProcessIds { get; } = [];

    /// <summary>非空时进程枚举按该异常失败（进程枚举失败分支，ERR-01）。</summary>
    public Exception? OnFindFailure { get; set; }

    /// <summary>枚举调用次数（FEAT-36：配置门禁拒绝时不得枚举进程）。</summary>
    public int FindCalls { get; private set; }

    public IReadOnlyList<RunningProcess> FindByName(string processName)
    {
        FindCalls++;
        lock (_lock)
        {
            if (OnFindFailure is { } failure)
            {
                throw failure;
            }

            return Processes
                .Where(p => string.Equals(p.Name, processName, StringComparison.OrdinalIgnoreCase))
                .Select(p => new RunningProcess(p.Id, p.Name))
                .ToList();
        }
    }

    public void SetPriority(int processId, ProcessPriorityClass priority)
    {
        lock (_lock)
        {
            var process = Require(processId);
            if (FailingProcessIds.Contains(processId))
            {
                throw new InvalidOperationException("注入的进程操作失败");
            }

            process.Priority = priority;
        }
    }

    public long GetAffinityMask(int processId)
    {
        lock (_lock)
        {
            var process = Require(processId);
            if (FailingProcessIds.Contains(processId))
            {
                throw new InvalidOperationException("注入的进程操作失败");
            }

            return process.AffinityMask;
        }
    }

    public void SetAffinityMask(int processId, long mask)
    {
        lock (_lock)
        {
            var process = Require(processId);
            if (FailingProcessIds.Contains(processId))
            {
                throw new InvalidOperationException("注入的进程操作失败");
            }

            process.AffinityMask = mask;
        }
    }

    private FakeProcess Require(int processId) =>
        Processes.FirstOrDefault(p => p.Id == processId)
        ?? throw new InvalidOperationException($"进程不存在：{processId}");
}

/// <summary>FEAT-36：运行中进程只读事实假件（默认返回“未配置事实”的字段级失败，用例可逐 PID 注入）。</summary>
internal sealed class FakeRunningProcessInspector : IRunningProcessInspector
{
    public Dictionary<int, ProcessRuntimeFacts> Facts { get; } = [];

    public int Calls { get; private set; }

    public Func<int, ProcessRuntimeFacts>? OnInspect { get; set; }

    public ProcessRuntimeFacts Inspect(int processId)
    {
        Calls++;
        if (OnInspect is { } inspect)
        {
            return inspect(processId);
        }

        return Facts.TryGetValue(processId, out var facts)
            ? facts
            : new ProcessRuntimeFacts(
                processId, null, "测试未提供进程事实", null, "测试未提供进程事实",
                null, "测试未提供进程事实", null, "测试未提供进程事实");
    }
}

/// <summary>内存版系统信息（即时优化的处理器数检查）。</summary>
internal sealed class FakeSystemInformation : ISystemInformation
{
    /// <summary>模拟的逻辑处理器总数；默认 8（受支持范围）。</summary>
    public int LogicalProcessorCount { get; set; } = 8;

    public int GetLogicalProcessorCount() => LogicalProcessorCount;
}

/// <summary>
/// 内存版供电 / 拓扑探针（PWR-04）：默认笔记本交流供电、非混合 8 核 16 线程，
/// 可整体替换或注入查询实现（含抛异常以验证分节隔离）。不触碰任何系统 API。
/// </summary>
internal sealed class FakeSystemHardwareInspector : ISystemHardwareInspector
{
    public PowerSupplyStatus PowerSupply { get; set; } = new()
    {
        State = PowerSupplyState.Ac,
        HasBattery = true,
        BatteryPercent = 80,
    };

    public ProcessorTopology Topology { get; set; } = new()
    {
        LogicalProcessorCount = 16,
        PhysicalCoreCount = 8,
        EfficiencyClasses = [0],
        PerformanceCoreCount = 8,
        ProcessorGroupCount = 1,
        MaxProcessorsPerGroup = 64,
        CurrentProcessAffinityMask = 0xFFFF,
        CurrentAffinityKnown = true,
    };

    public Func<PowerSupplyStatus>? OnPowerSupply { get; set; }

    public Func<ProcessorTopology>? OnTopology { get; set; }

    public PowerSupplyStatus GetPowerSupply() => OnPowerSupply?.Invoke() ?? PowerSupply;

    public ProcessorTopology GetProcessorTopology() => OnTopology?.Invoke() ?? Topology;
}

/// <summary>
/// 内存版英雄联盟路径探测：结果由测试注入，注册表 / 磁盘枚举完全不发生；
/// 可注入确定性门（保持忙碌状态）与探测异常（验证独占样板的异常折算）。</summary>
internal sealed class FakeLoLPathProber : ILoLPathProber
{
    /// <summary>手动路径探测的返回值（null = 该目录下找不到 Cross 文件夹）。</summary>
    public string? ManualRoot { get; set; }

    /// <summary>多源自动探测的返回值（null = 未找到安装路径）。</summary>
    public string? AutoRoot { get; set; }

    /// <summary>最近一次收到的候选路径（验证界面侧的裁剪与传参）。</summary>
    public string? LastCandidatePath { get; private set; }

    public int Calls { get; private set; }

    /// <summary>非 null 时在门上等待；等待有上限，避免测试死锁。</summary>
    public ManualResetEventSlim? Gate { get; set; }

    /// <summary>非 null 时抛出（模拟探测异常）。</summary>
    public Exception? Throwing { get; set; }

    public string? ResolveCrossFolderRoot(string? candidatePath) => Probe(candidatePath);

    public string? FindInstallPathWithCross() => Probe(candidatePath: null);

    private string? Probe(string? candidatePath)
    {
        LastCandidatePath = candidatePath;
        Calls++;
        Gate?.Wait(TimeSpan.FromSeconds(10));
        if (Throwing is not null)
        {
            throw Throwing;
        }

        return candidatePath is null ? AutoRoot : ManualRoot;
    }
}

/// <summary>内存版运行进程扫描：只返回注入的进程名，不枚举真实进程。</summary>
internal sealed class FakeRunningProcessScanner : IRunningProcessScanner
{
    public List<string> Running { get; } = [];

    public IReadOnlyList<string> FindRunning(IEnumerable<string> processNames) =>
        processNames.Where(name => Running.Contains(name, StringComparer.OrdinalIgnoreCase)).Distinct().ToList();
}

/// <summary>内存版本机游戏扫描（FEAT-16）：只返回注入的候选，不做真实注册表 / 目录枚举。</summary>
internal sealed class FakeGameInstallationScanner : IGameInstallationScanner
{
    public List<GameInstallCandidate> Found { get; } = [];

    public int Calls { get; private set; }

    public List<string> SourceErrors { get; } = [];

    // SCAN-02：接口带取消与进度参数（假件零取消、零进度，语义与无参调用一致）。
    public GameScanResult Scan(CancellationToken cancellationToken = default, IProgress<GameScanProgress>? progress = null)
    {
        Calls++;
        return new GameScanResult([.. Found], SourceErrors);
    }
}

/// <summary>内存版机器级数据目录：默认指向一次性的临时目录（不触碰 %ProgramData%），路径可按用例覆写。</summary>
internal sealed class FakeGameDataLocations : IGameDataLocations
{
    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), $"GameOptimizer.LogVmTests.{Guid.NewGuid():N}");

    public string GamesJsonPath { get; set; }

    public string ProfilesJsonPath { get; set; }

    public string LogsDirectory { get; set; }

    public string GuiLogPath { get; set; }

    public string WorkerLogPath { get; set; }

    public string OptimizationEventsPath { get; set; }

    public FakeGameDataLocations()
    {
        LogsDirectory = Path.Combine(DataDirectory, "logs");
        GamesJsonPath = Path.Combine(DataDirectory, "games.json");
        ProfilesJsonPath = Path.Combine(DataDirectory, "profiles.json");
        GuiLogPath = Path.Combine(LogsDirectory, "gui.log");
        WorkerLogPath = Path.Combine(LogsDirectory, "worker.log");
        OptimizationEventsPath = Path.Combine(LogsDirectory, "optimize-events.jsonl");
    }
}

/// <summary>
/// 内存版优化事件记录（FEAT-01）：结果与读取次数可回溯，读取可设门闩或注入失败。
/// <see cref="AppendCalls"/> 存在是为了能断言"面板从不写"这条边界。
/// </summary>
internal sealed class FakeOptimizationEventLog : IOptimizationEventLog
{
    public string? AppendError { get; set; }
    public List<OptimizationEvent> Events { get; } = [];

    public int ReadCalls { get; private set; }

    public int AppendCalls { get; private set; }

    /// <summary>FEAT-32：记录追加的行（状态页 / 启动维护自愈事件断言用；与读取用的 Events 分开）。</summary>
    public List<OptimizationEvent> Appended { get; } = [];

    /// <summary>最近一次读取收到的条数上限（锁定面板的取数边界）。</summary>
    public int? LastReadMaxCount { get; private set; }

    /// <summary>非 null 时读取在此门上等待（确定性保持忙碌状态）；等待有上限，避免测试死锁。</summary>
    public ManualResetEventSlim? ReadGate { get; set; }

    /// <summary>非 null 时读取抛出该异常（模拟记录文件不可读）。</summary>
    public Exception? FailWith { get; set; }

    public OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events)
    {
        AppendCalls++;
        Appended.AddRange(events);
        return AppendError is null ? OptimizationEventAppendResult.Ok : new(false, AppendError);
    }

    public IReadOnlyList<OptimizationEvent> ReadRecent(int maxCount)
    {
        ReadCalls++;
        LastReadMaxCount = maxCount;
        ReadGate?.Wait(TimeSpan.FromSeconds(10));
        if (FailWith is not null)
        {
            throw FailWith;
        }

        return [.. Events];
    }
}

/// <summary>FEAT-38：恢复中心证据适配器替身，可注入 staging / 悬空 binding / 查询失败。</summary>
internal sealed class FakeWmiRecoveryInspector : IWmiRecoveryInspector
{
    public WmiRecoveryEvidence Evidence { get; set; } = new(true, [], []);

    public int Calls { get; private set; }

    public WmiRecoveryEvidence Inspect()
    {
        Calls++;
        return Evidence;
    }
}

/// <summary>健康中心 ACL 修复端口的内存假件（FEAT-05）：返回预设结果并计数，不触碰真实 DACL。</summary>
internal sealed class FakeDataDirectoryAclRepairer : IDataDirectoryAclRepairer
{
    /// <summary>默认返回"已达标、零写入"的修复结果（与硬化的检查器默认现场一致）。</summary>
    public DataDirectoryRepairResult Result { get; set; } = new(
        true, false, false, false, [], [], new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        }, null);

    public int Calls { get; private set; }

    public IGameDataLocations? LastLocations { get; private set; }

    public DataDirectoryRepairResult Repair(IGameDataLocations locations)
    {
        Calls++;
        LastLocations = locations;
        return Result;
    }
}

/// <summary>
/// 内存版数据目录 ACL 检查器（FEAT-04）：返回注入的状态并回溯调用，
/// 使诊断报告的 ACL 分节可确定性驱动（真实实现读 DACL，不进默认测试组）。
/// </summary>
internal sealed class FakeDataDirectoryAclInspector : IDataDirectoryAclInspector
{
    /// <summary>默认返回与安装器 icacls 同基线的"已加固"现场。</summary>
    public DataDirectoryAclStatus Status { get; set; } = new()
    {
        DirectoryExists = true,
        InheritanceDisabled = true,
        SystemFullControl = true,
        AdministratorsFullControl = true,
        UsersReadOnly = true,
    };

    public int Calls { get; private set; }

    public string? LastDirectory { get; private set; }

    /// <summary>ACL-01：检查器现在同时需要数据目录与关键配置文件路径（均取自同一处路径解析）。</summary>
    public string? LastGamesJsonPath { get; private set; }

    public DataDirectoryAclStatus Inspect(IGameDataLocations locations)
    {
        Calls++;
        LastDirectory = locations.DataDirectory;
        LastGamesJsonPath = locations.GamesJsonPath;
        return Status;
    }
}

/// <summary>
/// 诊断服务替身（FEAT-04）：返回注入的报告并计数 —— 用于锁定"脱敏只重画不重读"与
/// "忙碌门控"这类只关心调用次数的用例；需要真实分节折算的用例走布景里的真实
/// <see cref="DiagnosticsService"/>。
/// </summary>
internal sealed class FakeDiagnosticsService : IDiagnosticsService
{
    public DiagnosticsReport Result { get; set; } = DiagnosticsReportFixtures.HealthyReport();

    public int Calls { get; private set; }

    public DiagnosticsReport GetReport()
    {
        Calls++;
        return Result;
    }
}

/// <summary>系统体检探针假件（FEAT-29）：事实可整体注入；默认"未设置"，逐项矩阵由专用测试构造。</summary>
internal sealed class FakeSystemHealthProbe : ISystemHealthProbe
{
    public SystemHealthProbeFacts Facts { get; set; } = new();

    public int Calls { get; private set; }

    /// <summary>置位后 ReadFacts 抛出异常（整体失败折算用）。</summary>
    public bool Throw { get; set; }

    /// <summary>可注入的读取钩子（忙碌门控用例用 TaskCompletionSource 阻塞读取）。</summary>
    public Action OnRead { get; set; } = static () => { };

    public SystemHealthProbeFacts ReadFacts()
    {
        Calls++;
        OnRead();
        if (Throw)
        {
            throw new InvalidOperationException("体检探针不可用");
        }

        return Facts;
    }
}

/// <summary>诊断报告测试现场（FEAT-04）：各分节可逐项覆盖的可调构造，App 呈现测试与 Worker 假接缝共用同一形状。</summary>
internal static class DiagnosticsReportFixtures
{
    public const string TesterName = "tester";
    public const string TesterDataDirectory = @"C:\ProgramData\GameOptimizer";

    public static DiagnosticsReport HealthyReport(
        string version = "1.0.0",
        int logicalProcessors = 8,
        string? workerPath = AppTestHarness.WorkerExePath,
        bool workerExists = false) => Report(
            version: version,
            system: DiagnosticsSection<SystemCapabilities>.Ok(new SystemCapabilities(logicalProcessors)),
            worker: DiagnosticsSection<WorkerDiagnostics>.Ok(new WorkerDiagnostics(workerPath, Exists: workerExists)));

    /// <summary>构造报告；未指定的分节取健康默认值，分节参数可整体注入（含失败分节）。</summary>
    public static DiagnosticsReport Report(
        string version = "1.0.0",
        string? userName = TesterName,
        bool isElevated = true,
        string? dataDirectory = TesterDataDirectory,
        DiagnosticsSection<SystemCapabilities>? system = null,
        DiagnosticsSection<PowerSupplyStatus>? powerSupply = null,
        DiagnosticsSection<ProcessorTopology>? processorTopology = null,
        WmiSubscriptionState? antiCheatWmi = null,
        WmiSubscriptionState? gameAffinityWmi = null,
        WmiSubscriptionState? gameExitWmi = null,
        WmiSubscriptionState? gameLaunchWmi = null,
        PowerPlanStatus? powerPlan = null,
        DiagnosticsSection<IReadOnlyList<string>>? ifeoBackups = null,
        DiagnosticsSection<IfeoOwnershipDiagnostics>? ifeoOwnership = null,
        DiagnosticsSection<WorkerDiagnostics>? worker = null,
        DataDirectoryAclStatus? acl = null,
        DiagnosticsSection<SettingsDiagnostics>? settings = null,
        DiagnosticsSection<SystemHealthReport>? systemHealth = null) => new()
    {
        Version = version,
        GeneratedAt = DateTimeOffset.Now,
        UserName = userName ?? string.Empty,
        IsElevated = isElevated,
        DataDirectory = dataDirectory ?? string.Empty,
        System = system ?? DiagnosticsSection<SystemCapabilities>.Ok(new SystemCapabilities(8)),
        PowerSupply = powerSupply ?? DiagnosticsSection<PowerSupplyStatus>.Ok(new PowerSupplyStatus
        {
            State = PowerSupplyState.Ac,
            HasBattery = true,
            BatteryPercent = 80,
        }),
        ProcessorTopology = processorTopology ?? DiagnosticsSection<ProcessorTopology>.Ok(new ProcessorTopology
        {
            LogicalProcessorCount = 16,
            PhysicalCoreCount = 8,
            EfficiencyClasses = [0],
            PerformanceCoreCount = 8,
            ProcessorGroupCount = 1,
            MaxProcessorsPerGroup = 64,
            CurrentProcessAffinityMask = 0xFFFF,
            CurrentAffinityKnown = true,
        }),
        AntiCheatWmi = antiCheatWmi ?? CompleteState(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
        GameAffinityWmi = gameAffinityWmi ?? CompleteState(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
        GameExitWmi = gameExitWmi ?? CompleteState(KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName),
        GameLaunchWmi = gameLaunchWmi ?? CompleteState(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName),
        PowerPlan = powerPlan ?? new PowerPlanStatus { Exists = true, Guid = KnownIdentifiers.GamePowerPlanGuid, IsActive = true },
        IfeoBackups = ifeoBackups ?? DiagnosticsSection<IReadOnlyList<string>>.Ok(["game1.exe", "game2.exe"]),
        IfeoOwnership = ifeoOwnership ?? DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = true }),
        Worker = worker ?? DiagnosticsSection<WorkerDiagnostics>.Ok(
            new WorkerDiagnostics(AppTestHarness.WorkerExePath, Exists: false)),
        DataDirectoryAcl = acl ?? new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        },
        Settings = settings ?? DiagnosticsSection<SettingsDiagnostics>.Ok(
            new SettingsDiagnostics(SettingsSource.File, null, [], 2, 1)),
        // FEAT-29：系统体检分节默认为空报告（呈现测试不消费它；体检矩阵由专用测试注入）。
        SystemHealth = systemHealth ?? DiagnosticsSection<SystemHealthReport>.Ok(new SystemHealthReport([])),
    };

    private static WmiSubscriptionState CompleteState(string filterName, string consumerName) => new()
    {
        FilterName = filterName,
        ConsumerName = consumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
    };
}

/// <summary>
/// 发布源替身（FEAT-10）：返回注入的结构化结果并计数；<see cref="Block"/> 为 true 时等待
/// <see cref="Release"/> 或取消令牌，用来验证在途门控与主动取消。
/// </summary>
internal sealed class FakeReleaseFeed : IReleaseFeed
{
    private readonly TaskCompletionSource _gate =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ReleaseFeedResult Response { get; set; } =
        ReleaseFeedResult.Failed(ReleaseFeedFailure.NetworkFailure, "未设置");

    public bool Block { get; set; }

    public int Calls { get; private set; }

    public ManualResetEventSlim Entered { get; } = new(false);

    public void Release() => _gate.TrySetResult();

    public async Task<ReleaseFeedResult> QueryLatestReleaseAsync(CancellationToken cancellationToken)
    {
        Calls++;
        if (!Block)
        {
            return Response;
        }

        Entered.Set();
        try
        {
            await _gate.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return ReleaseFeedResult.Failed(ReleaseFeedFailure.Canceled, "检查已取消");
        }

        return Response;
    }
}

internal sealed class FakeExternalLinkLauncher : IExternalLinkLauncher
{
    public List<string> LaunchedUrls { get; } = [];

    public Exception? ExceptionToThrow { get; set; }

    public void Launch(string url)
    {
        LaunchedUrls.Add(url);
        if (ExceptionToThrow is not null)
        {
            throw ExceptionToThrow;
        }
    }
}

/// <summary>启动检查偏好替身（FEAT-10）：默认关；可注入保存失败以验证开关回退与说明文案。</summary>
internal sealed class FakeUpdateCheckPreferences : IUpdateCheckPreferences
{
    public bool CheckOnStartup { get; set; }

    public bool ThrowOnSave { get; set; }

    public int SaveCalls { get; private set; }

    /// <summary>UI-05 判别接缝：保存执行时回调（捕获执行线程，断言不在调用线程上）。</summary>
    public Action<bool>? OnSave { get; set; }

    public bool GetCheckOnStartup() => CheckOnStartup;

    public void SaveCheckOnStartup(bool enabled)
    {
        // 钩子先于计数：以 SaveCalls 观察写入完成时，OnSave 捕获的执行线程必然已就绪（UI-05 判别）。
        OnSave?.Invoke(enabled);
        SaveCalls++;
        if (ThrowOnSave)
        {
            throw new UnauthorizedAccessException("对注册表项 GameOptimizer 的访问被拒绝");
        }

        CheckOnStartup = enabled;
    }
}

/// <summary>亲和性策略偏好替身（FEAT-15）：默认现行规则；可注入保存失败以验证下拉回退与说明文案。</summary>
internal sealed class FakeAffinityPolicyPreferences : IAffinityPolicyPreferences
{
    public AffinityPolicy Policy { get; set; }

    public bool ThrowOnSave { get; set; }

    public int SaveCalls { get; private set; }

    public List<AffinityPolicy> Saved { get; } = [];

    public AffinityPolicy GetPolicy() => Policy;

    public void SavePolicy(AffinityPolicy policy)
    {
        SaveCalls++;
        if (ThrowOnSave)
        {
            throw new UnauthorizedAccessException("对注册表项 GameOptimizer 的访问被拒绝");
        }

        Policy = policy;
        Saved.Add(policy);
    }
}

/// <summary>内存版 Foreign 订阅处置策略偏好（FEAT-21）：开关回填 / 保存与失败注入，与 FEAT-15 假件同形态。</summary>
/// <summary>
/// FEAT-31：进程调度提示偏好的内存假件（默认双关）。记录保存调用与保存值；ThrowOnSave 注入
/// 管理员权限失败，供"保存失败回退开关并如实提示"的回归用例。
/// </summary>
internal sealed class FakeProcessSchedulingPolicyPreferences : IProcessSchedulingPolicyPreferences
{
    public bool Enabled { get; set; }

    public bool ApplyToAntiCheat { get; set; }

    public bool ThrowOnSave { get; set; }

    public int SaveCalls { get; private set; }

    public List<ProcessSchedulingPolicy> Saved { get; } = [];

    public ProcessSchedulingPolicy GetPolicy() => new(Enabled, ApplyToAntiCheat);

    public void SavePolicy(ProcessSchedulingPolicy policy)
    {
        SaveCalls++;
        if (ThrowOnSave)
        {
            throw new UnauthorizedAccessException("对注册表项 GameOptimizer 的访问被拒绝");
        }

        Saved.Add(policy);
        Enabled = policy.Enabled;
        ApplyToAntiCheat = policy.ApplyToAntiCheat;
    }
}

/// <summary>
/// FEAT-32：IFEO 漂移自愈偏好的内存假件（默认关）。记录保存调用；ThrowOnSave 注入
/// 管理员权限失败，供"保存失败回退开关并如实提示"的回归用例（与 FEAT-31 假件同形态）。
/// </summary>
internal sealed class FakeIfeoDriftRepairPreferences : IIfeoDriftRepairPreferences
{
    public bool Enabled { get; set; }

    public bool ThrowOnSave { get; set; }

    public int SaveCalls { get; private set; }

    public List<bool> Saved { get; } = [];

    public bool GetEnabled() => Enabled;

    public void Save(bool enabled)
    {
        SaveCalls++;
        if (ThrowOnSave)
        {
            throw new UnauthorizedAccessException("对注册表项 GameOptimizer 的访问被拒绝");
        }

        Saved.Add(enabled);
        Enabled = enabled;
    }
}

internal sealed class FakeWmiForeignSubscriptionPreferences : IWmiForeignSubscriptionPreferences
{
    public bool ReportForeignOnly { get; set; }

    public bool ThrowOnSave { get; set; }

    public int SaveCalls { get; private set; }

    public List<bool> Saved { get; } = [];

    public bool GetReportForeignOnly() => ReportForeignOnly;

    public void SaveReportForeignOnly(bool reportForeignOnly)
    {
        SaveCalls++;
        if (ThrowOnSave)
        {
            throw new UnauthorizedAccessException("对注册表项 GameOptimizer 的访问被拒绝");
        }

        ReportForeignOnly = reportForeignOnly;
        Saved.Add(reportForeignOnly);
    }
}

/// <summary>内存版健康提醒关闭标记（FEAT-24）：关闭记录 / 保存与失败注入，与 FEAT-21 假件同形态。</summary>
internal sealed class FakeHealthReminderPreferences : IHealthReminderPreferences
{
    public bool Dismissed { get; set; }

    public string DismissedSubjects { get; set; } = string.Empty;

    public bool ThrowOnSave { get; set; }

    public int SaveCalls { get; private set; }

    public List<(bool Dismissed, string Subjects)> Saved { get; } = [];

    public bool GetDismissed() => Dismissed;

    public string GetDismissedSubjects() => DismissedSubjects;

    public void SaveDismissal(bool dismissed, string dismissedSubjects)
    {
        SaveCalls++;
        if (ThrowOnSave)
        {
            throw new UnauthorizedAccessException("对注册表项 GameOptimizer 的访问被拒绝");
        }

        Dismissed = dismissed;
        DismissedSubjects = dismissedSubjects;
        Saved.Add((dismissed, dismissedSubjects));
    }
}

/// <summary>内存版心跳偏好（FEAT-37）：默认开、阈值 7 天；保存记录与失败注入，与 FEAT-24 假件同形态。</summary>
internal sealed class FakeHeartbeatPreferences : IHeartbeatPreferences
{
    public bool Enabled { get; set; } = true;

    public int StaleAfterDays { get; set; } = IHeartbeatPreferences.DefaultStaleAfterDays;

    public bool ThrowOnSave { get; set; }

    public int SaveCalls { get; private set; }

    public List<bool> Saved { get; } = [];

    public bool GetEnabled() => Enabled;

    public int GetStaleAfterDays() => StaleAfterDays;

    public void SaveEnabled(bool enabled)
    {
        SaveCalls++;
        if (ThrowOnSave)
        {
            throw new UnauthorizedAccessException("对注册表项 GameOptimizer 的访问被拒绝");
        }

        Enabled = enabled;
        Saved.Add(enabled);
    }
}

/// <summary>内存版新会话通知偏好（FEAT-25）：默认关，保存记录最近写入、可注入失败。</summary>
internal sealed class FakeEventNotificationPreferences : IEventNotificationPreferences
{
    public bool Enabled { get; set; }

    public bool ThrowOnSave { get; set; }

    public int SaveCalls { get; private set; }

    public List<bool> Saved { get; } = [];

    public bool GetEnabled() => Enabled;

    public void Save(bool enabled)
    {
        SaveCalls++;
        if (ThrowOnSave)
        {
            throw new UnauthorizedAccessException("对注册表项 GameOptimizer 的访问被拒绝");
        }

        Enabled = enabled;
        Saved.Add(enabled);
    }
}

/// <summary>内存版新会话通知监视器（FEAT-25）：记录启停调用与调用顺序，可注入 Start 失败；
/// 测试可用 <see cref="RaiseNewSessions"/> 模拟检测回调。</summary>
internal sealed class FakeEventNotificationWatcher : IEventNotificationWatcher
{
    public bool Running { get; private set; }

    public bool IsRunning => Running;

    public bool ThrowOnStart { get; set; }

    public int StartCalls { get; private set; }

    public int StopCalls { get; private set; }

    public event EventHandler<IReadOnlyList<OptimizationEventSession>>? NewSessionsDetected;

    public void Start()
    {
        StartCalls++;
        if (ThrowOnStart)
        {
            throw new IOException("监视目录不可用");
        }

        Running = true;
    }

    public void Stop()
    {
        StopCalls++;
        Running = false;
    }

    public void RaiseNewSessions(IReadOnlyList<OptimizationEventSession> sessions) =>
        NewSessionsDetected?.Invoke(this, sessions);
}

/// <summary>
/// 内存版场景配置档存储（FEAT-11）：目录整体读写、结局可控（模拟损坏 / 读取失败）、保存可注入失败。
/// 不落盘：切换用例的"写前备份 games.json"由 <see cref="FakeSettingsStore.FilePath"/> 指向的临时文件决定。
/// </summary>
internal sealed class FakeScenarioProfileStore : IScenarioProfileStore
{
    public ScenarioProfileCatalog Catalog { get; set; } = ScenarioProfileCatalog.Empty;

    public SettingsLoadOutcome Outcome { get; set; } = SettingsLoadOutcome.Ok;

    public string? FallbackReason { get; set; }

    /// <summary>注入保存失败（非 null 时返回该错误，目录不变）。</summary>
    public string? SaveError { get; set; }

    public int SaveCalls { get; private set; }

    public ScenarioProfileLoadResult Load() => new()
    {
        Catalog = Outcome.CanApplyToSystem() ? Catalog : ScenarioProfileCatalog.Empty,
        Outcome = Outcome,
        FallbackReason = FallbackReason,
    };

    public ScenarioProfileSaveResult Save(ScenarioProfileCatalog catalog)
    {
        SaveCalls++;
        if (SaveError is not null)
        {
            return ScenarioProfileSaveResult.Fail(SaveError);
        }

        Catalog = catalog;
        return ScenarioProfileSaveResult.Ok;
    }
}

/// <summary>部署体检首次提示偏好假件（FEAT-33）：内存记录"不再提示"与保存调用。</summary>
internal sealed class FakeDeploymentWizardPreferences : IDeploymentWizardPreferences
{
    public bool Dismissed { get; set; }

    public bool ThrowOnSave { get; set; }

    public int SaveCalls { get; private set; }

    public bool GetPromptDismissed() => Dismissed;

    public void SavePromptDismissed()
    {
        SaveCalls++;
        if (ThrowOnSave)
        {
            throw new UnauthorizedAccessException("对注册表项 GameOptimizer 的访问被拒绝");
        }

        Dismissed = true;
    }
}

/// <summary>Worker 试运行假件（FEAT-33 演练）：可编程结局与调用记录，不启动任何真实进程。</summary>
internal sealed class FakeWorkerProcessRunner : IWorkerProcessRunner
{
    /// <summary>默认成功（退出码 0）；用 <see cref="FailWith"/> 或 <see cref="ExitCode"/> 覆盖。</summary>
    public int? ExitCode { get; set; }

    public string? FailWith { get; set; }

    public List<string> Calls { get; } = [];

    public WorkerProcessRunResult Run(string exePath, string arguments)
    {
        Calls.Add(exePath);
        if (FailWith is not null)
        {
            return WorkerProcessRunResult.Fail(FailWith);
        }

        return WorkerProcessRunResult.Ok(ExitCode ?? 0);
    }
}
