using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏进程 CPU 相关性即时优化用例（P3-3，系统行为与旧版实现一致）：
/// 对游戏列表中正在运行的进程，读取当前亲和性掩码并仅清除 bit 0（首核位），
/// 其余核心保持系统默认分配不变（取消首核绑定，而非强制重绑其他核心）。
/// 处理器组策略（工程评审 SYS-01 定案）：本用例不按逻辑处理器总数拒绝——
/// 掩码由系统报告、按主处理器组解释，清除 bit 0 写回的是原掩码的严格子集，不跨组构造掩码；
/// 读取失败（Win10 线程跨组 / Win11 显式钉核出主组时 Win32 API 失败）与写入失败逐进程如实报告。
/// 按核心数构造掩码的反作弊末核绑定不在本例外内，超 64 逻辑处理器仍保守拒绝，
/// 见 <see cref="RuntimeOptimizationService"/>。
/// 当前仅绑定首核的进程跳过（移除后将无可用核心）；进程退出 / 权限拒绝逐进程报告；
/// 进程枚举失败记为 <see cref="Operations.OperationStatus.EnumerationFailed"/>（不是"未找到"，ERR-01）。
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
            // SEC-05 纵深防御：手工编辑 games.json 留下的受保护进程 / 路径形态进程名，也绝不调整其亲和性。
            if (ProcessTargetPolicy.DescribeRejection(game.Process) is { } rejection)
            {
                items.Add(new ProcessOptimizationResult(game.Name, 0, Operations.OperationStatus.Failed, rejection));
                continue;
            }

            var processName = RuntimeOptimizationService.StripExeSuffix(game.Process);
            IReadOnlyList<RunningProcess> running;
            try
            {
                running = _processes.FindByName(processName);
            }
            catch (Exception ex)
            {
                // 访问失败不能折算成"进程不存在"（ERR-01，与反作弊分支同一状态语义）。
                items.Add(new ProcessOptimizationResult(
                    game.Name, 0, Operations.OperationStatus.EnumerationFailed, $"进程枚举失败：{ex.Message}"));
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
