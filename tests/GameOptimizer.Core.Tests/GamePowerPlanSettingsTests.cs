using GameOptimizer.Core.PowerPlan;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 游戏电源计划设置矩阵（PWR-04）：AC 列保持旧版性能优先值，DC 列降级为 Balanced 默认值，
/// 两项都在同一矩阵内显式声明 —— 锁死矩阵即锁死电池分支（写入端不按当前供电状态分支）。
/// </summary>
public sealed class GamePowerPlanSettingsTests
{
    [Fact]
    public void Matrix_HasTwelveUniqueSettings_AcrossTwoSubGroups()
    {
        Assert.Equal(12, GamePowerPlanSettings.All.Count);
        Assert.Equal(12, GamePowerPlanSettings.All.Select(s => s.Setting).Distinct().Count());
        Assert.Equal(2, GamePowerPlanSettings.All.Select(s => s.SubGroup).Distinct().Count());
        Assert.All(GamePowerPlanSettings.All, s => Assert.False(string.IsNullOrWhiteSpace(s.Name)));
    }

    [Fact]
    public void Matrix_AcColumn_KeepsFrozenPerformanceValues()
    {
        // AC 列与 PWR-04 之前的实现逐项一致（回归锁：不得借助分离 AC/DC 顺带改性能档位）。
        AssertValue("48e6b7a6-50f5-4782-a5d4-53bb8f07e226", ac: 0, dc: 1);
        AssertValue("d4e98f31-5ffe-4ce1-be31-1b38b384c009", ac: 0, dc: 2);
        AssertValue("06cadf0e-64ed-448a-8927-ce7bf90eb35d", ac: 1, dc: 90);
        AssertValue("06cadf0e-64ed-448a-8927-ce7bf90eb35e", ac: 1, dc: 90);
        AssertValue("0cc5b647-c1df-4637-891a-dec35c318583", ac: 100, dc: 25);
        AssertValue("0cc5b647-c1df-4637-891a-dec35c318584", ac: 100, dc: 0);
        AssertValue("3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb", ac: 0, dc: 2);
        AssertValue("4b92d758-5a24-4851-a470-815d78aee119", ac: 100, dc: 20);
        AssertValue("4d2b0152-7d5c-498b-88e2-34345392a2c5", ac: 5000, dc: 30);
        AssertValue("893dee8e-2bef-41e0-89c6-b55d0929964c", ac: 100, dc: 5);
        AssertValue("bc5038f7-23e0-4960-96da-33abaf5935ec", ac: 100, dc: 100);
        AssertValue("93b8b6dc-0698-4d1c-9ee4-0644e900c85d", ac: 0, dc: 0);
    }

    [Fact]
    public void Matrix_ReducedPolicy_CoversEverySettingWhoseDcDiffers()
    {
        // 电池策略是唯一的分组来源：DC 与 AC 不同的设置必须标 Reduced，相同必须标 Same。
        foreach (var setting in GamePowerPlanSettings.All)
        {
            var expected = setting.AcValue == setting.DcValue
                ? GamePowerPlanBatteryPolicy.Same
                : GamePowerPlanBatteryPolicy.Reduced;
            Assert.Equal(expected, setting.BatteryPolicy);
        }

        Assert.Equal(10, GamePowerPlanSettings.ReducedOnBattery.Count);
        Assert.Equal(
            new[] { "异类线程调度策略", "最大处理器状态" },
            GamePowerPlanSettings.All.Except(GamePowerPlanSettings.ReducedOnBattery)
                .Select(s => s.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray());
    }

    [Fact]
    public void Matrix_DcColumn_IsNoMoreAggressiveThanAc()
    {
        // 电池列的基本方向：处理器最低状态、核心停放、降级阈值不高于 AC；允许节流不低于 AC；
        // USB 节能类设置只能从 0（关闭）升到非 0（开启）。
        Assert.True(Get("893dee8e-2bef-41e0-89c6-b55d0929964c").DcValue < Get("893dee8e-2bef-41e0-89c6-b55d0929964c").AcValue);
        Assert.True(Get("0cc5b647-c1df-4637-891a-dec35c318583").DcValue < Get("0cc5b647-c1df-4637-891a-dec35c318583").AcValue);
        Assert.True(Get("3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb").DcValue > Get("3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb").AcValue);
        Assert.True(Get("4b92d758-5a24-4851-a470-815d78aee119").DcValue < Get("4b92d758-5a24-4851-a470-815d78aee119").AcValue);
        Assert.True(Get("4d2b0152-7d5c-498b-88e2-34345392a2c5").DcValue < Get("4d2b0152-7d5c-498b-88e2-34345392a2c5").AcValue);
        Assert.True(Get("06cadf0e-64ed-448a-8927-ce7bf90eb35d").DcValue > Get("06cadf0e-64ed-448a-8927-ce7bf90eb35d").AcValue);
        Assert.True(Get("48e6b7a6-50f5-4782-a5d4-53bb8f07e226").DcValue > Get("48e6b7a6-50f5-4782-a5d4-53bb8f07e226").AcValue);
        Assert.True(Get("d4e98f31-5ffe-4ce1-be31-1b38b384c009").DcValue > Get("d4e98f31-5ffe-4ce1-be31-1b38b384c009").AcValue);
    }

    private static GamePowerPlanSetting Get(string settingGuid) =>
        Assert.Single(GamePowerPlanSettings.All, s => s.Setting == new Guid(settingGuid));

    private static void AssertValue(string settingGuid, int ac, int dc)
    {
        var setting = Get(settingGuid);
        Assert.Equal(ac, setting.AcValue);
        Assert.Equal(dc, setting.DcValue);
    }
}
