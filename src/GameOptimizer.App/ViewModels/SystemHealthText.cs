using GameOptimizer.Core.Health;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 系统体检卡片的呈现文本（FEAT-29）：报告是结构化模型（Core 零中文字面量），本类把逐项检查结果
/// 渲染为"状态 + 一句话影响 + 手动调整入口"。体检零写入 —— 渲染里只有文字指针（设置页路径），
/// 没有任何自动修复动作；自由文本（Detail 中的读取失败原因）按诊断报告同一脱敏口径处理。
/// </summary>
internal static class SystemHealthText
{
    /// <summary>把体检报告渲染为逐行文本（一项一行；顺序与报告一致）。</summary>
    public static IReadOnlyList<string> BuildLines(SystemHealthReport report, Func<string?, string?> mask) =>
        report.Items.Select(item => Describe(item, mask)).ToList();

    /// <summary>
    /// 诊断报告分节的紧凑行（FEAT-29）：「名称：状态（事实）」——与工具页卡片共用名称 / 状态文案，
    /// 避免两份映射漂移；事实文本同样经脱敏委托。
    /// </summary>
    internal static string DescribeCompact(SystemHealthCheckItem item, Func<string?, string?> mask) =>
        item.Detail is null
            ? $"{Name(item.Id)}：{StateMark(item.State)}"
            : $"{Name(item.Id)}：{StateMark(item.State)}（{mask(item.Detail)}）";

    private static string Describe(SystemHealthCheckItem item, Func<string?, string?> mask)
    {
        var fact = item.Detail is null ? string.Empty : $"{mask(item.Detail)}，";
        var impact = DescribeImpact(item);
        var entry = DescribeManualEntry(item.Id);
        var entryText = entry is null ? string.Empty : $"手动调整：{entry}。";
        return $"[{StateMark(item.State)}] {Name(item.Id)}：{fact}{impact}{entryText}";
    }

    private static string StateMark(SystemHealthCheckState state) => state switch
    {
        SystemHealthCheckState.Ok => "正常",
        SystemHealthCheckState.Attention => "建议关注",
        SystemHealthCheckState.NotSupported => "不支持",
        _ => "无法确认",
    };

    private static string Name(string id) => id switch
    {
        SystemHealthCheckIds.GameMode => "游戏模式",
        SystemHealthCheckIds.GameBarBackgroundRecording => "Game Bar 后台录制",
        SystemHealthCheckIds.HardwareAcceleratedGpuScheduling => "硬件加速 GPU 计划",
        SystemHealthCheckIds.VirtualizationBasedSecurity => "虚拟化安全 / 内存完整性",
        SystemHealthCheckIds.PendingReboot => "待重启的更新",
        SystemHealthCheckIds.DefenderRealTimeProtection => "Defender 实时防护",
        SystemHealthCheckIds.DefenderExclusions => "Defender 扫描排除项",
        SystemHealthCheckIds.PowerPlanDuplicateNames => "同名电源方案",
        SystemHealthCheckIds.HybridTopology => "处理器拓扑",
        _ => id,
    };

    /// <summary>一句话影响：按检查项与状态折算；"无法确认"统一说明原因在事实里、不猜测结论。</summary>
    private static string DescribeImpact(SystemHealthCheckItem item)
    {
        if (item.State == SystemHealthCheckState.Unknown)
        {
            return "当前状态无法确认，请人工核对（未对系统做任何修改）。";
        }

        return item.Id switch
        {
            SystemHealthCheckIds.GameMode => item.State == SystemHealthCheckState.Ok
                ? "游戏运行时 Windows 会自动提升游戏进程的资源优先级。"
                : "游戏运行时缺少系统级调度倾斜，掉帧时少一层加速。",
            SystemHealthCheckIds.GameBarBackgroundRecording => item.State == SystemHealthCheckState.Ok
                ? "不会在游戏时持续占用编码器与磁盘。"
                : "游戏时持续录制画面会占用编码器与磁盘资源，可能造成掉帧。",
            SystemHealthCheckIds.HardwareAcceleratedGpuScheduling => item.State == SystemHealthCheckState.Ok
                ? "GPU 自主调度帧提交，对帧生成与延迟的影响因机型而异。"
                : "部分机型上启用后可改善帧调度延迟，可自行尝试。",
            SystemHealthCheckIds.VirtualizationBasedSecurity => item.State == SystemHealthCheckState.Ok
                ? "内存完整性关闭时内核防护开销最小。"
                : "内核防护会带来少量性能开销（换取内核漏洞防护，请按安全需求权衡）。",
            SystemHealthCheckIds.PendingReboot => item.State == SystemHealthCheckState.Ok
                ? "没有等待重启生效的系统更新。"
                : "重启前系统可能仍运行旧驱动 / 组件，帧稳定性可能受影响。",
            SystemHealthCheckIds.DefenderRealTimeProtection => item.State == SystemHealthCheckState.Ok
                ? "常规防护状态，实时扫描的开销通常很小。"
                : "失去实时病毒防护——性能开销更小但安全风险显著，建议重新开启。",
            SystemHealthCheckIds.DefenderExclusions => item.State == SystemHealthCheckState.Ok
                ? "所有路径都在实时扫描范围内。"
                : "被排除的路径不受扫描保护（如曾为游戏目录添加排除，属预期内权衡）。",
            SystemHealthCheckIds.PowerPlanDuplicateNames => item.State == SystemHealthCheckState.Ok
                ? "各电源方案名称唯一，不易误选。"
                : "同名方案容易选错，建议整理后保留一个。",
            SystemHealthCheckIds.HybridTopology => "呈现信息：核心布局影响调度策略的适用性。",
            _ => string.Empty,
        };
    }

    /// <summary>手动调整入口（文字指针，不自动修改）；拓扑为呈现信息，无入口。</summary>
    private static string? DescribeManualEntry(string id) => id switch
    {
        SystemHealthCheckIds.GameMode => "Windows 设置 > 游戏 > 游戏模式",
        SystemHealthCheckIds.GameBarBackgroundRecording => "Windows 设置 > 游戏 > 摄像和捕获",
        SystemHealthCheckIds.HardwareAcceleratedGpuScheduling => "Windows 设置 > 系统 > 屏幕 > 显示卡 > 默认图形设置",
        SystemHealthCheckIds.VirtualizationBasedSecurity => "Windows 安全中心 > 设备安全性 > 内核隔离",
        SystemHealthCheckIds.PendingReboot => "Windows 设置 > Windows 更新 > 立即重启",
        SystemHealthCheckIds.DefenderRealTimeProtection => "Windows 安全中心 > 病毒和威胁防护 > 实时保护",
        SystemHealthCheckIds.DefenderExclusions => "Windows 安全中心 > 病毒和威胁防护 > 排除项",
        SystemHealthCheckIds.PowerPlanDuplicateNames => "控制面板 > 电源选项",
        _ => null,
    };
}
