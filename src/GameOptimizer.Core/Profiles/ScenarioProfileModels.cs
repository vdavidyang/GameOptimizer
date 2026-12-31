using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Profiles;

/// <summary>
/// 一个场景配置档记住的开关（与自动优化页的开关一一对应）：反作弊订阅、游戏相关性订阅、
/// 游戏退出还原订阅、游戏启动激活订阅（FEAT-13）、游戏专用电源计划。
/// "开启"在捕获侧的含义是该对象现网三要素齐全 / 方案存在，
/// 在应用侧的含义是走既有开关路径（创建订阅 / 创建并激活方案；关闭则精确移除）。
/// </summary>
public sealed record ScenarioProfileSwitches
{
    public bool AntiCheatSubscription { get; init; }

    public bool GameAffinitySubscription { get; init; }

    public bool GameExitSubscription { get; init; }

    public bool GameLaunchSubscription { get; init; }

    public bool PowerPlan { get; init; }
}

/// <summary>
/// 一个命名的场景配置档：名字 + 五个开关 + 一份与 <c>games.json</c> 同 schema 的配置快照
/// （<see cref="OptimizerSettings"/> 的条目映射与序列化和机器级配置共用同一份实现）。
/// </summary>
public sealed record ScenarioProfile
{
    /// <summary>切换前自动保存的"上一档"固定标识（每次切换覆盖它，用户可切回）。</summary>
    public const string PreviousProfileId = "previous";

    /// <summary>"上一档"的固定显示名称。</summary>
    public const string PreviousProfileName = "上一档（切换前自动保存）";

    /// <summary>档案名长度上限（含首尾空白修剪后）。</summary>
    public const int MaxNameLength = 32;

    public required string Id { get; init; }

    public required string Name { get; init; }

    public ScenarioProfileSwitches Switches { get; init; } = new();

    /// <summary>游戏 / 反作弊列表快照（与 <c>games.json</c> 同 schema）。</summary>
    public OptimizerSettings Settings { get; init; } = new();

    /// <summary>是否为自动保存的"上一档"（不可重命名，切换时不被覆盖）。</summary>
    public bool IsPrevious => string.Equals(Id, PreviousProfileId, StringComparison.Ordinal);
}

/// <summary>
/// <c>profiles.json</c> 的根对象：版本化的档案目录 + 当前档标记。
/// 档案是 <c>games.json</c> 之上的薄层——它只保存"切到这一档时机器级配置与各开关应该是什么"，
/// 应用时一律经既有收敛路径写入（见 <see cref="ScenarioProfileService"/>）。
/// </summary>
public sealed class ScenarioProfileCatalog
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>档案数上限（含"上一档"）：用户手建的场景是两位数以内的量级，超出即拒绝保存。</summary>
    public const int MaxProfiles = 20;

    /// <summary>文件大小上限：整份档案目录要读进内存，超过即拒绝读取。</summary>
    public const long MaxFileBytes = 1024 * 1024;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>当前档（最近一次成功切换 / 保存到的档案）；null 表示尚未记录。</summary>
    public string? ActiveProfileId { get; init; }

    /// <summary>最近一次未完成切换的目标档。用于重试时保留首次切换前的“上一档”恢复槽。</summary>
    public string? PendingProfileId { get; init; }

    public IReadOnlyList<ScenarioProfile> Profiles { get; init; } = [];

    public ScenarioProfile? Find(string id) =>
        Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));

    public ScenarioProfile? Active => ActiveProfileId is { } id ? Find(id) : null;

    /// <summary>以同一 schema 版本生成一份替换了档案列表 / 当前档标记的目录。</summary>
    public ScenarioProfileCatalog With(
        IReadOnlyList<ScenarioProfile> profiles,
        string? activeProfileId,
        string? pendingProfileId = null) => new()
    {
        SchemaVersion = SchemaVersion,
        ActiveProfileId = activeProfileId,
        PendingProfileId = pendingProfileId,
        Profiles = profiles,
    };

    public static ScenarioProfileCatalog Empty { get; } = new();
}

/// <summary>
/// 档案目录的加载结局：复用 <see cref="SettingsLoadOutcome"/> 的四档词汇（Ok / Missing / Corrupt / Transient），
/// 判据与 CFG-01 同一口径——只有 <see cref="SettingsLoadOutcome.Ok"/> 与
/// <see cref="SettingsLoadOutcome.Missing"/> 可以作为切换系统的依据。
/// </summary>
public sealed record ScenarioProfileLoadResult
{
    public required ScenarioProfileCatalog Catalog { get; init; }

    public SettingsLoadOutcome Outcome { get; init; } = SettingsLoadOutcome.Ok;

    /// <summary>不可用时的原因（供界面与日志呈现，不参与任何系统写入判定）。</summary>
    public string? FallbackReason { get; init; }

    /// <summary>逐项跳过 / 忽略的警告（无效条目、重复标识、非当前内嵌 schema 等）。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>本次读取观察到的文件版本标识（供 CAS 写入比对）；非 <see cref="SettingsLoadOutcome.Ok"/> / <see cref="SettingsLoadOutcome.Missing"/> 结局时可能为 null。</summary>
    public string? Revision { get; init; }

    public bool CanApplyToSystem => Outcome.CanApplyToSystem();
}

/// <summary>档案目录的保存结果（失败时 Error 非空，调用方如实报告，不谎报成功）。</summary>
public sealed record ScenarioProfileSaveResult(bool Succeeded, string? Error = null)
{
    public static ScenarioProfileSaveResult Ok { get; } = new(true);

    public static ScenarioProfileSaveResult Fail(string error) => new(false, error);

    /// <summary>因期望版本（CAS）不匹配或无法复核而未写入（原文件保持不变），调用方可刷新后重试。</summary>
    public bool Conflict { get; init; }
}

/// <summary>档案的保存 / 删除结果（消息与失败原因分开，避免把失败文案当成功消息展示）。</summary>
public sealed record ScenarioProfileOperationResult
{
    public bool Succeeded { get; init; }

    public string? Error { get; init; }

    public string? Message { get; init; }

    /// <summary>本次保存出的档案（删除时为被删除的档案）。</summary>
    public ScenarioProfile? Profile { get; init; }

    public static ScenarioProfileOperationResult Ok(string message, ScenarioProfile profile) =>
        new() { Succeeded = true, Message = message, Profile = profile };

    public static ScenarioProfileOperationResult Fail(string error) => new() { Error = error };
}

/// <summary>
/// 一次档案切换的结果。三种结局必须分开（刻意不全套两要素信封约定，原因见下）：
/// <list type="number">
/// <item><see cref="Succeeded"/> 为 true（<see cref="Error"/> 为 null 且无失败步骤）：完整切换成功。</item>
/// <item><see cref="Error"/> 非空：前置条件失败（档案不可用、读不到当前状态、上一档保存失败、写前备份失败、配置写入失败）——本次没有按档案改动系统。
/// 即便 <see cref="Steps"/> 中记录了失败的配置写入步骤使 <see cref="HasFailures"/> 为 true，只要 <see cref="Error"/> 非空就不是半切换。</item>
/// <item>半切换（<see cref="IsPartialSwitch"/> 为 true，即 <see cref="Error"/> 为 null 且 <see cref="HasFailures"/> 为 true）：
/// 部分步骤已写进系统。<see cref="Error"/> 在这里**刻意保持 null**，供自动场景与界面据此区分"清掉临时记录即可"与"保留恢复依据、提供重试或切回上一档"；
/// 半切换信息由 <see cref="HasFailures"/> / <see cref="IsPartialSwitch"/> 与 <see cref="Steps"/> 结构化承载。</item>
/// </list>
/// </summary>
public sealed record ScenarioProfileSwitchResult
{
    /// <summary>前置条件失败的原因；非空表示本次切换未开始系统改动（系统未按档案改动）。半切换时该值为 null。</summary>
    public string? Error { get; init; }

    /// <summary>逐步骤结局（机器级配置写入、三条订阅、电源计划、当前档标记），顺序即执行顺序。</summary>
    public IReadOnlyList<OperationItemResult> Steps { get; init; } = [];

    /// <summary>切换前自动保存的上一档；目标本身就是"上一档"时为 null（未覆盖它）。</summary>
    public ScenarioProfile? PreviousProfile { get; init; }

    public string? TargetProfileId { get; init; }

    public string? TargetProfileName { get; init; }

    /// <summary>切换前对 <c>games.json</c> 的备份路径（现文件不存在时为 null）。</summary>
    public string? SettingsBackupPath { get; init; }

    public bool HasFailures => Steps.Any(step => step.Status.IsFailure());

    /// <summary>是否为半切换：<see cref="Error"/> 为 null 且至少一个执行步骤失败（系统已部分按档案改动）。</summary>
    public bool IsPartialSwitch => Error is null && HasFailures;

    /// <summary>目标档案不存在（或准备期间被并发删除）导致未执行；与读取失败 / 备份失败等其它前置失败区分。</summary>
    public bool TargetMissing { get; init; }

    /// <summary>切换完整成功：没有前置条件失败，且每个步骤都没有失败。</summary>
    public bool Succeeded => Error is null && !HasFailures;

    public static ScenarioProfileSwitchResult Fail(string error) => new() { Error = error };
}
