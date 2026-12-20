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
    private const string NotCheckedStatus = "尚未检查更新。";

    private readonly UpdateCheckService _updates;
    private readonly IUpdateCheckPreferences _preferences;
    private readonly IExternalLinkLauncher _externalLinks;
    private readonly ILogger<AboutViewModel> _logger;
    private readonly ExplicitUpdateService? _explicitUpdates;
    private readonly BackfillGuard _preferenceWriteGuard = new();
    private bool _startupCheckAttempted;
    private CancellationTokenSource? _checkCancellation;

    public AboutViewModel(
        UpdateCheckService updates,
        IUpdateCheckPreferences preferences,
        IExternalLinkLauncher externalLinks,
        ILogger<AboutViewModel> logger,
        ExplicitUpdateService? explicitUpdates = null)
    {
        _updates = updates;
        _preferences = preferences;
        _externalLinks = externalLinks;
        _logger = logger;
        _explicitUpdates = explicitUpdates;

        // 偏好读取失败由适配器按默认关处理；构造期赋值不触发写回。
        _preferenceWriteGuard.Run(() => CheckOnStartup = preferences.GetCheckOnStartup());
    }

    public string ProjectUrl { get; } = "https://github.com/vdavidyang/GameOptimizer";

    public string ProductName => "鱼腥味的游戏优化工具箱";

    public string Author => "作者：鱼腥味 / vdavidyang";

    public string License => "许可证：MIT";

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

    public string Version => $"版本：{CurrentVersion}";

    public string Description =>
        "本工具仅调整系统调度规则，不修改任何游戏内存或文件；"
        + "自动优化由无界面的 GameOptimizer.Worker 在系统上下文中完成。";

    public string Disclaimer =>
        "本工具仅供学习和技术研究使用；优化效果取决于硬件配置与游戏环境，作者不对使用本工具导致的任何后果负责。"
        + "使用即表示您已了解并接受相关风险。";

    public string SupportNote =>
        "如果这个工具帮你减少了游戏卡顿，欢迎在 GitHub 主页右上角 Star 或 Sponsor 支持作者持续维护，感谢！";

    /// <summary>最近一次更新检查的呈现文本；从未检查时为说明性空态。</summary>
    [ObservableProperty]
    public partial string UpdateStatusText { get; set; } = NotCheckedStatus;

    /// <summary>检查在途（检查与取消按钮按此切换；不登记 UiBusyTracker —— 网络检查不阻塞关窗）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCheckCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial bool IsCheckingUpdates { get; set; }

    /// <summary>发布页地址（仅当发布源给出可信地址时存在）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReleasePage))]
    [NotifyCanExecuteChangedFor(nameof(OpenReleasePageCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial string? ReleasePageUrl { get; set; }

    public bool HasReleasePage => !string.IsNullOrEmpty(ReleasePageUrl);

    public bool CanInstallUpdate => _explicitUpdates is not null
        && HasReleasePage
        && !IsCheckingUpdates
        && !IsInstallingUpdate
        && !string.IsNullOrEmpty(LatestVersion);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial bool IsInstallingUpdate { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial string? LatestVersion { get; set; }

    /// <summary>启动时自动检查更新（默认关；偏好写入本工具机器级设置，不参与系统调度写入）。</summary>
    [ObservableProperty]
    public partial bool CheckOnStartup { get; set; }

    /// <summary>偏好保存失败的提示（空 = 无异常）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreferenceMessage))]
    public partial string PreferenceMessageText { get; set; } = string.Empty;

    public bool HasPreferenceMessage => PreferenceMessageText.Length > 0;

    public bool CanCheckForUpdates => !IsCheckingUpdates;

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
        if (_explicitUpdates is null || string.IsNullOrEmpty(ReleasePageUrl) || string.IsNullOrEmpty(LatestVersion))
        {
            return;
        }

        IsInstallingUpdate = true;
        try
        {
            var result = await _explicitUpdates.InstallAsync(
                ReleasePageUrl,
                LatestVersion,
                confirmed: true,
                CancellationToken.None);
            UpdateStatusText = result.Succeeded
                ? $"更新安装已启动：{result.InstalledVersion ?? LatestVersion}"
                : $"更新未安装：{result.Message}";
            _logger.LogInformation("显式更新结束 [{Outcome}]：{Message}", result.Outcome, result.Message);
        }
        catch (Exception ex)
        {
            UpdateStatusText = "更新未安装，当前版本保持不变。";
            _logger.LogError(ex, "显式更新未预期失败");
        }
        finally
        {
            IsInstallingUpdate = false;
        }
    }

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
        if (IsCheckingUpdates)
        {
            return null;
        }

        using var cancellation = new CancellationTokenSource();
        _checkCancellation = cancellation;
        IsCheckingUpdates = true;
        UpdateStatusText = "正在检查更新…";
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
            UpdateStatusText = "无法检查更新：发生未预期错误。不影响本次使用，可稍后重试。";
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
        UpdateStatusText = result.Outcome switch
        {
            UpdateCheckOutcome.NewVersionAvailable =>
                $"发现新版本：{result.LatestVersion}（当前 {result.CurrentVersion}）。"
                + "本工具不会自动下载或安装，请到 GitHub Releases 手动下载安装包；"
                + "下载后请用 SHA-256 校验（发布页附带 SHA256SUMS.txt，"
                + "可运行 Get-FileHash -Algorithm SHA256 <安装包> 与清单比对）。",
            UpdateCheckOutcome.UpToDate =>
                $"当前已是最新版本（{result.LatestVersion}），无需操作。",
            UpdateCheckOutcome.Timeout =>
                "无法检查更新：请求超时（网络较慢或代理设置异常）。不影响本次使用，可稍后重试。",
            UpdateCheckOutcome.NetworkFailure =>
                "无法检查更新：网络不可用或请求被拒绝。不影响本次使用，可稍后重试。",
            UpdateCheckOutcome.InvalidResponse =>
                "无法检查更新：发布侧没有可比较的版本标签（或接口返回异常）。请直接打开 GitHub Releases 页面查看。",
            UpdateCheckOutcome.Canceled =>
                "已取消更新检查。可稍后重新检查。",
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
            PreferenceMessageText = "启动检查设置保存失败（需要管理员权限）；已恢复为关闭。";
            return;
        }

        PreferenceMessageText = string.Empty;
        _logger.LogInformation("启动时自动检查更新偏好已保存：{Enabled}", value);
    }
}
