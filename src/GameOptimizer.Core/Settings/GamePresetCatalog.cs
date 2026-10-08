using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 内置游戏 / 反作弊预设库（FEAT-02）：供"添加预设"逐条经 <see cref="GameSettingsService"/>
/// 的既有用例加入用户的机器级列表。本表是一份**独立于 <see cref="DefaultSettings"/> 的可维护数据**——
/// DefaultSettings 是"缺 games.json 时的兜底回退"，本表是"用户可选的候选项"，两者口径不同、互不为来源：
/// 改动兜底列表只动 DefaultSettings，改动候选项只动本表。
/// 约定：游戏进程名含 <c>.exe</c>（即 IFEO 键名），反作弊进程名不含 <c>.exe</c>
/// （与既有反作弊条目同形，使"已存在"去重能识别旧条目；WQL 构造器会为缺后缀的条目补 <c>.exe</c>，
/// 因此本表不得加入非 <c>.exe</c> 扩展名的进程，如 nProtect 的 GameMon.des——那类名字会被补成错误后缀）。
/// 条目形状与 games.json 完全一致；预设不自动启用订阅、不改电源计划，仅作为默认值候选，
/// 由用户勾选后经校验与去重用例写入。
/// </summary>
public static class GamePresetCatalog
{
    /// <summary>游戏候选（含兜底列表的全部条目，便于用户重新加回已删除的条目）。</summary>
    public static IReadOnlyList<GameDefinition> Games { get; } =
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
        new GameDefinition { Name = "绝地求生", Process = "TslGame.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "地下城与勇士", Process = "DNF.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "原神(国服)", Process = "YuanShen.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "原神(国际服)", Process = "GenshinImpact.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "崩坏：星穹铁道", Process = "StarRail.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "绝区零", Process = "ZenlessZoneZero.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "黑神话：悟空", Process = "b1-Win64-Shipping.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "Apex英雄", Process = "r5apex.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "逃离塔科夫", Process = "EscapeFromTarkov.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "彩虹六号：围攻", Process = "RainbowSixSiege.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "刀塔2", Process = "dota2.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "堡垒之夜", Process = "FortniteClient-Win64-Shipping.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "炉石传说", Process = "Hearthstone.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "星际争霸II", Process = "SC2_x64.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "魔兽世界", Process = "Wow.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "艾尔登法环", Process = "eldenring.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "赛博朋克2077", Process = "Cyberpunk2077.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new GameDefinition { Name = "怪物猎人：世界", Process = "MonsterHunterWorld.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
    ];

    /// <summary>反作弊候选（含兜底列表的三个 TX 条目；其余为常见第三方反作弊）。</summary>
    public static IReadOnlyList<AntiCheatDefinition> AntiCheat { get; } =
    [
        new AntiCheatDefinition { Name = "TX反作弊-SGuard", Process = "SGuard", Priority = AntiCheatPriority.Idle },
        new AntiCheatDefinition { Name = "TX反作弊-SGuard64", Process = "SGuard64", Priority = AntiCheatPriority.Idle },
        new AntiCheatDefinition { Name = "TX反作弊-SGuardSvc", Process = "SGuardSvc64", Priority = AntiCheatPriority.Idle },
        new AntiCheatDefinition { Name = "EasyAntiCheat", Process = "EasyAntiCheat", Priority = AntiCheatPriority.Idle },
        new AntiCheatDefinition { Name = "EasyAntiCheat (EOS)", Process = "EasyAntiCheat_EOS", Priority = AntiCheatPriority.Idle },
        new AntiCheatDefinition { Name = "BattlEye", Process = "BEService", Priority = AntiCheatPriority.Idle },
        new AntiCheatDefinition { Name = "BattlEye (x64)", Process = "BEService_x64", Priority = AntiCheatPriority.Idle },
        new AntiCheatDefinition { Name = "Riot Vanguard", Process = "vgc", Priority = AntiCheatPriority.Idle },
    ];
}
