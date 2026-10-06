using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 即时进程优化用例（P3-2/P3-3）：以假进程适配器验证核心数守卫、掩码计算与逐进程错误处理。
/// </summary>
public sealed class RuntimeOptimizationServiceTests
{
    private sealed class FakeController : IProcessController
    {
        private readonly Dictionary<string, List<RunningProcess>> _processes = [];
        private readonly Dictionary<int, long> _affinity = [];

        public List<string> Log { get; } = [];
        public Func<int, Exception>? OnSetAffinity { get; set; }

        public void AddProcess(string name, int id, long affinity = 0b111111)
        {
            if (!_processes.TryGetValue(name, out var list))
            {
                _processes[name] = list = [];
            }

            list.Add(new RunningProcess(id, name));
            _affinity[id] = affinity;
        }

        public IReadOnlyList<RunningProcess> FindByName(string processName) =>
            _processes.TryGetValue(processName, out var list) ? list : [];

        public void SetPriority(int processId, ProcessPriorityClass priority) =>
            Log.Add($"priority:{processId}:{priority}");

        public long GetAffinityMask(int processId) => _affinity.GetValueOrDefault(processId);

        public void SetAffinityMask(int processId, long mask)
        {
            if (OnSetAffinity is { } thrower && thrower(processId) is { } ex)
            {
                throw ex;
            }

            _affinity[processId] = mask;
            Log.Add($"affinity:{processId}:{mask}");
        }
    }

    private sealed class FakeSystemInfo(int cpuCount) : ISystemInformation
    {
        public int GetLogicalProcessorCount() => cpuCount;
    }

    private static readonly AntiCheatDefinition[] AntiCheat =
    [
        new() { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle },
    ];

    private static readonly GameDefinition[] Games =
    [
        new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
    ];

    [Fact]
    public void OptimizeAntiCheat_MoreThan64LogicalProcessors_ConservativelyRefused()
    {
        var controller = new FakeController();
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(128));

        var result = service.OptimizeAntiCheat(AntiCheat);

        Assert.False(result.EnvironmentSupported);
        Assert.NotNull(result.UnsupportedReason);
        Assert.Empty(result.Items);
        Assert.Empty(controller.Log);
    }

    [Fact]
    public void OptimizeAntiCheat_RunningProcess_SetsIdlePriorityAndLastCoreMask()
    {
        var controller = new FakeController();
        controller.AddProcess("acA", 100, affinity: 0b111111);
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var result = service.OptimizeAntiCheat(AntiCheat);

        Assert.True(result.EnvironmentSupported);
        Assert.True(result.AnyProcessOptimized);
        // 8 核：最后核心掩码 = 0b10000000。
        Assert.Contains("priority:100:Idle", controller.Log);
        Assert.Contains("affinity:100:128", controller.Log);
    }

    /// <summary>ProcessPriorityClass 数值与领域枚举不同名不同值，必须按名映射（Realtime 不开放）。</summary>
    [Fact]
    public void ToProcessPriorityClass_MapsByWindowsSemantics()
    {
        Assert.Equal(ProcessPriorityClass.Idle, RuntimeOptimizationService.ToProcessPriorityClass(AntiCheatPriority.Idle));
        Assert.Equal(ProcessPriorityClass.BelowNormal, RuntimeOptimizationService.ToProcessPriorityClass(AntiCheatPriority.BelowNormal));
        Assert.Equal(ProcessPriorityClass.Normal, RuntimeOptimizationService.ToProcessPriorityClass(AntiCheatPriority.Normal));
        Assert.Equal(ProcessPriorityClass.AboveNormal, RuntimeOptimizationService.ToProcessPriorityClass(AntiCheatPriority.AboveNormal));
        Assert.Equal(ProcessPriorityClass.High, RuntimeOptimizationService.ToProcessPriorityClass(AntiCheatPriority.High));
    }

    [Fact]
    public void OptimizeAntiCheat_ProcessNotRunning_Skipped()
    {
        var controller = new FakeController();
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var result = service.OptimizeAntiCheat(AntiCheat);

        Assert.False(result.AnyProcessOptimized);
        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
    }

    /// <summary>权限拒绝/进程退出：该进程记为失败（含异常消息），其余进程继续。</summary>
    [Fact]
    public void OptimizeAntiCheat_AccessDenied_ReportsFailurePerProcess()
    {
        var controller = new FakeController();
        controller.AddProcess("acA", 100);
        controller.OnSetAffinity = _ => new InvalidOperationException("拒绝访问。");
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var result = service.OptimizeAntiCheat(AntiCheat);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Failed, item.Status);
        Assert.Contains("拒绝访问", item.Message);
        // 进程已退出形态：优先级已设置但亲和性失败 → 仍如实报告失败。
        Assert.Contains(controller.Log, l => l.StartsWith("priority:100", StringComparison.Ordinal));
    }

    [Fact]
    public void OptimizeAntiCheat_ExeSuffixStrippedForLookup()
    {
        var controller = new FakeController();
        controller.AddProcess("acA", 100);
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var result = service.OptimizeAntiCheat([new AntiCheatDefinition { Name = "反作弊A", Process = "acA.EXE", Priority = AntiCheatPriority.Idle }]);

        Assert.True(result.AnyProcessOptimized);
    }

    [Fact]
    public void OptimizeRunningGames_ClearsOnlyBit0()
    {
        var controller = new FakeController();
        controller.AddProcess("game1", 200, affinity: 0b11111111);
        var service = new GameAffinityService(controller);

        var result = service.OptimizeRunningGames(Games);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Succeeded, item.Status);
        Assert.Contains("affinity:200:254", controller.Log);
    }

    [Fact]
    public void OptimizeRunningGames_OnlyCoreZeroBound_Skipped()
    {
        var controller = new FakeController();
        controller.AddProcess("game1", 200, affinity: 0b1);
        var service = new GameAffinityService(controller);

        var result = service.OptimizeRunningGames(Games);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
        Assert.Contains("仅绑定核心0", item.Message);
    }

    [Fact]
    public void OptimizeRunningGames_NoRunningProcess_Skipped()
    {
        var controller = new FakeController();
        var service = new GameAffinityService(controller);

        var result = service.OptimizeRunningGames(Games);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
    }

    /// <summary>
    /// SYS-01 定案锁定：游戏亲和性不按逻辑处理器总数拒绝——64 位全宽掩码
    /// （&gt;64 逻辑处理器机器上主组默认掩码的形态）也只清除 bit 0，环境始终报告为受支持。
    /// </summary>
    [Fact]
    public void OptimizeRunningGames_WideMask_ClearsOnlyBit0()
    {
        var controller = new FakeController();
        const long fullWideMask = -1L; // 0xFFFFFFFFFFFFFFFF
        controller.AddProcess("game1", 200, affinity: fullWideMask);
        var service = new GameAffinityService(controller);

        var result = service.OptimizeRunningGames(Games);

        Assert.True(result.EnvironmentSupported);
        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Succeeded, item.Status);
        Assert.Equal(unchecked((long)0xFFFF_FFFF_FFFF_FFFE), controller.GetAffinityMask(200)); // 只清 bit 0
    }
}
