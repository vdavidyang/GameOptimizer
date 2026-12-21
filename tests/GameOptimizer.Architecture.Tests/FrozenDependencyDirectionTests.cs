using System.Reflection;
using System.Xml.Linq;
using NetArchTest.Rules;
using Xunit;

namespace GameOptimizer.Architecture.Tests;

/// <summary>
/// 冻结依赖方向的自动化守卫（MAINT-14，AGENTS.md 冻结约束 1）：分层此前只靠项目引用与人工检查，
/// Core 加一个 <c>System.Management</c> 包引用或 ViewModel 引用一个 <c>GameOptimizer.Windows</c>
/// 类型都不会令构建失败。断言分两层，全部在现有代码上为绿：
/// <list type="bullet">
/// <item>IL 元数据层（NetArchTest，编译产物）：Core 不触碰 Windows API 类型；App 的 ViewModel 与
/// 页面 / 对话框代码后置不依赖 <c>GameOptimizer.Windows</c>；Worker 不依赖 App；Windows 不依赖 App / Worker。</item>
/// <item>工程文件层（csproj 解析）：Core 的包引用不含 Windows API 包；项目引用只允许既定方向
/// （Worker → Core + Windows 等），unused 的包引用（编译器会剔除未使用的程序集引用）也拦得住。</item>
/// </list>
/// 刻意不做源码文本扫描（计划 MAINT-14 边界）；组合根（<c>App.xaml.cs</c>）是唯一允许同时看到
/// Core 与 Windows 的地方，页面对象在容器里装配，不在本守卫的禁止面内。
/// </summary>
public sealed class FrozenDependencyDirectionTests
{
    // ---- IL 元数据断言（NetArchTest）----

    [Fact]
    public void Core_Assembly_DoesNotTouchWindowsApiTypes()
    {
        var result = Types.InAssembly(Load("GameOptimizer.Core"))
            .ShouldNot()
            .HaveDependencyOnAny(
                "System.Management",
                "Microsoft.Win32",
                "Microsoft.UI",
                "Microsoft.WinUI",
                "Microsoft.WindowsAppSDK",
                "Microsoft.Windows.AppSdk",
                "Windows.")
            .GetResult();

        Assert.True(result.IsSuccessful, $"Core 触碰 Windows API 类型：{Describe(result)}");
    }

    [Fact]
    public void App_ViewModels_DoNotDependOnWindowsAdapters()
    {
        var result = Types.InAssembly(Load("GameOptimizer.App"))
            .That()
            .ResideInNamespace("GameOptimizer.App.ViewModels")
            .ShouldNot()
            .HaveDependencyOn("GameOptimizer.Windows")
            .GetResult();

        Assert.True(result.IsSuccessful, $"ViewModel 依赖 Windows 适配器：{Describe(result)}");
    }

    [Fact]
    public void App_Pages_DoNotDependOnWindowsAdapters()
    {
        var result = Types.InAssembly(Load("GameOptimizer.App"))
            .That()
            .ResideInNamespace("GameOptimizer.App")
            .And()
            .HaveNameEndingWith("Page")
            .ShouldNot()
            .HaveDependencyOn("GameOptimizer.Windows")
            .GetResult();

        Assert.True(result.IsSuccessful, $"页面代码后置依赖 Windows 适配器：{Describe(result)}");
    }

    [Fact]
    public void App_Dialogs_DoNotDependOnWindowsAdapters()
    {
        var result = Types.InAssembly(Load("GameOptimizer.App"))
            .That()
            .ResideInNamespace("GameOptimizer.App")
            .And()
            .HaveNameEndingWith("Dialog")
            .ShouldNot()
            .HaveDependencyOn("GameOptimizer.Windows")
            .GetResult();

        Assert.True(result.IsSuccessful, $"对话框代码后置依赖 Windows 适配器：{Describe(result)}");
    }

    [Fact]
    public void Worker_Assembly_DoesNotDependOnApp()
    {
        var result = Types.InAssembly(Load("GameOptimizer.Worker"))
            .ShouldNot()
            .HaveDependencyOn("GameOptimizer.App")
            .GetResult();

        Assert.True(result.IsSuccessful, $"Worker 依赖 App：{Describe(result)}");
    }

    [Fact]
    public void Windows_Assembly_DoesNotDependOnAppOrWorker()
    {
        var result = Types.InAssembly(Load("GameOptimizer.Windows"))
            .ShouldNot()
            .HaveDependencyOnAny("GameOptimizer.App", "GameOptimizer.Worker")
            .GetResult();

        Assert.True(result.IsSuccessful, $"Windows 依赖 App / Worker：{Describe(result)}");
    }

    // ---- 工程文件断言（csproj：包引用 + 项目引用）----

    [Fact]
    public void Core_ProjectFile_ReferencesNoWindowsPackagesOrProjects()
    {
        var (packages, projects) = ReadReferences("src/GameOptimizer.Core/GameOptimizer.Core.csproj");

        foreach (var package in packages)
        {
            Assert.False(IsWindowsApiPackage(package),
                $"Core 引用了 Windows API 包 {package}（冻结约束 1：Core 零 Windows 依赖）");
        }

        foreach (var project in projects)
        {
            Assert.False(IsLayeredProjectReference(project, "GameOptimizer.Windows", "GameOptimizer.App", "GameOptimizer.Worker"),
                $"Core 项目引用了 {project}（依赖方向必须单向：Windows / App → Core）");
        }
    }

    [Fact]
    public void Windows_ProjectFile_ReferencesNoAppOrWorkerProjects()
    {
        var (_, projects) = ReadReferences("src/GameOptimizer.Windows/GameOptimizer.Windows.csproj");

        foreach (var project in projects)
        {
            Assert.False(IsLayeredProjectReference(project, "GameOptimizer.App", "GameOptimizer.Worker"),
                $"Windows 项目引用了 {project}（依赖方向必须单向：App / Worker → Windows）");
        }
    }

    [Fact]
    public void Worker_ProjectFile_ReferencesNoAppProjects()
    {
        var (_, projects) = ReadReferences("src/GameOptimizer.Worker/GameOptimizer.Worker.csproj");

        foreach (var project in projects)
        {
            Assert.False(IsLayeredProjectReference(project, "GameOptimizer.App"),
                $"Worker 项目引用了 {project}（依赖方向必须单向：App → Core + Windows，Worker 不与 App 相依）");
        }
    }

    [Fact]
    public void Solution_DeclaresOnlyX64AndMapsEveryProjectToIt()
    {
        var solution = XDocument.Load(Path.Combine(FindRepoRoot(), "GameOptimizer.slnx"));

        var namedPlatforms = solution.Descendants("Platform")
            .Select(element => (string?)element.Attribute("Name"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToArray();
        Assert.Equal(["x64"], namedPlatforms);

        var projects = solution.Descendants("Project")
            .Where(element => ((string?)element.Attribute("Path"))?.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) == true)
            .ToArray();
        Assert.NotEmpty(projects);
        Assert.All(projects, project =>
        {
            Assert.Equal("*|x64", project.Element("Platform")?.Attribute("Solution")?.Value);
            Assert.Equal("x64", project.Element("Platform")?.Attribute("Project")?.Value);
        });
    }

    [Fact]
    public void ProductProjects_DeclareTheSupportedTargetFrameworks()
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/GameOptimizer.Core/GameOptimizer.Core.csproj"] = "net10.0",
            ["src/GameOptimizer.Windows/GameOptimizer.Windows.csproj"] = "net10.0-windows10.0.19041.0",
            ["src/GameOptimizer.App/GameOptimizer.App.csproj"] = "net10.0-windows10.0.19041.0",
            ["src/GameOptimizer.Worker/GameOptimizer.Worker.csproj"] = "net10.0-windows10.0.19041.0",
        };

        foreach (var (relativePath, targetFramework) in expected)
        {
            var project = XDocument.Load(Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar)));
            Assert.Equal(targetFramework, project.Descendants("TargetFramework").Single().Value);
        }
    }

    // ---- 断言辅助 ----

    private static Assembly Load(string name) => Assembly.Load(name);

    private static string Describe(NetArchTest.Rules.TestResult result) =>
        result.FailingTypeNames is { Count: > 0 } failing
            ? string.Join(", ", failing)
            : "（NetArchTest 未返回失败类型清单）";

    private static bool IsWindowsApiPackage(string packageName) =>
        packageName is "System.Management" or "Microsoft.Win32.Registry"
        || packageName.StartsWith("Microsoft.WinUI", StringComparison.Ordinal)
        || packageName.StartsWith("Microsoft.WindowsAppSDK", StringComparison.Ordinal)
        || packageName.StartsWith("Microsoft.Windows.SDK", StringComparison.Ordinal)
        || packageName.StartsWith("Microsoft.UI", StringComparison.Ordinal)
        || packageName.StartsWith("Windows.", StringComparison.Ordinal);

    private static bool IsLayeredProjectReference(string referencedProject, params string[] forbiddenLayers)
    {
        var name = Path.GetFileNameWithoutExtension(referencedProject);
        return forbiddenLayers.Contains(name, StringComparer.Ordinal);
    }

    private static (IReadOnlyList<string> Packages, IReadOnlyList<string> Projects) ReadReferences(
        string projectFileRelativePath)
    {
        var projectFile = Path.Combine(FindRepoRoot(), projectFileRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var document = XDocument.Load(projectFile);

        var packages = document.Descendants("PackageReference")
            .Select(element => (string?)element.Attribute("Include") ?? string.Empty)
            .Where(include => include.Length > 0)
            .ToList();
        var projects = document.Descendants("ProjectReference")
            .Select(element => (string?)element.Attribute("Include") ?? string.Empty)
            .Where(include => include.Length > 0)
            .ToList();

        return (packages, projects);
    }

    /// <summary>从测试输出目录向上定位仓库根（以 <c>GameOptimizer.slnx</c> 为界标）。</summary>
    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GameOptimizer.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory!.FullName;
    }
}
