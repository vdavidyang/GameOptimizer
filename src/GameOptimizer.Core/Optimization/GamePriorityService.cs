using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏 IFEO 优先级批量/单项设置与删除用例（P3-1）。
/// 系统访问全部经由 <see cref="IProcessPriorityStore"/>（Windows 注册表适配器），本用例只做编排与统计。
/// </summary>
public sealed class GamePriorityService
{
    private readonly IProcessPriorityStore _store;
    private readonly BaselineSnapshotGuard? _baselineGuard;

    public GamePriorityService(IProcessPriorityStore store, BaselineSnapshotGuard? baselineGuard = null) =>
        (_store, _baselineGuard) = (store, baselineGuard);

    /// <summary>按游戏列表逐项写入 IFEO 优先级（语义对齐 旧版实现 Set-AllGamePriorities）。</summary>
    public BatchOperationResult SetAll(IReadOnlyList<GameDefinition> games)
    {
        // FEAT-14：整批写入前只确保一次基线快照（单项写入路径各自确保，已存在则零写入）。
        var baseline = _baselineGuard?.Ensure();
        var items = new List<OperationItemResult>();
        foreach (var game in games)
        {
            items.Add(SetPriority(game.Name, game.Process, game.Cpu, game.Io));
        }

        var batch = new BatchOperationResult(items);
        return baseline is null ? batch : batch with { Baseline = baseline };
    }

    public OperationItemResult SetSingle(GameDefinition game)
    {
        // FEAT-14：单游戏开关的 IFEO 写入前确保基线快照（与批量写入同一结局结构）。
        var baseline = _baselineGuard?.Ensure();
        var item = SetPriority(game.Name, game.Process, game.Cpu, game.Io);
        return baseline is null ? item : item with { Baseline = baseline };
    }

    /// <summary>自定义进程设置（语义对齐 旧版实现 Set-CustomGamePriority 静默分支：先校验再写入）。</summary>
    public OperationItemResult SetCustom(string processName, CpuPriority cpu, IoPriority io, string? displayName = null)
    {
        var probe = new GameDefinition { Name = displayName ?? processName, Process = processName, Cpu = cpu, Io = io };
        if (!GameSettingsValidator.IsValid(probe))
        {
            return OperationItemResult.Failure(processName, "无效输入：进程名不得为空，CPU 优先级须为 1-6，I/O 优先级须为 0-3");
        }

        var baseline = _baselineGuard?.Ensure();
        var item = SetPriority(probe.Name, probe.Process, probe.Cpu, probe.Io);
        return baseline is null ? item : item with { Baseline = baseline };
    }

    /// <summary>按游戏列表逐项删除并精确恢复（NotOwned 计为跳过，不算失败；对齐 旧版实现 Remove-AllGamePriorities 统计）。</summary>
    public BatchOperationResult RemoveAll(IReadOnlyList<GameDefinition> games)
    {
        var items = new List<OperationItemResult>();
        foreach (var game in games)
        {
            var result = _store.RemovePriority(game.Process);
            items.Add(result.Status switch
            {
                PriorityRemovalStatus.Removed => OperationItemResult.Success(game.Name, "已恢复/移除本工具写入的优先级"),
                PriorityRemovalStatus.NotOwned => OperationItemResult.Skipped(game.Name, "本工具未设置过该进程的优先级，未做修改"),
                _ => OperationItemResult.Failure(game.Name, result.Error ?? "删除失败"),
            });
        }

        return new BatchOperationResult(items);
    }

    public PriorityRemovalResult RemoveSingle(string processName) => _store.RemovePriority(processName);

    /// <summary>
    /// 读取单个游戏现网的 IFEO 优先级事实并按该游戏的目标值归类所有权（OC-01 的只读 pre-state 面）：
    /// 一键全开据此判定哪些条目一键前已处于本工具目标状态。适配器只提供事实，归类在 Core 完成（IFEO-01）。
    /// </summary>
    public GamePriorityStatus InspectPriority(GameDefinition game) =>
        _store.GetPriorityState(game.Process).Classify(game.Cpu, game.Io);

    private OperationItemResult SetPriority(string displayName, string processName, CpuPriority cpu, IoPriority io)
    {
        // SEC-05 纵深防御：手工编辑 games.json 留下的受保护进程 / 路径形态进程名，也绝不在 IFEO 写入。
        if (ProcessTargetPolicy.DescribeRejection(processName) is { } rejection)
        {
            return OperationItemResult.Failure(displayName, rejection);
        }

        var result = _store.SetPriority(processName, cpu, io);
        return result.Succeeded
            ? OperationItemResult.Success(displayName, $"已设置 {processName} 的 CPU/I/O 优先级")
            : OperationItemResult.Failure(displayName, result.Error ?? "设置失败");
    }
}
