using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>保存结果（失败时 Error 非空，调用方如实报告，不谎报成功）。</summary>
public sealed record SettingsSaveResult(bool Succeeded, string? Error = null)
{
    public static SettingsSaveResult Ok { get; } = new(true);

    public static SettingsSaveResult Fail(string error) => new(false, error);

    /// <summary>
    /// 失败发生在写前备份阶段（写回已取消，当前配置未修改）。调用方据此给出自己的备份失败文案
    /// （导入 / 配置档切换 / 快照恢复各自有稳定措辞）；普通写入失败为 false。
    /// </summary>
    public bool BackupFailed { get; init; }

    /// <summary>本次写入前生成的备份路径（<c>games.json.&lt;原因&gt;-&lt;时间戳&gt;.bak</c>）；未要求备份或原文件不存在时为 null。</summary>
    public string? BackupPath { get; init; }
}

/// <summary>配置写入工作单元的可选项（SET-03）。</summary>
public sealed record SettingsWriteOptions
{
    /// <summary>不备份的默认写入（页面保存、旧配置导入等既有语义）。</summary>
    public static SettingsWriteOptions None { get; } = new();

    /// <summary>写前备份的命名原因；null 表示本次写入不生成备份。</summary>
    public string? BackupReason { get; init; }
}

/// <summary>游戏/反作弊配置的读取与保存（实现方负责原子写入与迁移，见计划 §3 P1/P3）。</summary>
public interface IGameSettingsStore
{
    /// <summary>
    /// 加载当前配置；失败时回退默认并说明原因，不抛异常打断调用方。
    /// 结果带 <see cref="SettingsLoadResult.Outcome"/>：只有 <see cref="SettingsLoadOutcome.Ok"/> /
    /// <see cref="SettingsLoadOutcome.Missing"/> 可作为系统写入依据，调用方必须检查
    /// <see cref="SettingsLoadResult.CanApplyToSystem"/>（CFG-01）。
    /// 旧数组格式在加载时自动迁移（备份原文件后原子写入新格式，P3 落地）。
    /// </summary>
    SettingsLoadResult Load();

    /// <summary>原子保存配置（先写临时文件再替换）；调用方负责先校验条目。</summary>
    SettingsSaveResult Save(OptimizerSettings settings);

    /// <summary>
    /// 配置写入工作单元（SET-03）：跨进程串行 → 写前备份 → 唯一临时文件 → 原子替换。
    /// 与 <see cref="Save(OptimizerSettings)"/> 是同一个写入实现，只按 <paramref name="options"/> 增加
    /// "备份在锁内、写回之前完成"这一步；备份失败即取消写回（<see cref="SettingsSaveResult.BackupFailed"/>），
    /// 原文件保持可恢复。需要写前备份的入口（配置导入 / 配置档切换 / 快照恢复 / 旧格式迁移）必须经过本重载。
    /// </summary>
    SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options);
}
