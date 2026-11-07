using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>冒烟验证：测试工程可以引用 WinUI App 工程并装配 ViewModel（不实例化 XAML 类型）。</summary>
public sealed class ViewModelWiringTests
{
    [Fact]
    public void Harness_CreatesViewModels_WithoutTouchingSystem()
    {
        var harness = new AppTestHarness();

        var status = harness.CreateStatusViewModel();
        var autoOptimize = harness.CreateAutoOptimizeViewModel();
        var gamePriority = harness.CreateGamePriorityViewModel();

        Assert.Equal(6, status.Items.Count);
        Assert.Equal(6, status.Items.Select(i => i.Title).Distinct().Count());
        Assert.False(autoOptimize.StatesKnown);
        Assert.False(autoOptimize.CanToggle);
        Assert.Empty(gamePriority.Games);

        // 布景默认数据可从设置服务读回（走真实 GameSettingsService）。
        var settings = harness.SettingsService.Load();
        Assert.Equal(2, settings.Settings.Games.Count);
        Assert.Single(settings.Settings.AntiCheat);
    }

    [Fact]
    public void WorkerPath_IsAbsoluteQuotablePath()
    {
        var callback = WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

        Assert.Equal($"\"{AppTestHarness.WorkerExePath}\" {KnownIdentifiers.WorkerCommandOptimizeAntiCheat}", callback.CommandLine);
        Assert.Equal(@"C:\Program Files\GameOptimizer\Worker", callback.WorkingDirectory);
    }
}
