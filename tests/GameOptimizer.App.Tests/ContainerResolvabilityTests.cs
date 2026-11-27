using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Settings;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 容器可解析性测试（MAINT-15）：组合根按层拆分（<see cref="AppComposition"/>）后的注册全集
/// 在"临时数据目录 + NullLogger"下逐项真解析 —— 漏注册 / 构造依赖断裂在测试期暴露，
/// 不再等运行时。XAML 页面与主窗口不能在无 XAML 环境的测试宿主构造（InitializeComponent 需要
/// XAML 运行时），它们以**注册描述符存在性**断言（移除任一页面注册即红），其构造依赖由
/// ViewModel 的真解析覆盖；页面单例与全部非 XAML 单例的解析结果与身份（同实例）一并锁定。
/// 本测试不触碰真实 %ProgramData%（数据目录指向测试临时目录），适配器构造均为惰性
/// （注册表 / WMI / HTTP 只在方法调用时访问）。
/// </summary>
public sealed class ContainerResolvabilityTests : IDisposable
{
    private readonly string _dataDirectory;
    private readonly ServiceProvider _provider;
    private readonly List<ServiceDescriptor> _descriptors;

    public ContainerResolvabilityTests()
    {
        _dataDirectory = Path.Combine(Path.GetTempPath(), "go-app-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataDirectory);
        var locations = new ProgramDataLocations(_dataDirectory);
        var settingsStore = new JsonGameSettingsStore(locations.GamesJsonPath);

        var services = new ServiceCollection();
        services.AddWindows(locations, settingsStore);
        services.AddCore(locations, settingsStore);
        services.AddAppServices(settingsStore);
        services.AddViewModels();
        services.AddPages();
        // 组合根在生产建立本机文件日志；测试用 NullLogger 等价物（日志不进本测试的断言面）。
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));

        _descriptors = services.ToList();
        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        try
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>全部非 XAML 注册（含工厂与接口转发）逐项解析且不为 null；单例身份在两次解析间保持。</summary>
    [Fact]
    public void EveryNonXamlRegistration_ResolvesToTheSameSingleton()
    {
        var resolved = new List<object>();
        foreach (var descriptor in NonXamlDescriptors())
        {
            if (descriptor.ServiceType.IsGenericTypeDefinition)
            {
                continue; // ILogger<> 开放泛型：由 ViewModel 的 closed ILogger<T> 解析覆盖。
            }

            var first = _provider.GetService(descriptor.ServiceType);
            Assert.True(first is not null,
                $"注册的 {descriptor.ServiceType.FullName} 无法解析（漏注册依赖或构造失败）");
            var second = _provider.GetService(descriptor.ServiceType);
            Assert.Same(first, second);
            resolved.Add(first);
        }

        Assert.NotEmpty(resolved);
    }

    /// <summary>七个页面与主窗口全部已注册（XAML 类型不能在测试宿主构造，以描述符断言替代实例化）。</summary>
    [Fact]
    public void EveryPageAndMainWindow_IsRegistered()
    {
        var registered = _descriptors
            .Select(d => d.ImplementationType ?? d.ServiceType)
            .Select(t => t.Name)
            .ToHashSet();

        foreach (var name in new[] { "StatusPage", "AutoOptimizePage", "EventsPage", "GamePriorityPage",
                 "ToolsPage", "LogPage", "AboutPage", "MainWindow" })
        {
            Assert.True(registered.Contains(name), $"组合根缺少 {name} 的注册");
        }
    }

    /// <summary>七个 ViewModel 全部真解析（页面的构造依赖由此覆盖：页面只装配 ViewModel）。</summary>
    [Fact]
    public void EveryViewModel_Resolves()
    {
        StatusViewModel status = _provider.GetRequiredService<StatusViewModel>();
        AutoOptimizeViewModel autoOptimize = _provider.GetRequiredService<AutoOptimizeViewModel>();
        EventsViewModel events = _provider.GetRequiredService<EventsViewModel>();
        GamePriorityViewModel gamePriority = _provider.GetRequiredService<GamePriorityViewModel>();
        ToolsViewModel tools = _provider.GetRequiredService<ToolsViewModel>();
        LogViewModel log = _provider.GetRequiredService<LogViewModel>();
        AboutViewModel about = _provider.GetRequiredService<AboutViewModel>();

        Assert.NotNull(status);
        Assert.NotNull(autoOptimize);
        Assert.NotNull(events);
        Assert.NotNull(gamePriority);
        Assert.NotNull(tools);
        Assert.NotNull(log);
        Assert.NotNull(about);
    }

    /// <summary>关键 Core 接口全部可取得（呈现层与 Worker 回调共用的消费面）。</summary>
    [Fact]
    public void KeyCoreInterfaces_AreResolvable()
    {
        Assert.IsAssignableFrom<IGameDataLocations>(_provider.GetRequiredService<IGameDataLocations>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.Settings.IGameSettingsStore>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.Optimization.IProcessPriorityStore>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.Optimization.IWmiSubscriptionManager>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.PowerPlan.IPowerPlanAdapter>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.Status.IOptimizerStatusService>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.Diagnostics.IDiagnosticsService>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.Events.IOptimizationEventLog>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.Updates.IUpdateCheckPreferences>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.Profiles.IScenarioProfileStore>());
        Assert.NotNull(_provider.GetService<GameOptimizer.Core.Discovery.IGameInstallationScanner>());
    }

    private IEnumerable<ServiceDescriptor> NonXamlDescriptors() =>
        _descriptors.Where(descriptor =>
        {
            var type = descriptor.ImplementationType;
            return type is null
                || !(type.Name.EndsWith("Page", StringComparison.Ordinal)
                     || type.Name.EndsWith("Dialog", StringComparison.Ordinal)
                     || type.Name == "MainWindow");
        });
}
