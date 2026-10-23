using System.Reflection;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Diagnostics;

/// <summary>
/// 只读诊断聚合用例（FEAT-04）：把版本 / 系统能力 / WMI 订阅三要素 / IFEO 备份 /
/// 电源计划 / Worker 可达性 / 数据目录 ACL / 配置来源编排为一份结构化报告。
/// 每个分节独立 try/catch —— 任一节失败只影响该节，报告仍完整产出并如实标注失败原因；
/// 全程只读：只调用各检查面的查询方法，不触碰任何写路径。
/// Worker selfcheck 与 App「生成报告」共用本用例。
/// </summary>
public sealed class DiagnosticsService : IDiagnosticsService
{
    private readonly IWmiSubscriptionInspector _wmiInspector;
    private readonly IPowerPlanInspector _powerPlanInspector;
    private readonly IProcessPriorityStore _priorityStore;
    private readonly ISystemInformation _systemInformation;
    private readonly IGameSettingsStore _settingsStore;
    private readonly IGameDataLocations _locations;
    private readonly IDataDirectoryAclInspector _aclInspector;
    private readonly WorkerInstallation _worker;

    public DiagnosticsService(
        IWmiSubscriptionInspector wmiInspector,
        IPowerPlanInspector powerPlanInspector,
        IProcessPriorityStore priorityStore,
        ISystemInformation systemInformation,
        IGameSettingsStore settingsStore,
        IGameDataLocations locations,
        IDataDirectoryAclInspector aclInspector,
        WorkerInstallation worker)
    {
        _wmiInspector = wmiInspector;
        _powerPlanInspector = powerPlanInspector;
        _priorityStore = priorityStore;
        _systemInformation = systemInformation;
        _settingsStore = settingsStore;
        _locations = locations;
        _aclInspector = aclInspector;
        _worker = worker;
    }

    public DiagnosticsReport GetReport() => new()
    {
        Version = ResolveVersion(),
        GeneratedAt = DateTimeOffset.Now,
        UserName = Environment.UserName,
        IsElevated = Environment.IsPrivilegedProcess,
        DataDirectory = _locations.DataDirectory,
        System = InspectSystem(),
        AntiCheatWmi = InspectWmi(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
        GameAffinityWmi = InspectWmi(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
        PowerPlan = InspectPowerPlan(),
        IfeoBackups = InspectIfeoBackups(),
        Worker = InspectWorker(),
        DataDirectoryAcl = InspectAcl(),
        Settings = InspectSettings(),
    };

    /// <summary>入口程序集版本（Worker / App 各自的版本），无法解析时回退 Core 程序集版本。</summary>
    private static string ResolveVersion() =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3)
        ?? typeof(DiagnosticsService).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";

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

    private WmiSubscriptionState InspectWmi(string filterName, string consumerName)
    {
        try
        {
            return _wmiInspector.Inspect(filterName, consumerName);
        }
        catch (Exception ex)
        {
            return WmiSubscriptionState.Failed(filterName, consumerName, ex.Message);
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
            return DiagnosticsSection<WorkerDiagnostics>.Ok(new WorkerDiagnostics(path, File.Exists(path)));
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
            return _aclInspector.Inspect(_locations.DataDirectory);
        }
        catch (Exception ex)
        {
            return DataDirectoryAclStatus.Failed(ex.Message);
        }
    }

    private DiagnosticsSection<SettingsDiagnostics> InspectSettings()
    {
        try
        {
            var load = _settingsStore.Load();
            return DiagnosticsSection<SettingsDiagnostics>.Ok(new SettingsDiagnostics(
                load.Source,
                load.FallbackReason,
                load.Warnings,
                load.Settings.Games.Count,
                load.Settings.AntiCheat.Count)
            {
                Outcome = load.Outcome,
            });
        }
        catch (Exception ex)
        {
            return DiagnosticsSection<SettingsDiagnostics>.Fail(ex.Message);
        }
    }
}
