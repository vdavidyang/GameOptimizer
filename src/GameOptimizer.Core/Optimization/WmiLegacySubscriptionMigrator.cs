using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Optimization;

/// <summary>单个旧订阅迁移条目的结局。</summary>
public enum WmiMigrationOutcome
{
    /// <summary>旧订阅已替换为指向 Worker 的新订阅。</summary>
    Migrated,

    /// <summary>订阅已指向新 Worker，无需迁移。</summary>
    AlreadyCurrent,

    /// <summary>不存在订阅（全新安装路径），无需迁移。</summary>
    NotPresent,

    /// <summary>同名订阅的回调命令行非本工具管理（归属不可判定），保持不动并记录。</summary>
    ForeignCommandLine,

    /// <summary>迁移失败（Detail 含具体步骤与错误；旧订阅已按快照恢复时在 Detail 说明）。</summary>
    Failed,

    /// <summary>
    /// 该订阅的目标列表为空（MIG-03）：按 WMI-02 不重建订阅（空列表意味着订阅本不该存在），
    /// 旧订阅由本次的散落清理移除；用户添加目标后由启动核对重建。
    /// </summary>
    SkippedEmptyTargets,
}

public sealed record WmiMigrationItemResult(string Kind, WmiMigrationOutcome Outcome, string? Detail = null);

/// <summary>
/// 旧 WMI 订阅迁移结果。失败时 <see cref="Error"/> 汇总各失败条目（与残留引用）；
/// <see cref="Notes"/> 记录设置加载回退等非致命信息；<see cref="StraysRemoved"/> 为精确清理掉的散落旧订阅数。
/// </summary>
public sealed record WmiMigrationResult(
    bool Succeeded,
    string? Error,
    IReadOnlyList<WmiMigrationItemResult> Items,
    IReadOnlyList<string> Notes,
    int StraysRemoved);

/// <summary>
/// 旧 PowerShell 订阅 → Worker 订阅迁移用例（P4，计划 §3 P4）。
/// 识别依据：root\subscription 中 CommandLineEventConsumer 的 CommandLineTemplate 引用
/// KnownIdentifiers.LegacyPowerShellScriptName（旧订阅与新版共用稳定命名，散落副本按脚本引用识别）。
/// 流程：
/// 1. 验证 Worker 可执行文件存在 —— 失败则不做任何修改并如实报告（旧订阅原样保留，优化链路不断）；
/// 2. 两条稳定命名订阅分别处理：引用旧脚本 → 以同名新建（manager 内部以事务替换，WMI-01）；
///    已指向 Worker → 幂等跳过；命令行归属不可判定 → 不动并记录；
///    目标列表为空 → 不重建（WMI-02 / MIG-03），旧订阅由第 3 步清理，添加目标后由启动核对重建。
///    创建失败时由 manager 的订阅事务按快照恢复旧订阅，"恢复成功 / 恢复失败"随
///    <see cref="WmiOperationResult.Error"/> 透传到 Detail —— 本用例不再自行重建旧订阅
///    （重复的删除 + 重建会再次打断刚恢复的订阅，且丢掉消费者工作目录快照）；
///    配置存在但读不到 / 损坏时不用内置默认列表重建，保留旧订阅并如实失败（CFG-01）；
/// 3. 精确清理仍引用旧脚本的散落副本（绑定 → 消费者 → 已无引用的筛选器）；
///    迁移失败的稳定命名订阅不在此列 —— 它仍是唯一可用的优化链路（MIG-02）；
/// 4. 终验：无任何消费者再引用旧脚本（防一条进程事件执行两次），否则如实失败。
/// </summary>
public sealed class WmiLegacySubscriptionMigrator
{
    private sealed record KindSpec(
        string Kind,
        string FilterName,
        string ConsumerName,
        string WorkerCommand,
        Func<OptimizerSettings, IEnumerable<string>> ProcessNames);

    private static readonly KindSpec[] Kinds =
    [
        new("反作弊自动优化",
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName,
            KnownIdentifiers.WorkerCommandOptimizeAntiCheat,
            s => s.AntiCheat.Select(t => t.Process)),
        new("游戏CPU相关性",
            KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName,
            KnownIdentifiers.WorkerCommandOptimizeGameAffinity,
            s => s.Games.Select(g => g.Process)),
    ];

    private readonly IWmiSubscriptionManager _manager;
    private readonly ILegacyWmiSubscriptionFinder _finder;
    private readonly ILegacyWmiSubscriptionRemover _remover;
    private readonly IGameSettingsStore _settingsStore;

    public WmiLegacySubscriptionMigrator(
        IWmiSubscriptionManager manager,
        ILegacyWmiSubscriptionFinder finder,
        ILegacyWmiSubscriptionRemover remover,
        IGameSettingsStore settingsStore)
    {
        _manager = manager;
        _finder = finder;
        _remover = remover;
        _settingsStore = settingsStore;
    }

    public WmiMigrationResult Migrate(WorkerInstallation worker)
    {
        // 1. 先验证 Worker：失败绝不触碰系统（旧订阅保留，回滚升级仍可用旧链路）。
        if (worker is null || string.IsNullOrWhiteSpace(worker.ExePath) || !File.Exists(worker.ExePath))
        {
            return new WmiMigrationResult(
                Succeeded: false,
                Error: $"Worker 可执行文件不存在或路径无效：{worker?.ExePath ?? "<null>"}（未做任何修改，旧订阅保留）",
                Items: [],
                Notes: [],
                StraysRemoved: 0);
        }

        var load = _settingsStore.Load();
        var notes = new List<string>(load.Warnings);
        if (load.Outcome == SettingsLoadOutcome.Missing)
        {
            // 全新安装：机器级配置尚不存在，内置默认是合法基线（MIG-01 允许的安全门迁移）。
            notes.Add($"设置回退内置默认：{load.FallbackReason}");
        }
        else if (!load.CanApplyToSystem)
        {
            // 配置存在但读不到 / 损坏：不用内置默认列表重建订阅（CFG-01）。
            notes.Add($"配置不可作为系统写入依据（{load.Outcome.Describe()}）：{load.FallbackReason}；"
                + "不会用内置默认列表重建订阅，旧订阅保持原样");
        }

        // 2. 两条稳定命名订阅逐一迁移（保留结局供第 3 步判定哪些旧订阅必须保留）。
        // MIG-03：逐项隔离 —— 单条订阅的契约外异常折算为该条的 Failed，绝不让整次迁移崩溃
        // （安装器按 MIG-01 保留旧入口文件；另一条订阅仍继续处理）。
        var items = new List<WmiMigrationItemResult>();
        var stableResults = new List<(KindSpec Kind, WmiMigrationItemResult Result)>();
        foreach (var kind in Kinds)
        {
            WmiMigrationItemResult item;
            try
            {
                item = MigrateKind(kind, worker, load);
            }
            catch (Exception ex)
            {
                item = new WmiMigrationItemResult(
                    kind.Kind,
                    WmiMigrationOutcome.Failed,
                    $"迁移步骤未处理异常（{ex.GetType().Name}）：{ex.Message}");
            }

            items.Add(item);
            stableResults.Add((kind, item));
        }

        // 3. 精确清理仍指向旧脚本的散落副本（迁移失败的稳定命名订阅按脚本引用识别时予以保留）。
        var straysRemoved = CleanResidual(items, stableResults);

        // 4. 终验：不允许任何消费者再引用旧脚本。
        string? residualError = null;
        try
        {
            var residual = _finder.FindReferencing(KnownIdentifiers.LegacyPowerShellScriptName);
            if (residual.Count > 0)
            {
                residualError = $"仍残留指向旧脚本的订阅：{string.Join("、", residual.Select(r => r.ConsumerName))}"
                    + "（为避免一条进程事件执行两次，请处理后重试）";
            }
        }
        catch (Exception ex)
        {
            residualError = $"残留订阅扫描失败：{ex.Message}";
        }

        // MIG-03：失败条目与终验残留归并进同一 Error（任一存在都如实失败），
        // 不再在存在失败条目时丢弃残留原因。
        var errorParts = items
            .Where(i => i.Outcome == WmiMigrationOutcome.Failed)
            .Select(i => $"{i.Kind}：{i.Detail}")
            .ToList();
        if (residualError is not null)
        {
            errorParts.Add(residualError);
        }

        return new WmiMigrationResult(
            Succeeded: errorParts.Count == 0,
            Error: errorParts.Count > 0 ? string.Join("；", errorParts) : null,
            Items: items,
            Notes: notes,
            StraysRemoved: straysRemoved);
    }

    private WmiMigrationItemResult MigrateKind(KindSpec kind, WorkerInstallation worker, SettingsLoadResult load)
    {
        var state = _manager.Inspect(kind.FilterName, kind.ConsumerName);
        if (!state.QuerySucceeded)
        {
            return new WmiMigrationItemResult(kind.Kind, WmiMigrationOutcome.Failed, $"订阅状态查询失败：{state.Error}");
        }

        if (!state.ConsumerExists)
        {
            return new WmiMigrationItemResult(kind.Kind, WmiMigrationOutcome.NotPresent, "不存在订阅，无需迁移");
        }

        if (!ReferencesLegacyScript(state.ConsumerCommandLine))
        {
            if (ReferencesWorker(state.ConsumerCommandLine, worker.ExePath))
            {
                return new WmiMigrationItemResult(kind.Kind, WmiMigrationOutcome.AlreadyCurrent, "订阅已指向 Worker，无需迁移");
            }

            return new WmiMigrationItemResult(kind.Kind, WmiMigrationOutcome.ForeignCommandLine,
                "同名订阅的回调命令行非本工具管理，保持不动");
        }

        // CFG-01：重建订阅需要进程列表 —— 配置不可作为系统写入依据时保留旧订阅（旧链路仍可用），
        // 不拿内置默认列表拼一个会把用户已删除的条目重新监控起来的查询。
        if (!load.CanApplyToSystem)
        {
            return new WmiMigrationItemResult(kind.Kind, WmiMigrationOutcome.Failed,
                $"配置不可作为系统写入依据（{load.Outcome.Describe()}：{load.FallbackReason}），未重建订阅；旧订阅保留");
        }

        // 迁移前快照由 manager 的事务在创建失败时恢复（WMI-01）：本用例只透传
        // "恢复成功 / 恢复失败（链路已断开，需人工处理）"的结论文本。
        // MIG-03：目标列表为空时不重建订阅 —— WMI-02 定案"空列表意味着订阅不应存在"，
        // 拼一条空查询会得到永不触发的假订阅；旧订阅由第 3 步散落清理移除（该条不按失败保留），
        // 用户添加目标后由下次启动核对重建。
        var processNames = kind.ProcessNames(load.Settings)
            .Select(WmiQueryBuilder.NormalizeProcessName)
            .ToList();
        if (processNames.Count == 0)
        {
            return new WmiMigrationItemResult(kind.Kind, WmiMigrationOutcome.SkippedEmptyTargets,
                "目标列表为空：按空列表语义不重建订阅（该订阅应禁用）；旧订阅由本次清理移除，添加目标后由核对重建");
        }

        var callback = WorkerCallbackCommand.Create(worker.ExePath, kind.WorkerCommand);
        var query = WmiQueryBuilder.BuildProcessCreationQuery(processNames);

        var created = _manager.Create(new WmiSubscriptionRequest
        {
            FilterName = kind.FilterName,
            ConsumerName = kind.ConsumerName,
            Query = query,
            ConsumerCommandLineTemplate = callback.CommandLine,
            WorkingDirectory = callback.WorkingDirectory,
        });

        return created.Succeeded
            ? new WmiMigrationItemResult(kind.Kind, WmiMigrationOutcome.Migrated, "已替换为指向 Worker 的新订阅")
            : new WmiMigrationItemResult(kind.Kind, WmiMigrationOutcome.Failed,
                $"创建新订阅失败：{created.Error}");
    }

    private int CleanResidual(
        List<WmiMigrationItemResult> items,
        IReadOnlyList<(KindSpec Kind, WmiMigrationItemResult Result)> stableResults)
    {
        // MIG-02：稳定命名订阅迁移失败（配置不可用 / 创建失败后已按快照恢复）时，
        // 旧订阅仍是唯一可用的优化链路 —— 按脚本引用一刀切会把它删掉，因此按消费者名跳过。
        var preserved = stableResults
            .Where(s => s.Result.Outcome == WmiMigrationOutcome.Failed)
            .Select(s => s.Kind.ConsumerName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int removed = 0;
        try
        {
            foreach (var legacy in _finder.FindReferencing(KnownIdentifiers.LegacyPowerShellScriptName))
            {
                if (preserved.Contains(legacy.ConsumerName))
                {
                    continue;
                }

                var removedResult = _remover.Remove(legacy);
                if (removedResult.Succeeded)
                {
                    removed++;
                }
                else
                {
                    items.Add(new WmiMigrationItemResult(
                        $"残余旧订阅 {legacy.ConsumerName}", WmiMigrationOutcome.Failed, $"清理失败：{removedResult.Error}"));
                }
            }
        }
        catch (Exception ex)
        {
            items.Add(new WmiMigrationItemResult("残余旧订阅", WmiMigrationOutcome.Failed, $"扫描失败：{ex.Message}"));
        }

        return removed;
    }

    private static bool ReferencesLegacyScript(string? commandLine) =>
        commandLine is not null
        && commandLine.Contains(KnownIdentifiers.LegacyPowerShellScriptName, StringComparison.OrdinalIgnoreCase);

    private static bool ReferencesWorker(string? commandLine, string workerExePath) =>
        commandLine is not null
        && commandLine.Contains(Path.GetFullPath(workerExePath), StringComparison.OrdinalIgnoreCase);
}
