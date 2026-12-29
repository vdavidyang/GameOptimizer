using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Profiles;

/// <summary>场景切换的调用选项。自动场景可临时保留退出还原订阅，并补足本次参与游戏。</summary>
public sealed record ScenarioProfileSwitchOptions
{
    public static ScenarioProfileSwitchOptions Default { get; } = new();

    public bool EnsureGameExitSubscription { get; init; }

    public IReadOnlyList<GameDefinition> RequiredGameExitTargets { get; init; } = [];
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

    /// <summary>原子保存整份档案目录（先写临时文件再替换）。</summary>
    ScenarioProfileSaveResult Save(ScenarioProfileCatalog catalog);
}

/// <summary>场景切换用例的最小端口，供自动场景编排复用并支持确定性失败注入。</summary>
public interface IScenarioProfileSwitcher
{
    ScenarioProfileSwitchResult SwitchTo(string profileId);

    /// <summary>带自动场景保护选项的切换；旧实现默认沿用普通切换。</summary>
    ScenarioProfileSwitchResult SwitchTo(string profileId, ScenarioProfileSwitchOptions options) => SwitchTo(profileId);
}
