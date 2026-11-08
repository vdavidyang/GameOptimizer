using GameOptimizer.Core.Optimization;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Worker.Tests;

/// <summary>
/// <see cref="WorkerUseCases"/> 即时优化装配冒烟（FEAT-15）：锁定"策略端口 + 拓扑探针"接进
/// <see cref="RuntimeOptimizationService"/> / <see cref="GameAffinityService"/> 的真实装配不因缺省
/// 参数而断裂。空目标列表的端到端只触发两次只读系统查询（策略偏好注册表读取、逻辑处理器数），
/// 不触碰任何进程与系统写入；断言不依赖机器事实（核心数 / 是否混合架构），在任意 Windows 机器确定性通过。
/// </summary>
public sealed class WorkerUseCasesTests
{
    [Fact]
    public void OptimizeAntiCheat_EmptyTargets_WiredAssemblyCompletesWithoutTouches()
    {
        var useCases = new WorkerUseCases(
            new ProgramDataLocations(Path.Combine(Path.GetTempPath(), "GameOptimizerWorkerUseCaseTests")));

        var result = useCases.OptimizeAntiCheat([]);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.AppliedCount);
    }

    [Fact]
    public void OptimizeGameAffinity_EmptyTargets_WiredAssemblyCompletesWithoutTouches()
    {
        var useCases = new WorkerUseCases(
            new ProgramDataLocations(Path.Combine(Path.GetTempPath(), "GameOptimizerWorkerUseCaseTests")));

        var result = useCases.OptimizeGameAffinity([]);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.AppliedCount);
    }
}
