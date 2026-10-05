using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>设置加载来源：实际文件或内置默认。</summary>
public enum SettingsSource
{
    /// <summary>成功读取自数据目录中的 games.json。</summary>
    File,

    /// <summary>文件缺失/不可读/格式不受支持，回退到内置默认列表。</summary>
    Defaults,
}

/// <summary>
/// 设置加载结果：<see cref="Settings"/> 非空时可用；回退时 <see cref="FallbackReason"/>
/// 说明原因（供状态页展示，不做静默覆盖）。旧数组格式的自动迁移（备份原文件后原子写入新格式）已随 P3 落地。
/// </summary>
public sealed class SettingsLoadResult
{
    public required OptimizerSettings Settings { get; init; }
    public SettingsSource Source { get; init; } = SettingsSource.File;

    /// <summary>逐项校验被跳过的条目警告（条目级失败不阻断其余项，对齐 PS 版语义）。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public string? FallbackReason { get; init; }
}
