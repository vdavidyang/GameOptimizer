using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Health;

/// <summary>
/// 单个注册表读取的结构化事实（FEAT-29）：<see cref="ValuePresent"/> = false 表示键值不存在
/// （子键 / 值的存在性检查复用本模型：存在即 <see cref="ValuePresent"/> = true，<see cref="Dword"/> 为 null）。
/// 读取失败绝不猜成默认值 —— <see cref="Succeeded"/> = false 携带原因，归类由 Core 按项折算为"无法确认"。
/// </summary>
public sealed record SystemHealthRegistryRead
{
    /// <summary>读取是否成功；false 时 <see cref="ValuePresent"/> / <see cref="Dword"/> 无意义。</summary>
    public bool Succeeded { get; init; } = true;

    /// <summary>读取失败原因（异常消息；呈现层按自由文本脱敏）。</summary>
    public string? Error { get; init; }

    /// <summary>键值 / 子键是否存在（不是"开启"的含义 —— 开关语义由 Core 归类）。</summary>
    public bool ValuePresent { get; init; }

    /// <summary>DWORD 值；存在但类型不可读为整数时为 null（呈现为无法确认，不猜测）。</summary>
    public int? Dword { get; init; }

    /// <summary>键值 / 子键不存在（读取成功）。</summary>
    public static SystemHealthRegistryRead Absent { get; } = new();

    /// <summary>存在且无 DWORD 语义（子键存在性等）。</summary>
    public static SystemHealthRegistryRead Present { get; } = new() { ValuePresent = true };

    /// <summary>存在且读出 DWORD 值。</summary>
    public static SystemHealthRegistryRead Value(int value) => new() { ValuePresent = true, Dword = value };

    /// <summary>存在但值类型不可读为整数。</summary>
    public static SystemHealthRegistryRead NonNumeric { get; } = new() { ValuePresent = true };

    /// <summary>读取失败。</summary>
    public static SystemHealthRegistryRead Failed(string error) => new() { Succeeded = false, Error = error };
}

/// <summary>Defender 扫描排除项计数（FEAT-29 隐私口径：只报数量，不收集路径 —— 路径可能暴露本机目录布局）。</summary>
public sealed record DefenderExclusionCounts
{
    /// <summary>读取是否成功；false 时三个计数无意义。</summary>
    public bool Succeeded { get; init; } = true;

    /// <summary>读取失败原因。</summary>
    public string? Error { get; init; }

    /// <summary>「路径」排除项数量。</summary>
    public int Paths { get; init; }

    /// <summary>「扩展名」排除项数量。</summary>
    public int Extensions { get; init; }

    /// <summary>「进程」排除项数量。</summary>
    public int Processes { get; init; }

    /// <summary>三类排除项总数。</summary>
    public int Total => Paths + Extensions + Processes;
}

/// <summary>
/// 系统体检的原始事实集合（FEAT-29）：全部是适配器读到的现网事实，**不含任何归类结论** ——
/// 开 / 关 / 默认 / 无法确认的判定在 Core 用例（<see cref="SystemHealthCheckService"/>）里，
/// 与 IFEO-01"适配器只报事实、Core 归类"同一纪律。
/// </summary>
public sealed record SystemHealthProbeFacts
{
    // —— 注册表读取（HKCU：用户作用域；HKLM：机器作用域）——

    /// <summary>Game Mode：HKCU GameBar 的 AllowAutoGameMode。</summary>
    public SystemHealthRegistryRead GameModeAllowAuto { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>Game Bar 后台录制：HKCU GameConfigStore 的 GameDVR_Enabled。</summary>
    public SystemHealthRegistryRead GameDvrEnabled { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>Game Bar 后台录制：HKCU GameDVR 的 AppCaptureEnabled。</summary>
    public SystemHealthRegistryRead GameDvrAppCapture { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>硬件加速 GPU 计划（HAGS）：HKLM GraphicsDrivers 的 HwSchMode。</summary>
    public SystemHealthRegistryRead HwSchMode { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>虚拟化安全（VBS）：HKLM DeviceGuard 的 EnableVirtualizationBasedSecurity。</summary>
    public SystemHealthRegistryRead VbsEnabled { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>内存完整性（HVCI）：HKLM DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity 的 Enabled。</summary>
    public SystemHealthRegistryRead HvciEnabled { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>待重启更新之一：CBS RebootPending 子键存在性。</summary>
    public SystemHealthRegistryRead CbsRebootPending { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>待重启更新之二：WindowsUpdate RebootRequired 子键存在性。</summary>
    public SystemHealthRegistryRead WuRebootRequired { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>待重启更新之三：Session Manager 的 PendingFileRenameOperations 值存在性。</summary>
    public SystemHealthRegistryRead PendingFileRename { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>Defender 实时防护：DisableRealTimeMonitoring（1 = 关闭，0 / 未设置 = 开启）。</summary>
    public SystemHealthRegistryRead DefenderDisableRealtime { get; init; } = SystemHealthRegistryRead.Absent;

    /// <summary>Defender 扫描排除项计数（只报数量）。</summary>
    public DefenderExclusionCounts DefenderExclusions { get; init; } = new();

    // —— powercfg /list 与拓扑 ——
    // 与注册表读取同一失败通道：失败不猜成"无冲突 / 非混合"。

    /// <summary>电源方案列表读取是否成功（powercfg /list）。</summary>
    public bool PowerPlanListSucceeded { get; init; } = true;

    /// <summary>电源方案列表读取失败原因。</summary>
    public string? PowerPlanListError { get; init; }

    /// <summary>显示名被多个不同 GUID 使用的方案名（同名冲突；空列表 = 无冲突）。</summary>
    public IReadOnlyList<string> DuplicatePowerPlanNames { get; init; } = [];

    /// <summary>处理器拓扑探针结果；null = 探针抛出异常（<see cref="TopologyError"/> 携带原因）。</summary>
    public ProcessorTopology? Topology { get; init; }

    /// <summary>拓扑探针失败原因（<see cref="Topology"/> 为 null 时有效）。</summary>
    public string? TopologyError { get; init; }
}

/// <summary>
/// 系统体检的只读事实探针（FEAT-29）。实现位于 GameOptimizer.Windows（注册表 / powercfg / 拓扑读取）；
/// 实现承诺**不抛异常** —— 逐项读取失败折算进各事实自身的失败通道，任一项失败不影响其他项。
/// 接口只有读取方法：本探针不提供任何写系统状态的入口（体检零写入）。
/// </summary>
public interface ISystemHealthProbe
{
    /// <summary>读取全部体检事实（逐项失败折算进事实，不抛出）。</summary>
    SystemHealthProbeFacts ReadFacts();
}
