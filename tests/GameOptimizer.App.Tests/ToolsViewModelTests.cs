using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 其他工具页交互回归（MAINT-02 新增覆盖）：两个清理命令只差"是否忽略占用"一项用户确认，
/// 请求装配、忙碌门控与异常折算走共享样板；页面文案逐字锁定。
/// 路径探测与进程扫描为内存假件，删除动作只作用于用例自建的空 Cross 目录。
/// </summary>
public sealed class ToolsViewModelTests : IDisposable
{
    /// <summary>模拟的英雄联盟安装根目录（其下 Cross 为空目录 = 无可删内容）。</summary>
    private readonly string _installRoot = Path.Combine(Path.GetTempPath(), $"GameOptimizer.ToolsVmTests.{Guid.NewGuid():N}");

    public ToolsViewModelTests() => Directory.CreateDirectory(Path.Combine(_installRoot, "Cross"));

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

        // 用户明确确认后重试：同一请求仅置 IgnoreRunningProcesses，空目录如实报告"已是空的"。
        await vm.CleanCrossIgnoreRunningCommand.ExecuteAsync(null);

        Assert.Equal($"Cross 目录已是空的，无需清理（{Path.Combine(_installRoot, "Cross")}）", vm.LastMessage);
        Assert.False(vm.CanIgnoreRunning);
        Assert.Equal(2, harness.Prober.Calls);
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
        Assert.True(harness.Tracker.IsBusy);

        // 忙碌期间的第二次执行（含"忽略占用并重试"）被拒绝：不产生第二次系统访问。
        vm.CleanCrossIgnoreRunningCommand.Execute(null);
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
        var vm = new ToolsViewModel(harness.CrossCleaner, diagnostics, harness.Tracker, NullLogger<ToolsViewModel>.Instance);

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
            harness.Tracker,
            NullLogger<ToolsViewModel>.Instance);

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
