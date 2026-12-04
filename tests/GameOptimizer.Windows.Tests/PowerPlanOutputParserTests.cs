using GameOptimizer.Core.Domain;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// powercfg 输出解析与方案识别的纯逻辑测试（中英文环境样例，不调用 powercfg）。
/// 识别口径与 <see cref="PowerPlanService"/> 一致：按固定 GUID 认领本工具方案，名称只用于冲突说明（PWR-01）。
/// </summary>
public sealed class PowerPlanOutputParserTests
{
    private const string PlanName = "游戏专用高性能";

    [Fact]
    public void ExtractGuid_FromActiveSchemeOutput()
    {
        var guid = PowerPlanOutputParser.ExtractGuid("活动电源方案 (AC): 9a3d5f1e-1a2b-3c4d-5e6f-7a8b9c0d1e2f 游戏专用高性能");

        Assert.Equal("9a3d5f1e-1a2b-3c4d-5e6f-7a8b9c0d1e2f", guid);
        Assert.Null(PowerPlanOutputParser.ExtractGuid("没有 GUID 的输出"));
    }

    [Fact]
    public void ParseSchemes_ZhCnOutput_ListsAllWithNamesAndActiveFlag()
    {
        const string output = """
            以下电源计划在系统上可用:

              电源方案 GUID: 381b4222-f854-4d43-a04c-2d7b0f6c8e1c  (活动) 平衡
              电源方案 GUID: 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c  高性能
              电源方案 GUID: 9a3d5f1e-1a2b-3c4d-5e6f-7a8b9c0d1e2f  游戏专用高性能
            """;

        var schemes = PowerPlanOutputParser.ParseSchemes(output);

        Assert.Equal(3, schemes.Count);
        Assert.Equal("平衡", schemes[0].Name);
        Assert.True(schemes[0].IsActive);
        Assert.Equal("高性能", schemes[1].Name);
        Assert.False(schemes[1].IsActive);
        Assert.Equal("游戏专用高性能", schemes[2].Name);
        Assert.False(schemes[2].IsActive);
    }

    [Fact]
    public void ParseSchemes_EnUsOutput_ListsAllWithNamesAndActiveFlag()
    {
        const string output = """
            The following power plans are available:

              Power Scheme GUID: 381b4222-f854-4d43-a04c-2d7b0f6c8e1c  (Active) Balanced
              Power Scheme GUID: 0a3d5f1e-1a2b-3c4d-5e6f-7a8b9c0d1e2f  Game Plan
            """;

        var schemes = PowerPlanOutputParser.ParseSchemes(output);

        Assert.Equal(2, schemes.Count);
        Assert.True(schemes[0].IsActive);
        Assert.Equal("Game Plan", schemes[1].Name);
        Assert.False(schemes[1].IsActive);
    }

    [Fact]
    public void ParseSchemes_EnUsSuffixActiveMarkerAfterParenthesizedName_IsRecognized()
    {
        const string output = "Power Scheme GUID: 381b4222-f854-4d43-a04c-2d7b0f6c8e1c  (Balanced) * Active";

        var scheme = Assert.Single(PowerPlanOutputParser.ParseSchemes(output));

        Assert.Equal("Balanced", scheme.Name);
        Assert.True(scheme.IsActive);
    }

    /// <summary>
    /// VM-01 本机验收（2026-10-07，Windows 10 22H2 zh-CN）捕获的真实 /list 输出格式：
    /// 名称被 ASCII 括号包裹、活动方案在括号后带尾部星号。此前解析把 "(名称) *" 整体当作
    /// 名称，导致按名查找严格相等永远失配 —— 重复启用不会复用（duplicatescheme 同
    /// GUID 失败）、删除误报"无需删除"（电源方案残留）。回归锁定：名称必须剥到纯文本。
    /// </summary>
    [Fact]
    public void ParseSchemes_Win10ZhCnParenthesizedNames_StripsParensAndActiveAsterisk()
    {
        const string output = """
            以下电源计划在系统上可用:

              电源方案 GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  (平衡)
              电源方案 GUID: aa7369b5-3efd-4089-bbad-f8ff309ab0b0  (卓越性能)
              电源方案 GUID: af527407-532b-4391-90c8-5e943dd66c90  (游戏专用高性能) *
              电源方案 GUID: eaa02c79-7ad5-418c-848e-c1d8ac656a08  (Driver Booster Power Plan)
            """;

        var schemes = PowerPlanOutputParser.ParseSchemes(output);

        Assert.Equal(4, schemes.Count);
        Assert.Equal("平衡", schemes[0].Name);
        Assert.False(schemes[0].IsActive);
        Assert.Equal("游戏专用高性能", schemes[2].Name);
        Assert.Equal("af527407-532b-4391-90c8-5e943dd66c90", schemes[2].Guid);
        Assert.True(schemes[2].IsActive);
        Assert.Equal("Driver Booster Power Plan", schemes[3].Name);
        Assert.False(schemes[3].IsActive);

        // 方案识别按 GUID（PWR-01）：解析结果必须能被同一个固定 GUID 认领。
        var listed = new PowerPlanListResult(true, schemes: schemes);
        Assert.NotNull(listed.FindByGuid(KnownIdentifiers.GamePowerPlanGuid));
    }

    [Fact]
    public void ParseSchemes_Win11ZhCnAsteriskInsideParens_StripsToBareName()
    {
        const string output = """
            以下电源计划在系统上可用:

              电源方案 GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  ( * 平衡 * )
              电源方案 GUID: af527407-532b-4391-90c8-5e943dd66c90  (游戏专用高性能)
            """;

        var schemes = PowerPlanOutputParser.ParseSchemes(output);

        Assert.Equal(2, schemes.Count);
        Assert.True(schemes[0].IsActive);
        Assert.Equal("平衡", schemes[0].Name);
        Assert.False(schemes[1].IsActive);
        Assert.Equal("游戏专用高性能", schemes[1].Name);
    }

    /// <summary>被改名的本工具方案仍按 GUID 认领：名称不参与识别，只用于说明需改回标准名称。</summary>
    [Fact]
    public void ResolveOwnPlan_RenamedInList_FoundByGuid()
    {
        const string output = """
            以下电源计划在系统上可用:

              电源方案 GUID: af527407-532b-4391-90c8-5e943dd66c90  (我的游戏方案)
              电源方案 GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  (平衡) *
            """;

        var listed = new PowerPlanListResult(true, schemes: PowerPlanOutputParser.ParseSchemes(output));

        var plan = listed.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);

        Assert.NotNull(plan);
        Assert.Equal("我的游戏方案", plan.Name);
        Assert.False(plan.IsActive);
        // 标准名称此刻不存在 —— 旧实现按名称查找会误报"未创建"。
        Assert.Null(listed.FindByName(PlanName));
    }

    /// <summary>同名不同 GUID 的方案不是本工具方案：GUID 认领失败，按名查找只能用于冲突提示。</summary>
    [Fact]
    public void ResolveOwnPlan_SameNameDifferentGuid_IsOnlyAForeignCandidate()
    {
        const string output = """
            以下电源计划在系统上可用:

              电源方案 GUID: 0b7ba5e7-1111-2222-3333-444444444444  (游戏专用高性能) *
            """;

        var listed = new PowerPlanListResult(true, schemes: PowerPlanOutputParser.ParseSchemes(output));

        Assert.Null(listed.FindByGuid(KnownIdentifiers.GamePowerPlanGuid));
        Assert.Equal("0b7ba5e7-1111-2222-3333-444444444444", listed.FindByName(PlanName)?.Guid);
    }

    /// <summary>空列表 / 无方案行：认领与冲突查找都返回 null（状态页据此报"未创建"）。</summary>
    [Fact]
    public void ResolveOwnPlan_EmptyOrUnparsableOutput_ReturnsNull()
    {
        Assert.Null(PowerPlanOutputParser.ExtractGuid(string.Empty));

        var listed = new PowerPlanListResult(true, schemes: PowerPlanOutputParser.ParseSchemes(string.Empty));

        Assert.Null(listed.FindByGuid(KnownIdentifiers.GamePowerPlanGuid));
        Assert.Null(listed.FindByName(PlanName));
    }
}
