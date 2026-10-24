using GameOptimizer.Core.Domain;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// PowerPlanInspector 的结构化查询通道回归（PWR-03）：/list 或 /getactivescheme 失败（退出码非 0 / 运行层超时 /
/// 启动异常）都折算为 <see cref="PowerPlanStatus.Failed"/>，检查器对调用方不再抛异常；
/// 查询成功时按固定 GUID 识别，并如实标注同名但 GUID 不同的外部方案。powercfg 以注入替身提供，不触真实电源计划。
/// </summary>
public sealed class PowerPlanInspectorTests
{
    private static readonly string GameGuid = KnownIdentifiers.GamePowerPlanGuid;
    private const string GameName = KnownIdentifiers.PowerPlanName;
    private const string ForeignGuid = "11111111-2222-3333-4444-555555555555";
    private const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";

    [Fact]
    public void GetStatus_ListExitCodeNonZero_ReturnsStructuredFailureInsteadOfThrowing()
    {
        var inspector = new PowerPlanInspector(Runner(new PowerCfgRunResult(1, string.Empty, "拒绝访问。")));

        var status = inspector.GetStatus();

        Assert.False(status.QuerySucceeded);
        Assert.False(status.Exists);
        Assert.Null(status.IsActive);
        Assert.Contains("powercfg /list 退出码 1", status.Error);
        Assert.Contains("拒绝访问", status.Error);
    }

    [Fact]
    public void GetStatus_ListRunLayerFailure_ReturnsStructuredFailure()
    {
        var inspector = new PowerPlanInspector(
            Runner(new PowerCfgRunResult(-1, string.Empty, string.Empty, "powercfg.exe 在 30 秒内未退出，已终止进程树")));

        var status = inspector.GetStatus();

        Assert.False(status.QuerySucceeded);
        Assert.Contains("powercfg /list 未能执行", status.Error);
        Assert.Contains("已终止进程树", status.Error);
    }

    [Fact]
    public void GetStatus_ActiveSchemeFails_ReturnsStructuredFailure()
    {
        var list = new PowerCfgRunResult(0, ListOutput((GameGuid, GameName, true)), string.Empty);
        var active = new PowerCfgRunResult(5, string.Empty, "堆栈溢出");
        var inspector = new PowerPlanInspector(Runner(list, active));

        var status = inspector.GetStatus();

        Assert.False(status.QuerySucceeded);
        Assert.Contains("powercfg /getactivescheme 退出码 5", status.Error);
        Assert.Contains("堆栈溢出", status.Error);
    }

    [Fact]
    public void GetStatus_RunnerThrows_ReturnsStructuredFailure()
    {
        var inspector = new PowerPlanInspector(_ => throw new InvalidOperationException("无法启动 powercfg 进程。"));

        var status = inspector.GetStatus();

        Assert.False(status.QuerySucceeded);
        Assert.Contains("无法启动 powercfg 进程", status.Error);
    }

    [Fact]
    public void GetStatus_GamePlanExists_ReportsGuidNameAndActiveState()
    {
        var list = new PowerCfgRunResult(0, ListOutput((BalancedGuid, "平衡", false), (GameGuid, GameName, true)), string.Empty);
        var active = new PowerCfgRunResult(0, ActiveOutput(GameGuid, GameName), string.Empty);
        var inspector = new PowerPlanInspector(Runner(list, active));

        var status = inspector.GetStatus();

        Assert.True(status.QuerySucceeded, status.Error);
        Assert.True(status.Exists);
        Assert.Equal(GameGuid, status.Guid);
        Assert.Equal(GameName, status.Name);
        Assert.True(status.IsActive);
    }

    [Fact]
    public void GetStatus_ForeignSameNamePlan_ReportsForeignGuidWithoutTakingOver()
    {
        var list = new PowerCfgRunResult(0, ListOutput((ForeignGuid, GameName, false)), string.Empty);
        var active = new PowerCfgRunResult(0, ActiveOutput(BalancedGuid, "平衡"), string.Empty);
        var inspector = new PowerPlanInspector(Runner(list, active));

        var status = inspector.GetStatus();

        Assert.True(status.QuerySucceeded, status.Error);
        Assert.False(status.Exists); // 按固定 GUID 识别：同名外部方案不算本工具方案
        Assert.Null(status.Guid);
        Assert.Equal(ForeignGuid, status.ForeignSameNameGuid);
    }

    [Fact]
    public void GetStatus_UnparseableActiveOutput_ReportsExistingPlanNotActive()
    {
        var list = new PowerCfgRunResult(0, ListOutput((GameGuid, GameName, false)), string.Empty);
        var active = new PowerCfgRunResult(0, "无法识别的输出", string.Empty);
        var inspector = new PowerPlanInspector(Runner(list, active));

        var status = inspector.GetStatus();

        Assert.True(status.QuerySucceeded, status.Error);
        Assert.True(status.Exists);
        Assert.False(status.IsActive);
    }

    [Fact]
    public void GetStatus_QueriesListThenActiveSchemeWithArgumentList()
    {
        var commands = new List<IReadOnlyList<string>>();
        var inspector = new PowerPlanInspector(arguments =>
        {
            commands.Add(arguments);
            return arguments[0] == "/list"
                ? new PowerCfgRunResult(0, ListOutput((GameGuid, GameName, true)), string.Empty)
                : new PowerCfgRunResult(0, ActiveOutput(GameGuid, GameName), string.Empty);
        });

        _ = inspector.GetStatus();

        Assert.Equal(2, commands.Count);
        Assert.Equal(["/list"], commands[0]);
        Assert.Equal(["/getactivescheme"], commands[1]);
    }

    /// <summary>按命令分派的 powercfg 替身：/list 返回预设结果，其他命令返回 activeRun（默认空输出）。</summary>
    private static Func<IReadOnlyList<string>, PowerCfgRunResult> Runner(
        PowerCfgRunResult listRun,
        PowerCfgRunResult? activeRun = null) =>
        arguments => arguments[0] == "/list" ? listRun : activeRun ?? new PowerCfgRunResult(0, string.Empty, string.Empty);

    private static string ListOutput(params (string Guid, string Name, bool Active)[] schemes) =>
        string.Join("\r\n", schemes.Select(s => $"电源方案 GUID: {s.Guid}  ({s.Name}){(s.Active ? " *" : string.Empty)}")) + "\r\n";

    private static string ActiveOutput(string guid, string name) =>
        $"电源方案 GUID: {guid}  ({name})\r\n";
}
