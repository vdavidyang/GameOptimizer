using System.Diagnostics;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.App.ViewModels;
using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 游戏优先级页“运行中进程核对”区块（FEAT-36）：只读、不轮询、刷新走页面忙碌门控；
/// 报告文本呈现汇总与逐项对照，隐藏 PID 只重画不重查；配置不可读与配置为空分开呈现。
/// </summary>
public sealed class RuntimeVerificationPanelViewModelTests
{
    private static readonly OptimizerSettings OneGame = new()
    {
        Games = [new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High }],
        AntiCheat = [],
    };

    [Fact]
    public void InitialState_HasNoReportAndExplainsReadOnly()
    {
        using var harness = new AppTestHarness(OneGame);
        var panel = harness.CreateGamePriorityViewModel().RuntimeVerification;

        Assert.False(panel.HasReport);
        Assert.Equal(string.Empty, panel.ReportText);
        Assert.Contains("尚未核对", panel.StatusMessage);
        Assert.Contains("只读", panel.StatusMessage);
        Assert.Equal("刷新运行态核对", panel.RefreshButtonText);
        Assert.True(panel.CanRefresh);
        Assert.False(panel.MaskPids);
    }

    [Fact]
    public async Task Refresh_NoRunningProcess_ReportsNotRunningAndWritesNothing()
    {
        using var harness = new AppTestHarness(OneGame);
        var panel = harness.CreateGamePriorityViewModel().RuntimeVerification;

        await panel.RefreshCommand.ExecuteAsync(null);

        Assert.True(panel.HasReport);
        Assert.Contains("未运行", panel.ReportText);
        Assert.Contains("游戏一", panel.ReportText);
        Assert.Contains("game1", panel.ReportText);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Equal(0, harness.RunningProcessInspector.Calls);
        Assert.Equal("已核对 1 项运行中进程（只读，未修改任何设置）。", panel.StatusMessage);
    }

    [Fact]
    public async Task Refresh_WithAppliedProcess_ShowsExpectedAndActualWithPid()
    {
        using var harness = new AppTestHarness(OneGame);
        AddRunning(harness, 100, "game1", ProcessPriorityClass.High, 0xFE);
        harness.RunningProcessInspector.Facts[100] = AppliedGameFacts(100, 0xFE);
        var panel = harness.CreateGamePriorityViewModel().RuntimeVerification;

        await panel.RefreshCommand.ExecuteAsync(null);

        Assert.Contains("[已生效] 游戏 游戏一（game1.exe，进程 ID 100）", panel.ReportText);
        Assert.Contains("优先级：期望", panel.ReportText);
        Assert.Contains("IFEO", panel.ReportText);
        Assert.Contains("亲和性：期望 首核（CPU 0）不在相关性掩码内", panel.ReportText);
        Assert.Contains("实际 0xFE", panel.ReportText);
        Assert.Contains("内存优先级：期望 未请求（调度提示关闭）", panel.ReportText);
        Assert.Contains("期望项均已生效", panel.ReportText);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task MaskPids_RerendersWithoutRequery()
    {
        using var harness = new AppTestHarness(OneGame);
        AddRunning(harness, 100, "game1", ProcessPriorityClass.High, 0xFE);
        harness.RunningProcessInspector.Facts[100] = AppliedGameFacts(100, 0xFE);
        var panel = harness.CreateGamePriorityViewModel().RuntimeVerification;
        await panel.RefreshCommand.ExecuteAsync(null);
        var calls = harness.RunningProcessInspector.Calls;

        panel.MaskPids = true;

        Assert.DoesNotContain("PID 100", panel.ReportText);
        Assert.Contains("进程 ID 已隐藏", panel.ReportText);
        Assert.Equal(calls, harness.RunningProcessInspector.Calls);

        panel.MaskPids = false;

        Assert.Contains("进程 ID 100", panel.ReportText);
        Assert.Equal(calls, harness.RunningProcessInspector.Calls);
    }

    [Fact]
    public async Task Refresh_EmptyConfiguration_ShowsExplicitEmptyState()
    {
        using var harness = new AppTestHarness(new OptimizerSettings());
        var panel = harness.CreateGamePriorityViewModel().RuntimeVerification;

        await panel.RefreshCommand.ExecuteAsync(null);

        Assert.True(panel.HasReport);
        Assert.Contains("当前配置为空", panel.ReportText);
        Assert.Equal("当前配置为空：没有可核对的游戏 / 反作弊进程。", panel.StatusMessage);
    }

    [Fact]
    public async Task Refresh_UnreadableConfiguration_ShowsGateNoteNotEmptyState()
    {
        using var harness = new AppTestHarness(OneGame);
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "根节点不是对象";
        var panel = harness.CreateGamePriorityViewModel().RuntimeVerification;

        await panel.RefreshCommand.ExecuteAsync(null);

        Assert.Contains("配置不可读", panel.ReportText);
        Assert.Contains("配置损坏", panel.ReportText);
        Assert.DoesNotContain("当前配置为空", panel.ReportText);
        Assert.Equal(panel.ReportText, panel.StatusMessage);
        Assert.Equal(0, harness.Processes.FindCalls);
    }

    [Fact]
    public async Task PageBusyState_DisablesRefreshAndIsRestoredWhenDone()
    {
        using var harness = new AppTestHarness(OneGame);
        var vm = harness.CreateGamePriorityViewModel();
        var panel = vm.RuntimeVerification;

        vm.IsBusy = true;
        Assert.True(panel.IsBusy);
        Assert.False(panel.CanRefresh);

        vm.IsBusy = false;
        Assert.False(panel.IsBusy);
        Assert.True(panel.CanRefresh);

        // 忙碌期间直接调用命令也会被共享执行门拒绝，并写入页面提示条（不静默）。
        vm.IsBusy = true;
        await panel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(ExclusiveOperationRunner.BusyRejectionMessage, vm.LastMessage);
        Assert.False(panel.HasReport);
    }

    [Fact]
    public async Task Refresh_DuringOperation_IsExposedAsPageBusy()
    {
        using var harness = new AppTestHarness(OneGame);
        AddRunning(harness, 100, "game1", ProcessPriorityClass.High, 0xFE);
        using var inspectorEntered = new ManualResetEventSlim();
        using var releaseInspector = new ManualResetEventSlim();
        harness.RunningProcessInspector.OnInspect = _ =>
        {
            inspectorEntered.Set();
            releaseInspector.Wait(TimeSpan.FromSeconds(10));
            return AppliedGameFacts(100, 0xFE);
        };
        var vm = harness.CreateGamePriorityViewModel();
        var panel = vm.RuntimeVerification;

        var refresh = panel.RefreshCommand.ExecuteAsync(null);
        Assert.True(inspectorEntered.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(vm.IsBusy);
        Assert.True(panel.IsBusy);
        Assert.False(panel.CanRefresh);

        releaseInspector.Set();
        await refresh;

        Assert.False(vm.IsBusy);
        Assert.False(panel.IsBusy);
        Assert.True(panel.CanRefresh);
        Assert.True(panel.HasReport);
    }

    [Fact]
    public async Task Refresh_MixedOutcomes_SummaryCountsEveryKind()
    {
        var settings = new OptimizerSettings
        {
            Games =
            [
                new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High },
                new() { Name = "游戏二", Process = "game2.exe", Cpu = CpuPriority.High },
            ],
        };
        using var harness = new AppTestHarness(settings);
        AddRunning(harness, 100, "game1", ProcessPriorityClass.High, 0xFE);
        harness.RunningProcessInspector.Facts[100] = AppliedGameFacts(100, 0xFE);
        var panel = harness.CreateGamePriorityViewModel().RuntimeVerification;

        await panel.RefreshCommand.ExecuteAsync(null);

        Assert.Contains("汇总：已生效 1，未生效 0，未运行 1，读取失败 0，不支持 0，跳过 0", panel.ReportText);
        Assert.Contains("[未运行] 游戏 游戏二", panel.ReportText);
    }

    private static ProcessRuntimeFacts AppliedGameFacts(int processId, long affinity) =>
        new(processId, ProcessPriorityClass.High, null, affinity, null, 5, null, true, null);

    private static void AddRunning(AppTestHarness harness, int processId, string name, ProcessPriorityClass priority, long affinity) =>
        harness.Processes.Processes.Add(new FakeProcessController.FakeProcess(processId, name)
        {
            Priority = priority,
            AffinityMask = affinity,
        });
}
