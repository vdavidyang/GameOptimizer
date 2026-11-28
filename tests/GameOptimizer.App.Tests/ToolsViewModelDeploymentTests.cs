using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 工具页「部署体检」卡片交互回归（FEAT-33）：只读体检走独占执行模板（结果行 = 面标题 + 结论 +
/// 事实 + 处理说明）；首次提示的展示 / 运行后关闭 / 显式"不再提示"（含保存失败保留提示条）；
/// 受控演练经假件逐步验证四步结局与消息（真实 WMI / 进程不在 App.Tests 面）。全程零系统写入。
/// </summary>
public sealed class ToolsViewModelDeploymentTests
{
    [Fact]
    public async Task Deployment_UsesPageGateAndCloseProtection_RejectsCrossPanelReentry()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        var panel = vm.Deployment;
        var busyStates = new List<bool>();
        Task? rejected = null;
        harness.Tracker.Changed += () =>
        {
            busyStates.Add(harness.Tracker.IsBusy);
            if (!harness.Tracker.IsBusy)
            {
                return;
            }

            Assert.True(vm.IsBusy);
            Assert.False(panel.RunDeploymentCheckCommand.CanExecute(null));
            Assert.False(panel.RunCallbackDrillCommand.CanExecute(null));
            Assert.False(panel.DismissDeploymentPromptCommand.CanExecute(null));
            Assert.False(vm.CleanCrossCommand.CanExecute(null));
            Assert.False(vm.Snapshots.RefreshCommand.CanExecute(null));
            // Direct execution also meets the page gate, even if a stale button still fires.
            rejected = panel.RunCallbackDrillCommand.ExecuteAsync(null);
        };

        await panel.RunDeploymentCheckCommand.ExecuteAsync(null);
        await Assert.IsAssignableFrom<Task>(rejected);

        Assert.Same(panel, vm.Deployment);
        Assert.Equal([true, false], busyStates);
        Assert.False(vm.IsBusy);
        Assert.True(panel.RunCallbackDrillCommand.CanExecute(null));
        Assert.True(vm.CleanCrossCommand.CanExecute(null));
        Assert.Empty(harness.WorkerRunner.Calls);
        Assert.Empty(harness.WmiManager.CreateCalls);
    }

    [Fact]
    public async Task PageOperation_DisablesDeploymentCommandsAndNotifiesTheirAvailability()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        var availability = new List<bool>();
        vm.Deployment.RunCallbackDrillCommand.CanExecuteChanged += (_, _) =>
            availability.Add(vm.Deployment.RunCallbackDrillCommand.CanExecute(null));

        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);

        Assert.Contains(false, availability);
        Assert.True(availability.Last());
        Assert.False(harness.Tracker.IsBusy);
    }

    [Fact]
    public async Task MaskChange_RerendersChildPropertiesWithoutRunningAnotherCheckOrDrill()
    {
        var harness = new AppTestHarness();
        harness.WorkerRunner.FailWith = $"无法访问 {AppTestHarness.WorkerExePath}";
        var vm = harness.CreateToolsViewModel();
        vm.MaskSensitiveInfo = false;
        await vm.Deployment.RunDeploymentCheckCommand.ExecuteAsync(null);
        await vm.Deployment.RunCallbackDrillCommand.ExecuteAsync(null);
        var changes = new List<string?>();
        vm.Deployment.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        vm.MaskSensitiveInfo = true;

        Assert.Contains(nameof(DeploymentPanelViewModel.DeploymentLines), changes);
        Assert.Contains(nameof(DeploymentPanelViewModel.HasDeploymentReport), changes);
        Assert.Contains(nameof(DeploymentPanelViewModel.DrillLines), changes);
        Assert.Contains(nameof(DeploymentPanelViewModel.HasDrillReport), changes);
        Assert.DoesNotContain(vm.Deployment.DeploymentLines, line => line.Contains(AppTestHarness.WorkerExePath));
        Assert.DoesNotContain(vm.Deployment.DrillLines, line => line.Contains(AppTestHarness.WorkerExePath));
        Assert.Single(harness.WorkerRunner.Calls);
        Assert.Single(harness.WmiManager.CreateCalls);
        Assert.Equal(1, harness.WizardPreferences.SaveCalls);
    }

    [Fact]
    public async Task RunDeploymentCheck_RendersFourGroupedItemsAndDismissesPrompt()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        Assert.True(vm.Deployment.ShowDeploymentPrompt); // 偏好默认未关闭 → 首次运行提示展示

        await vm.Deployment.RunDeploymentCheckCommand.ExecuteAsync(null);

        Assert.True(vm.Deployment.HasDeploymentReport);
        // 每面一行标题（结论词，无缩进），标题下另有事实 / 处理说明行（全角缩进开头）。
        // harness 布景的现网事实：Worker 假路径不存在 → 需要处理；其余三面通过。
        var titleLines = vm.Deployment.DeploymentLines.Where(line => !line.StartsWith('　')).ToList();
        Assert.Equal(
            ["Worker 与安装布局：需要处理", "数据目录 ACL：通过", "WMI 订阅完整性：通过", "Defender 状态：通过"],
            titleLines);
        Assert.Contains(vm.Deployment.DeploymentLines, line => line.Contains("→ 重新安装本工具"));
        foreach (var title in new[] { "Worker 与安装布局", "数据目录 ACL", "WMI 订阅完整性", "Defender 状态" })
        {
            Assert.Contains(vm.Deployment.DeploymentLines, line => line.StartsWith(title));
        }
        Assert.False(vm.Deployment.ShowDeploymentPrompt);
        Assert.Equal(1, harness.WizardPreferences.SaveCalls); // 运行即关闭提示并持久化
        Assert.Equal(string.Empty, vm.LastMessage);
    }

    [Fact]
    public async Task RunDeploymentCheck_SavePreferenceFailure_KeepsPromptVisibleWithExplanation()
    {
        var harness = new AppTestHarness();
        harness.WizardPreferences.ThrowOnSave = true;
        var vm = harness.CreateToolsViewModel();

        await vm.Deployment.RunDeploymentCheckCommand.ExecuteAsync(null);

        // 体检结果照常呈现；提示条保留（下次启动还会出现），不吞保存失败。
        Assert.True(vm.Deployment.HasDeploymentReport);
        Assert.True(vm.Deployment.ShowDeploymentPrompt);
    }

    [Fact]
    public async Task DismissDeploymentPrompt_PersistsAndHides_SaveFailureKeepsPrompt()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        await vm.Deployment.DismissDeploymentPromptCommand.ExecuteAsync(null);
        Assert.False(vm.Deployment.ShowDeploymentPrompt);
        Assert.Equal(1, harness.WizardPreferences.SaveCalls);

        harness.WizardPreferences.ThrowOnSave = true;
        harness.WizardPreferences.Dismissed = false;
        var second = harness.CreateToolsViewModel();
        Assert.True(second.Deployment.ShowDeploymentPrompt); // 未关闭的偏好 → 提示再展示
        await second.Deployment.DismissDeploymentPromptCommand.ExecuteAsync(null);
        Assert.True(second.Deployment.ShowDeploymentPrompt); // 保存失败：提示条保留
        Assert.Contains("管理员", second.LastMessage);
    }

    [Fact]
    public async Task RunCallbackDrill_AllStepsSucceed_RendersFourStepsAndDrillRequestUsesRegisteredNames()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        await vm.Deployment.RunCallbackDrillCommand.ExecuteAsync(null);

        Assert.True(vm.Deployment.HasDrillReport);
        Assert.Equal(4, vm.Deployment.DrillLines.Count);
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("创建临时订阅") && line.Contains("完成"));
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("回读验证三要素") && line.Contains("完成"));
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("试运行 Worker") && line.Contains("完成"));
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("清理临时订阅") && line.Contains("完成"));
        Assert.Contains("演练完成", vm.LastMessage);
        // 演练请求走登记的临时名与合成进程名（永不触发），清理按精确名执行。
        var request = Assert.Single(harness.WmiManager.CreateCalls);
        Assert.Equal(KnownIdentifiers.DeploymentDrillWmiFilterName, request.FilterName);
        Assert.Equal(KnownIdentifiers.DeploymentDrillWmiConsumerName, request.ConsumerName);
        Assert.Contains(KnownIdentifiers.DeploymentDrillTargetProcessName, request.Query);
        Assert.Equal(
            [(request.FilterName, request.ConsumerName)],
            harness.WmiManager.RemoveCalls);
        Assert.Single(harness.WorkerRunner.Calls);
    }

    [Fact]
    public async Task RunCallbackDrill_CreateFails_LaterStepsSkippedAndCleanupStillRuns()
    {
        var harness = new AppTestHarness();
        harness.WmiManager.CreateError = "预创建校验失败（注入）";
        var vm = harness.CreateToolsViewModel();

        await vm.Deployment.RunCallbackDrillCommand.ExecuteAsync(null);

        Assert.True(vm.Deployment.HasDrillReport);
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("创建临时订阅") && line.Contains("失败"));
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("回读验证三要素") && line.Contains("未执行"));
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("试运行 Worker") && line.Contains("未执行"));
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("清理临时订阅") && line.Contains("完成"));
        Assert.Contains("演练未全部通过", vm.LastMessage);
        Assert.Empty(harness.WorkerRunner.Calls);
    }

    [Fact]
    public async Task RunCallbackDrill_CleanupFails_ReportedSeparatelyWithGuidance()
    {
        var harness = new AppTestHarness();
        harness.WmiManager.RemoveError = "移除后仍残留对象：filter=True";
        var vm = harness.CreateToolsViewModel();

        await vm.Deployment.RunCallbackDrillCommand.ExecuteAsync(null);

        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("清理临时订阅") && line.Contains("失败"));
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains("重跑演练"));
        Assert.Contains(vm.Deployment.DrillLines, line => line.Contains(KnownIdentifiers.DeploymentDrillWmiFilterName)); // 指引带精确对象名
        Assert.Contains("演练链路通过", vm.LastMessage);
        Assert.Contains("清理失败", vm.LastMessage);
    }

    [Fact]
    public async Task BuildDrillLines_UnmaskedErrorKeepsWorkerPath()
    {
        var harness = new AppTestHarness();
        harness.WorkerRunner.FailWith = $@"启动或等待进程失败：{AppTestHarness.WorkerExePath} 不可访问";
        var vm = harness.CreateToolsViewModel();
        vm.MaskSensitiveInfo = false;

        await vm.Deployment.RunCallbackDrillCommand.ExecuteAsync(null);

        var errorLine = Assert.Single(vm.Deployment.DrillLines, line => line.Contains("试运行 Worker"));
        Assert.Contains(AppTestHarness.WorkerExePath, errorLine);
    }

    [Fact]
    public async Task BuildDrillLines_MaskedErrorHidesWorkerPath()
    {
        var harness = new AppTestHarness();
        harness.WorkerRunner.FailWith = $@"启动或等待进程失败：{AppTestHarness.WorkerExePath} 不可访问";
        var vm = harness.CreateToolsViewModel();
        vm.MaskSensitiveInfo = true;

        await vm.Deployment.RunCallbackDrillCommand.ExecuteAsync(null);

        var errorLine = Assert.Single(vm.Deployment.DrillLines, line => line.Contains("试运行 Worker"));
        Assert.Contains(DiagnosticsReportText.MaskedText, errorLine);
        Assert.DoesNotContain(AppTestHarness.WorkerExePath, errorLine);
    }
}
