using System.Text;
using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Support;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// FEAT-39：支持包必须在本地生成、预览与最终写入一致，并在所有可分享字段上统一脱敏。
/// </summary>
public sealed class SupportPackageServiceTests : IDisposable
{
    private readonly List<IDisposable> _harnesses = [];

    [Fact]
    public void Preview_RedactsMixedPathsPidsTokensAndDiagnosticsErrors()
    {
        using var harness = NewHarness();
        var eventStart = new DateTimeOffset(2026, 12, 4, 1, 2, 3, TimeSpan.Zero);
        var eventEnd = eventStart.AddMinutes(17);
        Directory.CreateDirectory(harness.Locations.DataDirectory);
        Directory.CreateDirectory(harness.Locations.LogsDirectory);
        File.WriteAllText(harness.Locations.GuiLogPath,
            $"user={Environment.UserName} path={harness.Locations.DataDirectory}\\games.json pid=123 token=abc123{Environment.NewLine}");
        File.WriteAllText(harness.Locations.WorkerLogPath,
            "machine=" + Environment.MachineName + " processId: 456 secret: 'worker-secret'" + Environment.NewLine);
        harness.Events.Events.Add(new(
            eventStart,
            "optimize-game",
            $"C:\\Games\\secret\\game.exe",
            987,
            OperationStatus.Succeeded));
        harness.Events.Events.Add(new(
            eventEnd,
            "optimize-game",
            $"C:\\Games\\secret\\game.exe",
            988,
            OperationStatus.Failed));

        var preview = new SupportPackageService(
            new FakeDiagnosticsService
            {
                Result = DiagnosticsReportFixtures.Report(
                    system: GameOptimizer.Core.Diagnostics.DiagnosticsSection<GameOptimizer.Core.Diagnostics.SystemCapabilities>.Fail(
                        $"读取失败：C:\\Users\\{Environment.UserName}\\machine.log"),
                    worker: GameOptimizer.Core.Diagnostics.DiagnosticsSection<GameOptimizer.Core.Diagnostics.WorkerDiagnostics>.Fail(
                        $"Worker 路径不可读：{harness.Worker.ExePath}")),
            },
            harness.SettingsStore,
            harness.Locations,
            harness.Events).Preview();

        Assert.True(preview.Succeeded);
        Assert.Contains("[logs]", preview.Content);
        Assert.Contains(SupportPackageRedactor.MaskedText, preview.Content);
        Assert.DoesNotContain(Environment.UserName, preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(harness.Locations.DataDirectory, preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(harness.Worker.ExePath, preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pid=123", preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("processId: 456", preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token=abc123", preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret: 'worker-secret'", preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pid=987", preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(eventStart, preview.EventStartAt);
        Assert.Equal(eventEnd, preview.EventEndAt);
        Assert.Contains($"eventRange: {eventStart:O} - {eventEnd:O}", preview.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Preview_ConfigurationUnavailableProducesNoConfirmableContent()
    {
        using var harness = NewHarness();
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "配置路径不可读";

        var preview = harness.SupportPackage.Preview();

        Assert.False(preview.Succeeded);
        Assert.Empty(preview.Content);
        Assert.Contains("配置不可作为支持包依据", preview.Error);
    }

    [Fact]
    public void Preview_LogReadFailureIsReportedAndDoesNotProduceText()
    {
        using var harness = NewHarness();
        Directory.CreateDirectory(harness.Locations.DataDirectory);
        Directory.CreateDirectory(harness.Locations.LogsDirectory);
        harness.Locations.GuiLogPath = harness.Locations.DataDirectory;

        var preview = harness.SupportPackage.Preview();

        Assert.False(preview.Succeeded);
        Assert.Empty(preview.Content);
        Assert.Contains("日志读取失败", preview.Error);
    }

    [Fact]
    public void Preview_EventReadFailureIsReportedAndDoesNotProduceText()
    {
        using var harness = NewHarness();
        harness.Events.FailWith = new IOException("JSONL 损坏");

        var preview = harness.SupportPackage.Preview();

        Assert.False(preview.Succeeded);
        Assert.Empty(preview.Content);
        Assert.Contains("优化事件读取失败", preview.Error);
    }

    [Fact]
    public void Export_UsesPreviewContentExactlyAndWritesUtf8WithoutBom()
    {
        using var harness = NewHarness();
        Directory.CreateDirectory(harness.Locations.DataDirectory);
        Directory.CreateDirectory(harness.Locations.LogsDirectory);
        File.WriteAllText(harness.Locations.GuiLogPath, "hello\n");
        var preview = harness.SupportPackage.Preview();
        var target = Path.Combine(harness.TransferDirectory, "support.txt");

        var result = harness.SupportPackage.Export(target, preview);

        Assert.True(result.Succeeded);
        var bytes = File.ReadAllBytes(target);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal(preview.Content, new UTF8Encoding(false).GetString(bytes));
    }

    [Fact]
    public void Export_FailedPreviewAndBlankTargetAreZeroWrite()
    {
        using var harness = NewHarness();
        var failed = SupportPackagePreview.Failed("不可用", DateTimeOffset.UtcNow, "1.0.0");
        var target = Path.Combine(harness.TransferDirectory, "support.txt");

        Assert.False(harness.SupportPackage.Export(target, failed).Succeeded);
        Assert.False(File.Exists(target));
        Assert.False(harness.SupportPackage.Export(" ", failed).Succeeded);
    }

    [Fact]
    public async Task ToolsViewModel_PreviewsAndSavesTheSameSupportText()
    {
        using var harness = NewHarness();
        Directory.CreateDirectory(harness.Locations.DataDirectory);
        Directory.CreateDirectory(harness.Locations.LogsDirectory);
        File.WriteAllText(harness.Locations.GuiLogPath, "pid=123 token=hidden\n");
        var vm = harness.CreateToolsViewModel();
        var target = Path.Combine(harness.TransferDirectory, "viewmodel-support.txt");

        await vm.PreviewSupportPackageCommand.ExecuteAsync(null);
        var preview = vm.SupportPreviewText;
        var error = await vm.SaveSupportPackageAsync(target);

        Assert.True(vm.HasSupportPreview);
        Assert.NotEmpty(preview);
        Assert.Null(error);
        Assert.Equal(preview, File.ReadAllText(target));
        Assert.Contains("已保存", vm.SupportPackageStatusText);
    }

    [Fact]
    public async Task ToolsViewModel_CorruptConfigurationClearsPreviewAndCancelDoesNotWrite()
    {
        using var harness = NewHarness();
        Directory.CreateDirectory(harness.Locations.DataDirectory);
        Directory.CreateDirectory(harness.Locations.LogsDirectory);
        var vm = harness.CreateToolsViewModel();
        await vm.PreviewSupportPackageCommand.ExecuteAsync(null);
        Assert.True(vm.HasSupportPreview);

        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        await vm.PreviewSupportPackageCommand.ExecuteAsync(null);
        Assert.False(vm.HasSupportPreview);

        var target = Path.Combine(harness.TransferDirectory, "cancelled-support.txt");
        Assert.Equal("取消", await vm.SaveSupportPackageAsync(null));
        Assert.False(File.Exists(target));
    }

    private AppTestHarness NewHarness()
    {
        var harness = new AppTestHarness();
        _harnesses.Add(harness);
        return harness;
    }

    public void Dispose()
    {
        foreach (var harness in _harnesses)
        {
            harness.Dispose();
        }
    }
}
