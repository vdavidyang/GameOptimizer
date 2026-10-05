namespace GameOptimizer.Core.Shortcuts;

/// <summary>桌面快捷方式创建请求。</summary>
public sealed record ShortcutRequest
{
    /// <summary>.lnk 完整路径。</summary>
    public required string ShortcutPath { get; init; }

    /// <summary>目标程序完整路径。</summary>
    public required string TargetPath { get; init; }

    /// <summary>目标程序参数（可为空）。</summary>
    public string Arguments { get; init; } = string.Empty;

    /// <summary>工作目录。</summary>
    public string WorkingDirectory { get; init; } = string.Empty;

    /// <summary>快捷方式描述。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>是否置位 SLDF_RUN_AS_USER（对带 requireAdministrator 清单的程序无需置位）。</summary>
    public bool RunAsAdmin { get; init; }
}

/// <summary>快捷方式创建结果（失败时 Error 非空）。</summary>
public sealed record ShortcutResult(bool Succeeded, string? Error = null, string? ShortcutPath = null)
{
    public static ShortcutResult Ok(string shortcutPath) => new(true, ShortcutPath: shortcutPath);

    public static ShortcutResult Fail(string error) => new(false, error);
}

/// <summary>.lnk 快捷方式创建（实现位于 GameOptimizer.Windows，经 COM IShellLink/WScript.Shell）。</summary>
public interface IShortcutService
{
    ShortcutResult Create(ShortcutRequest request);
}
