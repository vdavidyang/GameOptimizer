using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 游戏 / 反作弊列表用例（P3-1，反作弊增补与批量形态为 FEAT-02）：所有变更先经统一校验，
/// 再经 <see cref="IGameSettingsStore"/> 原子持久化。校验失败与重复进程名返回明确错误，不做静默修正。
/// 批量形态一次读取、逐条在内存中校验去重、至多一次原子保存（SET-01），逐条折算结果。
/// </summary>
public sealed class GameSettingsService
{
    private const string InvalidGameMessage = "游戏条目无效：Name/Process 不得为空，Cpu 须为 1-6，Io 须为 0-3";
    private const string InvalidAntiCheatMessage = "反作弊条目无效：Name/Process 不得为空，Priority 须为 0-4";

    private readonly IGameSettingsStore _store;

    public GameSettingsService(IGameSettingsStore store) => _store = store;

    public SettingsLoadResult Load() => _store.Load();

    /// <summary>新增游戏；进程名与既有条目重复时拒绝（P5 校验错误要求的服务端实现）。</summary>
    public SettingsSaveResult AddGame(GameDefinition game)
    {
        if (!GameSettingsValidator.IsValid(game))
        {
            return SettingsSaveResult.Fail(InvalidGameMessage);
        }

        if (ProcessTargetPolicy.DescribeRejection(game.Process) is { } rejection)
        {
            return SettingsSaveResult.Fail(rejection);
        }

        // FEAT-18：安装目录约束写错等于该条目永远不被优化 —— 保存入口当场拒绝，不写半有效配置。
        if (ProcessIdentityPolicy.DescribeRejection(game.InstallRoot) is { } identityRejection)
        {
            return SettingsSaveResult.Fail(identityRejection);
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
            return SettingsSaveResult.Fail(InvalidAntiCheatMessage);
        }

        if (ProcessTargetPolicy.DescribeRejection(antiCheat.Process) is { } rejection)
        {
            return SettingsSaveResult.Fail(rejection);
        }

        // FEAT-18：安装目录约束校验与游戏条目同一口径。
        if (ProcessIdentityPolicy.DescribeRejection(antiCheat.InstallRoot) is { } identityRejection)
        {
            return SettingsSaveResult.Fail(identityRejection);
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
    /// 批量新增游戏与反作弊条目（预设库"添加预设"的入口，FEAT-02；SET-01 定案一次落盘）：
    /// 一次读取当前配置，逐条在内存中经与单项用例同一套校验、去重（大小写不敏感，含批内先到条目）
    /// 后应用，随后**至多一次**原子保存——没有任何条目成功时不写盘；保存失败时本次待新增的条目
    /// 整批如实转报失败（原子替换保证原文件不动），不谎报成功。已存在 / 无效条目不改动列表。
    /// </summary>
    public BatchOperationResult AddGamesAndAntiCheats(
        IReadOnlyList<GameDefinition> games,
        IReadOnlyList<AntiCheatDefinition> antiCheats)
    {
        if (games.Count == 0 && antiCheats.Count == 0)
        {
            return new BatchOperationResult([]);
        }

        var loaded = _store.Load();
        var settings = loaded.Settings;
        var items = new List<OperationItemResult>(games.Count + antiCheats.Count);
        items.AddRange(games.Select(game => ApplyNewGame(settings, game)));
        items.AddRange(antiCheats.Select(entry => ApplyNewAntiCheat(settings, entry)));

        if (items.All(item => item.Status != OperationStatus.Succeeded))
        {
            return new BatchOperationResult(items);
        }

        var save = _store.Save(settings);
        if (save.Succeeded)
        {
            return new BatchOperationResult(items);
        }

        return new BatchOperationResult(items
            .Select(item => item.Status == OperationStatus.Succeeded
                ? OperationItemResult.Failure(item.Target, save.Error ?? "保存失败")
                : item)
            .ToList());
    }

    /// <summary>批量条目的逐条折算：无效 → 失败、进程名已存在（现有列表或批内先到条目）→ 跳过、其余加入列表 → 成功。</summary>
    private static OperationItemResult ApplyNewGame(OptimizerSettings settings, GameDefinition game)
    {
        var target = string.IsNullOrWhiteSpace(game.Name) ? game.Process : game.Name;
        if (!GameSettingsValidator.IsValid(game))
        {
            return OperationItemResult.Failure(target, InvalidGameMessage);
        }

        if (ProcessTargetPolicy.DescribeRejection(game.Process) is { } rejection)
        {
            return OperationItemResult.Failure(target, rejection);
        }

        // FEAT-18：批量添加与单项保存同一套身份约束校验。
        if (ProcessIdentityPolicy.DescribeRejection(game.InstallRoot) is { } identityRejection)
        {
            return OperationItemResult.Failure(target, identityRejection);
        }

        if (HasProcess(settings.Games, game.Process))
        {
            return OperationItemResult.Skipped(target, $"已存在相同进程名的游戏条目：{game.Process}");
        }

        settings.Games.Add(game);
        return OperationItemResult.Success(target, $"已添加 {game.Process}");
    }

    /// <summary>反作弊条目的逐条折算；语义与 <see cref="ApplyNewGame"/> 相同（FEAT-02）。</summary>
    private static OperationItemResult ApplyNewAntiCheat(OptimizerSettings settings, AntiCheatDefinition antiCheat)
    {
        var target = string.IsNullOrWhiteSpace(antiCheat.Name) ? antiCheat.Process : antiCheat.Name;
        if (!GameSettingsValidator.IsValid(antiCheat))
        {
            return OperationItemResult.Failure(target, InvalidAntiCheatMessage);
        }

        if (ProcessTargetPolicy.DescribeRejection(antiCheat.Process) is { } rejection)
        {
            return OperationItemResult.Failure(target, rejection);
        }

        // FEAT-18：批量添加与单项保存同一套身份约束校验。
        if (ProcessIdentityPolicy.DescribeRejection(antiCheat.InstallRoot) is { } identityRejection)
        {
            return OperationItemResult.Failure(target, identityRejection);
        }

        if (HasProcess(settings.AntiCheat, antiCheat.Process))
        {
            return OperationItemResult.Skipped(target, $"已存在相同进程名的反作弊条目：{antiCheat.Process}");
        }

        settings.AntiCheat.Add(antiCheat);
        return OperationItemResult.Success(target, $"已添加 {antiCheat.Process}");
    }

    /// <summary>按进程名更新游戏（名称与优先级）；目标不存在时拒绝。</summary>
    public SettingsSaveResult UpdateGame(string process, GameDefinition updated)
    {
        if (!GameSettingsValidator.IsValid(updated))
        {
            return SettingsSaveResult.Fail(InvalidGameMessage);
        }

        if (ProcessTargetPolicy.DescribeRejection(updated.Process) is { } rejection)
        {
            return SettingsSaveResult.Fail(rejection);
        }

        // FEAT-18：安装目录约束与新增同一套校验。
        if (ProcessIdentityPolicy.DescribeRejection(updated.InstallRoot) is { } identityRejection)
        {
            return SettingsSaveResult.Fail(identityRejection);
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
