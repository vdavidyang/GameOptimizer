using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Profiles;

/// <summary>场景切换的调用选项。自动场景可临时保留退出还原订阅，并补足本次参与游戏。</summary>
public sealed record ScenarioProfileSwitchOptions
{
    public static ScenarioProfileSwitchOptions Default { get; } = new();

    public bool EnsureGameExitSubscription { get; init; }

    public IReadOnlyList<GameDefinition> RequiredGameExitTargets { get; init; } = [];

    /// <summary>
    /// 是否为半切换后的显式重试（默认 false）。仅当为 true 且目录 <see cref="ScenarioProfileCatalog.PendingProfileId"/>
    /// 与目标档案一致时才沿用首次切换前的“上一档”恢复槽；普通切换（false）始终按当前现网状态重拍“上一档”。
    /// </summary>
    public bool IsRetry { get; init; }
}

/// <summary>
/// 场景配置档目录（<c>profiles.json</c>）的读取与保存。实现方负责原子写入与解析容错，
/// 失败时回退空目录并说明原因、不抛异常打断调用方（与 <see cref="Settings.IGameSettingsStore"/> 同形）。
/// </summary>
public interface IScenarioProfileStore
{
    /// <summary>
    /// 读取档案目录。结局为 <see cref="Domain.SettingsLoadOutcome.Corrupt"/> /
    /// <see cref="Domain.SettingsLoadOutcome.Transient"/> 时目录不可作为切换依据
    /// （<see cref="ScenarioProfileLoadResult.CanApplyToSystem"/> 为 false）。
    /// </summary>
    ScenarioProfileLoadResult Load();

    /// <summary>原子保存整份档案目录（跨进程短写锁串行，先写临时文件落盘再原子替换）。</summary>
    ScenarioProfileSaveResult Save(ScenarioProfileCatalog catalog);

    /// <summary>
    /// 带期望版本（CAS）的保存：<paramref name="expectedRevision"/> 非空时，仅当当前文件版本与
    /// <see cref="ScenarioProfileLoadResult.Revision"/> 一致才写入；不一致或无法复核返回
    /// <see cref="ScenarioProfileSaveResult.Conflict"/> 为 true 的失败且不覆盖文件。null 表示无条件覆盖。
    /// 默认实现回退普通 <see cref="Save(ScenarioProfileCatalog)"/>，供内存假件直接复用。
    /// </summary>
    ScenarioProfileSaveResult Save(ScenarioProfileCatalog catalog, string? expectedRevision) => Save(catalog);

    /// <summary>
    /// 在存储的短临界区内读取最新目录、应用 <paramref name="update"/> 并原子写回，避免慢速系统步骤之后
    /// 拿旧快照覆盖并发档案增删。回调返回传入的原实例表示无需写盘。实现不得在持有目录写锁时再获取系统状态锁。
    /// </summary>
    ScenarioProfileSaveResult UpdateCatalog(Func<ScenarioProfileCatalog, ScenarioProfileCatalog> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var loaded = Load();
        if (!loaded.CanApplyToSystem)
        {
            return ScenarioProfileSaveResult.Fail($"配置档文件不可用，未写入：{loaded.FallbackReason ?? loaded.Outcome.Describe()}");
        }

        var updated = update(loaded.Catalog);
        ArgumentNullException.ThrowIfNull(updated);
        return ReferenceEquals(updated, loaded.Catalog)
            ? ScenarioProfileSaveResult.Ok
            : Save(updated, loaded.Revision);
    }

    /// <summary>
    /// 尝试获取跨进程的整次 SwitchTo 互斥租约（与短目录写锁 <c>profiles.json.lock</c> 不同的锁文件，
    /// 持有期间调用 Save / UpdateCatalog 不会自锁，也不在锁内嵌套获取系统状态锁以外的反向顺序）。
    /// 返回 null 表示未获取（超时或锁不可用），非 null 时 Dispose 释放。默认实现返回无操作租约供内存假件复用。
    /// </summary>
    IDisposable? TryAcquireSwitchLock(TimeSpan timeout, out string? error)
    {
        error = null;
        return ScenarioProfileNoopLease.Instance;
    }
}

internal sealed class ScenarioProfileNoopLease : IDisposable
{
    public static readonly ScenarioProfileNoopLease Instance = new();

    private ScenarioProfileNoopLease()
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>场景切换用例的最小端口，供自动场景编排复用并支持确定性失败注入。</summary>
public interface IScenarioProfileSwitcher
{
    ScenarioProfileSwitchResult SwitchTo(string profileId);

    /// <summary>带自动场景保护选项的切换；旧实现默认沿用普通切换。</summary>
    ScenarioProfileSwitchResult SwitchTo(string profileId, ScenarioProfileSwitchOptions options) => SwitchTo(profileId);
}
