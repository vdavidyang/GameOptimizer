namespace GameOptimizer.Core.PowerPlan;

/// <summary>一项游戏电源计划设置在电池供电时的处理方式（PWR-04）。</summary>
public enum GamePowerPlanBatteryPolicy
{
    /// <summary>交流与电池写入相同值（行为不随供电状态改变）。</summary>
    Same,

    /// <summary>电池下降级为 Windows Balanced 默认值（允许降频、核心停放与 USB 节能）。</summary>
    Reduced,
}

/// <summary>
/// 游戏专用电源计划的一项设置（PWR-04）：AC 列保持性能优先，DC 列在电池供电时降级。
/// 名称只用于写入失败的逐项文案。
/// </summary>
public sealed record GamePowerPlanSetting(
    string Name,
    Guid SubGroup,
    Guid Setting,
    int AcValue,
    int DcValue,
    GamePowerPlanBatteryPolicy BatteryPolicy);

/// <summary>
/// 游戏专用电源计划的设置矩阵（PWR-04）：AC / DC 两列显式写入，拔插电后由 Windows 自动切换，
/// 写入端不按当前供电状态分支。AC 列保持旧版实现冻结的"性能优先"值；DC 列把 10 项降级为
/// Windows Balanced 方案的 DC 默认值（2026-11-01 在本机笔记本实测：最小处理器状态 5%、
/// 核心停放 25%、性能提高阈值 90、时间检查间隔 30 ms、允许节流 自动、USB 选择性暂停 开）。
/// 最大处理器状态显式写入 100%（模板可能被 OEM / 其他工具限制为 99%，会压掉睿频）；
/// 异类线程调度策略在两种供电下保持相同值 —— 混合架构语义尚未验证，本轮不做供电差异化。
/// 拓扑呈现与 FEAT-15 的可选混合架构感知策略共用同一探针；默认策略不查询拓扑，SYS-01 冻结行为不变。
/// </summary>
public static class GamePowerPlanSettings
{
    private static readonly Guid UsbSubGroupGuid = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid ProcessorSubGroupGuid = new("54533251-82be-4824-96c1-47b60b740d00");

    public static IReadOnlyList<GamePowerPlanSetting> All { get; } =
    [
        new("USB 选择性暂停", UsbSubGroupGuid, new Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"),
            AcValue: 0, DcValue: 1, GamePowerPlanBatteryPolicy.Reduced),
        new("USB 3 链接电源管理", UsbSubGroupGuid, new Guid("d4e98f31-5ffe-4ce1-be31-1b38b384c009"),
            AcValue: 0, DcValue: 2, GamePowerPlanBatteryPolicy.Reduced),
        new("处理器性能提高阈值", ProcessorSubGroupGuid, new Guid("06cadf0e-64ed-448a-8927-ce7bf90eb35d"),
            AcValue: 1, DcValue: 90, GamePowerPlanBatteryPolicy.Reduced),
        new("第 1 类处理器性能提升阈值", ProcessorSubGroupGuid, new Guid("06cadf0e-64ed-448a-8927-ce7bf90eb35e"),
            AcValue: 1, DcValue: 90, GamePowerPlanBatteryPolicy.Reduced),
        new("处理器性能核心放置最小核心数量", ProcessorSubGroupGuid, new Guid("0cc5b647-c1df-4637-891a-dec35c318583"),
            AcValue: 100, DcValue: 25, GamePowerPlanBatteryPolicy.Reduced),
        new("第 1 类处理器性能核心放置最小核心数量", ProcessorSubGroupGuid, new Guid("0cc5b647-c1df-4637-891a-dec35c318584"),
            AcValue: 100, DcValue: 0, GamePowerPlanBatteryPolicy.Reduced),
        new("允许节流状态", ProcessorSubGroupGuid, new Guid("3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb"),
            AcValue: 0, DcValue: 2, GamePowerPlanBatteryPolicy.Reduced),
        new("处理器闲置降级阈值", ProcessorSubGroupGuid, new Guid("4b92d758-5a24-4851-a470-815d78aee119"),
            AcValue: 100, DcValue: 20, GamePowerPlanBatteryPolicy.Reduced),
        new("处理器性能时间检查间隔", ProcessorSubGroupGuid, new Guid("4d2b0152-7d5c-498b-88e2-34345392a2c5"),
            AcValue: 5000, DcValue: 30, GamePowerPlanBatteryPolicy.Reduced),
        new("最小处理器状态", ProcessorSubGroupGuid, new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c"),
            AcValue: 100, DcValue: 5, GamePowerPlanBatteryPolicy.Reduced),
        new("最大处理器状态", ProcessorSubGroupGuid, new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec"),
            AcValue: 100, DcValue: 100, GamePowerPlanBatteryPolicy.Same),
        new("异类线程调度策略", ProcessorSubGroupGuid, new Guid("93b8b6dc-0698-4d1c-9ee4-0644e900c85d"),
            AcValue: 0, DcValue: 0, GamePowerPlanBatteryPolicy.Same),
    ];

    /// <summary>电池供电时降级为 Balanced 默认值的设置（UI 说明"哪些设置会变"的唯一来源）。</summary>
    public static IReadOnlyList<GamePowerPlanSetting> ReducedOnBattery { get; } =
        All.Where(s => s.BatteryPolicy == GamePowerPlanBatteryPolicy.Reduced).ToList();
}
