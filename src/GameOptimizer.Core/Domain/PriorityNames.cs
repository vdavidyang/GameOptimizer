namespace GameOptimizer.Core.Domain;

/// <summary>优先级数值 → 展示文本的唯一权威映射（对齐 PowerShell 版 core/Config.ps1 的显示层）。</summary>
public static class PriorityNames
{
    public static string Cpu(CpuPriority value) => value switch
    {
        CpuPriority.Idle => "空闲 (Idle)",
        CpuPriority.Normal => "正常 (Normal)",
        CpuPriority.High => "高 (High)",
        CpuPriority.Realtime => "实时 (Realtime)",
        CpuPriority.BelowNormal => "低于正常 (BelowNormal)",
        CpuPriority.AboveNormal => "高于正常 (AboveNormal)",
        _ => value.ToString(),
    };

    public static string Io(IoPriority value) => value switch
    {
        IoPriority.VeryLow => "非常低 (VeryLow)",
        IoPriority.Low => "低 (Low)",
        IoPriority.Normal => "正常 (Normal)",
        IoPriority.High => "高 (High)",
        _ => value.ToString(),
    };

    public static string AntiCheat(AntiCheatPriority value) => value switch
    {
        AntiCheatPriority.Idle => "低 (Idle)",
        AntiCheatPriority.BelowNormal => "低于正常 (BelowNormal)",
        AntiCheatPriority.Normal => "正常 (Normal)",
        AntiCheatPriority.AboveNormal => "高于正常 (AboveNormal)",
        AntiCheatPriority.High => "高 (High)",
        _ => value.ToString(),
    };
}
