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
/// 本机游戏安装扫描（实现位于 GameOptimizer.Windows：注册表与启动器目录枚举属于系统适配）。
/// 只读：不写注册表、不写文件、不触碰运行中的进程。
/// </summary>
public interface IGameInstallationScanner
{
    /// <summary>
    /// 只读扫描卸载注册表与常见启动器目录（Steam / WeGame / Riot / Epic），返回发现的候选。
    /// 单个数据源失败不抛异常（跳过并继续下一个源）；返回空列表表示"未发现"——
    /// 调用方按未发现如实呈现，不区分"没装启动器"与"装了但没扫到"。
    /// </summary>
    IReadOnlyList<GameInstallCandidate> Scan();
}
