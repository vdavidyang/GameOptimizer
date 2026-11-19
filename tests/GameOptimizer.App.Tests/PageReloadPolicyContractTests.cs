using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 页面加载口径契约（UI-04 定案）：三个"挂内容控件 Loaded"的页面是两种并存且都刻意的口径 ——
/// <list type="bullet">
/// <item><c>GamePriorityPage</c>：**每次导航全量重查**（IFEO 优先级 / 订阅 / 电源计划可被外部改变，
/// 回到本页必须看到现网事实；外部漂移正是该页要反映的对象）——无首刷守卫，且意图注释钉住定案。</item>
/// <item><c>StatusPage</c> / <c>ToolsPage</c>：**仅首次加载刷新一次**（状态卡与快照列表的低频只读快照，
/// 手动刷新入口在页面上）——保留 <c>_autoRefreshed</c> 守卫。</item>
/// </list>
/// 不实例化 XAML（与 <c>XamlAccessibilityContractTests</c> 同一取证方式，直接读代码后置源文件），
/// 锁定"页面行为与注释 / 定案一致"：守住守卫差异不被无意抹平，守住意图注释不丢失。
/// </summary>
public sealed class PageReloadPolicyContractTests
{
    [Fact]
    public void GamePriorityPage_ReloadsOnEveryNavigation_WithPinnedIntent()
    {
        var source = ReadPageSource("GamePriorityPage.xaml.cs");

        // 行为面：Loaded 直接执行重查，没有任何首刷守卫。
        Assert.Contains("ViewModel.ReloadCommand.Execute(null)", source);
        Assert.DoesNotContain("_autoRefreshed", source);

        // 意图面：注释钉住定案编号与"外部漂移"理由（删守卫或删注释都会让本用例翻红）。
        Assert.Contains("UI-04", source);
        Assert.Contains("外部漂移", source);
    }

    [Fact]
    public void StatusAndToolsPages_KeepFirstLoadOnlyGuard()
    {
        Assert.Contains("_autoRefreshed", ReadPageSource("StatusPage.xaml.cs"));
        Assert.Contains("_autoRefreshed", ReadPageSource("ToolsPage.xaml.cs"));
    }

    private static string ReadPageSource(string fileName)
    {
        var appRoot = FindRepositoryRoot();
        return File.ReadAllText(Path.Combine(appRoot, "src", "GameOptimizer.App", "Pages", fileName));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GameOptimizer.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("找不到仓库根目录（GameOptimizer.slnx）。");
    }
}
