using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Updates;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// REL-01：发布版本单一来源的结构性回归 —— App / Core / Windows 三个生产程序集
/// 的版本必须同源（发布链以同一 <c>-p:Version</c> 传入构建与发布）。任何一个项目
/// 单独设置版本属性都会让本用例失败；本地无版本构建时三者同为 SDK 默认 1.0.0，
/// 用例恒真（钉住"不允许第二套版本来源"的接线）。Worker 侧的对称用例见
/// GameOptimizer.Worker.Tests，四个生产程序集由两处合并覆盖。
/// </summary>
public sealed class AssemblyVersionConsistencyTests
{
    [Fact]
    public void App_Core_And_Windows_Assemblies_ShareOneVersionSource()
    {
        var app = typeof(AboutViewModel).Assembly.GetName().Version;
        var core = typeof(IReleaseFeed).Assembly.GetName().Version;
        var windows = typeof(ProgramDataLocations).Assembly.GetName().Version;

        Assert.Equal(core, app);
        Assert.Equal(core, windows);
    }
}
