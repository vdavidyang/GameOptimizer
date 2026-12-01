using GameOptimizer.Windows.IO;
using Microsoft.Win32;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 部署体检首次提示偏好的注册表适配器回归（FEAT-33）：以 HKCU 临时键替换真实 HKLM 访问（测试接缝），
/// 锁定默认"仍要提示"折算（值缺失 / 读取失败 / 非 1）、保存往返与写失败上抛；键为测试专用路径，
/// Dispose 只删自己的子树（不与并行测试类共享根键 —— FEAT-32 全量跑翻红后的既定夹具纪律）。
/// </summary>
[Trait("Category", "Process")]
public sealed class RegistryDeploymentWizardPreferencesTests : IDisposable
{
    private readonly string _keyPath = $@"Software\GameOptimizerTests\Wizard_{Guid.NewGuid():N}";

    public void Dispose()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        }
        catch (ArgumentException)
        {
            // 键不存在：清理目标本就是"恢复到不存在"。
        }
    }

    private RegistryDeploymentWizardPreferences Create() =>
        new(
            path => Registry.CurrentUser.OpenSubKey(path.Replace(@"SOFTWARE\GameOptimizer\DeploymentWizard", _keyPath)),
            path => Registry.CurrentUser.CreateSubKey(path.Replace(@"SOFTWARE\GameOptimizer\DeploymentWizard", _keyPath)));

    [Fact]
    public void GetPromptDismissed_MissingKey_FoldsToShowAgain()
    {
        Assert.False(Create().GetPromptDismissed());
    }

    [Fact]
    public void GetPromptDismissed_NonOneValues_FoldToShowAgain()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
        {
            key.SetValue("PromptDismissed", 2, RegistryValueKind.DWord);
        }

        Assert.False(Create().GetPromptDismissed());
    }

    [Fact]
    public void SaveThenGet_RoundTrips()
    {
        var preferences = Create();
        Assert.False(preferences.GetPromptDismissed());

        preferences.SavePromptDismissed();

        Assert.True(preferences.GetPromptDismissed());
    }

    [Fact]
    public void Save_CreateFailure_PropagatesToCaller()
    {
        var preferences = new RegistryDeploymentWizardPreferences(
            _ => Registry.CurrentUser.OpenSubKey(_keyPath),
            _ => throw new UnauthorizedAccessException("拒绝访问"));

        Assert.Throws<UnauthorizedAccessException>(() => preferences.SavePromptDismissed());
    }
}
