using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏进程 CPU 相关性即时优化用例（P3-3，对齐 PS 版 Optimize-GameAffinity 的系统行为）：
/// 对游戏列表中正在运行的进程，读取当前亲和性掩码并仅清除"核心 0"对应的 bit 0，
/// 其余核心保持系统默认分配不变（取消第 0 核绑定，而非强制重绑其他核心；
/// 该方式天然兼容处理器组/超 64 核场景——掩码只作用于主组，与 PS 版行为一致）。
/// 当前仅绑定核心 0 的进程跳过（移除后将无可用核心）；进程退出 / 权限拒绝逐进程报告。
/// </summary>
public sealed class GameAffinityService
{
    private readonly IProcessController _processes;

    public GameAffinityService(IProcessController processes) => _processes = processes;

    public RuntimeOptimizationResult OptimizeRunningGames(IReadOnlyList<GameDefinition> games)
    {
        var items = new List<ProcessOptimizationResult>();

        foreach (var game in games)
        {
            var processName = RuntimeOptimizationService.StripExeSuffix(game.Process);
            IReadOnlyList<RunningProcess> running;
            try
            {
                running = _processes.FindByName(processName);
            }
            catch (Exception ex)
            {
                items.Add(new ProcessOptimizationResult(game.Name, 0, Operations.OperationStatus.Failed, ex.Message));
                continue;
            }

            if (running.Count == 0)
            {
                items.Add(new ProcessOptimizationResult(game.Name, 0, Operations.OperationStatus.Skipped, $"未找到运行中的进程 {processName}"));
                continue;
            }

            foreach (var process in running)
            {
                try
                {
                    var currentMask = _processes.GetAffinityMask(process.Id);
                    var newMask = currentMask & ~1L;
                    if (newMask == 0)
                    {
                        items.Add(new ProcessOptimizationResult(
                            game.Name, process.Id, Operations.OperationStatus.Skipped,
                            "当前仅绑定核心0，移除后将无可用核心"));
                        continue;
                    }

                    _processes.SetAffinityMask(process.Id, newMask);
                    items.Add(new ProcessOptimizationResult(
                        game.Name, process.Id, Operations.OperationStatus.Succeeded, "已取消核心0绑定（保留其余核心）"));
                }
                catch (Exception ex)
                {
                    items.Add(new ProcessOptimizationResult(game.Name, process.Id, Operations.OperationStatus.Failed, ex.Message));
                }
            }
        }

        return new RuntimeOptimizationResult(EnvironmentSupported: true, UnsupportedReason: null, items);
    }
}
