using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;

namespace GameOptimizer.Core.Optimization;

/// <summary>订阅种类（RECON-01）：协调器的核对对象，与四条订阅的固定名称一一对应。</summary>
public enum WmiSubscriptionKind
{
    /// <summary>反作弊进程自动优化订阅（创建事件）。</summary>
    AntiCheat,

    /// <summary>游戏相关性自动优化订阅（创建事件）。</summary>
    GameAffinity,

    /// <summary>游戏退出还原订阅（删除事件，FEAT-08，默认关）。</summary>
    GameExit,

    /// <summary>游戏启动激活订阅（创建事件，FEAT-13，默认关）。</summary>
    GameLaunch,
}

/// <summary>
/// 配置变更分节（RECON-01）：调用方声明本次保存 / 导入实际写入了哪些列表，协调器据此选择核对对象——
/// 反作弊列表只进反作弊订阅；游戏列表同时进游戏相关性、游戏退出还原与游戏启动激活三条订阅。
/// </summary>
[Flags]
public enum SettingsChangeSections
{
    None = 0,

    /// <summary>游戏列表发生了写入（新增 / 更新 / 删除 / 批量加入）。</summary>
    Games = 1,

    /// <summary>反作弊列表发生了写入。</summary>
    AntiCheat = 1 << 1,
}

/// <summary>单个订阅的核对条目：种类、显示名与既有 Refresher 的结构化结果（原样透传，不重新包装结局语义）。</summary>
public sealed record SubscriptionReconciliationItem(
    WmiSubscriptionKind Kind,
    string Subject,
    WmiSubscriptionRefreshResult Result);

/// <summary>
/// 配置变更后的核对结果：逐项携带各订阅的结构化结局，并给出汇总口径（是否全部完成、是否改动了系统、
/// 失败 / 改动的用户可读说明）。调用方据此自行拼装各路径自己的提示文案（RECON-01：文本边界留在调用方）。
/// </summary>
public sealed record SubscriptionReconciliationResult
{
    public required IReadOnlyList<SubscriptionReconciliationItem> Items { get; init; }

    /// <summary>
    /// CFG-01 门禁拒绝原因（配置不可作为系统写入依据时非空）：此时零写入、<see cref="Items"/> 为空，
    /// 订阅保持原样，等待下次启动 / 手动开关的核对收敛。
    /// </summary>
    public string? GateError { get; init; }

    /// <summary>核对过程没有失败（门禁拒绝不算完成；未开启 / 一致 / 修复 / 重建 / 禁用都算完成）。</summary>
    public bool Succeeded => GateError is null && Items.All(item => item.Result.Succeeded);

    /// <summary>本次核对是否改动了系统状态（修复 / 重建 / 禁用任一）。</summary>
    public bool ChangedSystem => Items.Any(item => item.Result.ChangedSystem);

    /// <summary>
    /// 核对触发的自动基线快照结局（FEAT-14）：只取"首次创建 / 创建失败"这两类需要用户知情的结局，
    /// 已存在（正常情况）不冒出来；多项核对共享同一基线闸，首个需要留痕的结局即代表本次操作。
    /// </summary>
    public BaselineSnapshotEnsureResult? Baseline =>
        Items.Select(item => item.Result.Baseline)
            .FirstOrDefault(baseline => baseline is { Created: true } or { Failed: true });

    /// <summary>
    /// 失败项的逐条说明（每条自带"下次启动会再次核对"）；CFG-01 门禁拒绝时为单条门禁原因。
    /// 供调用方按自己的语境拼进提示条 / 备注列表。
    /// </summary>
    public IReadOnlyList<string> FailureNotes() =>
        GateError is not null
            ? [$"{GateError}（下次启动会再次核对）"]
            : Items
                .Where(item => !item.Result.Succeeded)
                .Select(item => $"{item.Subject}订阅未完成按新列表的核对：{item.Result.Error}（下次启动会再次核对）")
                .ToList();

    /// <summary>实际改动系统的条目说明（补齐 / 重建 / 禁用），按核对顺序；未改动的条目不产生说明。</summary>
    public IReadOnlyList<string> ChangedNotes() =>
        Items
            .Where(item => item.Result.ChangedSystem)
            .Select(item => item.Result.Message ?? string.Empty)
            .Where(message => message.Length > 0)
            .ToList();
}

/// <summary>
/// 配置变更后的订阅核对协调器（RECON-01）：手工保存、批量添加、配置导入与 App 启动核对共用同一条
/// "按新配置收敛四条订阅"的路径 —— 调用方只声明变更分节，由本协调器选择需要核对的三条游戏相关订阅
/// （游戏相关性 / 游戏退出还原 / 游戏启动激活，都消费游戏列表）与反作弊订阅，并逐项透传既有 Refresher
/// 的结构化结局。ViewModel 与导入用例不再各自拼装逐条 WMI 核对。
/// <para>收敛语义与各 Refresher 一致（WMI-01 / WMI-02）：未开启时只读零写入、内容一致零写入、
/// 结构不完整补齐、漂移重建、列表为空禁用；核对绝不自动开启订阅。核对失败不回滚已写盘的配置，
/// 由下次启动的既有一致性核对继续收敛。</para>
/// <para>不改变四条订阅的固定名称、WQL 语义、回调命令与退出码；场景配置档切换不经过本协调器
/// —— 它按档案的开关状态走既有 Enable / Disable 开关路径（开关语义不同：关闭档案条目的订阅必须禁用，
/// 而核对只收敛已开启订阅的内容）。</para>
/// </summary>
public sealed class SubscriptionReconciliationCoordinator
{
    public const string AntiCheatSubject = "反作弊";
    public const string GameAffinitySubject = "游戏相关性";
    public const string GameExitSubject = "游戏退出还原";
    public const string GameLaunchSubject = "游戏启动激活";

    private readonly AntiCheatSubscriptionRefresher _antiCheat;
    private readonly GameAffinitySubscriptionRefresher _affinity;
    private readonly GameExitSubscriptionRefresher _gameExit;
    private readonly GameLaunchSubscriptionRefresher _gameLaunch;
    private readonly WorkerInstallation _worker;

    public SubscriptionReconciliationCoordinator(
        AntiCheatSubscriptionRefresher antiCheatRefresher,
        GameAffinitySubscriptionRefresher affinityRefresher,
        GameExitSubscriptionRefresher gameExitRefresher,
        GameLaunchSubscriptionRefresher gameLaunchRefresher,
        WorkerInstallation worker) =>
        (_antiCheat, _affinity, _gameExit, _gameLaunch, _worker) =
        (antiCheatRefresher, affinityRefresher, gameExitRefresher, gameLaunchRefresher, worker);

    /// <summary>
    /// 以加载结果驱动（CFG-01）：门禁在协调器统一判定一次 —— 配置存在但读不到 / 损坏时不进入任何订阅核对，
    /// 零写入并返回 <see cref="SubscriptionReconciliationResult.GateError"/>；
    /// 订阅保持原样，不得按内置默认列表重写 WQL。
    /// </summary>
    public SubscriptionReconciliationResult ReconcileAfterSettingsChange(
        SettingsLoadResult load, SettingsChangeSections sections)
    {
        if (!load.CanApplyToSystem)
        {
            return new SubscriptionReconciliationResult
            {
                Items = [],
                GateError = $"配置不可作为系统写入依据（{load.Outcome.Describe()}：{load.FallbackReason}），订阅保持原样",
            };
        }

        return ReconcileAfterSettingsChange(load.Settings, sections);
    }

    /// <summary>
    /// 以权威内存列表驱动（刚写盘成功的列表，如导入合并结果）：按变更分节核对，
    /// 反作弊订阅在前（对齐启动核对的既有顺序），三条游戏相关订阅随后。
    /// </summary>
    public SubscriptionReconciliationResult ReconcileAfterSettingsChange(
        OptimizerSettings settings, SettingsChangeSections sections)
    {
        var items = new List<SubscriptionReconciliationItem>(4);

        if (sections.HasFlag(SettingsChangeSections.AntiCheat))
        {
            items.Add(new SubscriptionReconciliationItem(
                WmiSubscriptionKind.AntiCheat,
                AntiCheatSubject,
                _antiCheat.RefreshIfEnabled(
                    settings.AntiCheat,
                    WorkerCallbackCommand.Create(_worker.ExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat))));
        }

        if (sections.HasFlag(SettingsChangeSections.Games))
        {
            items.Add(new SubscriptionReconciliationItem(
                WmiSubscriptionKind.GameAffinity,
                GameAffinitySubject,
                _affinity.RefreshIfEnabled(
                    settings.Games,
                    WorkerCallbackCommand.Create(_worker.ExePath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity))));
            items.Add(new SubscriptionReconciliationItem(
                WmiSubscriptionKind.GameExit,
                GameExitSubject,
                _gameExit.RefreshIfEnabled(
                    settings.Games,
                    WorkerCallbackCommand.Create(_worker.ExePath, KnownIdentifiers.WorkerCommandRestorePowerPlan))));
            items.Add(new SubscriptionReconciliationItem(
                WmiSubscriptionKind.GameLaunch,
                GameLaunchSubject,
                _gameLaunch.RefreshIfEnabled(
                    settings.Games,
                    WorkerCallbackCommand.Create(_worker.ExePath, KnownIdentifiers.WorkerCommandActivatePowerPlan))));
        }

        return new SubscriptionReconciliationResult { Items = items };
    }
}
