using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 游戏列表增删改查用例（P3-1）：所有变更先经统一校验，再经 <see cref="IGameSettingsStore"/> 原子持久化。
/// 校验失败与重复进程名返回明确错误，不做静默修正。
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
            if (settings.Games.Any(g => string.Equals(g.Process, game.Process, StringComparison.OrdinalIgnoreCase)))
            {
                return SettingsSaveResult.Fail($"已存在相同进程名的游戏条目：{game.Process}");
            }

            settings.Games.Add(game);
            return SettingsSaveResult.Ok;
        });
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
