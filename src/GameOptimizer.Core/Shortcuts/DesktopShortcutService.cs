namespace GameOptimizer.Core.Shortcuts;

/// <summary>
/// 桌面快捷方式用例（P3-6）：为当前应用程序（GameOptimizer.App）创建桌面快捷方式。
/// 名称与描述沿用既有产品文案（与 PS 版一致）；新栈的 App 带 requireAdministrator 清单，
/// 双击自动 UAC 提权，故无需再置位 RunAsUser。
/// </summary>
public sealed class DesktopShortcutService
{
    public const string DefaultShortcutFileName = "鱼腥味的游戏优化工具箱.lnk";
    public const string DefaultDescription = "鱼腥味的游戏优化工具箱";

    private readonly IShortcutService _shortcuts;

    public DesktopShortcutService(IShortcutService shortcuts) => _shortcuts = shortcuts;

    public ShortcutResult CreateAppDesktopShortcut()
    {
        var targetPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(targetPath))
        {
            return ShortcutResult.Fail("无法确定当前应用程序路径");
        }

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        if (string.IsNullOrEmpty(desktop))
        {
            return ShortcutResult.Fail("无法解析桌面目录");
        }

        var request = new ShortcutRequest
        {
            ShortcutPath = Path.Combine(desktop, DefaultShortcutFileName),
            TargetPath = targetPath,
            WorkingDirectory = AppContext.BaseDirectory,
            Description = DefaultDescription,
        };
        return _shortcuts.Create(request);
    }
}
