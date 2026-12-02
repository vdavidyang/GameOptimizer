using System.Diagnostics;

namespace GameOptimizer.App;

/// <summary>打开由 App 生成或验证的外部链接。</summary>
public interface IExternalLinkLauncher
{
    void Launch(string url);
}

internal sealed class ShellExternalLinkLauncher : IExternalLinkLauncher
{
    public void Launch(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
