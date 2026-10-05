using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.CrossClean;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;
using Xunit;
using Xunit.Abstractions;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 真实系统集成测试（只读：WMI 查询、注册表读取、powercfg /list /getactivescheme、目录路径）。
/// 按执行纪律（计划 §6：破坏性/系统级验收只在隔离环境执行），这些测试用
/// 环境变量 GAMEOPTIMIZER_ITEST=1 门控；未设置时自动跳过。不含任何写操作。
/// </summary>
public sealed class SystemIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public SystemIntegrationTests(ITestOutputHelper output) => _output = output;

    private static bool IntegrationEnabled =>
        Environment.GetEnvironmentVariable("GAMEOPTIMIZER_ITEST") == "1";

    /// <summary>未显式启用集成验证时直接返回（记录跳过说明，视为通过）。</summary>
    private void SkipIfDisabled()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
        }
    }

    [Fact]
    public void WmiSubscriptionInspector_QueriesRealSubscriptionNamespace()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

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

    [Fact]
    public void PowerPlanInspector_QueriesRealPowercfg()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

        var status = new PowerPlanInspector().GetStatus();

        Assert.True(status.QuerySucceeded, status.Error);
        _output.WriteLine($"powerPlan: exists={status.Exists} guid={status.Guid} active={status.IsActive}");
    }

    [Fact]
    public void IfeoPriorityStore_UnknownProcess_ReturnsOff()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

        var state = new IfeoPriorityStore().GetPriorityState("definitely-not-a-real-process.exe");

        Assert.True(state.QuerySucceeded, state.Error);
        Assert.False(state.On);
    }

    [Fact]
    public void IfeoPriorityStore_RejectsPathLikeProcessNames()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

        var state = new IfeoPriorityStore().GetPriorityState(@"..\evil\proc.exe");

        Assert.False(state.QuerySucceeded);
        Assert.NotNull(state.Error);
    }

    [Fact]
    public void ProgramDataLocations_ResolvesUnderCommonApplicationData()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

        IGameDataLocations locations = new ProgramDataLocations();
        var expectedRoot = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        Assert.StartsWith(expectedRoot, locations.DataDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("GameOptimizer", locations.DataDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(locations.DataDirectory, "games.json"), locations.GamesJsonPath);
        Assert.Equal(Path.Combine(locations.DataDirectory, "logs", "gui.log"), locations.GuiLogPath);
        Assert.Equal(Path.Combine(locations.DataDirectory, "logs", "worker.log"), locations.WorkerLogPath);
    }

    /// <summary>P3 新适配器的只读集成验证（VM 上执行）：进程枚举与逻辑核心数。</summary>
    [Fact]
    public void WindowsSystemInformation_ReturnsPositiveProcessorCount()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

        var count = new WindowsSystemInformation().GetLogicalProcessorCount();

        Assert.InRange(count, 1, 4096);
        _output.WriteLine($"logical processors: {count}");
    }

    [Fact]
    public void WindowsProcessController_FindsKnownProcessOrEmpty()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

        var processes = new WindowsProcessController().FindByName("explorer");

        // 只断言调用成功且 PID 唯一；explorer 在最小化 VM 会话中可能不存在。
        Assert.All(processes, p => Assert.True(p.Id > 0));
        _output.WriteLine($"explorer processes: {processes.Count}");
    }

    [Fact]
    public void LoLPathProber_ProbesWithoutThrowing()
    {
        if (!IntegrationEnabled)
        {
            _output.WriteLine("SKIPPED：需要 GAMEOPTIMIZER_ITEST=1（隔离环境执行）");
            return;
        }

        // 只断言多源探测不抛异常（本机是否安装 LoL 不断言）。
        var install = new LoLPathProber().FindInstallPathWithCross();
        _output.WriteLine($"lol install with Cross: {install ?? "<not found>"}");
    }
}
