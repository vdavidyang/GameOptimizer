using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 审计回归：开关可用性通知、跨 ViewModel 写串行协调、页面别名替换、日志切换竞态与尾部读取、
/// 事件筛选后导出守卫、显式更新令牌与关窗取消。
/// </summary>
public sealed class AuditUiRegressionTests : IDisposable
{
    private readonly FakeGameDataLocations _locations = new();

    [Fact]
    public void AutoOptimize_PreferenceSwitchEnabledProperties_NotifyOnBusyAndKnownChanges()
    {
        var vm = new AppTestHarness().CreateAutoOptimizeViewModel();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.False(vm.SchedulingHintsEnabled);
        Assert.False(vm.IfeoDriftRepairEnabled);

        vm.StatesKnown = true;
        Assert.True(vm.SchedulingHintsEnabled);
        Assert.True(vm.IfeoDriftRepairEnabled);
        Assert.Contains(nameof(vm.SchedulingHintsEnabled), changed);
        Assert.Contains(nameof(vm.IfeoDriftRepairEnabled), changed);

        changed.Clear();
        vm.IsBusy = true;
        Assert.False(vm.SchedulingHintsEnabled);
        Assert.False(vm.IfeoDriftRepairEnabled);
        Assert.Contains(nameof(vm.SchedulingHintsEnabled), changed);
        Assert.Contains(nameof(vm.IfeoDriftRepairEnabled), changed);

        changed.Clear();
        vm.IsBusy = false;
        Assert.True(vm.SchedulingHintsEnabled);
        Assert.True(vm.IfeoDriftRepairEnabled);
        Assert.Contains(nameof(vm.SchedulingHintsEnabled), changed);
        Assert.Contains(nameof(vm.IfeoDriftRepairEnabled), changed);
    }

    [Fact]
    public async Task SystemWriteCoordinator_SerializesWritesAcrossRunners_AllowsReentryAndReadOnlyRefresh()
    {
        var tracker = new UiBusyTracker();
        var coordinator = new SystemWriteCoordinator();
        var gateA = new Gate();
        var gateB = new Gate();
        var gateRead = new Gate();
        var runnerA = new ExclusiveOperationRunner(tracker, NullLogger.Instance, () => gateA.Busy, v => gateA.Busy = v, m => gateA.Message = m, coordinator);
        var runnerB = new ExclusiveOperationRunner(tracker, NullLogger.Instance, () => gateB.Busy, v => gateB.Busy = v, m => gateB.Message = m, coordinator);
        var runnerRead = new ExclusiveOperationRunner(tracker, NullLogger.Instance, () => gateRead.Busy, v => gateRead.Busy = v, m => gateRead.Message = m, coordinator);

        var aEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bEntered = false;

        var taskA = runnerA.RunAsync("写 A", async () =>
        {
            aEntered.SetResult();
            // 同一异步调用链内的嵌套系统写入不得死锁。
            await runnerB.RunAsync("嵌套写", () => Task.FromResult<string?>("nested-ok"), isSystemWrite: true);
            await releaseA.Task;
            return null;
        }, isSystemWrite: true);
        await aEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var taskB = runnerB.RunAsync("写 B", () =>
        {
            bEntered = true;
            return Task.FromResult<string?>(null);
        }, isSystemWrite: true);

        var readDone = await runnerRead.RunAsync("只读刷新", () => Task.FromResult<string?>(null), isSystemWrite: false);
        Assert.Null(readDone);
        await Task.Delay(150);
        Assert.False(bEntered, "另一页面的系统写入不得在写 A 未完成时进入");

        releaseA.SetResult();
        await Task.WhenAll(taskA, taskB);
        Assert.True(bEntered);
        Assert.False(tracker.IsBusy);
    }

    [Fact]
    public void PageReloadPlan_ReplacesAllAliasTagsPointingToOldInstance()
    {
        var oldPage = new object();
        var otherPage = new object();
        var pages = new Dictionary<string, object>
        {
            ["tools"] = oldPage,
            ["tools-checks"] = oldPage,
            ["status"] = otherPage,
        };

        var keys = PageReloadPlan.FindKeysToReplace(pages, oldPage);
        Assert.Equal(2, keys.Count);
        Assert.Contains("tools", keys);
        Assert.Contains("tools-checks", keys);
        Assert.DoesNotContain("status", keys);
    }

    [Fact]
    public void MainWindowReloadSource_CreatesNewPageInstanceInsteadOfReattachingSingleton()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "GameOptimizer.App", "MainWindow.xaml.cs"));

        Assert.Contains("ActivatorUtilities.CreateInstance(_serviceProvider, current.GetType())", source);
        Assert.Contains("PageReloadPlan.FindKeysToReplace(_pages, current)", source);
        Assert.DoesNotContain("ContentFrame.Content = null;\n            ContentFrame.Content = current;", source.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void ExceptionPolicyExitRequired_ResolvesBeforeDialogReentryCheckInSource()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "GameOptimizer.App", "App.xaml.cs"));
        var exitIndex = source.IndexOf("if (decision.Disposition == UiExceptionDisposition.ExitRequired)", StringComparison.Ordinal);
        var dialogIndex = source.IndexOf("if (Interlocked.Exchange(ref _exceptionDialogActive, 1) == 1)", StringComparison.Ordinal);

        Assert.True(exitIndex >= 0 && dialogIndex > exitIndex);
    }

    [Fact]
    public async Task LogSwitch_DuringSlowPreviousRead_DoesNotPairOldContentWithNewPath()
    {
        using var slowEntered = new ManualResetEventSlim(false);
        using var releaseSlow = new ManualResetEventSlim(false);
        IReadOnlyList<string> Reader(string path, int maxLines)
        {
            if (path == _locations.GuiLogPath)
            {
                slowEntered.Set();
                releaseSlow.Wait(TimeSpan.FromSeconds(5));
                return ["GUI 慢结果"];
            }

            return ["WORKER 最新结果"];
        }

        var tracker = new UiBusyTracker();
        var vm = new LogViewModel(_locations, tracker, NullLogger<LogViewModel>.Instance, Reader);

        vm.SelectedLogIndex = 0;
        Assert.True(slowEntered.Wait(TimeSpan.FromSeconds(5)));

        // 第一次读取在途时切到 Worker 日志：新请求立即发出并被忙碌门拒绝或排队，最终必须收敛到 Worker。
        vm.SelectedLogIndex = 1;
        releaseSlow.Set();

        await TestWait.UntilAsync(
            () => !vm.IsBusy && vm.LogPathText == _locations.WorkerLogPath && vm.LogContent == "WORKER 最新结果",
            "日志切换收敛到最新来源",
            timeoutMs: 10_000);

        Assert.Equal(_locations.WorkerLogPath, vm.LogPathText);
        Assert.False(tracker.IsBusy);
    }

    [Fact]
    public async Task ReadTail_LargeFileReadsOnlyTailWindowWithoutBrokenCharacters()
    {
        Directory.CreateDirectory(_locations.LogsDirectory);
        // 生成超过 256KB 初始窗口的文件，包含中文多字节字符，确保跨块边界不产半行乱码。
        var lines = Enumerable.Range(1, 12000).Select(i => $"[2026-12-31 00:00:00] [INFO] 中文日志内容第 {i} 行").ToArray();
        await File.WriteAllLinesAsync(_locations.GuiLogPath, lines);

        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);
        vm.SelectedLogIndex = 0;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent.Contains($"中文日志内容第 {lines.Length} 行"), "大日志尾部加载");

        var shown = vm.LogContent.Split(Environment.NewLine);
        Assert.Equal(LogViewModel.MaxLines, shown.Length);
        Assert.Equal(lines[^LogViewModel.MaxLines], shown[0]);
        Assert.Equal(lines[^1], shown[^1]);
    }

    [Fact]
    public async Task SaveSessionReport_FilterMatchesNothing_DoesNotExportEmptyReport()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(new OptimizationEvent(DateTimeOffset.Now.AddMinutes(-5), "optimize-anticheat", "SGuard", 200, OperationStatus.Succeeded));
        var vm = harness.CreateEventsViewModel(events, _locations);
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.FilterText = "完全不存在的关键字xyz";

        var target = Path.Combine(Path.GetTempPath(), $"go-filtered-{Guid.NewGuid():N}", "report.md");
        var error = await vm.SaveSessionReportAsync(target, asMarkdown: true);

        Assert.Equal("无事件", error);
        Assert.Equal("没有匹配筛选的事件，未导出", vm.LastMessage);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task InstallUpdate_PassesCancellableTokenAndRegistersBusyTracker()
    {
        var harness = new AppTestHarness();
        bool trackerBusyInside = false;
        CancellationToken observedToken = default;
        var installer = new DelegateUpdateInstaller(async (token) =>
        {
            trackerBusyInside = harness.Tracker.IsBusy;
            observedToken = token;
            await Task.Delay(20, token);
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.Installed, "ok", "9.9.9");
        });
        var vm = new AboutViewModel(
            harness.Updates,
            harness.UpdateCheckPreferences,
            harness.ExternalLinks,
            NullLogger<AboutViewModel>.Instance,
            new ExplicitUpdateService(installer),
            harness.Tracker)
        {
            ReleasePageUrl = "https://github.com/vdavidyang/GameOptimizer/releases/tag/v9.9.9",
            LatestVersion = "9.9.9",
            IsUpdateAvailable = true,
        };

        await vm.InstallUpdateCommand.ExecuteAsync(null);

        Assert.True(trackerBusyInside);
        Assert.True(observedToken.CanBeCanceled);
        Assert.False(harness.Tracker.IsBusy);
        Assert.False(vm.IsInstallingUpdate);
        Assert.StartsWith("更新安装已启动", vm.UpdateStatusText);
    }

    [Fact]
    public async Task InstallUpdate_WindowCloseCancellation_CancelsTokenWithoutLeavingOrphanBusy()
    {
        var harness = new AppTestHarness();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var installer = new DelegateUpdateInstaller(async token =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.Installed, "ok");
        });
        var vm = new AboutViewModel(
            harness.Updates,
            harness.UpdateCheckPreferences,
            harness.ExternalLinks,
            NullLogger<AboutViewModel>.Instance,
            new ExplicitUpdateService(installer),
            harness.Tracker)
        {
            ReleasePageUrl = "https://github.com/vdavidyang/GameOptimizer/releases/tag/v9.9.9",
            LatestVersion = "9.9.9",
            IsUpdateAvailable = true,
        };

        var install = vm.InstallUpdateCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(harness.Tracker.IsBusy);
        Assert.False(vm.CheckForUpdatesCommand.CanExecute(null));
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.ReleaseFeed.Calls);

        vm.CancelInstallOnWindowClosing();
        await install.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("更新已取消，当前版本保持不变。", vm.UpdateStatusText);
        Assert.True(vm.CheckForUpdatesCommand.CanExecute(null));
        Assert.False(harness.Tracker.IsBusy);
        Assert.False(vm.IsInstallingUpdate);
    }

    [Fact]
    public async Task ProfileSummary_IncludesLaunchActivationSwitch()
    {
        var harness = new AppTestHarness();
        harness.ProfileStore.Catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p1",
            Profiles =
            [
                new ScenarioProfile
                {
                    Id = "p1",
                    Name = "全开",
                    Switches = new ScenarioProfileSwitches { GameLaunchSubscription = true },
                    Settings = AppTestHarness.TwoGamesAndOneAntiCheat(),
                },
            ],
        };

        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        Assert.Contains("启动激活 开", vm.Profiles.Items[0].Detail);
    }

    [Fact]
    public void AutoOptimizeXaml_ToggleSwitchesBindToEnabledProperties()
    {
        var xaml = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "GameOptimizer.App", "Pages", "AutoOptimizePage.xaml"));
        Assert.Contains("SchedulingHintsEnabled", xaml);
        Assert.Contains("IfeoDriftRepairEnabled", xaml);
    }

    [Fact]
    public void WmiFailureText_AllReasonCodesAndUnknown_MapToExpectedUserText()
    {
        var reasons = Enum.GetValues<GameOptimizer.Core.Optimization.WmiSubscriptionFailureReason>();
        var texts = reasons.Select(GameOptimizer.App.ViewModels.WmiSubscriptionFailureText.Describe).ToList();
        Assert.All(texts, text => Assert.False(string.IsNullOrWhiteSpace(text)));
        Assert.Equal(reasons.Length, texts.Distinct().Count());
        Assert.Equal("订阅操作失败，具体原因见错误详情",
            GameOptimizer.App.ViewModels.WmiSubscriptionFailureText.Describe((GameOptimizer.Core.Optimization.WmiSubscriptionFailureReason)999));
    }

    [Fact]
    public void SystemHealthText_RendersEveryCheckStateIdAndCompactWithoutLeakingUnmaskedDetail()
    {
        string[] ids =
        [
            GameOptimizer.Core.Health.SystemHealthCheckIds.GameMode,
            GameOptimizer.Core.Health.SystemHealthCheckIds.GameBarBackgroundRecording,
            GameOptimizer.Core.Health.SystemHealthCheckIds.HardwareAcceleratedGpuScheduling,
            GameOptimizer.Core.Health.SystemHealthCheckIds.VirtualizationBasedSecurity,
            GameOptimizer.Core.Health.SystemHealthCheckIds.PendingReboot,
            GameOptimizer.Core.Health.SystemHealthCheckIds.DefenderRealTimeProtection,
            GameOptimizer.Core.Health.SystemHealthCheckIds.DefenderExclusions,
            GameOptimizer.Core.Health.SystemHealthCheckIds.PowerPlanDuplicateNames,
            GameOptimizer.Core.Health.SystemHealthCheckIds.HybridTopology,
            "custom-check",
        ];
        var items = new List<GameOptimizer.Core.Health.SystemHealthCheckItem>();
        foreach (var id in ids)
        {
            foreach (var state in new[]
                     {
                         GameOptimizer.Core.Health.SystemHealthCheckState.Ok,
                         GameOptimizer.Core.Health.SystemHealthCheckState.Attention,
                         GameOptimizer.Core.Health.SystemHealthCheckState.NotSupported,
                         GameOptimizer.Core.Health.SystemHealthCheckState.Unknown,
                         (GameOptimizer.Core.Health.SystemHealthCheckState)99,
                     })
            {
                items.Add(new GameOptimizer.Core.Health.SystemHealthCheckItem(id, state, "C:\\secret\\path"));
                items.Add(new GameOptimizer.Core.Health.SystemHealthCheckItem(id, state, null));
            }
        }

        string Mask(string? s) => s is null ? string.Empty : "[MASKED]";
        var lines = GameOptimizer.App.ViewModels.SystemHealthText.BuildLines(
            new GameOptimizer.Core.Health.SystemHealthReport(items), Mask);

        Assert.Equal(items.Count, lines.Count);
        Assert.DoesNotContain(lines, line => line.Contains("C:\\secret", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("当前状态无法确认", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("核心布局影响调度策略", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("[正常] custom-check", StringComparison.Ordinal));

        var withDetail = GameOptimizer.App.ViewModels.SystemHealthText.DescribeCompact(items[0], Mask);
        var withoutDetail = GameOptimizer.App.ViewModels.SystemHealthText.DescribeCompact(
            new GameOptimizer.Core.Health.SystemHealthCheckItem(GameOptimizer.Core.Health.SystemHealthCheckIds.GameMode, GameOptimizer.Core.Health.SystemHealthCheckState.Ok, null),
            Mask);
        Assert.Equal("游戏模式：正常（[MASKED]）", withDetail);
        Assert.Equal("游戏模式：正常", withoutDetail);
    }

    [Fact]
    public async Task RulePackagePreviewAndApply_ThroughViewModel_RunRealServiceAndRejectOneTimeReplay()
    {
        var harness = new AppTestHarness();
        var rulePackages = new RulePackageService(harness.SettingsStore, new AlwaysValidRulePackageVerifier());
        var vm = new GamePriorityViewModel(
            harness.StatusService, harness.SettingsService, harness.Priorities,
            harness.Reconciler, harness.Transfer, harness.Discovery, harness.RuntimeVerification,
            harness.Tracker, NullLogger<GamePriorityViewModel>.Instance, rulePackages);

        var packageJson = CreateSignedPackageJson(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            games = new object[] { new { Name = "新增游戏", Process = "newgame.exe", Cpu = 6, Io = 3 } },
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        });
        var packagePath = Path.Combine(_locations.DataDirectory, "package.json");
        Directory.CreateDirectory(_locations.DataDirectory);
        await File.WriteAllTextAsync(packagePath, packageJson);

        var preview = await vm.PreviewRulePackageAsync(packagePath);

        Assert.NotNull(preview);
        Assert.True(preview!.CanImport);
        Assert.Contains("新增游戏", string.Join(",", preview.Added.Select(a => a.Name)));

        var applyError = await vm.ApplyRulePackageAsync(preview);
        Assert.Null(applyError);
        Assert.Contains(harness.SettingsStore.Load().Settings.Games, g => g.Process == "newgame.exe");

        var replayError = await vm.ApplyRulePackageAsync(preview);
        Assert.NotNull(replayError);

        var missingPreview = await vm.PreviewRulePackageAsync(Path.Combine(_locations.DataDirectory, "missing.json"));
        Assert.NotNull(missingPreview);
        Assert.False(missingPreview!.CanImport);
        Assert.NotNull(await vm.ApplyRulePackageAsync(missingPreview));
    }

    private static string CreateSignedPackageJson(object unsigned)
    {
        var unsignedJson = System.Text.Json.JsonSerializer.Serialize(unsigned);
        var hash = RulePackageService.ComputeUnsignedContentHash(unsignedJson);
        using var document = System.Text.Json.JsonDocument.Parse(unsignedJson);
        using var stream = new MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                property.WriteTo(writer);
            }

            writer.WritePropertyName("signature");
            writer.WriteStartObject();
            writer.WriteString("algorithm", "RSA-SHA256");
            writer.WriteString("keyId", "test-key");
            writer.WriteString("contentSha256", hash);
            writer.WriteString("value", "test-signature");
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class AlwaysValidRulePackageVerifier : RulePackageServiceVerifier
    {
    }

    private abstract class RulePackageServiceVerifier : IRulePackageSignatureVerifier
    {
        public RulePackageSignatureVerification Verify(ReadOnlyMemory<byte> unsignedContent, RulePackageSignatureMetadata signature) =>
            new(RulePackageCodes.SignatureValid);
    }

    private sealed class Gate
    {
        public bool Busy { get; set; }
        public string? Message { get; set; }
    }

    private sealed class DelegateUpdateInstaller(Func<CancellationToken, Task<ExplicitUpdateResult>> run) : IExplicitUpdateInstaller
    {
        public Task<ExplicitUpdateResult> DownloadAndInstallAsync(string releaseUrl, string expectedVersion, CancellationToken cancellationToken) =>
            run(cancellationToken);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GameOptimizer.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("找不到仓库根目录");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_locations.DataDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
