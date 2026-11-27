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
    public async Task RunDeploymentCheck_RendersFourGroupedItemsAndDismissesPrompt()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        Assert.True(vm.ShowDeploymentPrompt); // 偏好默认未关闭 → 首次运行提示展示

        await vm.RunDeploymentCheckCommand.ExecuteAsync(null);

        Assert.True(vm.HasDeploymentReport);
        // 每面一行标题（结论词，无缩进），标题下另有事实 / 处理说明行（全角缩进开头）。
        // harness 布景的现网事实：Worker 假路径不存在 → 需要处理；其余三面通过。
        var titleLines = vm.DeploymentLines.Where(line => !line.StartsWith('　')).ToList();
        Assert.Equal(
            ["Worker 与安装布局：需要处理", "数据目录 ACL：通过", "WMI 订阅完整性：通过", "Defender 状态：通过"],
            titleLines);
        Assert.Contains(vm.DeploymentLines, line => line.Contains("→ 重新安装本工具"));
        foreach (var title in new[] { "Worker 与安装布局", "数据目录 ACL", "WMI 订阅完整性", "Defender 状态" })
        {
            Assert.Contains(vm.DeploymentLines, line => line.StartsWith(title));
        }
        Assert.False(vm.ShowDeploymentPrompt);
        Assert.Equal(1, harness.WizardPreferences.SaveCalls); // 运行即关闭提示并持久化
        Assert.Equal(string.Empty, vm.LastMessage);
    }

    [Fact]
    public async Task RunDeploymentCheck_SavePreferenceFailure_KeepsPromptVisibleWithExplanation()
    {
        var harness = new AppTestHarness();
        harness.WizardPreferences.ThrowOnSave = true;
        var vm = harness.CreateToolsViewModel();

        await vm.RunDeploymentCheckCommand.ExecuteAsync(null);

        // 体检结果照常呈现；提示条保留（下次启动还会出现），不吞保存失败。
        Assert.True(vm.HasDeploymentReport);
        Assert.True(vm.ShowDeploymentPrompt);
    }

    [Fact]
    public async Task DismissDeploymentPrompt_PersistsAndHides_SaveFailureKeepsPrompt()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        await vm.DismissDeploymentPromptCommand.ExecuteAsync(null);
        Assert.False(vm.ShowDeploymentPrompt);
        Assert.Equal(1, harness.WizardPreferences.SaveCalls);

        harness.WizardPreferences.ThrowOnSave = true;
        harness.WizardPreferences.Dismissed = false;
        var second = harness.CreateToolsViewModel();
        Assert.True(second.ShowDeploymentPrompt); // 未关闭的偏好 → 提示再展示
        await second.DismissDeploymentPromptCommand.ExecuteAsync(null);
        Assert.True(second.ShowDeploymentPrompt); // 保存失败：提示条保留
        Assert.Contains("管理员", second.LastMessage);
    }

    [Fact]
    public async Task RunCallbackDrill_AllStepsSucceed_RendersFourStepsAndDrillRequestUsesRegisteredNames()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        await vm.RunCallbackDrillCommand.ExecuteAsync(null);

        Assert.True(vm.HasDrillReport);
        Assert.Equal(4, vm.DrillLines.Count);
        Assert.Contains(vm.DrillLines, line => line.Contains("创建临时订阅") && line.Contains("完成"));
        Assert.Contains(vm.DrillLines, line => line.Contains("回读验证三要素") && line.Contains("完成"));
        Assert.Contains(vm.DrillLines, line => line.Contains("试运行 Worker") && line.Contains("完成"));
        Assert.Contains(vm.DrillLines, line => line.Contains("清理临时订阅") && line.Contains("完成"));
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

        await vm.RunCallbackDrillCommand.ExecuteAsync(null);

        Assert.True(vm.HasDrillReport);
        Assert.Contains(vm.DrillLines, line => line.Contains("创建临时订阅") && line.Contains("失败"));
        Assert.Contains(vm.DrillLines, line => line.Contains("回读验证三要素") && line.Contains("未执行"));
        Assert.Contains(vm.DrillLines, line => line.Contains("试运行 Worker") && line.Contains("未执行"));
        Assert.Contains(vm.DrillLines, line => line.Contains("清理临时订阅") && line.Contains("完成"));
        Assert.Contains("演练未全部通过", vm.LastMessage);
        Assert.Empty(harness.WorkerRunner.Calls);
    }

    [Fact]
    public async Task RunCallbackDrill_CleanupFails_ReportedSeparatelyWithGuidance()
    {
        var harness = new AppTestHarness();
        harness.WmiManager.RemoveError = "移除后仍残留对象：filter=True";
        var vm = harness.CreateToolsViewModel();

        await vm.RunCallbackDrillCommand.ExecuteAsync(null);

        Assert.Contains(vm.DrillLines, line => line.Contains("清理临时订阅") && line.Contains("失败"));
        Assert.Contains(vm.DrillLines, line => line.Contains("重跑演练"));
        Assert.Contains(vm.DrillLines, line => line.Contains(KnownIdentifiers.DeploymentDrillWmiFilterName)); // 指引带精确对象名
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

        await vm.RunCallbackDrillCommand.ExecuteAsync(null);

        var errorLine = Assert.Single(vm.DrillLines, line => line.Contains("试运行 Worker"));
        Assert.Contains(AppTestHarness.WorkerExePath, errorLine);
    }

    [Fact]
    public async Task BuildDrillLines_MaskedErrorHidesWorkerPath()
    {
        var harness = new AppTestHarness();
        harness.WorkerRunner.FailWith = $@"启动或等待进程失败：{AppTestHarness.WorkerExePath} 不可访问";
        var vm = harness.CreateToolsViewModel();
        vm.MaskSensitiveInfo = true;

        await vm.RunCallbackDrillCommand.ExecuteAsync(null);

        var errorLine = Assert.Single(vm.DrillLines, line => line.Contains("试运行 Worker"));
        Assert.Contains(DiagnosticsReportText.MaskedText, errorLine);
        Assert.DoesNotContain(AppTestHarness.WorkerExePath, errorLine);
    }
}
