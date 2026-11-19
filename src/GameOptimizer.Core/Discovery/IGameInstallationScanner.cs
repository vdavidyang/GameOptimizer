namespace GameOptimizer.Core.Discovery;

/// <summary>
/// 本机已安装游戏的只读候选（FEAT-16）：一个可执行文件对应一条候选。
/// <see cref="Name"/> 是给用户看的名称（注册表 DisplayName / 启动器清单名 / 目录名），
/// <see cref="Process"/> 是候选进程名（IFEO 键名形态，含 <c>.exe</c>）。
/// </summary>
public sealed record GameInstallCandidate(
    string Name,
    string Process,
    string Source,
    string? InstallLocation);

/// <summary>
/// 一次只读扫描的完整结果（SCAN-01）：候选按来源优先级顺序排列；
/// <see cref="SourceErrors"/> 收集"整条来源失败"的结构化说明 —— 单条清单 / 单个候选损坏只跳过该条
/// （不出现在候选里也不产生错误），来源级失败（如注册表视图不可读）不吞掉：调用方据此把
/// "来源失败"与"本机没有游戏"分开呈现，不把扫描失败伪装成未发现。
/// </summary>
public sealed record GameScanResult(
    IReadOnlyList<GameInstallCandidate> Candidates,
    IReadOnlyList<string> SourceErrors)
{
    public static readonly GameScanResult Empty = new([], []);
}

/// <summary>
/// 本机游戏安装扫描（实现位于 GameOptimizer.Windows：注册表与启动器目录枚举属于系统适配）。
/// 只读：不写注册表、不写文件、不触碰运行中的进程。
/// </summary>
public interface IGameInstallationScanner
{
    /// <summary>
    /// 只读扫描卸载注册表与常见启动器目录（Steam / WeGame / Riot / Epic / Battle.net / GOG），返回发现的候选。
    /// 单个数据源失败不抛异常（结构化计入 <see cref="GameScanResult.SourceErrors"/> 后继续下一个源）；
    /// 单份清单 / 单个候选损坏只跳过该条。候选为空且无来源错误表示"未发现"；
    /// 候选为空但携带来源错误时调用方按"扫描部分失败"如实呈现。
    /// </summary>
    GameScanResult Scan();
}
