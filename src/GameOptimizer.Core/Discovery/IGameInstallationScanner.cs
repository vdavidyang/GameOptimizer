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
/// 扫描进度事件（SCAN-02）：一个来源聚合完成时的快照。<see cref="CandidatesFromSource"/> 是
/// 该来源刚产出的候选数，<see cref="TotalCandidates"/> 是到此为止的累计数；事件顺序即来源
/// 聚合顺序（固定优先级）。来源级失败也上报（候选数为 0、失败计入 <see cref="GameScanResult.SourceErrors"/>），
/// 进度不会因某个来源失败而缺一段。取消不走进度：取消经 <see cref="OperationCanceledException"/> 中止
/// （未取消前已上报的事件仍有效，调用方据此"先展示已发现项"）。
/// </summary>
public sealed record GameScanProgress(string Source, int CandidatesFromSource, int TotalCandidates);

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
    /// <param name="cancellationToken">SCAN-02：来源之间与目录遍历中响应取消，取消抛
    /// <see cref="OperationCanceledException"/>（公共结果模型不带"已取消"旗标，未取消前已上报的
    /// <see cref="GameScanProgress"/> 仍有效）；默认 <see cref="CancellationToken.None"/> 保持既有调用面。</param>
    /// <param name="progress">SCAN-02：可选进度接收器（每完成一个来源上报一次，顺序 = 来源聚合顺序）；
    /// null 时零上报、行为与无进度完全一致。</param>
    GameScanResult Scan(CancellationToken cancellationToken = default, IProgress<GameScanProgress>? progress = null);
}
