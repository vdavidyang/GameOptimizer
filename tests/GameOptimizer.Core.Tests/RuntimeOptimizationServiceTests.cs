using System.Diagnostics;
using GameOptimizer.Core.Events;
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

        /// <summary>对指定进程名的枚举注入异常（进程枚举失败分支）。</summary>
        public Func<string, Exception?>? OnFindByName { get; set; }

        public void AddProcess(string name, int id, long affinity = 0b111111, DateTimeOffset? startTime = null)
        {
            if (!_processes.TryGetValue(name, out var list))
            {
                _processes[name] = list = [];
            }

            list.Add(new RunningProcess(id, name, startTime));
            _affinity[id] = affinity;
        }

        public IReadOnlyList<RunningProcess> FindByName(string processName)
        {
            if (OnFindByName is { } thrower && thrower(processName) is { } failure)
            {
                throw failure;
            }

            return _processes.TryGetValue(processName, out var list) ? list : [];
        }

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

    /// <summary>"未运行"是确认过的无事可做：跳过 + "未找到"文案。</summary>
    [Fact]
    public void OptimizeAntiCheat_ProcessNotRunning_Skipped()
    {
        var controller = new FakeController();
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var result = service.OptimizeAntiCheat(AntiCheat);

        Assert.False(result.AnyProcessOptimized);
        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
        Assert.Contains("未找到进程", item.Message);
        Assert.Equal(OptimizationReason.ProcessNotRunning, Assert.Single(item.Actions).Explanation.Reason);
    }

    /// <summary>
    /// ERR-01：枚举失败是"无法判定"，不是"进程不存在"——单独状态 + 枚举失败文案，
    /// 且不触碰任何进程（旧实现吞异常后只能显示"未找到进程"，把排障方向带偏）。
    /// </summary>
    [Fact]
    public void OptimizeAntiCheat_EnumerationFailure_ReportsEnumerationFailed()
    {
        var controller = new FakeController { OnFindByName = _ => new InvalidOperationException("拒绝访问。") };
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var result = service.OptimizeAntiCheat(AntiCheat);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.EnumerationFailed, item.Status);
        Assert.Equal(OptimizationReason.EnumerationFailed, Assert.Single(item.Actions).Explanation.Reason);
        Assert.Contains("进程枚举失败", item.Message);
        Assert.Contains("拒绝访问", item.Message);
        Assert.DoesNotContain("未找到", item.Message);
        Assert.Empty(controller.Log);
        // 环境仍然受支持：枚举失败是逐目标结局，不是结构性拒绝。
        Assert.True(result.EnvironmentSupported);
    }

    /// <summary>枚举失败只影响对应目标，其余目标继续优化。</summary>
    [Fact]
    public void OptimizeAntiCheat_EnumerationFailure_OtherTargetsContinue()
    {
        var controller = new FakeController();
        controller.AddProcess("acB", 200);
        controller.OnFindByName = name => name == "acA" ? new InvalidOperationException("拒绝访问。") : null;
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var result = service.OptimizeAntiCheat(
        [
            new AntiCheatDefinition { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle },
            new AntiCheatDefinition { Name = "反作弊B", Process = "acB.exe", Priority = AntiCheatPriority.Idle },
        ]);

        Assert.Equal(OperationStatus.EnumerationFailed, result.Items.Single(i => i.Target == "反作弊A").Status);
        Assert.Equal(OperationStatus.Succeeded, result.Items.Single(i => i.Target == "反作弊B").Status);
        Assert.Equal(1, result.AppliedCount);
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
        Assert.Equal([OptimizationAction.Priority, OptimizationAction.Affinity], item.Actions.Select(a => a.Explanation.Action));
        Assert.Equal([OptimizationReason.Applied, OptimizationReason.AccessFailed], item.Actions.Select(a => a.Explanation.Reason));
        Assert.All(item.Actions, action => Assert.InRange(action.Explanation.DurationMs!.Value, 0, 86_400_000));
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
        Assert.Equal(OptimizationReason.EmptyAffinity, Assert.Single(item.Actions).Explanation.Reason);
    }

    /// <summary>相关性分支与反作弊分支同一状态语义：枚举失败不是"未找到"（ERR-01）。</summary>
    [Fact]
    public void OptimizeRunningGames_EnumerationFailure_ReportsEnumerationFailed()
    {
        var controller = new FakeController { OnFindByName = _ => new InvalidOperationException("拒绝访问。") };
        var service = new GameAffinityService(controller);

        var result = service.OptimizeRunningGames(Games);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.EnumerationFailed, item.Status);
        Assert.Equal(OptimizationReason.EnumerationFailed, Assert.Single(item.Actions).Explanation.Reason);
        Assert.Contains("进程枚举失败", item.Message);
        Assert.DoesNotContain("未找到", item.Message);
        Assert.True(result.EnvironmentSupported);
    }

    [Fact]
    public void OptimizeRunningGames_NoRunningProcess_Skipped()
    {
        var controller = new FakeController();
        var service = new GameAffinityService(controller);

        var result = service.OptimizeRunningGames(Games);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
        Assert.Contains("未找到运行中的进程", item.Message);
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

    // ---- SEC-05 运行时纵深防御：受保护进程 / 路径形态进程名绝不触碰 ----

    [Fact]
    public void OptimizeAntiCheat_ProtectedProcess_FailsWithoutTouchingProcess()
    {
        var controller = new FakeController();
        controller.AddProcess("lsass", 100);
        controller.AddProcess("acA", 200);
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var result = service.OptimizeAntiCheat([
            new AntiCheatDefinition { Name = "注入的登录进程", Process = "lsass.exe", Priority = AntiCheatPriority.Idle },
            new AntiCheatDefinition { Name = "安全反作弊", Process = "acA.exe", Priority = AntiCheatPriority.Idle },
        ]);

        Assert.Equal(OperationStatus.Failed, result.Items.Single(i => i.Target == "注入的登录进程").Status);
        Assert.Contains("关键系统进程", result.Items.Single(i => i.Target == "注入的登录进程").Message);
        // 只有安全目标被调整：受保护进程的日志里不存在任何写入。
        Assert.DoesNotContain(controller.Log, l => l.Contains(":100:", StringComparison.Ordinal));
        Assert.True(result.AnyProcessOptimized);
    }

    [Fact]
    public void OptimizeRunningGames_ProtectedGame_FailsWithoutTouchingProcess()
    {
        var controller = new FakeController();
        controller.AddProcess("lsass", 300, affinity: 0b11111111);
        var service = new GameAffinityService(controller);

        var result = service.OptimizeRunningGames([
            new GameDefinition { Name = "注入的登录进程", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ]);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Failed, item.Status);
        Assert.Contains("关键系统进程", item.Message);
        Assert.Equal(OptimizationReason.TargetRejected, Assert.Single(item.Actions).Explanation.Reason);
        Assert.Empty(controller.Log);
    }

    // ---- FEAT-37 启动时延：仅成功动作记录，启动时间不可读如实缺席 ----

    [Fact]
    public void OptimizeAntiCheat_ProcessStartTimeKnown_RecordsLatencyOnSuccessfulActions()
    {
        var controller = new FakeController();
        controller.AddProcess("acA", 100, startTime: DateTimeOffset.Now.AddHours(-1));
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var item = Assert.Single(service.OptimizeAntiCheat(AntiCheat).Items);

        Assert.Equal(2, item.Actions.Count);
        Assert.All(item.Actions, action =>
            Assert.InRange(action.Explanation.StartupToActionMs!.Value, 3_599_000, 3_601_000));
    }

    [Fact]
    public void OptimizeAntiCheat_ProcessStartTimeUnknown_OmitsLatency()
    {
        var controller = new FakeController();
        controller.AddProcess("acA", 100);
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var item = Assert.Single(service.OptimizeAntiCheat(AntiCheat).Items);

        Assert.Equal(OperationStatus.Succeeded, item.Status);
        Assert.All(item.Actions, action => Assert.Null(action.Explanation.StartupToActionMs));
    }

    [Fact]
    public void OptimizeAntiCheat_AffinityFailure_LatencyOnlyOnSucceededPriority()
    {
        var controller = new FakeController();
        controller.AddProcess("acA", 100, startTime: DateTimeOffset.Now.AddHours(-1));
        controller.OnSetAffinity = _ => new InvalidOperationException("拒绝访问");
        var service = new RuntimeOptimizationService(controller, new FakeSystemInfo(8));

        var item = Assert.Single(service.OptimizeAntiCheat(AntiCheat).Items);

        Assert.Equal(OperationStatus.Failed, item.Status);
        var priority = Assert.Single(item.Actions, action => action.Explanation.Action == OptimizationAction.Priority);
        var affinity = Assert.Single(item.Actions, action => action.Explanation.Action == OptimizationAction.Affinity);
        Assert.NotNull(priority.Explanation.StartupToActionMs);
        // 失败动作不记录"生效"时延（未生效）。
        Assert.Null(affinity.Explanation.StartupToActionMs);
    }

    [Fact]
    public void OptimizeRunningGames_ProcessStartTimeKnown_RecordsLatency()
    {
        var controller = new FakeController();
        controller.AddProcess("game1", 200, startTime: DateTimeOffset.Now.AddHours(-1));
        var service = new GameAffinityService(controller);

        var item = Assert.Single(service.OptimizeRunningGames(Games).Items);

        var action = Assert.Single(item.Actions);
        Assert.InRange(action.Explanation.StartupToActionMs!.Value, 3_599_000, 3_601_000);
    }
}
