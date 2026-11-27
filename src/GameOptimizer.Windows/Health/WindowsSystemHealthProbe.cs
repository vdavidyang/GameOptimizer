using GameOptimizer.Core.Health;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.SystemInterop;

namespace GameOptimizer.Windows.Health;

/// <summary>
/// 系统体检探针（FEAT-29）：把注册表只读读取、powercfg /list 与拓扑探针聚合为一份原始事实。
/// 全程零写入（只读打开注册表 / 只跑 powercfg /list / 只调拓扑探针）；逐项失败折算进事实自身
/// 的失败通道（<see cref="ISystemHealthProbe"/> 契约：不抛出、不猜测）—— 任一项失败不影响其他项。
/// 开关归类（含"值未设置按 Windows 文档默认折算"）在 Core 的 <see cref="SystemHealthCheckService"/>，
/// 本类只报现网事实（IFEO-01 同一纪律）。
/// </summary>
public sealed class WindowsSystemHealthProbe : ISystemHealthProbe
{
    private readonly ISystemHealthRegistry _registry;
    private readonly ISystemHardwareInspector _hardware;
    private readonly Func<IReadOnlyList<string>, PowerCfgRunResult> _runPowerCfg;

    public WindowsSystemHealthProbe(ISystemHardwareInspector hardwareInspector)
        : this(new SystemHealthRegistryAccess(), hardwareInspector, PowerCfgRunner.Run)
    {
    }

    /// <summary>测试接缝：注入注册表 / 拓扑 / powercfg 替身，确定性验证事实映射与失败隔离。</summary>
    internal WindowsSystemHealthProbe(
        ISystemHealthRegistry registry,
        ISystemHardwareInspector hardwareInspector,
        Func<IReadOnlyList<string>, PowerCfgRunResult> runPowerCfg)
    {
        _registry = registry;
        _hardware = hardwareInspector;
        _runPowerCfg = runPowerCfg;
    }

    /// <summary>Defender 扫描排除项的三个子键（只统计数量，不收集路径 —— 隐私口径）。</summary>
    private static readonly string[] DefenderExclusionKeyPaths =
    [
        @"SOFTWARE\Microsoft\Windows Defender\Exclusions\Paths",
        @"SOFTWARE\Microsoft\Windows Defender\Exclusions\Extensions",
        @"SOFTWARE\Microsoft\Windows Defender\Exclusions\Processes",
    ];

    public SystemHealthProbeFacts ReadFacts()
    {
        return new SystemHealthProbeFacts
        {
            // —— 用户作用域（HKCU）——
            GameModeAllowAuto = _registry.ReadDwordValue(
                SystemHealthRegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode"),
            GameDvrEnabled = _registry.ReadDwordValue(
                SystemHealthRegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled"),
            GameDvrAppCapture = _registry.ReadDwordValue(
                SystemHealthRegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled"),

            // —— 机器作用域（HKLM，只读）——
            HwSchMode = _registry.ReadDwordValue(
                SystemHealthRegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"),
            VbsEnabled = _registry.ReadDwordValue(
                SystemHealthRegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity"),
            HvciEnabled = _registry.ReadDwordValue(
                SystemHealthRegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled"),
            CbsRebootPending = _registry.SubKeyExists(
                SystemHealthRegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"),
            WuRebootRequired = _registry.SubKeyExists(
                SystemHealthRegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"),
            PendingFileRename = _registry.NonEmptyValueExists(
                SystemHealthRegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager", "PendingFileRenameOperations"),
            DefenderDisableRealtime = _registry.ReadDwordValue(
                SystemHealthRegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection", "DisableRealTimeMonitoring"),
            DefenderExclusions = _registry.CountValues(SystemHealthRegistryHive.LocalMachine, DefenderExclusionKeyPaths),

            // —— powercfg /list 与拓扑（失败折算，不猜测）——
            PowerPlanListSucceeded = ReadPowerPlanDuplicates(out var listError, out var duplicates),
            PowerPlanListError = listError,
            DuplicatePowerPlanNames = duplicates,
            Topology = ReadTopology(out var topologyError),
            TopologyError = topologyError,
        };
    }

    /// <summary>powercfg /list 全列表按显示名分组，取被多个 GUID 使用的名称（同名冲突；只读）。</summary>
    private bool ReadPowerPlanDuplicates(out string? error, out IReadOnlyList<string> duplicates)
    {
        error = null;
        duplicates = [];
        try
        {
            var run = _runPowerCfg(["/list"]);
            if (PowerCfgRunner.DescribeFailure(run, "/list") is { } failure)
            {
                error = failure;
                return false;
            }

            duplicates = PowerPlanOutputParser.ParseSchemes(run.Output)
                .GroupBy(scheme => scheme.Name, StringComparer.Ordinal)
                .Where(group => group.Count() > 1 && group.Key.Length > 0)
                .Select(group => group.Key)
                .ToList();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>拓扑探针；探针抛出异常时返回 null 并携带原因（呈现为"无法确认"）。</summary>
    private ProcessorTopology? ReadTopology(out string? error)
    {
        try
        {
            error = null;
            return _hardware.GetProcessorTopology();
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }
}
