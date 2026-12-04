using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 其他工具页健康中心的交互回归（FEAT-05）：生成计划只读零写入；执行只跑勾选条目并自动复检；
/// 失败如实呈现且计划被消费（重试需重新生成）；脱敏只重画不重查。WMI 与 ACL 修复为内存假件，
/// 不触碰真实系统；诊断报告可注入，保证 Worker 缺失分节的确定性。
/// </summary>
public sealed class ToolsViewModelHealthRepairTests
{
    private static void SeedPartialAntiCheat(AppTestHarness harness) =>
        harness.WmiManager.Seed(
            KnownIdentifiers.AntiCheatWmiFilterName,
            KnownIdentifiers.AntiCheatWmiConsumerName,
            filterExists: true,
            consumerExists: false,
            bindingExists: false,
            query: "OLD",
            commandLine: string.Empty);

    private static WmiSubscriptionState AbsentState(string filterName, string consumerName) => new()
    {
        FilterName = filterName,
        ConsumerName = consumerName,
    };

    [Fact]
    public async Task DiagnoseAndPlan_PartialSubscription_ShowsItemWithoutWritingSystem()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheat(harness);
        var vm = harness.CreateToolsViewModel();

        await vm.DiagnoseAndPlanCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.RepairItems);
        Assert.Equal(HealthRepairService.AntiCheatWmiItemId, row.Source.Id);
        Assert.Contains("结构不完整", row.Text);
        Assert.Contains("将执行", row.Text);
        Assert.Contains("回滚", row.Text);
        Assert.True(vm.HasRepairPlan);
        // 逐项确认（不自动修复）：生成计划零写入、全部未勾选、执行命令不可用。
        Assert.All(vm.RepairItems, r => Assert.False(r.IsSelected));
        Assert.False(vm.CanExecuteRepair);
        Assert.False(vm.ExecuteRepairCommand.CanExecute(null));
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Equal(0, harness.AclRepairer.Calls);
        Assert.Contains("发现 1 项可自动修复的问题", vm.LastMessage);
    }

    [Fact]
    public async Task DiagnoseAndPlan_WorkerMissing_ShowsManualFindingAndNoItems()
    {
        // 报告经假件注入：Worker 缺失分节确定，不依赖测试机的安装状态；四条订阅显式未开启（FEAT-27：
        // opt-in 订阅"未开启 + Absent"是正常态，不出修复项），ACL 分节默认已加固 ——
        // 计划应没有任何可执行项，只有一条手工处置建议。
        var harness = new AppTestHarness();
        var diagnostics = new FakeDiagnosticsService
        {
            Result = DiagnosticsReportFixtures.Report(
                antiCheatWmi: AbsentState(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
                gameAffinityWmi: AbsentState(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
                gameExitWmi: AbsentState(KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName),
                gameLaunchWmi: AbsentState(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName),
                worker: DiagnosticsSection<WorkerDiagnostics>.Ok(
                    new WorkerDiagnostics(AppTestHarness.WorkerExePath, Exists: false))),
        };
        var vm = new ToolsViewModel(
            harness.CrossCleaner, diagnostics, harness.ReportExport, harness.HealthRepair,
            harness.SystemHealth, harness.SnapshotLibrary, harness.SettingsBackups, harness.Locations, harness.Tracker,
            NullLogger<ToolsViewModel>.Instance,
            new DeploymentCheckService(harness.Diagnostics),
            new CallbackDrillService(harness.WmiManager, harness.WorkerRunner),
            harness.WizardPreferences, harness.Worker, harness.Recovery, harness.SupportPackage);

        await vm.DiagnoseAndPlanCommand.ExecuteAsync(null);

        Assert.Empty(vm.RepairItems);
        Assert.False(vm.HasRepairPlan);
        Assert.True(vm.HasRepairFindings);
        Assert.Contains("Worker 可执行文件缺失", vm.RepairFindingsText);
        Assert.Contains(AppTestHarness.WorkerExePath, vm.RepairFindingsText);
        Assert.Contains("重新安装", vm.RepairFindingsText);
        Assert.Empty(harness.WmiManager.CreateCalls);
    }

    [Fact]
    public async Task ExecuteRepair_RepairsSelectedItemsAndRechecks()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheat(harness);
        var vm = harness.CreateToolsViewModel();

        await vm.DiagnoseAndPlanCommand.ExecuteAsync(null);
        vm.RepairItems[0].IsSelected = true;
        Assert.True(vm.CanExecuteRepair);
        Assert.True(vm.ExecuteRepairCommand.CanExecute(null));

        await vm.ExecuteRepairCommand.ExecuteAsync(null);

        // 修复：经真实 Refresher → 管理器，按当前配置重建（勾选是唯一写入口）。
        var request = Assert.Single(harness.WmiManager.CreateCalls);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, request.FilterName);
        Assert.Contains("sguard.exe", request.Query);
        // 复检：报告区已刷新，计划被消费，结果逐项呈现。
        Assert.False(vm.HasRepairPlan);
        Assert.False(vm.CanExecuteRepair);
        Assert.NotEmpty(vm.ReportText);
        Assert.Contains("[成功]", vm.RepairResultText);
        Assert.Contains("反作弊自动优化订阅", vm.RepairResultText);
        Assert.Contains("已自动复检", vm.LastMessage);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
    }

    [Fact]
    public async Task ExecuteRepair_FailedItem_ReportsFailureAndConsumesPlan()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheat(harness);
        harness.WmiManager.CreateError = "注入的创建失败";
        harness.WmiManager.CreateRestoreOutcome = WmiSubscriptionRestoreOutcome.RestoreFailed;
        var vm = harness.CreateToolsViewModel();

        await vm.DiagnoseAndPlanCommand.ExecuteAsync(null);
        vm.RepairItems[0].IsSelected = true;
        await vm.ExecuteRepairCommand.ExecuteAsync(null);

        Assert.Contains("[失败]", vm.RepairResultText);
        Assert.Contains("注入的创建失败", vm.RepairResultText);
        // WMI-04：汇总按结构化恢复结局提示链路风险，而不是笼统宣称"目标保持原样"。
        Assert.Contains("旧订阅恢复未确认", vm.RepairResultText);
        Assert.DoesNotContain("失败项的目标保持原样", vm.RepairResultText);
        Assert.Contains("部分修复失败", vm.LastMessage);
        // 计划已消费：复检后的最新状态要重新生成计划才能再次修复。
        Assert.False(vm.HasRepairPlan);
        Assert.NotEmpty(vm.ReportText);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ExecuteRepair_WhileBusy_Rejected()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheat(harness);
        var vm = harness.CreateToolsViewModel();
        await vm.DiagnoseAndPlanCommand.ExecuteAsync(null);
        vm.RepairItems[0].IsSelected = true;
        harness.WmiManager.CreateGate = new ManualResetEventSlim(false);

        var execution = vm.ExecuteRepairCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => harness.WmiManager.CreateCalls.Count == 1, "修复执行进入门控");

        // 忙碌期间：生成计划与再次执行都被拒绝。
        Assert.True(vm.IsBusy);
        Assert.False(vm.DiagnoseAndPlanCommand.CanExecute(null));
        Assert.False(vm.ExecuteRepairCommand.CanExecute(null));

        harness.WmiManager.CreateGate.Set();
        await TestWait.UntilAsync(() => !vm.IsBusy, "门控修复收敛");
        await execution;
        // 执行完成：计划被消费（再次执行自然不可用），结果与复检如实呈现。
        Assert.False(vm.HasRepairPlan);
        Assert.Contains("[成功]", vm.RepairResultText);
        Assert.NotEmpty(vm.ReportText);
    }

    [Fact]
    public async Task MaskToggle_RerendersPlanAndFindingsWithoutRequery()
    {
        var harness = new AppTestHarness();
        var diagnostics = new FakeDiagnosticsService { Result = DiagnosticsReportFixtures.HealthyReport() };
        var vm = new ToolsViewModel(
            harness.CrossCleaner, diagnostics, harness.ReportExport, harness.HealthRepair,
            harness.SystemHealth, harness.SnapshotLibrary, harness.SettingsBackups, harness.Locations, harness.Tracker,
            NullLogger<ToolsViewModel>.Instance,
            new DeploymentCheckService(harness.Diagnostics),
            new CallbackDrillService(harness.WmiManager, harness.WorkerRunner),
            harness.WizardPreferences, harness.Worker, harness.Recovery, harness.SupportPackage);

        await vm.DiagnoseAndPlanCommand.ExecuteAsync(null);
        Assert.Contains(AppTestHarness.WorkerExePath, vm.RepairFindingsText);
        Assert.Equal(1, diagnostics.Calls);

        vm.MaskSensitiveInfo = true;
        Assert.DoesNotContain(AppTestHarness.WorkerExePath, vm.RepairFindingsText);
        Assert.Contains("（已隐藏）", vm.RepairFindingsText);
        Assert.Equal(1, diagnostics.Calls);
        Assert.True(vm.HasRepairFindings);
    }
}
