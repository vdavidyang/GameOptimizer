using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 游戏 / 反作弊列表用例（P3-1，反作弊增补与批量形态为 FEAT-02）：所有变更先经统一校验，
/// 再经 <see cref="IGameSettingsStore"/> 原子持久化。校验失败与重复进程名返回明确错误，不做静默修正。
/// 批量形态一次读取、逐条在内存中校验去重、至多一次原子保存（SET-01），逐条折算结果。
/// <para>CFG-04：只有 <c>Ok</c> / <c>Missing</c> 的加载结果可作为编辑基准 —— 配置损坏 / 暂不可读时
/// 所有变更入口返回结构化失败（结局 + 恢复指引）、零写盘，不再以"内置默认 ± 本次编辑"整体覆盖用户文件。</para>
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
            return SettingsSaveResult.Fail(InvalidGameMessage, SettingsSaveReasonCode.InvalidInput);
        }

        if (ProcessTargetPolicy.DescribeRejection(game.Process) is { } rejection)
        {
            return SettingsSaveResult.Fail(rejection, SettingsSaveReasonCode.InvalidInput);
        }

        // FEAT-18：安装目录约束写错等于该条目永远不被优化 —— 保存入口当场拒绝，不写半有效配置。
        if (ProcessIdentityPolicy.DescribeRejection(game.InstallRoot) is { } identityRejection)
        {
            return SettingsSaveResult.Fail(identityRejection, SettingsSaveReasonCode.InvalidInput);
        }

        return UpdateCurrent(settings =>
        {
            if (HasProcess(settings.Games, game.Process))
            {
                return SettingsSaveResult.Fail($"已存在相同进程名的游戏条目：{game.Process}", SettingsSaveReasonCode.InvalidInput);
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
            return SettingsSaveResult.Fail(InvalidAntiCheatMessage, SettingsSaveReasonCode.InvalidInput);
        }

        if (ProcessTargetPolicy.DescribeRejection(antiCheat.Process) is { } rejection)
        {
            return SettingsSaveResult.Fail(rejection, SettingsSaveReasonCode.InvalidInput);
        }

        // FEAT-18：安装目录约束校验与游戏条目同一口径。
        if (ProcessIdentityPolicy.DescribeRejection(antiCheat.InstallRoot) is { } identityRejection)
        {
            return SettingsSaveResult.Fail(identityRejection, SettingsSaveReasonCode.InvalidInput);
        }

        return UpdateCurrent(settings =>
        {
            if (HasProcess(settings.AntiCheat, antiCheat.Process))
            {
                return SettingsSaveResult.Fail($"已存在相同进程名的反作弊条目：{antiCheat.Process}", SettingsSaveReasonCode.InvalidInput);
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
        if (!loaded.CanApplyToSystem)
        {
            // CFG-04：配置存在但不可用时，内置默认只是展示回退 —— 不能以它为编辑起点整体覆盖用户文件。
            var reason = loaded.DescribeUnavailable();
            return new BatchOperationResult(
                games.Select(game => OperationItemResult.Failure(BatchTarget(game.Name, game.Process), reason))
                    .Concat(antiCheats.Select(entry => OperationItemResult.Failure(BatchTarget(entry.Name, entry.Process), reason)))
                    .ToList());
        }

        var settings = loaded.Settings;
        var items = new List<OperationItemResult>(games.Count + antiCheats.Count);
        items.AddRange(games.Select(game => ApplyNewGame(settings, game)));
        items.AddRange(antiCheats.Select(entry => ApplyNewAntiCheat(settings, entry)));

        if (items.All(item => item.Status != OperationStatus.Succeeded))
        {
            return new BatchOperationResult(items);
        }

        var save = SettingsWriteGate.SaveAfterLoad(_store, loaded, settings);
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

    /// <summary>批量条目在门禁拒绝时的定位名（与逐条成功 / 跳过使用同一口径）。</summary>
    private static string BatchTarget(string name, string process) =>
        string.IsNullOrWhiteSpace(name) ? process : name;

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
            return SettingsSaveResult.Fail(InvalidGameMessage, SettingsSaveReasonCode.InvalidInput);
        }

        if (ProcessTargetPolicy.DescribeRejection(updated.Process) is { } rejection)
        {
            return SettingsSaveResult.Fail(rejection, SettingsSaveReasonCode.InvalidInput);
        }

        // FEAT-18：安装目录约束与新增同一套校验。
        if (ProcessIdentityPolicy.DescribeRejection(updated.InstallRoot) is { } identityRejection)
        {
            return SettingsSaveResult.Fail(identityRejection, SettingsSaveReasonCode.InvalidInput);
        }

        return UpdateCurrent(settings =>
        {
            var index = settings.Games.FindIndex(g => GameSettingsSemantics.SameProcess(g.Process, process));
            if (index < 0)
            {
                return SettingsSaveResult.Fail($"未找到进程名为 {process} 的游戏条目", SettingsSaveReasonCode.InvalidInput);
            }

            var duplicate = settings.Games.Any(g =>
                !GameSettingsSemantics.SameProcess(g.Process, process)
                && GameSettingsSemantics.SameProcess(g.Process, updated.Process));
            if (duplicate)
            {
                return SettingsSaveResult.Fail($"已存在相同进程名的其他游戏条目：{updated.Process}", SettingsSaveReasonCode.InvalidInput);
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
            return SettingsSaveResult.Fail("进程名不得为空", SettingsSaveReasonCode.InvalidInput);
        }

        return UpdateCurrent(settings =>
        {
            var removed = settings.Games.RemoveAll(g => GameSettingsSemantics.SameProcess(g.Process, process));
            return removed > 0
                ? SettingsSaveResult.Ok
                : SettingsSaveResult.Fail($"未找到进程名为 {process} 的游戏条目", SettingsSaveReasonCode.InvalidInput);
        });
    }

    /// <summary>整体保存的内部测试接缝（生产代码无调用方；Core.Tests 经 InternalsVisibleTo 调用）。配置不可用时拒绝整体覆盖（CFG-04）。</summary>
    internal SettingsSaveResult SaveSettings(OptimizerSettings settings)
    {
        var loaded = _store.Load();
        return SettingsWriteGate.SaveAfterLoad(_store, loaded, settings);
    }

    private static bool HasProcess(IReadOnlyList<GameDefinition> games, string process) =>
        games.Any(game => GameSettingsSemantics.SameProcess(game.Process, process));

    private static bool HasProcess(IReadOnlyList<AntiCheatDefinition> antiCheat, string process) =>
        antiCheat.Any(entry => GameSettingsSemantics.SameProcess(entry.Process, process));

    private SettingsSaveResult UpdateCurrent(Func<OptimizerSettings, SettingsSaveResult> mutate)
    {
        // CFG-04：只有 Ok / Missing 可作为编辑基准。Corrupt / Transient 时 loaded.Settings 只是本进程的
        // 显示回退（内置默认或 last-known-good），以它为起点保存会把用户真实配置整体覆盖掉 —— 返回
        // 结构化失败（含结局与恢复指引），零写盘。
        var loaded = _store.Load();
        if (!loaded.CanApplyToSystem)
        {
            return SettingsSaveResult.Fail(loaded.DescribeUnavailable(), SettingsSaveReasonCode.ConfigurationUnavailable);
        }

        var result = mutate(loaded.Settings);
        if (!result.Succeeded)
        {
            return result;
        }

        return SettingsWriteGate.SaveAfterLoad(_store, loaded, loaded.Settings);
    }
}
