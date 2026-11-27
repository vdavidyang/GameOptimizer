namespace GameOptimizer.Core.Health;

/// <summary>
/// 单个系统体检检查项的状态（FEAT-29）：
/// <see cref="Ok"/> = 与该检查项的推荐状态一致；<see cref="Attention"/> = 与推荐状态不一致
/// （可能拖慢游戏或值得用户权衡）；<see cref="NotSupported"/> = 本系统不提供该项；
/// <see cref="Unknown"/> = 读取失败或无法确认 —— 查询失败绝不猜成"已开启"或"已关闭"。
/// </summary>
public enum SystemHealthCheckState
{
    /// <summary>与推荐状态一致。</summary>
    Ok,

    /// <summary>与推荐状态不一致，呈现层给出一句话影响与手动调整入口。</summary>
    Attention,

    /// <summary>本系统不提供该项（如过旧的系统没有该功能）。</summary>
    NotSupported,

    /// <summary>读取失败或无法确认；呈现层如实说明，绝不猜测。</summary>
    Unknown,
}

/// <summary>体检检查项的稳定标识（呈现层按 ID 折算文案；Core 不携带中文）。</summary>
public static class SystemHealthCheckIds
{
    /// <summary>Game Mode（HKCU GameBar AllowAutoGameMode）。</summary>
    public const string GameMode = "game-mode";

    /// <summary>Game Bar 后台录制（GameDVR 两处开关）。</summary>
    public const string GameBarBackgroundRecording = "game-bar-background-recording";

    /// <summary>硬件加速 GPU 计划 / HAGS（GraphicsDrivers HwSchMode）。</summary>
    public const string HardwareAcceleratedGpuScheduling = "hardware-accelerated-gpu-scheduling";

    /// <summary>VBS / 内存完整性（DeviceGuard HypervisorEnforcedCodeIntegrity）。</summary>
    public const string VirtualizationBasedSecurity = "virtualization-based-security";

    /// <summary>待重启的系统更新（CBS / WindowsUpdate / PendingFileRenameOperations）。</summary>
    public const string PendingReboot = "pending-reboot";

    /// <summary>Defender 实时防护状态。</summary>
    public const string DefenderRealTimeProtection = "defender-real-time-protection";

    /// <summary>Defender 扫描排除项（只报数量，不列路径）。</summary>
    public const string DefenderExclusions = "defender-exclusions";

    /// <summary>同名不同 GUID 的电源方案冲突（powercfg /list 全列表按显示名分组）。</summary>
    public const string PowerPlanDuplicateNames = "power-plan-duplicate-names";

    /// <summary>混合架构拓扑（P/E 核呈现，只读信息）。</summary>
    public const string HybridTopology = "hybrid-topology";
}

/// <summary>单项检查结果：稳定 ID + 状态 + 结构化说明（原始事实或失败原因；呈现层透传并脱敏）。</summary>
/// <param name="Id">检查项标识（<see cref="SystemHealthCheckIds"/>）。</param>
/// <param name="State">检查状态。</param>
/// <param name="Detail">结构化说明：显式设置 / Windows 默认 / 读取失败原因等；null 表示无补充说明。</param>
public sealed record SystemHealthCheckItem(string Id, SystemHealthCheckState State, string? Detail)
{
    /// <summary>构造一个"无法确认"条目（读取失败原因进 Detail；探针侧原因为可空，null = 原因未知）。</summary>
    public static SystemHealthCheckItem Unknown(string id, string? reason) =>
        new(id, SystemHealthCheckState.Unknown, reason);
}

/// <summary>
/// 一次系统体检的完整结果（FEAT-29）：逐项独立 —— 任一项失败只影响该项（<see cref="SystemHealthCheckState.Unknown"/>），
/// 报告仍完整产出。只读：本模型不含任何写入口，消费方（工具页卡片 / 诊断报告分节）不得据此改系统。
/// </summary>
/// <param name="Items">全部检查项（固定集合：<see cref="SystemHealthCheckIds"/> 的九项，顺序即呈现顺序）。</param>
public sealed record SystemHealthReport(IReadOnlyList<SystemHealthCheckItem> Items)
{
    /// <summary>按 ID 取单项（不存在返回 null —— 固定集合下只在误用时发生）。</summary>
    public SystemHealthCheckItem? Find(string id) => Items.FirstOrDefault(item => item.Id == id);
}
