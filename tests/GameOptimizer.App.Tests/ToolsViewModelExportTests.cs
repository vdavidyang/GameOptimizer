using System.Text;
using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 诊断报告文件导出（FEAT-17）：导出内容与页面所见逐字一致（脱敏状态跟随页面开关）、
/// 编码为 UTF-8 无 BOM（与日志 / 配置导出同一口径）、取消 / 无报告 / 写入失败都零写入并如实提示。
/// 写入目标是各用例自建的一次性临时目录；不触真实系统。
/// </summary>
public sealed class ToolsViewModelExportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"GameOptimizer.ReportExport.{Guid.NewGuid():N}");

    public ToolsViewModelExportTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task SaveReport_WritesPageTextExactlyAsUtf8NoBom()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);
        var targetPath = Path.Combine(_directory, "diagnostics.txt");

        var error = await vm.SaveReportAsync(targetPath);

        Assert.Null(error);
        Assert.Equal($"诊断报告已保存：{targetPath}", vm.LastMessage);
        Assert.True(vm.HasReport);
        var bytes = File.ReadAllBytes(targetPath);
        // 无 BOM：首字节不是 EF BB BF。
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        // 内容 = 页面内容（逐字一致），且中文以 UTF-8 完整保真。
        Assert.Equal(vm.ReportText, new UTF8Encoding(false).GetString(bytes));
        Assert.Contains("GameOptimizer 自检诊断报告", vm.ReportText);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task SaveReport_WithMaskOn_ExportsMaskedPageTextWithoutRequery()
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
        vm.MaskSensitiveInfo = true;
        Assert.Equal(1, diagnostics.Calls);
        var targetPath = Path.Combine(_directory, "masked.txt");

        var error = await vm.SaveReportAsync(targetPath);

        Assert.Null(error);
        var exported = File.ReadAllText(targetPath);
        Assert.Equal(vm.ReportText, exported);
        Assert.Contains("运行用户：（已隐藏）", exported);
        Assert.DoesNotContain(DiagnosticsReportFixtures.TesterName, exported);
        Assert.DoesNotContain(AppTestHarness.WorkerExePath, exported);
        Assert.DoesNotContain(DiagnosticsReportFixtures.TesterDataDirectory, exported);
        // 脱敏只影响呈现与导出内容，不重新查询。
        Assert.Equal(1, diagnostics.Calls);
    }

    [Fact]
    public async Task SaveReport_CancelledOrBlankPath_ZeroWritesAndHonestMessage()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);

        var cancelled = await vm.SaveReportAsync(null);
        var blank = await vm.SaveReportAsync("   ");

        Assert.Equal("未选择保存位置，未写入任何文件", vm.LastMessage);
        Assert.Equal("取消", cancelled);
        Assert.Equal("取消", blank);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task SaveReport_WithoutReport_ZeroWritesAndPromptsToGenerate()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        var targetPath = Path.Combine(_directory, "empty.txt");

        var error = await vm.SaveReportAsync(targetPath);

        Assert.Equal("无报告", error);
        Assert.Equal("还没有可保存的诊断报告，请先点击“生成报告”", vm.LastMessage);
        Assert.False(File.Exists(targetPath));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task SaveReport_WriteFailure_FoldsIntoMessageWithoutPartialFile()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        await vm.GenerateDiagnosticsCommand.ExecuteAsync(null);
        // 目标目录不存在：打开即失败，不产生半状态。
        var targetPath = Path.Combine(_directory, "不存在的目录", "diagnostics.txt");

        var error = await vm.SaveReportAsync(targetPath);

        // 返回值是原始异常消息；提示条是折算后的用户文案。
        Assert.Equal($"保存诊断报告失败：{error}", vm.LastMessage);
        Assert.StartsWith("保存诊断报告失败：", vm.LastMessage);
        Assert.False(File.Exists(targetPath));
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
    }

    [Fact]
    public async Task SaveReport_WhileBusy_RejectedWithoutWriting()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        var gate = new ManualResetEventSlim(false);
        harness.SettingsStore.LoadGate = gate;
        var first = vm.GenerateDiagnosticsCommand.ExecuteAsync(null);
        try
        {
            Assert.True(vm.IsBusy);
            var targetPath = Path.Combine(_directory, "busy.txt");

            var error = await vm.SaveReportAsync(targetPath);

            Assert.Equal(ExclusiveOperationRunner.BusyRejectionMessage, error);
            Assert.False(File.Exists(targetPath));
        }
        finally
        {
            gate.Set();
        }

        await first;
        Assert.False(vm.IsBusy);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响结论。
        }
    }
}
