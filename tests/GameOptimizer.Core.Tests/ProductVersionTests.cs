using GameOptimizer.Core;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 产品版本单源（MAINT-16）：Resolve / ResolveFor 共用三段格式与回退链；显式程序集解析锁定
/// 调用方自身程序集语义（Worker --version / App 启动日志 / 关于页 / User-Agent 的共同实现）。
/// 测试宿主的入口程序集恒有版本，"0.0.0" 末端回退不可达，回退链的中间档（Core 程序集版本）
/// 由 <c>ResolveFor(null)</c> 直接触发。
/// </summary>
public sealed class ProductVersionTests
{
    [Fact]
    public void ResolveFor_ExplicitAssembly_ReturnsThreePartVersion()
    {
        var version = ProductVersion.ResolveFor(typeof(ProductVersionTests).Assembly);

        Assert.Matches(@"^\d+\.\d+\.\d+$", version);
        Assert.Equal(typeof(ProductVersionTests).Assembly.GetName().Version!.ToString(3), version);
    }

    [Fact]
    public void ResolveFor_NullEntry_FallsBackToCoreAssemblyVersion()
    {
        var version = ProductVersion.ResolveFor(null);

        Assert.Equal(typeof(ProductVersion).Assembly.GetName().Version!.ToString(3), version);
    }

    [Fact]
    public void Resolve_EqualsResolveForOfTheTestEntryAssembly()
    {
        // 测试宿主自身就是入口程序集：两条路径此时必然同值（生产中 Resolve 取 Worker / App）。
        Assert.Equal(ProductVersion.ResolveFor(System.Reflection.Assembly.GetEntryAssembly()), ProductVersion.Resolve());
    }
}
