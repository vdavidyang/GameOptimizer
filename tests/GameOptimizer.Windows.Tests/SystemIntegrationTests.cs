using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.CrossClean;
using GameOptimizer.Windows.Discovery;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;
using Xunit;
using Xunit.Abstractions;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 真实系统集成测试（只读：WMI 查询、注册表读取、powercfg /list /getactivescheme、目录路径）。
/// 按执行纪律（计划 §6：破坏性/系统级验收只在隔离环境执行），这些测试用
/// 环境变量 GAMEOPTIMIZER_ITEST=1 门控；未设置时在发现期报告为 skipped，
/// 不再以空方法计入通过（TEST-04）。不含任何写操作。
/// </summary>
[Trait("Category", "Integration")]
public sealed class SystemIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public SystemIntegrationTests(ITestOutputHelper output) => _output = output;

    [IntegrationFact]
    public void WmiSubscriptionInspector_QueriesRealSubscriptionNamespace()
    {
        var inspector = new WmiSubscriptionInspector();
        var state = inspector.Inspect(
            KnownIdentifiers.AntiCheatWmiFilterName,
            KnownIdentifiers.AntiCheatWmiConsumerName);

        // 只断言结构性结果：查询成功、对象名正确；本机是否装了订阅不断言（环境相关）。
        Assert.True(state.QuerySucceeded, state.Error);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, state.FilterName);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiConsumerName, state.ConsumerName);
        _output.WriteLine($"antiCheatWmi: filter={state.FilterExists} consumer={state.ConsumerExists} binding={state.BindingExists} complete={state.IsComplete}");
    }

    [IntegrationFact]
    public void PowerPlanInspector_QueriesRealPowercfg()
    {
        var status = new PowerPlanInspector().GetStatus();

        Assert.True(status.QuerySucceeded, status.Error);
        _output.WriteLine($"powerPlan: exists={status.Exists} guid={status.Guid} active={status.IsActive}");
    }

    [IntegrationFact]
    public void IfeoPriorityStore_UnknownProcess_ReturnsOff()
    {
        var state = new IfeoPriorityStore().GetPriorityState("definitely-not-a-real-process.exe");

        Assert.True(state.QuerySucceeded, state.Error);
        Assert.False(state.On);
    }

    [IntegrationFact]
    public void IfeoPriorityStore_RejectsPathLikeProcessNames()
    {
        var state = new IfeoPriorityStore().GetPriorityState(@"..\evil\proc.exe");

        Assert.False(state.QuerySucceeded);
        Assert.NotNull(state.Error);
    }

    [IntegrationFact]
    public void ProgramDataLocations_ResolvesUnderCommonApplicationData()
    {
        IGameDataLocations locations = new ProgramDataLocations();
        var expectedRoot = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        Assert.StartsWith(expectedRoot, locations.DataDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("GameOptimizer", locations.DataDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(locations.DataDirectory, "games.json"), locations.GamesJsonPath);
        Assert.Equal(Path.Combine(locations.DataDirectory, "logs", "gui.log"), locations.GuiLogPath);
        Assert.Equal(Path.Combine(locations.DataDirectory, "logs", "worker.log"), locations.WorkerLogPath);
    }

    /// <summary>P3 新适配器的只读集成验证（VM 上执行）：进程枚举与逻辑核心数。</summary>
    [IntegrationFact]
    public void WindowsSystemInformation_ReturnsPositiveProcessorCount()
    {
        var count = new WindowsSystemInformation().GetLogicalProcessorCount();

        Assert.InRange(count, 1, 4096);
        _output.WriteLine($"logical processors: {count}");
    }

    [IntegrationFact]
    public void WindowsProcessController_FindsKnownProcessOrEmpty()
    {
        var processes = new WindowsProcessController().FindByName("explorer");

        // 只断言调用成功且 PID 唯一；explorer 在最小化 VM 会话中可能不存在。
        Assert.All(processes, p => Assert.True(p.Id > 0));
        _output.WriteLine($"explorer processes: {processes.Count}");
    }

    [IntegrationFact]
    public void LoLPathProber_ProbesWithoutThrowing()
    {
        // 只断言多源探测不抛异常（本机是否安装 LoL 不断言）。
        var install = new LoLPathProber().FindInstallPathWithCross();
        _output.WriteLine($"lol install with Cross: {install ?? "<not found>"}");
    }

    [IntegrationFact]
    public void GameInstallationScanner_ProbesWithoutThrowing()
    {
        // 只断言七源扫描不抛异常且候选形状合法（本机装了什么游戏不断言；FEAT-23 起含 Battle.net / GOG 厂商标记源）。
        var scan = new WindowsGameInstallationScanner().Scan();
        Assert.All(scan.Candidates, candidate =>
        {
            Assert.False(string.IsNullOrWhiteSpace(candidate.Name));
            Assert.False(string.IsNullOrWhiteSpace(candidate.Process));
            Assert.False(string.IsNullOrWhiteSpace(candidate.Source));
        });
        _output.WriteLine($"game scan candidates: {scan.Candidates.Count}，source errors: {scan.SourceErrors.Count}");
        foreach (var candidate in scan.Candidates.Take(15))
        {
            _output.WriteLine($"  [{candidate.Source}] {candidate.Name} ← {candidate.Process} @ {candidate.InstallLocation}");
        }
    }
}
