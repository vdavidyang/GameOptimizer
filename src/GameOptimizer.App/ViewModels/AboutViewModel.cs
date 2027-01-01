using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Updates;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 关于页 ViewModel（P5 + FEAT-10）：版本、许可证、项目链接与只读"检查更新"。
/// 检查更新只查询 GitHub Releases 的最新标签并展示版本号与发布页入口；
/// 不自动下载、不自动安装、失败静默降级为"无法检查"，不阻塞启动也不参与关闭门控。
/// </summary>
public partial class AboutViewModel : ObservableObject
{
    private static string NotCheckedStatus => LocalizedText.Get("About.NotChecked");

    private readonly UpdateCheckService _updates;
    private readonly IUpdateCheckPreferences _preferences;
    private readonly IExternalLinkLauncher _externalLinks;
    private readonly ILogger<AboutViewModel> _logger;
    private readonly ExplicitUpdateService? _explicitUpdates;
    private readonly BackfillGuard _preferenceWriteGuard = new();
    private bool _startupCheckAttempted;
    private CancellationTokenSource? _checkCancellation;
    private readonly UiBusyTracker? _busyTracker;
    private CancellationTokenSource? _installCancellation;

    public AboutViewModel(
        UpdateCheckService updates,
        IUpdateCheckPreferences preferences,
        IExternalLinkLauncher externalLinks,
        ILogger<AboutViewModel> logger,
        ExplicitUpdateService? explicitUpdates = null,
        UiBusyTracker? busyTracker = null)
    {
        _updates = updates;
        _preferences = preferences;
        _externalLinks = externalLinks;
        _logger = logger;
        _explicitUpdates = explicitUpdates;
        _busyTracker = busyTracker;

        // 偏好读取失败由适配器按默认关处理；构造期赋值不触发写回。
        _preferenceWriteGuard.Run(() => CheckOnStartup = preferences.GetCheckOnStartup());
    }

    public string ProjectUrl { get; } = "https://github.com/vdavidyang/GameOptimizer";

    public string ProductName => LocalizedText.Get("About.ProductName");

    public string Author => LocalizedText.Get("About.Author");

    public string License => LocalizedText.Get("About.License");

    /// <summary>当前程序版本（三段式，用于与发布标签比较与呈现）。</summary>
    public string CurrentVersion
    {
        get
        {
            // MAINT-16：版本格式规则收敛到 ProductVersion 单源（编译产物恒有版本，
            // 旧实现"null → 未知"分支不可达，统一为共享回退链）。
            return Core.ProductVersion.ResolveFor(typeof(AboutViewModel).Assembly);
        }
    }

    public string Version => LocalizedText.Get("About.Version", CurrentVersion);

    public string Description => LocalizedText.Get("About.Description");

    public string Disclaimer => LocalizedText.Get("About.Disclaimer");

    public string PageTitle => LocalizedText.Get("About.PageTitle");

    public string ProjectLinkText => LocalizedText.Get("About.ProjectLink");

    public string UpdateSectionTitle => LocalizedText.Get("About.UpdateSectionTitle");

    public string UpdateDescription => LocalizedText.Get("About.UpdateDescription");

    public string CheckButtonText => LocalizedText.Get("About.CheckButton");

    public string CancelButtonText => LocalizedText.Get("About.CancelButton");

    public string ReleaseButtonText => LocalizedText.Get("About.ReleaseButton");

    public string InstallButtonText => LocalizedText.Get("About.InstallButton");

    public string ProgressName => LocalizedText.Get("About.ProgressName");

    public string StartupToggleText => LocalizedText.Get("About.StartupToggle");

    public string ResultName => LocalizedText.Get("About.ResultName");

    public string ProductSectionTitle => LocalizedText.Get("About.ProductSectionTitle");

    public string DisclaimerTitle => LocalizedText.Get("About.DisclaimerTitle");

    /// <summary>最近一次更新检查的呈现文本；从未检查时为说明性空态。</summary>
    [ObservableProperty]
    public partial string UpdateStatusText { get; set; } = NotCheckedStatus;

    /// <summary>检查在途（检查与取消按钮按此切换；不登记 UiBusyTracker —— 网络检查不阻塞关窗）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(CanCancelCheck))]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCheckCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial bool IsCheckingUpdates { get; set; }

    /// <summary>发布页地址（仅当发布源给出可信地址时存在）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReleasePage))]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyCanExecuteChangedFor(nameof(OpenReleasePageCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial string? ReleasePageUrl { get; set; }

    public bool HasReleasePage => !string.IsNullOrEmpty(ReleasePageUrl);

    public bool CanInstallUpdate => _explicitUpdates is not null
        && IsUpdateAvailable
        && HasReleasePage
        && !IsCheckingUpdates
        && !IsInstallingUpdate
        && !string.IsNullOrEmpty(LatestVersion);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    public partial bool IsInstallingUpdate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial string? LatestVersion { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial bool IsUpdateAvailable { get; set; }

    /// <summary>启动时自动检查更新（默认关；偏好写入本工具机器级设置，不参与系统调度写入）。</summary>
    [ObservableProperty]
    public partial bool CheckOnStartup { get; set; }

    /// <summary>偏好保存失败的提示（空 = 无异常）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreferenceMessage))]
    public partial string PreferenceMessageText { get; set; } = string.Empty;

    public bool HasPreferenceMessage => PreferenceMessageText.Length > 0;

    public bool CanCheckForUpdates => !IsCheckingUpdates && !IsInstallingUpdate;

    public bool CanCancelCheck => IsCheckingUpdates;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private Task CheckForUpdatesAsync() => RunCheckAsync();

    /// <summary>取消在途检查：只结束本次查询，不写任何系统状态。</summary>
    [RelayCommand(CanExecute = nameof(CanCancelCheck))]
    private void CancelCheck() => _checkCancellation?.Cancel();

    /// <summary>
    /// 启动时一次检查（默认关）：偏好开启时才发起，每次进程生命周期最多尝试一次。
    /// 由组合根在窗口激活后调用；异步执行且失败静默降级 —— 绝不阻塞启动，也不登记 UiBusyTracker。
    /// </summary>
    public async Task RunStartupCheckIfEnabledAsync()
    {
        if (_startupCheckAttempted)
        {
            return;
        }

        _startupCheckAttempted = true;
        if (!CheckOnStartup)
        {
            return;
        }

        _logger.LogInformation("启动时自动检查更新（偏好已开启）");
        await RunCheckAsync();
    }

    [RelayCommand(CanExecute = nameof(HasReleasePage))]
    private void OpenReleasePage()
    {
        if (string.IsNullOrEmpty(ReleasePageUrl))
        {
            return;
        }

        try
        {
            _externalLinks.Launch(ReleasePageUrl);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开发布页失败");
        }
    }

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdateAsync()
    {
        if (!CanInstallUpdate || _explicitUpdates is null || ReleasePageUrl is not { } releasePageUrl
            || LatestVersion is not { } latestVersion)
        {
            return;
        }

        // 下载 / 安装期间登记 UiBusyTracker 延迟关窗与容器释放，同时支持关窗时取消下载阶段。
        using var busyScope = _busyTracker?.Begin();
        using var cancellation = new CancellationTokenSource();
        _installCancellation = cancellation;
        IsInstallingUpdate = true;
        try
        {
            var result = await _explicitUpdates.InstallAsync(
                releasePageUrl,
                latestVersion,
                confirmed: true,
                cancellation.Token);
            if (result.Succeeded)
            {
                IsUpdateAvailable = false;
            }

            UpdateStatusText = result.Succeeded
                ? LocalizedText.Get("About.InstallStarted", result.InstalledVersion ?? LatestVersion)
                : LocalizedText.Get($"About.InstallResult.{result.OutcomeCode}");
            _logger.LogInformation("显式更新结束 [{Outcome}]：{Message}", result.Outcome, result.Message);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            UpdateStatusText = LocalizedText.Get("About.InstallResult.canceled");
            _logger.LogInformation("显式更新已随取消请求结束");
        }
        catch (Exception ex)
        {
            UpdateStatusText = LocalizedText.Get("About.InstallUnexpectedFailure");
            _logger.LogError(ex, "显式更新未预期失败");
        }
        finally
        {
            _installCancellation = null;
            IsInstallingUpdate = false;
        }
    }

    /// <summary>窗口关闭时请求取消在途下载 / 安装；未在途时零操作。</summary>
    public void CancelInstallOnWindowClosing() => _installCancellation?.Cancel();

    [RelayCommand]
    private void OpenProjectSite()
    {
        try
        {
            _externalLinks.Launch(ProjectUrl);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开项目主页失败");
        }
    }

    private async Task<UpdateCheckResult?> RunCheckAsync()
    {
        if (IsCheckingUpdates || IsInstallingUpdate)
        {
            return null;
        }

        using var cancellation = new CancellationTokenSource();
        _checkCancellation = cancellation;
        IsCheckingUpdates = true;
        UpdateStatusText = LocalizedText.Get("About.Checking");
        try
        {
            var current = CurrentVersion;
            var result = await _updates.CheckAsync(current, cancellation.Token);
            ApplyResult(result);
            _logger.LogInformation(
                "更新检查完成：{Outcome}（当前 {CurrentVersion}，最新 {LatestVersion}）",
                result.Outcome,
                result.CurrentVersion,
                result.LatestVersion ?? "—");
            return result;
        }
        catch (Exception ex)
        {
            // UpdateCheckService 已折算端口失败；这里兜底，保证关于页不因检查更新而崩溃。
            _logger.LogError(ex, "更新检查失败");
            ReleasePageUrl = null;
            LatestVersion = null;
            IsUpdateAvailable = false;
            UpdateStatusText = LocalizedText.Get("About.NetworkFailure");
            return null;
        }
        finally
        {
            _checkCancellation = null;
            IsCheckingUpdates = false;
        }
    }

    private void ApplyResult(UpdateCheckResult result)
    {
        ReleasePageUrl = result.ReleaseUrl;
        IsUpdateAvailable = result.Outcome == UpdateCheckOutcome.NewVersionAvailable;
        UpdateStatusText = result.Outcome switch
        {
            UpdateCheckOutcome.NewVersionAvailable => LocalizedText.Get(
                "About.NewVersion", result.LatestVersion, result.CurrentVersion),
            UpdateCheckOutcome.UpToDate => LocalizedText.Get("About.UpToDate", result.LatestVersion),
            UpdateCheckOutcome.Timeout => LocalizedText.Get("About.Timeout"),
            UpdateCheckOutcome.NetworkFailure => LocalizedText.Get("About.NetworkFailure"),
            UpdateCheckOutcome.InvalidResponse => LocalizedText.Get("About.InvalidResponse"),
            UpdateCheckOutcome.Canceled => LocalizedText.Get("About.Canceled"),
            _ => NotCheckedStatus,
        };
        LatestVersion = result.LatestVersion;
        InstallUpdateCommand.NotifyCanExecuteChanged();
    }

    /// <summary>偏好变更即持久化；写入失败回退开关并给出说明（偏好属于机器级设置，写入需要管理员权限）。</summary>
    partial void OnCheckOnStartupChanged(bool value)
    {
        if (_preferenceWriteGuard.IsBackfilling)
        {
            return;
        }

        // UI-05：HKLM 写入经 Task.Run 执行（红线：系统写入不在 UI 线程同步执行）。INPC partial
        // 回调不能 await —— 采用计划定案的私有异步方法形态：写入在线程池执行，await 续体回到
        // 调用上下文（开关由 UI 线程触发 → 失败回退复位仍在 UI 线程），回退与写入保持同一执行流。
        _ = SaveStartupPreferenceAsync(value);
    }

    /// <summary>启动检查偏好的即选即存（fire-and-forget）：失败回退开关（抑制回写）与提示保持同一执行流。</summary>
    private async Task SaveStartupPreferenceAsync(bool value)
    {
        if (await PreferenceSave.TrySaveAsync(_logger, "保存启动时自动检查更新偏好失败",
                () => _preferences.SaveCheckOnStartup(value)) is { } error)
        {
            _preferenceWriteGuard.Run(() => CheckOnStartup = !value);
            PreferenceMessageText = LocalizedText.Get("About.PreferenceSaveFailed");
            return;
        }

        PreferenceMessageText = string.Empty;
        _logger.LogInformation("启动时自动检查更新偏好已保存：{Enabled}", value);
    }
}
