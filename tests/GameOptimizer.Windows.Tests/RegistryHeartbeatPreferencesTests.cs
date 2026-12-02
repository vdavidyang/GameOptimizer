using GameOptimizer.Core.Status;
using GameOptimizer.Windows.IO;
using Microsoft.Win32;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 回调心跳偏好的注册表适配器回归（FEAT-37）：以 HKCU 临时键替换真实 HKLM 访问（测试接缝），
/// 锁定默认开 / 阈值 1–30 折算、保存往返与写失败上抛；键为测试专用路径，Dispose 精确清理。
/// </summary>
[Trait("Category", "Process")]
public sealed class RegistryHeartbeatPreferencesTests : IDisposable
{
    // 唯一子键且只删自己的子树（并行测试类不共享根键，FEAT-32 偏好测试同一做法）。
    private readonly string _keyPath = $@"Software\GameOptimizerTests\Heartbeat_{Guid.NewGuid():N}";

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

    private RegistryHeartbeatPreferences Create() =>
        new(
            path => Registry.CurrentUser.OpenSubKey(path.Replace(@"SOFTWARE\GameOptimizer\Heartbeat", _keyPath)),
            path => Registry.CurrentUser.CreateSubKey(path.Replace(@"SOFTWARE\GameOptimizer\Heartbeat", _keyPath)));

    [Fact]
    public void MissingKey_FoldsToDefaults()
    {
        var preferences = Create();

        Assert.True(preferences.GetEnabled());
        Assert.Equal(IHeartbeatPreferences.DefaultStaleAfterDays, preferences.GetStaleAfterDays());
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public void GetEnabled_NonZeroFoldsToEnabled(int stored, bool expected)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
        {
            key.SetValue("Enabled", stored, RegistryValueKind.DWord);
        }

        Assert.Equal(expected, Create().GetEnabled());
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(14, 14)]
    [InlineData(30, 30)]
    [InlineData(0, IHeartbeatPreferences.DefaultStaleAfterDays)]
    [InlineData(31, IHeartbeatPreferences.DefaultStaleAfterDays)]
    public void GetStaleAfterDays_ClampsToSupportedRange(int stored, int expected)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
        {
            key.SetValue("StaleAfterDays", stored, RegistryValueKind.DWord);
        }

        Assert.Equal(expected, Create().GetStaleAfterDays());
    }

    [Fact]
    public void GetStaleAfterDays_NonDwordValue_FoldsToDefault()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
        {
            key.SetValue("StaleAfterDays", "14", RegistryValueKind.String);
        }

        Assert.Equal(IHeartbeatPreferences.DefaultStaleAfterDays, Create().GetStaleAfterDays());
    }

    [Fact]
    public void SaveThenGet_RoundTripsBothStates()
    {
        var preferences = Create();

        preferences.SaveEnabled(false);
        Assert.False(preferences.GetEnabled());

        preferences.SaveEnabled(true);
        Assert.True(preferences.GetEnabled());
    }

    [Fact]
    public void Save_CreateFailure_PropagatesToCaller()
    {
        var preferences = new RegistryHeartbeatPreferences(
            _ => Registry.CurrentUser.OpenSubKey(_keyPath),
            _ => throw new UnauthorizedAccessException("拒绝访问"));

        Assert.Throws<UnauthorizedAccessException>(() => preferences.SaveEnabled(true));
    }
}
