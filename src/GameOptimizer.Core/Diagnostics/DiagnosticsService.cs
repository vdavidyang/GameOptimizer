using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Diagnostics;

/// <summary>
/// 只读诊断聚合用例（FEAT-04）：把版本 / 系统能力 / WMI 订阅三要素 / IFEO 备份 /
/// 电源计划 / Worker 可达性 / 数据目录 ACL / 配置来源编排为一份结构化报告。
/// 每个分节独立 try/catch —— 任一节失败只影响该节，报告仍完整产出并如实标注失败原因；
/// 全程只读：只调用各检查面的查询方法，不触碰任何写路径。
/// FEAT-07 冲突检测：WMI 订阅分节按当前配置归类内容归属（Foreign = 同名订阅 / 旧内容 /
/// 回调指向非当前 Worker），IFEO 归属分节逐配置内进程归类所有权 —— 冲突只报告，不接管。
/// Worker selfcheck 与 App「生成报告」共用本用例。
/// </summary>
public sealed class DiagnosticsService : IDiagnosticsService
{
    private readonly IWmiSubscriptionInspector _wmiInspector;
    private readonly IPowerPlanInspector _powerPlanInspector;
    private readonly IProcessPriorityStore _priorityStore;
    private readonly ISystemInformation _systemInformation;
    private readonly ISystemHardwareInspector _hardwareInspector;
    private readonly IGameSettingsStore _settingsStore;
    private readonly IGameDataLocations _locations;
    private readonly IDataDirectoryAclInspector _aclInspector;
    private readonly SystemHealthCheckService _systemHealth;
    private readonly IOptimizationEventLog? _eventLog;
    private readonly WorkerInstallation _worker;
    private readonly WorkerCallbackCommand _antiCheatCallback;
    private readonly WorkerCallbackCommand _gameAffinityCallback;
    private readonly WorkerCallbackCommand _gameExitCallback;
    private readonly WorkerCallbackCommand _gameLaunchCallback;

    public DiagnosticsService(
        IWmiSubscriptionInspector wmiInspector,
        IPowerPlanInspector powerPlanInspector,
        IProcessPriorityStore priorityStore,
        ISystemInformation systemInformation,
        ISystemHardwareInspector hardwareInspector,
        IGameSettingsStore settingsStore,
        IGameDataLocations locations,
        IDataDirectoryAclInspector aclInspector,
        SystemHealthCheckService systemHealth,
        WorkerInstallation worker,
        IOptimizationEventLog? eventLog = null)
    {
        _wmiInspector = wmiInspector;
        _powerPlanInspector = powerPlanInspector;
        _priorityStore = priorityStore;
        _systemInformation = systemInformation;
        _hardwareInspector = hardwareInspector;
        _settingsStore = settingsStore;
        _locations = locations;
        _aclInspector = aclInspector;
        _systemHealth = systemHealth;
        _worker = worker;
        _eventLog = eventLog;
        _antiCheatCallback = WorkerCallbackCommand.Create(worker.ExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
        _gameAffinityCallback = WorkerCallbackCommand.Create(worker.ExePath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity);
        _gameExitCallback = WorkerCallbackCommand.Create(worker.ExePath, KnownIdentifiers.WorkerCommandRestorePowerPlan);
        _gameLaunchCallback = WorkerCallbackCommand.Create(worker.ExePath, KnownIdentifiers.WorkerCommandActivatePowerPlan);
    }

    public DiagnosticsReport GetReport()
    {
        // 配置只加载一次，同时供订阅内容归类、IFEO 归属与配置分节使用；异常折算为配置分节的
        // 失败（settingsError），其余分节照常产出 —— 此时无法归类，订阅保持未归类、归属分节为空。
        SettingsLoadResult? load = null;
        string? settingsError = null;
        try
        {
            load = _settingsStore.Load();
        }
        catch (Exception ex)
        {
            settingsError = ex.Message;
        }

        return new()
        {
            Version = ProductVersion.Resolve(),
            GeneratedAt = DateTimeOffset.Now,
            UserName = Environment.UserName,
            IsElevated = Environment.IsPrivilegedProcess,
            DataDirectory = _locations.DataDirectory,
            System = InspectSystem(),
            PowerSupply = InspectPowerSupply(),
            ProcessorTopology = InspectProcessorTopology(),
            AntiCheatWmi = InspectWmi(
                KnownIdentifiers.AntiCheatWmiFilterName,
                KnownIdentifiers.AntiCheatWmiConsumerName,
                ExpectedQuery(load, load?.Settings.AntiCheat, AntiCheatSubscriptionService.BuildExpectedQuery),
                _antiCheatCallback.CommandLine),
            GameAffinityWmi = InspectWmi(
                KnownIdentifiers.GameAffinityWmiFilterName,
                KnownIdentifiers.GameAffinityWmiConsumerName,
                ExpectedQuery(load, load?.Settings.Games, GameAffinitySubscriptionService.BuildExpectedQuery),
                _gameAffinityCallback.CommandLine),
            // FEAT-27：退出还原订阅（FEAT-08，默认关）纳入报告，与启动激活订阅同一套三要素 + 内容归属检查
            //（未开启时三要素全无，归属按期望空查询落空）。
            GameExitWmi = InspectWmi(
                KnownIdentifiers.GameExitWmiFilterName,
                KnownIdentifiers.GameExitWmiConsumerName,
                ExpectedQuery(load, load?.Settings.Games, GameExitSubscriptionService.BuildExpectedQuery),
                _gameExitCallback.CommandLine),
            // FEAT-13：启动激活订阅默认关，呈现同一套三要素 + 内容归属检查（未开启时三要素全无，归属按期望空查询落空）。
            GameLaunchWmi = InspectWmi(
                KnownIdentifiers.GameLaunchWmiFilterName,
                KnownIdentifiers.GameLaunchWmiConsumerName,
                ExpectedQuery(load, load?.Settings.Games, GameLaunchSubscriptionService.BuildExpectedQuery),
                _gameLaunchCallback.CommandLine),
            PowerPlan = InspectPowerPlan(),
            IfeoBackups = InspectIfeoBackups(),
            IfeoOwnership = InspectIfeoOwnership(load),
            Worker = InspectWorker(),
            DataDirectoryAcl = InspectAcl(),
            Settings = InspectSettings(load, settingsError),
            SystemHealth = InspectSystemHealth(),
        };
    }

    /// <summary>
    /// 订阅内容的期望 WQL（与修复计划同一口径：没有可监控目标时期望空查询，即订阅应不存在）。
    /// 配置不可作为系统写入依据时返回 null —— 此时不做内容归类（CFG-01：按兜底列表比对
    /// 会把"读取失败"误报成"内容冲突"）。SEC-05：该构造会过滤受保护进程，与运行时实际查询同一口径。
    /// </summary>
    private static string? ExpectedQuery<T>(SettingsLoadResult? load, IReadOnlyList<T>? targets, Func<IReadOnlyList<T>, string> buildExpectedQuery) =>
        load is { CanApplyToSystem: true } && targets is not null
            ? buildExpectedQuery(targets)
            : null;

    private DiagnosticsSection<SystemCapabilities> InspectSystem()
    {
        try
        {
            return DiagnosticsSection<SystemCapabilities>.Ok(
                new SystemCapabilities(_systemInformation.GetLogicalProcessorCount()));
        }
        catch (Exception ex)
        {
            return DiagnosticsSection<SystemCapabilities>.Fail(ex.Message);
        }
    }

    /// <summary>
    /// 检查一套订阅并把"内容是否属于当前配置"的归类结论附加到状态上（FEAT-07 冲突检测）：
    /// 三要素齐全但 WQL / 回调命令行与当前配置期望不一致（同名订阅、旧版本残留、回调指向非当前
    /// Worker）时为 Foreign。<paramref name="expectedQuery"/> 为 null（配置不可用）时不归类；
    /// 查询失败同样不归类（各项存在性都不可信，比对无意义）。
    /// </summary>
    private WmiSubscriptionState InspectWmi(string filterName, string consumerName, string? expectedQuery, string expectedCommandLine)
    {
        try
        {
            var state = _wmiInspector.Inspect(filterName, consumerName);
            return expectedQuery is null || !state.QuerySucceeded
                ? state
                : state.WithContentClassification(expectedQuery, expectedCommandLine);
        }
        catch (Exception ex)
        {
            return WmiSubscriptionState.Failed(filterName, consumerName, ex.Message);
        }
    }

    private DiagnosticsSection<PowerSupplyStatus> InspectPowerSupply()
    {
        try
        {
            return DiagnosticsSection<PowerSupplyStatus>.Ok(_hardwareInspector.GetPowerSupply());
        }
        catch (Exception ex)
        {
            return DiagnosticsSection<PowerSupplyStatus>.Fail(ex.Message);
        }
    }

    private DiagnosticsSection<ProcessorTopology> InspectProcessorTopology()
    {
        try
        {
            return DiagnosticsSection<ProcessorTopology>.Ok(_hardwareInspector.GetProcessorTopology());
        }
        catch (Exception ex)
        {
            return DiagnosticsSection<ProcessorTopology>.Fail(ex.Message);
        }
    }

    private PowerPlanStatus InspectPowerPlan()
    {
        try
        {
            return _powerPlanInspector.GetStatus();
        }
        catch (Exception ex)
        {
            return PowerPlanStatus.Failed(ex.Message);
        }
    }

    private DiagnosticsSection<IReadOnlyList<string>> InspectIfeoBackups()
    {
        try
        {
            return DiagnosticsSection<IReadOnlyList<string>>.Ok(_priorityStore.GetBackedUpProcessNames());
        }
        catch (Exception ex)
        {
            return DiagnosticsSection<IReadOnlyList<string>>.Fail(ex.Message);
        }
    }

    private DiagnosticsSection<WorkerDiagnostics> InspectWorker()
    {
        try
        {
            var path = _worker.ExePath;
            var exists = File.Exists(path);
            // FEAT-33：附带版本资源（读不出 = null，不影响存在性判定；FileVersionInfo 属 BCL）。
            string? fileVersion = null;
            if (exists)
            {
                fileVersion = FileVersionInfo.GetVersionInfo(path).FileVersion;
            }

            return DiagnosticsSection<WorkerDiagnostics>.Ok(new WorkerDiagnostics(path, exists) { FileVersion = fileVersion });
        }
        catch (Exception ex)
        {
            return DiagnosticsSection<WorkerDiagnostics>.Fail(ex.Message);
        }
    }

    private DataDirectoryAclStatus InspectAcl()
    {
        try
        {
            return _aclInspector.Inspect(_locations);
        }
        catch (Exception ex)
        {
            return DataDirectoryAclStatus.Failed(ex.Message);
        }
    }

    /// <summary>系统体检分节（FEAT-29）：整节失败只影响本节，逐项失败已在报告内折算为"无法确认"。</summary>
    private DiagnosticsSection<SystemHealthReport> InspectSystemHealth()
    {
        try
        {
            return DiagnosticsSection<SystemHealthReport>.Ok(_systemHealth.Probe());
        }
        catch (Exception ex)
        {
            return DiagnosticsSection<SystemHealthReport>.Fail(ex.Message);
        }
    }

    /// <summary>
    /// 逐配置内游戏归类 IFEO 所有权（FEAT-07 冲突检测）：适配器只返回现网事实，
    /// 这里按该游戏的当前配置期望值归类 Owned / Drift / Foreign / Missing（与状态页同一语义）。
    /// 配置不可作为归类依据时（CFG-01）不逐项检查，条目为空并明示 ConfigUsable=false。
    /// </summary>
    private DiagnosticsSection<IfeoOwnershipDiagnostics> InspectIfeoOwnership(SettingsLoadResult? load)
    {
        // FEAT-32：最近一次自愈与配置可用性无关（独立读取事件记录尾部），先于 CFG-01 早退计算。
        var lastRepair = DescribeLastRepair();
        if (load is not { CanApplyToSystem: true })
        {
            return DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics
            {
                ConfigUsable = false,
                LastRepairNote = lastRepair,
            });
        }

        var priorities = new List<GamePriorityStatus>();
        foreach (var game in load.Settings.Games)
        {
            try
            {
                priorities.Add(_priorityStore.GetPriorityState(game.Process).Classify(game.Cpu, game.Io));
            }
            catch (Exception ex)
            {
                // 单个进程的查询失败只影响该条目（与其他面的逐进程失败口径一致）。
                priorities.Add(new GamePriorityStatus { Process = game.Process, QuerySucceeded = false, Error = ex.Message });
            }
        }

        return DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics
        {
            ConfigUsable = true,
            Priorities = priorities,
            LastRepairNote = lastRepair,
        });
    }

    /// <summary>
    /// 最近一次 IFEO 漂移自愈（FEAT-32）：从事件记录尾部按会话窗口聚合自愈行 —— 记录本身不携带
    /// 修复前后值（字段是冻结契约），这里只呈现"何时 + 重写/失败计数"；前后值在 gui.log 逐项行里。
    /// 未接事件记录 / 无自愈行返回 null（分节里不出现该行）；读取失败如实给出一行说明（ERR-01：
    /// 读不到 ≠ 没有发生）。
    /// </summary>
    private string? DescribeLastRepair()
    {
        if (_eventLog is null)
        {
            return null;
        }

        IReadOnlyList<OptimizationEvent> tail;
        try
        {
            tail = _eventLog.ReadRecent(OptimizationEventLogTailSize);
        }
        catch (Exception ex)
        {
            return $"最近一次 IFEO 自愈：事件记录读取失败（{ex.Message}）";
        }

        return IfeoDriftRepairEventQueries.LastRun(tail) is { } run
            ? $"最近一次 IFEO 自愈：{run.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}（重写 {run.Rewritten} 项, 失败 {run.Failed} 项）"
            : null;
    }

    /// <summary>自愈行检索的尾部窗口（与事件面板同量级；自愈每启动至多一次、条目数为配置内游戏数）。</summary>
    private const int OptimizationEventLogTailSize = 200;

    private DiagnosticsSection<SettingsDiagnostics> InspectSettings(SettingsLoadResult? load, string? loadError)
    {
        if (loadError is not null || load is null)
        {
            return DiagnosticsSection<SettingsDiagnostics>.Fail(loadError ?? "配置读取失败");
        }

        return DiagnosticsSection<SettingsDiagnostics>.Ok(new SettingsDiagnostics(
            load.Source,
            load.FallbackReason,
            load.Warnings,
            load.Settings.Games.Count,
            load.Settings.AntiCheat.Count)
        {
            Outcome = load.Outcome,
            ReasonCode = load.EffectiveReasonCode,
        });
    }
}
