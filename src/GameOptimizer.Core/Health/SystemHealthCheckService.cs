namespace GameOptimizer.Core.Health;

/// <summary>
/// 系统体检归类用例（FEAT-29）：把探针读到的原始事实（<see cref="ISystemHealthProbe.ReadFacts"/>）
/// 归类为逐项的结构化检查结果（<see cref="SystemHealthReport"/>）。全部判定在本用例完成 ——
/// 与 IFEO-01"适配器只报事实、Core 归类"同一纪律；"值未设置时按 Windows 文档默认折算"的映射
/// 也集中在这里，并在每条结果的 <see cref="SystemHealthCheckItem.Detail"/> 里区分"已显式设置"与
/// "Windows 默认"，绝不把读取失败（<see cref="SystemHealthRegistryRead.Succeeded"/> = false）
/// 折算成开启或关闭。
/// 只读用例：除了调用探针的读取方法，不触碰任何系统写入面。
/// </summary>
public sealed class SystemHealthCheckService(ISystemHealthProbe probe)
{
    /// <summary>执行体检：读取事实并归类为固定九项的检查结果（顺序即呈现顺序）。</summary>
    public SystemHealthReport Probe()
    {
        var facts = probe.ReadFacts();
        return new SystemHealthReport(
        [
            CheckGameMode(facts.GameModeAllowAuto),
            CheckGameBarBackgroundRecording(facts.GameDvrEnabled, facts.GameDvrAppCapture),
            CheckGpuScheduling(facts.HwSchMode),
            CheckVirtualizationSecurity(facts.HvciEnabled, facts.VbsEnabled),
            CheckPendingReboot(facts),
            CheckDefenderRealTimeProtection(facts.DefenderDisableRealtime),
            CheckDefenderExclusions(facts.DefenderExclusions),
            CheckPowerPlanDuplicateNames(facts),
            CheckTopology(facts),
        ]);
    }

    private static SystemHealthCheckItem CheckGameMode(SystemHealthRegistryRead read)
    {
        if (Failed(read, SystemHealthCheckIds.GameMode) is { } failure)
        {
            return failure;
        }

        return (read.ValuePresent, read.Dword) switch
        {
            (true, 1) => new(SystemHealthCheckIds.GameMode, SystemHealthCheckState.Ok, "已显式启用"),
            (true, 0) => new(SystemHealthCheckIds.GameMode, SystemHealthCheckState.Attention, "已显式关闭"),
            (true, _) => UnknownValueShape(SystemHealthCheckIds.GameMode),
            _ => new(SystemHealthCheckIds.GameMode, SystemHealthCheckState.Ok, "未显式设置（Windows 默认启用游戏模式）"),
        };
    }

    private static SystemHealthCheckItem CheckGameBarBackgroundRecording(SystemHealthRegistryRead enabled, SystemHealthRegistryRead appCapture)
    {
        var failures = new List<string>();
        if (!enabled.Succeeded)
        {
            failures.Add($"GameDVR_Enabled：{enabled.Error}");
        }

        if (!appCapture.Succeeded)
        {
            failures.Add($"AppCaptureEnabled：{appCapture.Error}");
        }

        if (failures.Count > 0)
        {
            return SystemHealthCheckItem.Unknown(SystemHealthCheckIds.GameBarBackgroundRecording, string.Join("；", failures));
        }

        // 任一开关显式为 0 即视为后台录制已关闭；两个开关都非 0（含未设置的默认开）才判定为开启。
        var explicitOff = IsExplicitZero(enabled) || IsExplicitZero(appCapture);
        if (explicitOff)
        {
            return new(SystemHealthCheckIds.GameBarBackgroundRecording, SystemHealthCheckState.Ok, "已关闭");
        }

        var malformed = IsNonNumeric(enabled) || IsNonNumeric(appCapture);
        if (malformed)
        {
            return UnknownValueShape(SystemHealthCheckIds.GameBarBackgroundRecording);
        }

        var explicitOn = IsExplicitNonZero(enabled) || IsExplicitNonZero(appCapture);
        return new(
            SystemHealthCheckIds.GameBarBackgroundRecording,
            SystemHealthCheckState.Attention,
            explicitOn ? "已显式开启" : "未显式设置（Windows 默认开启后台录制）");
    }

    private static SystemHealthCheckItem CheckGpuScheduling(SystemHealthRegistryRead read)
    {
        if (Failed(read, SystemHealthCheckIds.HardwareAcceleratedGpuScheduling) is { } failure)
        {
            return failure;
        }

        return (read.ValuePresent, read.Dword) switch
        {
            (true, 2) => new(SystemHealthCheckIds.HardwareAcceleratedGpuScheduling, SystemHealthCheckState.Ok, "已启用"),
            (true, 1) => new(SystemHealthCheckIds.HardwareAcceleratedGpuScheduling, SystemHealthCheckState.Attention, "已禁用"),
            (true, _) => UnknownValueShape(SystemHealthCheckIds.HardwareAcceleratedGpuScheduling),
            // HAGS 只在支持的 GPU + 较新系统上出现该值；未设置不能折算为开或关（是否支持取决于驱动）。
            _ => new(SystemHealthCheckIds.HardwareAcceleratedGpuScheduling, SystemHealthCheckState.Unknown,
                "未显式设置（是否支持取决于 GPU 与驱动，实际状态无法从注册表确认）"),
        };
    }

    private static SystemHealthCheckItem CheckVirtualizationSecurity(SystemHealthRegistryRead hvci, SystemHealthRegistryRead vbs)
    {
        // 内存完整性（HVCI）是性能开销的直接来源，作为主判据；HVCI 读取失败时该条即无法确认（VBS 不能补判）。
        if (Failed(hvci, SystemHealthCheckIds.VirtualizationBasedSecurity) is { } failure)
        {
            return failure;
        }

        return (hvci.ValuePresent, hvci.Dword) switch
        {
            (true, 1) => new(SystemHealthCheckIds.VirtualizationBasedSecurity, SystemHealthCheckState.Attention,
                "内存完整性（HVCI）已显式启用"),
            (true, 0) => new(SystemHealthCheckIds.VirtualizationBasedSecurity, SystemHealthCheckState.Ok,
                "内存完整性（HVCI）已显式关闭"),
            (true, _) => UnknownValueShape(SystemHealthCheckIds.VirtualizationBasedSecurity),
            _ => DescribeUnsetVirtualization(vbs),
        };
    }

    private static SystemHealthCheckItem DescribeUnsetVirtualization(SystemHealthRegistryRead vbs)
    {
        if (!vbs.Succeeded)
        {
            return SystemHealthCheckItem.Unknown(
                SystemHealthCheckIds.VirtualizationBasedSecurity, $"EnableVirtualizationBasedSecurity：{vbs.Error}");
        }

        return (vbs.ValuePresent, vbs.Dword) switch
        {
            (true, 1) => new(SystemHealthCheckIds.VirtualizationBasedSecurity, SystemHealthCheckState.Attention,
                "内存完整性未显式设置，但虚拟化安全（VBS）已显式启用"),
            (true, 0) => new(SystemHealthCheckIds.VirtualizationBasedSecurity, SystemHealthCheckState.Ok,
                "虚拟化安全（VBS）已显式关闭"),
            (true, _) => UnknownValueShape(SystemHealthCheckIds.VirtualizationBasedSecurity),
            _ => new(SystemHealthCheckIds.VirtualizationBasedSecurity, SystemHealthCheckState.Unknown,
                "未显式设置（Windows 11 新安装默认开启内存完整性，实际状态无法从注册表确认）"),
        };
    }

    private static SystemHealthCheckItem CheckPendingReboot(SystemHealthProbeFacts facts)
    {
        var reads = new (string Name, SystemHealthRegistryRead Read)[]
        {
            ("Component Based Servicing\\RebootPending", facts.CbsRebootPending),
            ("WindowsUpdate\\RebootRequired", facts.WuRebootRequired),
            ("PendingFileRenameOperations", facts.PendingFileRename),
        };

        var failures = reads.Where(item => !item.Read.Succeeded)
            .Select(item => $"{item.Name}：{item.Read.Error}")
            .ToList();
        if (failures.Count > 0)
        {
            return SystemHealthCheckItem.Unknown(SystemHealthCheckIds.PendingReboot, string.Join("；", failures));
        }

        var pending = reads.Where(item => item.Read.ValuePresent).Select(item => item.Name).ToList();
        return pending.Count > 0
            ? new(SystemHealthCheckIds.PendingReboot, SystemHealthCheckState.Attention, $"待重启标记：{string.Join("、", pending)}")
            : new(SystemHealthCheckIds.PendingReboot, SystemHealthCheckState.Ok, "无待重启标记");
    }

    private static SystemHealthCheckItem CheckDefenderRealTimeProtection(SystemHealthRegistryRead read)
    {
        if (Failed(read, SystemHealthCheckIds.DefenderRealTimeProtection) is { } failure)
        {
            return failure;
        }

        return (read.ValuePresent, read.Dword) switch
        {
            (true, 1) => new(SystemHealthCheckIds.DefenderRealTimeProtection, SystemHealthCheckState.Attention, "已关闭"),
            (true, 0) => new(SystemHealthCheckIds.DefenderRealTimeProtection, SystemHealthCheckState.Ok, "已显式开启"),
            (true, _) => UnknownValueShape(SystemHealthCheckIds.DefenderRealTimeProtection),
            _ => new(SystemHealthCheckIds.DefenderRealTimeProtection, SystemHealthCheckState.Ok,
                "未显式设置（Windows 默认开启实时防护）"),
        };
    }

    private static SystemHealthCheckItem CheckDefenderExclusions(DefenderExclusionCounts counts)
    {
        if (!counts.Succeeded)
        {
            return SystemHealthCheckItem.Unknown(SystemHealthCheckIds.DefenderExclusions, counts.Error);
        }

        return counts.Total == 0
            ? new(SystemHealthCheckIds.DefenderExclusions, SystemHealthCheckState.Ok, "无扫描排除项")
            : new(SystemHealthCheckIds.DefenderExclusions, SystemHealthCheckState.Attention,
                $"共 {counts.Total} 条（路径 {counts.Paths} / 扩展名 {counts.Extensions} / 进程 {counts.Processes}）");
    }

    private static SystemHealthCheckItem CheckPowerPlanDuplicateNames(SystemHealthProbeFacts facts)
    {
        if (!facts.PowerPlanListSucceeded)
        {
            return SystemHealthCheckItem.Unknown(SystemHealthCheckIds.PowerPlanDuplicateNames, facts.PowerPlanListError);
        }

        return facts.DuplicatePowerPlanNames.Count == 0
            ? new(SystemHealthCheckIds.PowerPlanDuplicateNames, SystemHealthCheckState.Ok, "无同名方案冲突")
            : new(SystemHealthCheckIds.PowerPlanDuplicateNames, SystemHealthCheckState.Attention,
                $"同名方案：{string.Join("、", facts.DuplicatePowerPlanNames)}");
    }

    private static SystemHealthCheckItem CheckTopology(SystemHealthProbeFacts facts)
    {
        if (facts.Topology is not { } topology)
        {
            return SystemHealthCheckItem.Unknown(SystemHealthCheckIds.HybridTopology, facts.TopologyError);
        }

        if (!topology.QuerySucceeded)
        {
            return SystemHealthCheckItem.Unknown(SystemHealthCheckIds.HybridTopology, topology.Error);
        }

        if (topology.PhysicalCoreCount <= 0)
        {
            return SystemHealthCheckItem.Unknown(SystemHealthCheckIds.HybridTopology, "系统未返回物理核心信息");
        }

        return topology.IsHybrid
            ? new(SystemHealthCheckIds.HybridTopology, SystemHealthCheckState.Ok,
                $"混合架构：性能核 {topology.PerformanceCoreCount} / 能效核 {topology.EfficiencyCoreCount}")
            : new(SystemHealthCheckIds.HybridTopology, SystemHealthCheckState.Ok,
                $"非混合架构（物理核心 {topology.PhysicalCoreCount}，逻辑处理器 {topology.LogicalProcessorCount}）");
    }

    /// <summary>读取失败的统一折算：原因原样进 Detail，绝不折算为开启 / 关闭。</summary>
    private static SystemHealthCheckItem? Failed(SystemHealthRegistryRead read, string id) =>
        read.Succeeded ? null : SystemHealthCheckItem.Unknown(id, read.Error);

    private static SystemHealthCheckItem UnknownValueShape(string id) =>
        SystemHealthCheckItem.Unknown(id, "键值存在但无法读为整数（可能被其他软件写入非标准值）");

    private static bool IsExplicitZero(SystemHealthRegistryRead read) => read.Succeeded && read.ValuePresent && read.Dword == 0;

    private static bool IsExplicitNonZero(SystemHealthRegistryRead read) => read.Succeeded && read.ValuePresent && read.Dword > 0;

    private static bool IsNonNumeric(SystemHealthRegistryRead read) => read.Succeeded && read.ValuePresent && read.Dword is null;
}
