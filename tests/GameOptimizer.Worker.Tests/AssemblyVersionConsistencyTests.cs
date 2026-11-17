using GameOptimizer.Core.Operations;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Worker.Tests;

/// <summary>
/// REL-01：发布版本单一来源的结构性回归 —— 生产程序集的版本必须同源
/// （发布链以同一 <c>-p:Version</c> 传入构建与发布，Core / Windows 经
/// ProjectReference 全局属性继承随 Worker 一起取版本）。任何一个项目
/// 单独设置版本属性都会让本用例失败；本地无版本构建时三者同为 SDK 默认
/// 1.0.0，用例恒真（钉住"不允许第二套版本来源"的接线）。
/// </summary>
public sealed class AssemblyVersionConsistencyTests
{
    [Fact]
    public void Worker_Core_And_Windows_Assemblies_ShareOneVersionSource()
    {
        var worker = typeof(CommandRouter).Assembly.GetName().Version;
        var core = typeof(WorkerExitCodes).Assembly.GetName().Version;
        var windows = typeof(ProgramDataLocations).Assembly.GetName().Version;

        Assert.Equal(core, worker);
        Assert.Equal(core, windows);
    }
}
