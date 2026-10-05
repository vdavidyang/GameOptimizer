using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// games.json 不可用时的内置兜底列表（12 项，与 PowerShell 版 Config.ps1 的 $script:GameListDefault 一致），
/// 保证工具在缺文件或坏文件情况下仍可运行。
/// </summary>
public static class DefaultSettings
{
    public static OptimizerSettings Create() => new()
    {
        SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
        Games =
        [
            new GameDefinition { Name = "英雄联盟", Process = "League of Legends.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "穿越火线", Process = "crossfire.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "无畏契约(WeGame版)", Process = "VALORANT-Win64-Shipping.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "无畏契约(官方版)", Process = "VALORANT.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "三角洲(WeGame版)", Process = "DeltaForce-Win64-Shipping.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "三角洲(官方版)", Process = "DeltaForceClient-Win64-Shipping.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "枪神纪", Process = "TPS.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "界外狂潮", Process = "FragPunk.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "守望先锋", Process = "Overwatch.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "CSGO2", Process = "cs2.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "暗区突围", Process = "UAgame.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "永劫无间", Process = "NarakaBladepoint.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ],
        AntiCheat =
        [
            new AntiCheatDefinition { Name = "TX反作弊-SGuard", Process = "SGuard", Priority = AntiCheatPriority.Idle },
            new AntiCheatDefinition { Name = "TX反作弊-SGuard64", Process = "SGuard64", Priority = AntiCheatPriority.Idle },
            new AntiCheatDefinition { Name = "TX反作弊-SGuardSvc", Process = "SGuardSvc64", Priority = AntiCheatPriority.Idle },
        ],
    };
}
