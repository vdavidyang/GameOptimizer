using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>保存结果（失败时 Error 非空，调用方如实报告，不谎报成功）。</summary>
public sealed record SettingsSaveResult(bool Succeeded, string? Error = null)
{
    public static SettingsSaveResult Ok { get; } = new(true);

    public static SettingsSaveResult Fail(string error) => new(false, error);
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
}
