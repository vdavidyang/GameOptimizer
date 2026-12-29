using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;

namespace GameOptimizer.Core.Settings;

/// <summary>保存结果（失败时 Error 非空，调用方如实报告，不谎报成功）。</summary>
public sealed record SettingsSaveResult(bool Succeeded, string? Error = null)
{
    public static SettingsSaveResult Ok { get; } = new(true) { ReasonCode = SettingsSaveReasonCode.Success };

    public static SettingsSaveResult Fail(
        string error,
        SettingsSaveReasonCode reasonCode = SettingsSaveReasonCode.WriteFailed) =>
        new(false, error) { ReasonCode = reasonCode };

    /// <summary>Stable code; <see cref="Error"/> remains display text for existing callers.</summary>
    public SettingsSaveReasonCode ReasonCode { get; init; } = SettingsSaveReasonCode.WriteFailed;

    /// <summary>
    /// 失败发生在写前备份阶段（写回已取消，当前配置未修改）。调用方据此给出自己的备份失败文案
    /// （导入 / 配置档切换 / 快照恢复各自有稳定措辞）；普通写入失败为 false。
    /// </summary>
    public bool BackupFailed { get; init; }

    /// <summary>本次写入前生成的备份路径（<c>games.json.&lt;原因&gt;-&lt;时间戳&gt;.bak</c>）；原文件不存在（首次保存）时为 null。</summary>
    public string? BackupPath { get; init; }
}

/// <summary>配置写入工作单元的可选项（SET-03）。</summary>
public sealed record SettingsWriteOptions
{
    /// <summary>
    /// 未显式指定备份原因的普通写入（页面保存等）：替换既有文件时仍按默认原因 <c>Save</c>
    /// 生成写前备份（CFG-04，备份保留策略由后续功能承担）。
    /// </summary>
    public static SettingsWriteOptions None { get; } = new();

    /// <summary>写前备份的命名原因；null = 使用默认原因 <c>Save</c>（替换既有文件时总会备份）。</summary>
    public string? BackupReason { get; init; }

    internal FileRevision? ExpectedRevision { get; init; }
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

    /// <summary>Reads the configuration without migrating it or creating recovery files.</summary>
    SettingsLoadResult LoadReadOnly() => Load();

    /// <summary>原子保存配置（先写临时文件再替换）；调用方负责先校验条目。</summary>
    SettingsSaveResult Save(OptimizerSettings settings);

    /// <summary>
    /// 配置写入工作单元（SET-03）：跨进程串行 → 写前备份 → 唯一临时文件 → 原子替换。
    /// 替换既有文件时写前备份是**默认行为**（CFG-04：未指定原因时记作 <c>Save</c>），备份失败即取消写回
    /// （<see cref="SettingsSaveResult.BackupFailed"/>），原文件保持可恢复；原文件不存在（首次保存）不产生备份。
    /// 导入 / 配置档切换 / 快照恢复 / 旧格式迁移各自传入明确原因。
    /// </summary>
    SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options);
}
