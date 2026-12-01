using GameOptimizer.Windows.IO;
using Microsoft.Win32;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// IFEO 漂移自愈偏好的注册表适配器回归（FEAT-32）：以 HKCU 临时键替换真实 HKLM 访问（测试接缝），
/// 锁定默认关折算（值缺失 / 读取失败 / 非 1）、保存往返与写失败上抛；键为测试专用路径，Dispose 精确清理。
/// </summary>
[Trait("Category", "Process")]
public sealed class RegistryIfeoDriftRepairPreferencesTests : IDisposable
{
    // 唯一子键且只删自己的子树：并行测试类不共享根键、互不拆除（共享根 + 整树删除在并行下
    // 会拆掉他类正在使用的键——本任务全量跑实测翻红一次，改独立子键后消除）。
    private readonly string _keyPath = $@"Software\GameOptimizerTests\Repair_{Guid.NewGuid():N}";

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

    private RegistryIfeoDriftRepairPreferences Create() =>
        new(
            path => Registry.CurrentUser.OpenSubKey(path.Replace(@"SOFTWARE\GameOptimizer\IfeoDriftRepair", _keyPath)),
            path => Registry.CurrentUser.CreateSubKey(path.Replace(@"SOFTWARE\GameOptimizer\IfeoDriftRepair", _keyPath)));

    [Fact]
    public void GetEnabled_MissingKey_FoldsToDefaultOff()
    {
        Assert.False(Create().GetEnabled());
    }

    [Fact]
    public void GetEnabled_NonOneValues_FoldToOff()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
        {
            key.SetValue("Enabled", 2, RegistryValueKind.DWord);
        }

        Assert.False(Create().GetEnabled());
    }

    [Fact]
    public void SaveThenGet_RoundTripsBothStates()
    {
        var preferences = Create();

        preferences.Save(true);
        Assert.True(preferences.GetEnabled());

        preferences.Save(false);
        Assert.False(preferences.GetEnabled());
    }

    [Fact]
    public void Save_CreateFailure_PropagatesToCaller()
    {
        var preferences = new RegistryIfeoDriftRepairPreferences(
            _ => Registry.CurrentUser.OpenSubKey(_keyPath),
            _ => throw new UnauthorizedAccessException("拒绝访问"));

        Assert.Throws<UnauthorizedAccessException>(() => preferences.Save(true));
    }
}
