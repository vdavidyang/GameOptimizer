using System.ComponentModel;
using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 关于页更新检查（FEAT-10）：提示文案（含 SHA-256 校验口径）、在途门控、
/// 启动检查默认关且每次进程只尝试一次、偏好保存与失败回退。全部使用内存假件，不访问网络 / 注册表。
/// </summary>
public sealed class AboutViewModelTests
{
    private sealed class RecordingLogger : ILogger<AboutViewModel>
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception));
    }

    private const string ReleaseUrl =
        "https://github.com/vdavidyang/GameOptimizer/releases/tag/v9.9.9";

    [Fact]
    public async Task StartupCheck_DefaultOff_DoesNotQueryFeed()
    {
        var harness = new AppTestHarness();
        var viewModel = harness.CreateAboutViewModel();

        await viewModel.RunStartupCheckIfEnabledAsync();

        Assert.Equal(0, harness.ReleaseFeed.Calls);
        Assert.False(viewModel.IsCheckingUpdates);
        Assert.False(harness.Tracker.IsBusy);
        Assert.StartsWith("尚未检查更新", viewModel.UpdateStatusText);
        Assert.False(viewModel.CheckOnStartup);
    }

    [Fact]
    public async Task StartupCheck_WhenEnabled_RunsAtMostOncePerLaunch()
    {
        var harness = new AppTestHarness();
        harness.UpdateCheckPreferences.CheckOnStartup = true;
        harness.ReleaseFeed.Response = ReleaseFeedResult.Found("v9.9.9", ReleaseUrl);
        var viewModel = harness.CreateAboutViewModel();

        await viewModel.RunStartupCheckIfEnabledAsync();
        await viewModel.RunStartupCheckIfEnabledAsync();

        Assert.Equal(1, harness.ReleaseFeed.Calls);
        Assert.Contains("发现新版本：9.9.9", viewModel.UpdateStatusText);
    }

    [Fact]
    public async Task StartupCheck_ReturnsBeforeSlowQueryCompletes()
    {
        var harness = new AppTestHarness();
        harness.UpdateCheckPreferences.CheckOnStartup = true;
        harness.ReleaseFeed.Block = true;
        var viewModel = harness.CreateAboutViewModel();

        var startup = viewModel.RunStartupCheckIfEnabledAsync();

        Assert.True(harness.ReleaseFeed.Entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(startup.IsCompleted);
        Assert.True(viewModel.IsCheckingUpdates);
        // 网络检查不登记 UiBusyTracker：启动 / 关窗都不会被它拖住。
        Assert.False(harness.Tracker.IsBusy);

        harness.ReleaseFeed.Release();
        await startup;

        Assert.False(viewModel.IsCheckingUpdates);
    }

    [Fact]
    public async Task ManualCheck_NewVersion_ShowsVersionAndSha256Guidance()
    {
        var harness = new AppTestHarness();
        harness.ReleaseFeed.Response = ReleaseFeedResult.Found("v9.9.9", ReleaseUrl);
        var viewModel = harness.CreateAboutViewModel();

        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);

        var expected =
            $"发现新版本：9.9.9（当前 {viewModel.CurrentVersion}）。"
            + "点击“下载并安装”后会先校验 SHA-256 和 Authenticode 签名，再运行安装器。";
        Assert.Equal(expected, viewModel.UpdateStatusText);
        Assert.Equal(ReleaseUrl, viewModel.ReleasePageUrl);
        Assert.True(viewModel.HasReleasePage);
        Assert.True(viewModel.OpenReleasePageCommand.CanExecute(null));
        Assert.False(viewModel.IsCheckingUpdates);
    }

    [Fact]
    public async Task ManualCheck_UpToDate_ShowsLatestVersionWithoutReleasePage()
    {
        var harness = new AppTestHarness();
        var viewModel = harness.CreateAboutViewModel();
        harness.ReleaseFeed.Response = ReleaseFeedResult.Found($"v{viewModel.CurrentVersion}", null);

        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal($"当前已是最新版本（{viewModel.CurrentVersion}），无需操作。", viewModel.UpdateStatusText);
        Assert.False(viewModel.HasReleasePage);
        Assert.False(viewModel.OpenReleasePageCommand.CanExecute(null));
    }

    [Fact]
    public async Task ManualCheck_NetworkFailure_ShowsSilentFallback()
    {
        var harness = new AppTestHarness();
        harness.ReleaseFeed.Response = ReleaseFeedResult.Failed(ReleaseFeedFailure.NetworkFailure, "connection refused");
        var viewModel = harness.CreateAboutViewModel();

        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(
            "无法检查更新：网络不可用或请求被拒绝。不影响本次使用，可稍后重试。",
            viewModel.UpdateStatusText);
        Assert.False(viewModel.IsCheckingUpdates);
        Assert.False(viewModel.HasReleasePage);
    }

    [Fact]
    public async Task ManualCheck_Timeout_ShowsTimeoutHint()
    {
        var harness = new AppTestHarness();
        harness.ReleaseFeed.Response = ReleaseFeedResult.Failed(ReleaseFeedFailure.Timeout, "请求超过 10 秒未完成");
        var viewModel = harness.CreateAboutViewModel();

        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(
            "无法检查更新：请求超时（网络较慢或代理设置异常）。不影响本次使用，可稍后重试。",
            viewModel.UpdateStatusText);
    }

    [Fact]
    public async Task ManualCheck_InvalidResponse_PointsToReleasesPage()
    {
        var harness = new AppTestHarness();
        harness.ReleaseFeed.Response = ReleaseFeedResult.Failed(ReleaseFeedFailure.InvalidResponse, "not json");
        var viewModel = harness.CreateAboutViewModel();

        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(
            "无法检查更新：发布侧没有可比较的版本标签（或接口返回异常）。请直接打开 GitHub Releases 页面查看。",
            viewModel.UpdateStatusText);
        Assert.False(viewModel.IsCheckingUpdates);
    }

    [Fact]
    public async Task ManualCheck_WhenInFlight_IsGatedAgainstReentry()
    {
        var harness = new AppTestHarness();
        harness.ReleaseFeed.Block = true;
        var viewModel = harness.CreateAboutViewModel();

        var first = viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(harness.ReleaseFeed.Entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(viewModel.IsCheckingUpdates);
        Assert.False(viewModel.CheckForUpdatesCommand.CanExecute(null));

        var second = viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(second.IsCompleted);

        harness.ReleaseFeed.Release();
        await first;

        Assert.Equal(1, harness.ReleaseFeed.Calls);
        Assert.False(viewModel.IsCheckingUpdates);
        Assert.True(viewModel.CheckForUpdatesCommand.CanExecute(null));
    }

    [Fact]
    public async Task ManualCheck_Cancel_RestoresButtonAndShowsCanceledText()
    {
        var harness = new AppTestHarness();
        harness.ReleaseFeed.Block = true;
        var viewModel = harness.CreateAboutViewModel();

        var check = viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(harness.ReleaseFeed.Entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(viewModel.IsCheckingUpdates);
        Assert.True(viewModel.CancelCheckCommand.CanExecute(null));

        viewModel.CancelCheckCommand.Execute(null);
        await check;

        Assert.Equal("已取消更新检查。可稍后重新检查。", viewModel.UpdateStatusText);
        Assert.False(viewModel.IsCheckingUpdates);
        Assert.True(viewModel.CheckForUpdatesCommand.CanExecute(null));
        Assert.False(viewModel.CancelCheckCommand.CanExecute(null));
        Assert.False(viewModel.HasReleasePage);
        Assert.False(harness.Tracker.IsBusy);
    }

    [Fact]
    public void CheckOnStartup_InitialValueFromPreferences_IsNotWrittenBack()
    {
        var harness = new AppTestHarness();
        harness.UpdateCheckPreferences.CheckOnStartup = true;

        var viewModel = harness.CreateAboutViewModel();

        Assert.True(viewModel.CheckOnStartup);
        Assert.Equal(0, harness.UpdateCheckPreferences.SaveCalls);
        Assert.False(viewModel.HasPreferenceMessage);
    }

    /// <summary>UI-05：偏好写入异步化后的既有持久化矩阵（同步断言改为等待完成，断言内容零变化）。</summary>
    [Fact]
    [Trait("Category", "Concurrency")]
    public async Task CheckOnStartup_WhenToggled_PersistsPreference()
    {
        var harness = new AppTestHarness();
        var viewModel = harness.CreateAboutViewModel();

        viewModel.CheckOnStartup = true;
        await TestWait.UntilAsync(() => harness.UpdateCheckPreferences.SaveCalls == 1, "开启偏好写入完成");

        Assert.True(harness.UpdateCheckPreferences.CheckOnStartup);
        Assert.False(viewModel.HasPreferenceMessage);

        viewModel.CheckOnStartup = false;
        await TestWait.UntilAsync(() => harness.UpdateCheckPreferences.SaveCalls == 2, "关闭偏好写入完成");

        Assert.False(harness.UpdateCheckPreferences.CheckOnStartup);
        Assert.Equal(2, harness.UpdateCheckPreferences.SaveCalls);
    }

    /// <summary>UI-05：偏好写入异步化后的既有失败回退矩阵（断言内容零变化，等待回退收敛后断言）。</summary>
    [Fact]
    public async Task CheckOnStartup_SaveFailure_RevertsAndExplains()
    {
        var harness = new AppTestHarness();
        harness.UpdateCheckPreferences.ThrowOnSave = true;
        var viewModel = harness.CreateAboutViewModel();

        viewModel.CheckOnStartup = true;
        await TestWait.UntilAsync(() => viewModel.HasPreferenceMessage, "失败回退收敛");

        Assert.False(viewModel.CheckOnStartup);
        Assert.False(harness.UpdateCheckPreferences.CheckOnStartup);
        Assert.True(viewModel.HasPreferenceMessage);
        Assert.Contains("已恢复为关闭", viewModel.PreferenceMessageText);
    }

    /// <summary>
    /// UI-05 判别用例：偏好 HKLM 写入在线程池执行，不阻塞调用线程
    /// （注入式 —— 经假件 OnSave 挂钩捕获执行线程与调用线程对比，不引入真实注册表竞态）。
    /// </summary>
    [Fact]
    public async Task StartupPreferenceWrite_RunsOnWorkerThread_NotOnCallerThread()
    {
        var harness = new AppTestHarness();
        var viewModel = harness.CreateAboutViewModel();
        var callerThreadId = Environment.CurrentManagedThreadId;
        int? saveThreadId = null;
        harness.UpdateCheckPreferences.OnSave = _ => saveThreadId = Environment.CurrentManagedThreadId;

        viewModel.CheckOnStartup = true;
        await TestWait.UntilAsync(() => harness.UpdateCheckPreferences.SaveCalls == 1, "偏好写入完成");

        Assert.NotNull(saveThreadId);
        Assert.NotEqual(callerThreadId, saveThreadId!.Value);
        Assert.True(viewModel.CheckOnStartup);
    }

    // ---- TEST-07 命令矩阵补齐：呈现事实与打开发布页的守卫 ----

    [Fact]
    public void PresentationFacts_StaticTexts_AreStable()
    {
        var viewModel = new AppTestHarness().CreateAboutViewModel();

        Assert.Equal("https://github.com/vdavidyang/GameOptimizer", viewModel.ProjectUrl);
        Assert.Equal("鱼腥味的游戏优化工具箱", viewModel.ProductName);
        Assert.Equal("作者：鱼腥味 / vdavidyang", viewModel.Author);
        Assert.Equal("许可证：MIT", viewModel.License);
        Assert.StartsWith("版本：", viewModel.Version);
        Assert.Equal(2, viewModel.CurrentVersion.Count(c => c == '.'));
        Assert.Contains("不修改游戏内存或文件", viewModel.Description);
        Assert.Contains("仅供学习和技术研究使用", viewModel.Disclaimer);
    }

    [Fact]
    public void OpenReleasePage_WithoutUrl_GuardsWithoutLaunching()
    {
        var harness = new AppTestHarness();
        var viewModel = harness.CreateAboutViewModel();

        Assert.False(viewModel.HasReleasePage);
        Assert.False(viewModel.OpenReleasePageCommand.CanExecute(null));

        // 双保险的第二层：直接执行也不抛出、不启动进程。
        viewModel.OpenReleasePageCommand.Execute(null);

        Assert.Null(viewModel.ReleasePageUrl);
        Assert.False(harness.Tracker.IsBusy);
    }

    [Fact]
    public void OpenReleasePage_WhenLaunchFails_LogsWithoutThrowing()
    {
        var harness = new AppTestHarness();
        var logger = new RecordingLogger();
        var failure = new Win32Exception(1155);
        harness.ExternalLinks.ExceptionToThrow = failure;
        var viewModel = harness.CreateAboutViewModel(logger);
        var unresolvable = "not-a-real-protocol://无效地址";
        viewModel.ReleasePageUrl = unresolvable;

        var exception = Record.Exception(() => viewModel.OpenReleasePageCommand.Execute(null));

        Assert.Null(exception);
        Assert.Equal(new[] { unresolvable }, harness.ExternalLinks.LaunchedUrls);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(failure, entry.Exception);
        Assert.Equal(unresolvable, viewModel.ReleasePageUrl);
    }

    [Fact]
    public async Task InstallUpdate_RequiresReleaseResultAndRunsOnlyAfterExplicitCommand()
    {
        var harness = new AppTestHarness();
        harness.ReleaseFeed.Response = ReleaseFeedResult.Found("v9.9.9", ReleaseUrl);
        var installer = new FakeExplicitUpdateInstaller();
        var viewModel = new AboutViewModel(
            harness.Updates,
            harness.UpdateCheckPreferences,
            harness.ExternalLinks,
            NullLogger<AboutViewModel>.Instance,
            new ExplicitUpdateService(installer));

        Assert.False(viewModel.InstallUpdateCommand.CanExecute(null));
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(viewModel.InstallUpdateCommand.CanExecute(null));
        Assert.Contains(nameof(viewModel.CanInstallUpdate), changes);

        harness.ReleaseFeed.Block = true;
        var checking = viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        await viewModel.InstallUpdateCommand.ExecuteAsync(null);
        harness.ReleaseFeed.Release();
        await checking;
        Assert.Equal(0, installer.Calls);

        await viewModel.InstallUpdateCommand.ExecuteAsync(null);

        Assert.Equal(1, installer.Calls);
        Assert.Contains("更新安装已启动", viewModel.UpdateStatusText);
        Assert.False(viewModel.CanInstallUpdate);
    }

    [Fact]
    public async Task UpToDate_WithReleaseLink_AllowsViewingButDoesNotOfferInstallation()
    {
        using var harness = new AppTestHarness();
        var installer = new FakeExplicitUpdateInstaller();
        var vm = new AboutViewModel(harness.Updates, harness.UpdateCheckPreferences, harness.ExternalLinks,
            NullLogger<AboutViewModel>.Instance, new ExplicitUpdateService(installer));
        harness.ReleaseFeed.Response = ReleaseFeedResult.Found($"v{vm.CurrentVersion}", ReleaseUrl);

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.True(vm.OpenReleasePageCommand.CanExecute(null));
        Assert.False(vm.CanInstallUpdate);
        await vm.InstallUpdateCommand.ExecuteAsync(null);
        Assert.Equal(0, installer.Calls);
    }

    [Fact]
    public async Task InstallInFlight_BlocksUpdateCheckUntilInstallerFinishes()
    {
        using var harness = new AppTestHarness();
        using var installer = new BlockingExplicitUpdateInstaller();
        var vm = new AboutViewModel(harness.Updates, harness.UpdateCheckPreferences, harness.ExternalLinks,
            NullLogger<AboutViewModel>.Instance, new ExplicitUpdateService(installer));
        harness.ReleaseFeed.Response = ReleaseFeedResult.Found("v9.9.9", ReleaseUrl);
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        var install = vm.InstallUpdateCommand.ExecuteAsync(null);
        Assert.True(installer.Entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(vm.IsInstallingUpdate);
        Assert.False(vm.CanCheckForUpdates);
        Assert.False(vm.CheckForUpdatesCommand.CanExecute(null));
        Assert.False(vm.CanInstallUpdate);

        var check = vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(check.IsCompleted);
        Assert.Equal(1, harness.ReleaseFeed.Calls);

        installer.Release.Set();
        await install;
        Assert.True(vm.CheckForUpdatesCommand.CanExecute(null));
    }

    private sealed class FakeExplicitUpdateInstaller : IExplicitUpdateInstaller
    {
        public int Calls { get; private set; }

        public Task<ExplicitUpdateResult> DownloadAndInstallAsync(
            string releaseUrl,
            string expectedVersion,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ExplicitUpdateResult(
                ExplicitUpdateOutcome.Installed,
                "安装成功",
                expectedVersion));
        }
    }

    private sealed class BlockingExplicitUpdateInstaller : IExplicitUpdateInstaller, IDisposable
    {
        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);

        public async Task<ExplicitUpdateResult> DownloadAndInstallAsync(
            string releaseUrl,
            string expectedVersion,
            CancellationToken cancellationToken)
        {
            Entered.Set();
            await Task.Run(() => Release.Wait(cancellationToken), cancellationToken);
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.Installed, "安装成功", expectedVersion);
        }

        public void Dispose()
        {
            Entered.Dispose();
            Release.Dispose();
        }
    }
}
