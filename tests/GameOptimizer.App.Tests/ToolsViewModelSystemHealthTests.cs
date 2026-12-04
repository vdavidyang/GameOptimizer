using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Health;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 工具页「系统体检」卡片交互回归（FEAT-29）：命令走独占执行模板（忙碌门控 / 异常折算），
/// 结果为逐行呈现文本（状态 + 影响 + 手动调整入口）；脱敏开关只按最后一次报告重画不重查；
/// 整体失败不阻塞页面。探针为内存假件，全程零系统写入。
/// </summary>
public sealed class ToolsViewModelSystemHealthTests
{
    [Fact]
    public async Task RunHealthCheck_Success_RendersNineLinesWithStatesAndEntries()
    {
        var harness = new AppTestHarness();
        harness.SystemHealthProbe.Facts = new SystemHealthProbeFacts
        {
            GameModeAllowAuto = SystemHealthRegistryRead.Value(0),
            DefenderDisableRealtime = SystemHealthRegistryRead.Value(1),
        };
        var vm = CreateViewModel(harness);

        await vm.RunHealthCheckCommand.ExecuteAsync(null);

        Assert.Equal(9, vm.HealthLines.Count);
        Assert.True(vm.HasHealthReport);
        // 显式关闭 / 已关闭的项标"建议关注"，未设置的项按文档默认折算并注明。
        Assert.Contains("[建议关注] 游戏模式", vm.HealthLines[0]);
        Assert.Contains("手动调整：Windows 设置 > 游戏 > 游戏模式", vm.HealthLines[0]);
        Assert.Contains("[建议关注] Defender 实时防护", vm.HealthLines[5]);
        // 未设置 HAGS 不能折算为开或关。
        Assert.Contains("[无法确认] 硬件加速 GPU 计划", vm.HealthLines[2]);
        // 拓扑是呈现信息，无手动调整入口。
        Assert.Contains("[无法确认] 处理器拓扑", vm.HealthLines[8]);
        Assert.DoesNotContain("手动调整", vm.HealthLines[8]);
        Assert.Equal(string.Empty, vm.LastMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task RunHealthCheck_ProbeThrows_FoldsIntoPageMessageAndKeepsPageUsable()
    {
        var harness = new AppTestHarness();
        harness.SystemHealthProbe.Throw = true;
        var vm = CreateViewModel(harness);

        await vm.RunHealthCheckCommand.ExecuteAsync(null);

        Assert.Contains("系统体检失败", vm.LastMessage);
        Assert.Contains("体检探针不可用", vm.LastMessage);
        Assert.False(vm.HasHealthReport);
        Assert.False(vm.IsBusy);
        Assert.True(vm.RunHealthCheckCommand.CanExecute(null));
    }

    [Fact]
    public async Task RunHealthCheck_MaskToggle_RerendersDetailWithoutRequery()
    {
        var harness = new AppTestHarness();
        harness.SystemHealthProbe.Facts = new SystemHealthProbeFacts
        {
            GameModeAllowAuto = SystemHealthRegistryRead.Failed(
                @"读取 C:\ProgramData\GameOptimizer 相关注册表项失败"),
        };
        var vm = CreateViewModel(harness);

        await vm.RunHealthCheckCommand.ExecuteAsync(null);
        Assert.Contains(@"C:\ProgramData\GameOptimizer", vm.HealthLines[0]);
        Assert.Equal(1, harness.SystemHealthProbe.Calls);

        vm.MaskSensitiveInfo = true;
        Assert.DoesNotContain(@"C:\ProgramData\GameOptimizer", vm.HealthLines[0]);
        Assert.Contains("（已隐藏）", vm.HealthLines[0]);
        Assert.Equal(1, harness.SystemHealthProbe.Calls);

        vm.MaskSensitiveInfo = false;
        Assert.Contains(@"C:\ProgramData\GameOptimizer", vm.HealthLines[0]);
        Assert.Equal(1, harness.SystemHealthProbe.Calls);
    }

    [Fact]
    public async Task RunHealthCheck_WhileBusy_IsRejectedByExclusiveGate()
    {
        var harness = new AppTestHarness();
        var vm = CreateViewModel(harness);
        var block = new TaskCompletionSource();
        harness.SystemHealthProbe.OnRead = () => block.Task.Wait();

        var running = vm.RunHealthCheckCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => vm.IsBusy, "体检进入忙碌");

        // 忙碌拒绝只返回提示语、不写入页面提示条（ExclusiveOperationRunner 契约）；
        // 可观察行为是第二次调用不执行探针。
        await vm.RunHealthCheckCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);

        block.SetResult();
        await running;
        Assert.Equal(1, harness.SystemHealthProbe.Calls);
        Assert.False(vm.IsBusy);
    }

    private static ToolsViewModel CreateViewModel(AppTestHarness harness) => new(
        harness.CrossCleaner, harness.Diagnostics, harness.ReportExport, harness.HealthRepair,
        harness.SystemHealth, harness.SnapshotLibrary, harness.SettingsBackups, harness.Locations, harness.Tracker,
        NullLogger<ToolsViewModel>.Instance,
            new DeploymentCheckService(harness.Diagnostics),
            new CallbackDrillService(harness.WmiManager, harness.WorkerRunner),
            harness.WizardPreferences, harness.Worker, harness.Recovery, harness.SupportPackage);
}
