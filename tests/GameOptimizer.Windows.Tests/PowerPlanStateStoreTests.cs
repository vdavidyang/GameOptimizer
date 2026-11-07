using GameOptimizer.Windows.IO;
using Microsoft.Win32;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// PowerPlanStateStore 的确定性行为测试（ERR-04 失败注入）：注册表打开面经内部接缝替换，
/// 锁定"读取 / 清除失败不吞"——吞掉会把读取失败静默当作"无记录"，Core 用例里本应产生
/// 警告的 catch（PowerPlanService / GameExitPowerPlanService）变成死代码，回退"平衡"方案
/// 无任何留痕。键缺失仍按"无记录"返回 null（这是正常语义，不是失败）。真实注册表行为
/// 由 GAMEOPTIMIZER_ITEST=1 门控的集成用例与隔离 VM 验收覆盖。
/// </summary>
public sealed class PowerPlanStateStoreTests
{
    [Fact]
    public void Get_WhenRegistryOpenFails_ThrowsInsteadOfSwallowing()
    {
        var store = new PowerPlanStateStore((_, _) => throw new InvalidOperationException("模拟注册表打开失败"));

        Assert.Throws<InvalidOperationException>(() => store.GetPreviousActiveSchemeGuid());
    }

    [Fact]
    public void Get_WhenKeyMissing_ReturnsNullAsNoRecord()
    {
        var store = new PowerPlanStateStore((_, _) => null);

        Assert.Null(store.GetPreviousActiveSchemeGuid());
    }

    [Fact]
    public void Clear_WhenRegistryOpenFails_ThrowsInsteadOfSwallowing()
    {
        var store = new PowerPlanStateStore((_, _) => throw new InvalidOperationException("模拟注册表打开失败"));

        Assert.Throws<InvalidOperationException>(() => store.ClearPreviousActiveSchemeGuid());
    }

    [Fact]
    public void Clear_WhenKeyMissing_IsNoOpWithoutThrowing()
    {
        var store = new PowerPlanStateStore((_, _) => null);

        store.ClearPreviousActiveSchemeGuid();
    }
}
