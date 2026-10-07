using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>关于页 ViewModel（P5）：版本、许可证与项目链接；文案沿用产品既有说明。</summary>
public partial class AboutViewModel : ObservableObject
{
    public string ProjectUrl { get; } = "https://github.com/vdavidyang/GameOptimizer";

    private readonly ILogger<AboutViewModel> _logger;

    public AboutViewModel(ILogger<AboutViewModel> logger) => _logger = logger;

    public string ProductName => "鱼腥味的游戏优化工具箱";

    public string Author => "作者：鱼腥味（vdavidyang）";

    public string License => "许可证：MIT";

    public string Version
    {
        get
        {
            var version = typeof(AboutViewModel).Assembly.GetName().Version;
            return $"版本：{(version is null ? "未知" : version.ToString(3))}";
        }
    }

    public string Description =>
        "本工具仅调整系统调度规则（注册表 IFEO / WMI 永久订阅 / 电源计划 / 进程优先级与亲和性），"
        + "不修改任何游戏内存或文件。WMI 回调由无界面的 GameOptimizer.Worker 在系统上下文中完成。";

    public string Disclaimer =>
        "本工具仅供学习和技术研究使用；优化效果取决于硬件配置与游戏环境，作者不对使用本工具导致的任何后果负责。"
        + "使用即表示您已了解并接受相关风险。";

    public string SupportNote =>
        "如果这个工具帮你减少了游戏卡顿，欢迎在 GitHub 主页右上角 Star 或 Sponsor 支持作者持续维护，感谢！";

    [RelayCommand]
    private void OpenProjectSite()
    {
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(ProjectUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开项目主页失败");
        }
    }
}
