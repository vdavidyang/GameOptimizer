using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 其他工具页交互回归（MAINT-02 新增覆盖 / CROSS-01 两阶段清理）：清理命令只预览（零删除），
/// 「确认清理」才删除；请求装配、忙碌门控与异常折算走共享样板；页面文案逐字锁定。
/// 路径探测与进程扫描为内存假件，删除动作只作用于用例自建的临时 Cross 目录。
/// </summary>
public sealed class ToolsViewModelTests : IDisposable
{
    /// <summary>模拟的英雄联盟安装根目录（含客户端标记 + 空的 Cross 子目录）。</summary>
    private readonly string _installRoot = Path.Combine(Path.GetTempPath(), $"GameOptimizer.ToolsVmTests.{Guid.NewGuid():N}");

    public ToolsViewModelTests()
    {
        Directory.CreateDirectory(Path.Combine(_installRoot, "Cross"));
        File.WriteAllText(Path.Combine(_installRoot, "LeagueClient.exe"), string.Empty);
    }

    private string CrossPath => Path.Combine(_installRoot, "Cross");

    [Fact]
    public async Task CleanCross_ManualPathNotFound_ReportsFailureAndPassesTrimmedPath()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        vm.ManualPathInput = $"  {_installRoot}\\缺失  ";
        harness.Prober.ManualRoot = null;

        await vm.CleanCrossCommand.ExecuteAsync(null);

        Assert.Equal($"{_installRoot}\\缺失", harness.Prober.LastCandidatePath);
        Assert.Equal("清理失败：该目录下找不到 Cross 文件夹，请检查路径是否正确", vm.LastMessage);
        Assert.False(vm.CanIgnoreRunning);
        Assert.False(vm.CanConfirmClean);
        Assert.False(vm.IsBusy);
        Assert.True(vm.CleanCrossCommand.CanExecute(null));
    }

    [Fact]
    public async Task CleanCross_BlankManualPath_UsesAutoProbe()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        vm.ManualPathInput = "   ";
        harness.Prober.AutoRoot = null;

        await vm.CleanCrossCommand.ExecuteAsync(null);

        Assert.Null(harness.Prober.LastCandidatePath);
        Assert.Equal("清理失败：未找到英雄联盟安装路径", vm.LastMessage);
        Assert.False(vm.IsBusy);
    }

    /// <summary>父级结构校验：只有名为 Cross 的同名目录、没有英雄联盟可执行标记 → 拒绝且不删任何文件。</summary>
    [Fact]
    public async Task CleanCross_NonLeagueDirectory_RejectedWithoutDeleting()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        var fakeRoot = Path.Combine(Path.GetTempPath(), $"GameOptimizer.NotLeague.{Guid.NewGuid():N}");
        var fakeCross = Path.Combine(fakeRoot, "Cross");
        Directory.CreateDirectory(fakeCross);
        try
        {
            File.WriteAllText(Path.Combine(fakeCross, "cache.bin"), "x");
            vm.ManualPathInput = fakeRoot;
            harness.Prober.ManualRoot = fakeRoot;

            await vm.CleanCrossCommand.ExecuteAsync(null);

            Assert.StartsWith("清理失败：目标不是英雄联盟安装目录", vm.LastMessage);
            Assert.False(vm.CanConfirmClean);
            Assert.False(vm.CanIgnoreRunning);
            Assert.True(File.Exists(Path.Combine(fakeCross, "cache.bin")));
        }
        finally
        {
            Directory.Delete(fakeRoot, recursive: true);
        }
    }

    /// <summary>两阶段：预览只报目标 / 条目数并置位确认入口，确认后才真正删除。</summary>
    [Fact]
    public async Task CleanCross_PreviewReportsTargetThenConfirmDeletes()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        vm.ManualPathInput = _installRoot;
        harness.Prober.ManualRoot = _installRoot;
        File.WriteAllText(Path.Combine(CrossPath, "cache.bin"), "1234");

        await vm.CleanCrossCommand.ExecuteAsync(null);

        Assert.Contains($"准备清理：{CrossPath}（共 1 项，约 4 B）", vm.LastMessage);
        Assert.Contains("删除不可恢复", vm.LastMessage);
        Assert.True(vm.CanConfirmClean);
        Assert.True(vm.ConfirmCleanCommand.CanExecute(null));
        Assert.False(vm.CanIgnoreRunning);
        Assert.True(File.Exists(Path.Combine(CrossPath, "cache.bin")));

        await vm.ConfirmCleanCommand.ExecuteAsync(null);

        Assert.Equal($"Cross 目录已清理完成：{CrossPath}", vm.LastMessage);
        Assert.False(vm.CanConfirmClean);
        Assert.False(vm.ConfirmCleanCommand.CanExecute(null));
        Assert.Empty(Directory.GetFileSystemEntries(CrossPath));
    }

    [Fact]
    public async Task CleanCross_NoPreview_ConfirmCommandIsNotExecutable()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        Assert.False(vm.CanConfirmClean);
        Assert.False(vm.ConfirmCleanCommand.CanExecute(null));

        // 直接触发（绕过 CanExecute）也只给出提示，不产生任何系统访问。
        await vm.ConfirmCleanCommand.ExecuteAsync(null);

        Assert.Equal("没有待确认的清理操作，请先点击“自动探测并清理”预览目标", vm.LastMessage);
        Assert.Equal(0, harness.Prober.Calls);
    }

    /// <summary>手动路径一改，之前的预览作废：确认入口关闭，必须重新预览。</summary>
    [Fact]
    public async Task CleanCross_ChangingManualPath_InvalidatesPendingConfirmation()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        vm.ManualPathInput = _installRoot;
        harness.Prober.ManualRoot = _installRoot;
        File.WriteAllText(Path.Combine(CrossPath, "cache.bin"), "x");

        await vm.CleanCrossCommand.ExecuteAsync(null);
        Assert.True(vm.CanConfirmClean);

        vm.ManualPathInput = $"{_installRoot}\\另一个";

        Assert.False(vm.CanConfirmClean);
        Assert.False(vm.ConfirmCleanCommand.CanExecute(null));
        Assert.Equal("手动路径已修改，请重新预览后再确认清理", vm.LastMessage);
        Assert.True(File.Exists(Path.Combine(CrossPath, "cache.bin")));
    }

    [Fact]
    public async Task CleanCross_EditingPathDuringProbe_DiscardsOldPreview()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        using var gate = new ManualResetEventSlim(false);
        harness.Prober.Gate = gate;
        harness.Prober.ManualRoot = _installRoot;
        vm.ManualPathInput = _installRoot;
        var file = Path.Combine(CrossPath, "cache.bin");
        File.WriteAllText(file, "x");

        var preview = vm.CleanCrossCommand.ExecuteAsync(null);
        vm.ManualPathInput = "another";
        gate.Set();
        await preview;

        Assert.False(vm.CanConfirmClean);
        Assert.Contains("重新预览", vm.LastMessage);
        await vm.ConfirmCleanCommand.ExecuteAsync(null);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task CleanCross_AutoDetectionChangedAfterPreview_DoesNotDeleteNewTarget()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        harness.Prober.AutoRoot = _installRoot;
        File.WriteAllText(Path.Combine(CrossPath, "cache.bin"), "x");
        await vm.CleanCrossCommand.ExecuteAsync(null);
        Assert.True(vm.CanConfirmClean);

        var other = Path.Combine(_installRoot, "other");
        Directory.CreateDirectory(Path.Combine(other, "Cross"));
        File.WriteAllText(Path.Combine(other, "LeagueClient.exe"), string.Empty);
        var file = Path.Combine(other, "Cross", "cache.bin");
        File.WriteAllText(file, "x");
        harness.Prober.AutoRoot = other;
        await vm.ConfirmCleanCommand.ExecuteAsync(null);

        Assert.True(File.Exists(file));
        Assert.Contains("重新预览", vm.LastMessage);
        Assert.False(vm.CanConfirmClean);
    }

    [Fact]
    public async Task CleanCross_RunningProcessesBlock_OfferIgnoreAndRetryClears()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        vm.ManualPathInput = _installRoot;
        harness.Prober.ManualRoot = _installRoot;
        harness.Scanner.Running.Add("LeagueClientUx");

        await vm.CleanCrossCommand.ExecuteAsync(null);

        Assert.Equal(
            "检测到英雄联盟相关进程正在运行，已取消清理：LeagueClientUx。请先关闭游戏/客户端，或点击“忽略占用并重试”。",
            vm.LastMessage);
        Assert.True(vm.CanIgnoreRunning);
        Assert.False(vm.CanConfirmClean);

        // 用户明确确认后重试：空目录如实报告"已是空的"（空目录无需确认）。
        await vm.CleanCrossIgnoreRunningCommand.ExecuteAsync(null);

        Assert.Equal($"Cross 目录已是空的，无需清理（{CrossPath}）", vm.LastMessage);
        Assert.False(vm.CanIgnoreRunning);
        Assert.Equal(2, harness.Prober.Calls);
    }

    /// <summary>忽略占用只跳过进程阻断：仍然先预览，确认后才删除。</summary>
    [Fact]
    public async Task CleanCross_IgnoreRunning_PreviewsThenDeletesOnConfirm()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        vm.ManualPathInput = _installRoot;
        harness.Prober.ManualRoot = _installRoot;
        harness.Scanner.Running.Add("League of Legends");
        File.WriteAllText(Path.Combine(CrossPath, "cache.bin"), "x");

        await vm.CleanCrossCommand.ExecuteAsync(null);
        Assert.True(vm.CanIgnoreRunning);

        await vm.CleanCrossIgnoreRunningCommand.ExecuteAsync(null);

        Assert.Contains("准备清理：", vm.LastMessage);
        Assert.True(vm.CanConfirmClean);
        Assert.False(vm.CanIgnoreRunning);
        Assert.True(File.Exists(Path.Combine(CrossPath, "cache.bin")));

        await vm.ConfirmCleanCommand.ExecuteAsync(null);

        Assert.Equal($"Cross 目录已清理完成：{CrossPath}", vm.LastMessage);
        Assert.Empty(Directory.GetFileSystemEntries(CrossPath));
    }

    [Fact]
    public async Task CleanCross_WhileBusy_SecondCommandRejectedWithoutSystemCall()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        var gate = new ManualResetEventSlim(false);
        vm.ManualPathInput = _installRoot;
        harness.Prober.ManualRoot = _installRoot;
        harness.Prober.Gate = gate;

        var first = vm.CleanCrossCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => harness.Prober.Calls == 1, "清理进入探测");

        Assert.True(vm.IsBusy);
        Assert.False(vm.CleanCrossCommand.CanExecute(null));
        Assert.False(vm.CleanCrossIgnoreRunningCommand.CanExecute(null));
        Assert.False(vm.ConfirmCleanCommand.CanExecute(null));
        Assert.True(harness.Tracker.IsBusy);

        // 忙碌期间的第二次执行（含"忽略占用并重试"与"确认清理"）被拒绝：不产生第二次系统访问。
        vm.CleanCrossIgnoreRunningCommand.Execute(null);
        vm.ConfirmCleanCommand.Execute(null);
        gate.Set();
        await first;

        Assert.Equal(1, harness.Prober.Calls);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
        Assert.True(vm.CleanCrossCommand.CanExecute(null));
    }

    [Fact]
    public async Task CleanCross_ProbeThrows_FoldedBySharedTemplate()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        vm.ManualPathInput = _installRoot;
        harness.Prober.Throwing = new InvalidOperationException("注入的探测失败");

        await vm.CleanCrossCommand.ExecuteAsync(null);

        Assert.Equal("操作失败：清理英雄联盟 Cross 文件夹 —— 注入的探测失败", vm.LastMessage);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
    }

    // ---- FEAT-04：一键自检诊断报告 ----

    [Fact]
    public async Task GenerateDiagnostics_RendersReportThroughCoreUseCase()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        // 未生成时报告区为空。
        Assert.Equal(string.Empty, vm.ReportText);

        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);

        // 各分节来自真实 DiagnosticsService + 布景假件：布景默认未启用订阅 / 未建电源计划 / 无 IFEO 备份。
        Assert.Contains("GameOptimizer 自检诊断报告", vm.ReportText);
        Assert.Contains("逻辑处理器：8（反作弊末核绑定：支持）", vm.ReportText);
        Assert.Contains("反作弊订阅：三要素缺失：filter=False，consumer=False，binding=False", vm.ReportText);
        Assert.Contains("[电源计划]", vm.ReportText);
        Assert.Contains("未创建", vm.ReportText);
        Assert.Contains("无备份记录", vm.ReportText);
        Assert.Contains($"缺失：{AppTestHarness.WorkerExePath}", vm.ReportText);
        Assert.Contains("已加固：SYSTEM / Administrators 完全控制，Users 只读，继承已关闭", vm.ReportText);
        Assert.Contains("来源：games.json（游戏 2 项，反作弊 1 项）", vm.ReportText);
        // 全程只读 → 页面提示条保持干净，门控释放。
        Assert.Equal(string.Empty, vm.LastMessage);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
        Assert.True(vm.GenerateDiagnosticsCommand.CanExecute(null));
    }

    [Fact]
    public async Task GenerateDiagnostics_MaskHidesUserNameAndPathsWithoutRequery()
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

        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);
        Assert.Equal(1, diagnostics.Calls);

        vm.MaskSensitiveInfo = true;
        Assert.Contains("运行用户：（已隐藏）（已提升：是）", vm.ReportText);
        Assert.Contains("数据目录：（已隐藏）", vm.ReportText);
        Assert.Contains("缺失：（已隐藏）", vm.ReportText);
        Assert.DoesNotContain(DiagnosticsReportFixtures.TesterName, vm.ReportText);
        Assert.DoesNotContain(AppTestHarness.WorkerExePath, vm.ReportText);
        Assert.Equal(1, diagnostics.Calls);

        // 切回不脱敏同样只重画。
        vm.MaskSensitiveInfo = false;
        Assert.Contains($"运行用户：{DiagnosticsReportFixtures.TesterName}（已提升：是）", vm.ReportText);
        Assert.Equal(1, diagnostics.Calls);
    }

    // ---- PRIV-01：反馈页外发门（打开页面即发送查询串；默认脱敏，未脱敏需显式选择）----

    [Fact]
    public async Task PrepareFeedbackOutbound_DefaultChoiceSendsMaskedTextEvenWhenToggleOff()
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
        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);
        Assert.False(vm.MaskSensitiveInfo); // 页面当前为未脱敏渲染。

        var plan = vm.PrepareFeedbackOutbound(FeedbackOutboundChoice.OpenMasked);

        // 默认选项发送脱敏文本：用户名与绝对路径不随 URL 外发（与页面开关无关）。
        Assert.NotNull(plan);
        Assert.True(plan!.Masked);
        Assert.Contains("运行用户：（已隐藏）", plan.ReportText);
        Assert.DoesNotContain(DiagnosticsReportFixtures.TesterName, plan.ReportText);
        Assert.DoesNotContain(DiagnosticsReportFixtures.TesterDataDirectory, plan.ReportText);
    }

    [Fact]
    public async Task PrepareFeedbackOutbound_UnmaskedTextRequiresExplicitChoiceAndStaysCurrent()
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
        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);

        // 未脱敏渲染下的显式选择：按当前文本原样发送（Masked=false）。
        var unmasked = vm.PrepareFeedbackOutbound(FeedbackOutboundChoice.OpenUnmasked);
        Assert.NotNull(unmasked);
        Assert.False(unmasked!.Masked);
        Assert.Equal(vm.ReportText, unmasked.ReportText);
        Assert.Contains(DiagnosticsReportFixtures.TesterName, unmasked.ReportText);

        // 开关切回脱敏后到达的过期未脱敏选择：折算为取消，绝不把脱敏文本标成"未脱敏"发送。
        vm.MaskSensitiveInfo = true;
        Assert.Null(vm.PrepareFeedbackOutbound(FeedbackOutboundChoice.OpenUnmasked));
    }

    [Fact]
    public async Task PrepareFeedbackOutbound_CancelOrMissingReport_ZeroOutbound()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        // 无报告：任何选择都不产生外发计划。
        Assert.Null(vm.PrepareFeedbackOutbound(FeedbackOutboundChoice.OpenMasked));
        Assert.Null(vm.PrepareFeedbackOutbound(FeedbackOutboundChoice.OpenUnmasked));

        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);
        Assert.NotEmpty(vm.ReportText);

        // 有报告但用户取消：零外发（页面契约：null → 不启动浏览器、不写剪贴板）。
        Assert.Null(vm.PrepareFeedbackOutbound(FeedbackOutboundChoice.Cancel));
    }

    [Fact]
    public async Task GenerateDiagnostics_WhileBusy_SecondCommandRejected()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        var gate = new ManualResetEventSlim(false);
        harness.SettingsStore.LoadGate = gate;

        var first = vm.GenerateDiagnosticsCommand.ExecuteAsync(null);
        try
        {
            // 同步前缀进入忙碌；所有命令（含清理）在忙碌期间被拒。
            Assert.True(vm.IsBusy);
            Assert.False(vm.GenerateDiagnosticsCommand.CanExecute(null));
            Assert.False(vm.CleanCrossCommand.CanExecute(null));

            vm.CleanCrossCommand.Execute(null);
        }
        finally
        {
            gate.Set();
        }

        await first;

        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
        Assert.Equal(0, harness.Prober.Calls);
    }

    [Fact]
    public async Task GenerateDiagnostics_UseCaseThrows_FoldsIntoPageMessage()
    {
        var harness = new AppTestHarness();
        var vm = new ToolsViewModel(
            harness.CrossCleaner,
            new ThrowingDiagnosticsService(),
            harness.ReportExport,
            harness.HealthRepair,
            harness.SystemHealth,
            harness.SnapshotLibrary,
            harness.SettingsBackups,
            harness.Locations,
            harness.Tracker,
            NullLogger<ToolsViewModel>.Instance,
            new DeploymentCheckService(harness.Diagnostics),
            new CallbackDrillService(harness.WmiManager, harness.WorkerRunner),
            harness.WizardPreferences, harness.Worker, harness.Recovery, harness.SupportPackage);

        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);

        Assert.Equal("生成诊断报告失败：注入的查询失败", vm.LastMessage);
        Assert.Equal(string.Empty, vm.ReportText);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
        Assert.True(vm.GenerateDiagnosticsCommand.CanExecute(null));
    }

    [Fact]
    public async Task GenerateDiagnostics_ReadsNoSystemWrites()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);

        // 全程只读：任何系统写面都没有被触碰；ACL 检查恰好以布景数据目录调用一次。
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.WmiManager.RemoveCalls);
        Assert.Empty(harness.PriorityStore.SetCalls);
        Assert.Empty(harness.PriorityStore.RemoveCalls);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Empty(harness.PowerPlanAdapter.SetActiveCalls);
        Assert.Empty(harness.PowerPlanAdapter.DeleteCalls);
        Assert.Empty(harness.PowerPlanAdapter.DuplicateCalls);
        Assert.Empty(harness.PowerPlanAdapter.ApplySettingsCalls);
        Assert.Equal(0, harness.Prober.Calls);
        Assert.Equal(1, harness.AclInspector.Calls);
        Assert.Equal(harness.Locations.DataDirectory, harness.AclInspector.LastDirectory);
    }

    private sealed class ThrowingDiagnosticsService : IDiagnosticsService
    {
        public DiagnosticsReport GetReport() => throw new InvalidOperationException("注入的查询失败");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_installRoot, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响结论。
        }
    }
}
