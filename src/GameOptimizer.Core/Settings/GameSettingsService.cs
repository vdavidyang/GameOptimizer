using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 游戏 / 反作弊列表用例（P3-1，反作弊增补与批量形态为 FEAT-02）：所有变更先经统一校验，
/// 再经 <see cref="IGameSettingsStore"/> 原子持久化。校验失败与重复进程名返回明确错误，不做静默修正。
/// 批量形态逐条走单项用例（校验、去重与原子保存完全同源），逐条折算结果。
/// </summary>
public sealed class GameSettingsService
{
    private readonly IGameSettingsStore _store;

    public GameSettingsService(IGameSettingsStore store) => _store = store;

    public SettingsLoadResult Load() => _store.Load();

    /// <summary>新增游戏；进程名与既有条目重复时拒绝（P5 校验错误要求的服务端实现）。</summary>
    public SettingsSaveResult AddGame(GameDefinition game)
    {
        if (!GameSettingsValidator.IsValid(game))
        {
            return SettingsSaveResult.Fail("游戏条目无效：Name/Process 不得为空，Cpu 须为 1-6，Io 须为 0-3");
        }

        return UpdateCurrent(settings =>
        {
            if (HasProcess(settings.Games, game.Process))
            {
                return SettingsSaveResult.Fail($"已存在相同进程名的游戏条目：{game.Process}");
            }

            settings.Games.Add(game);
            return SettingsSaveResult.Ok;
        });
    }

    /// <summary>新增反作弊条目；校验与去重语义与 <see cref="AddGame"/> 相同（FEAT-02 的增补用例）。</summary>
    public SettingsSaveResult AddAntiCheat(AntiCheatDefinition antiCheat)
    {
        if (!GameSettingsValidator.IsValid(antiCheat))
        {
            return SettingsSaveResult.Fail("反作弊条目无效：Name/Process 不得为空，Priority 须为 0-4");
        }

        return UpdateCurrent(settings =>
        {
            if (HasProcess(settings.AntiCheat, antiCheat.Process))
            {
                return SettingsSaveResult.Fail($"已存在相同进程名的反作弊条目：{antiCheat.Process}");
            }

            settings.AntiCheat.Add(antiCheat);
            return SettingsSaveResult.Ok;
        });
    }

    /// <summary>
    /// 批量新增游戏（预设库"添加预设"的入口，FEAT-02）：逐条经 <see cref="AddGame"/> 复用校验、
    /// 去重与原子保存，结果逐条折算——无效条目与保存失败按失败报告，重复进程名按"已存在"跳过
    /// （跳过不是错误，但也不是成功），已成功的条目不回滚（每条各自原子落盘）。
    /// </summary>
    public BatchOperationResult AddGames(IReadOnlyList<GameDefinition> games)
    {
        var items = games.Select(AddOneGame).ToList();
        return new BatchOperationResult(items);
    }

    /// <summary>批量新增反作弊条目；折算语义与 <see cref="AddGames"/> 相同（FEAT-02）。</summary>
    public BatchOperationResult AddAntiCheats(IReadOnlyList<AntiCheatDefinition> antiCheat)
    {
        var items = antiCheat.Select(AddOneAntiCheat).ToList();
        return new BatchOperationResult(items);
    }

    private OperationItemResult AddOneGame(GameDefinition game)
    {
        var target = string.IsNullOrWhiteSpace(game.Name) ? game.Process : game.Name;
        var save = AddGame(game);
        if (save.Succeeded)
        {
            return OperationItemResult.Success(target, $"已添加 {game.Process}");
        }

        if (!GameSettingsValidator.IsValid(game))
        {
            return OperationItemResult.Failure(target, save.Error ?? "游戏条目无效");
        }

        // 非校验原因的失败只有两种：重复进程名（当前列表即可判定，按跳过报告）与保存失败（按失败报告）。
        // 拒绝原因文案复用 AddGame 的返回，不另造一套。
        return HasProcess(_store.Load().Settings.Games, game.Process)
            ? OperationItemResult.Skipped(target, save.Error ?? $"已存在相同进程名的游戏条目：{game.Process}")
            : OperationItemResult.Failure(target, save.Error ?? "保存失败");
    }

    private OperationItemResult AddOneAntiCheat(AntiCheatDefinition antiCheat)
    {
        var target = string.IsNullOrWhiteSpace(antiCheat.Name) ? antiCheat.Process : antiCheat.Name;
        var save = AddAntiCheat(antiCheat);
        if (save.Succeeded)
        {
            return OperationItemResult.Success(target, $"已添加 {antiCheat.Process}");
        }

        if (!GameSettingsValidator.IsValid(antiCheat))
        {
            return OperationItemResult.Failure(target, save.Error ?? "反作弊条目无效");
        }

        return HasProcess(_store.Load().Settings.AntiCheat, antiCheat.Process)
            ? OperationItemResult.Skipped(target, save.Error ?? $"已存在相同进程名的反作弊条目：{antiCheat.Process}")
            : OperationItemResult.Failure(target, save.Error ?? "保存失败");
    }

    /// <summary>按进程名更新游戏（名称与优先级）；目标不存在时拒绝。</summary>
    public SettingsSaveResult UpdateGame(string process, GameDefinition updated)
    {
        if (!GameSettingsValidator.IsValid(updated))
        {
            return SettingsSaveResult.Fail("游戏条目无效：Name/Process 不得为空，Cpu 须为 1-6，Io 须为 0-3");
        }

        return UpdateCurrent(settings =>
        {
            var index = settings.Games.FindIndex(g => string.Equals(g.Process, process, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return SettingsSaveResult.Fail($"未找到进程名为 {process} 的游戏条目");
            }

            var duplicate = settings.Games.Any(g =>
                !string.Equals(g.Process, process, StringComparison.OrdinalIgnoreCase)
                && string.Equals(g.Process, updated.Process, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
            {
                return SettingsSaveResult.Fail($"已存在相同进程名的其他游戏条目：{updated.Process}");
            }

            settings.Games[index] = updated;
            return SettingsSaveResult.Ok;
        });
    }

    /// <summary>按进程名删除游戏；目标不存在时返回失败（调用方决定如何提示）。</summary>
    public SettingsSaveResult RemoveGame(string process)
    {
        if (string.IsNullOrWhiteSpace(process))
        {
            return SettingsSaveResult.Fail("进程名不得为空");
        }

        return UpdateCurrent(settings =>
        {
            var removed = settings.Games.RemoveAll(g => string.Equals(g.Process, process, StringComparison.OrdinalIgnoreCase));
            return removed > 0
                ? SettingsSaveResult.Ok
                : SettingsSaveResult.Fail($"未找到进程名为 {process} 的游戏条目");
        });
    }

    /// <summary>整体保存（含反作弊段；调用方自行校验后传入）。</summary>
    public SettingsSaveResult SaveSettings(OptimizerSettings settings) => _store.Save(settings);

    private static bool HasProcess(IReadOnlyList<GameDefinition> games, string process) =>
        games.Any(game => string.Equals(game.Process, process, StringComparison.OrdinalIgnoreCase));

    private static bool HasProcess(IReadOnlyList<AntiCheatDefinition> antiCheat, string process) =>
        antiCheat.Any(entry => string.Equals(entry.Process, process, StringComparison.OrdinalIgnoreCase));

    private SettingsSaveResult UpdateCurrent(Func<OptimizerSettings, SettingsSaveResult> mutate)
    {
        // 回退默认时以默认列表为编辑起点，首次保存自然落盘（FallbackReason 由 Load 结果透出）。
        var loaded = _store.Load();
        var result = mutate(loaded.Settings);
        if (!result.Succeeded)
        {
            return result;
        }

        return _store.Save(loaded.Settings);
    }
}
