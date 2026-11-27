using GameOptimizer.Core.Discovery;

namespace GameOptimizer.Windows.Discovery;

/// <summary>
/// 本机游戏安装只读扫描（FEAT-16、FEAT-23）——SCAN-02 起为按来源拆分的 partial 类：
/// 本文件只承载来源聚合协调器，七个数据源与其共享原语分布在同名的五个分域文件
/// （<c>.Epic</c> / <c>.Steam</c> / <c>.LauncherDirectories</c> / <c>.UninstallRegistry</c> /
/// <c>.GameDirectories</c>）。数据源按固定优先级求值：Epic 清单（<c>LaunchExecutable</c> 精确给出
/// 进程名）→ Steam 库（<c>appmanifest_*.acf</c> 的 <c>name</c> / <c>installdir</c> + 游戏目录内
/// 可执行文件）→ WeGame / Riot 目录约定 → 卸载注册表 → Battle.net / GOG 厂商标记卸载项（FEAT-23）。
/// 卸载注册表无法判定"是否游戏"，只收进程名命中内置预设库（<see cref="GamePresetCatalog"/>）的
/// 条目——宁缺勿滥；Battle.net / GOG 卸载项靠厂商名（Publisher）确认"是游戏"，因此不再过预设库名单门；
/// Battle.net Agent 的产品数据库是 SQLite（解析需新运行时依赖，MAINT-01 红线），数据源定案走
/// 卸载注册表厂商标记（FEAT-23 档案）。目录扫描不跟随重解析点（与 CROSS-01 同口径）；
/// 来源级失败被隔离为结构化来源错误并继续其余来源，单份清单 / 单个候选的损坏或非法路径字段只跳过该条
/// （SCAN-01），不把扫描失败伪装成"未发现"。
/// SCAN-02：来源之间与目录遍历中响应取消（<see cref="OperationCanceledException"/> 上抛，
/// 公共结果模型不带取消旗标），每完成一个来源经 <see cref="IProgress{T}"/> 上报一次进度；
/// 无进度 / 无取消（默认参数）时行为与拆分前逐字一致。
/// </summary>
/// <remarks>
/// 解析与筛选逻辑提取为 <c>internal</c> 纯函数 / 临时目录可测函数（沿 LoLPathProber 的 TEST-01 先例），
/// 由 WindowsGameInstallationScannerTests 在不访问真实注册表 / 安装状态的前提下锁定行为；
/// 分域拆分不改变任何既有成员名（SCAN-02 既有测试矩阵锁定等价性；接口 / 聚合器的取消与进度
/// 参数均为默认参数，SCAN-01 边界用例只把来源委托从无参改为接收令牌，其余零修改）。
/// </remarks>
public sealed partial class WindowsGameInstallationScanner : IGameInstallationScanner
{
    /// <summary>游戏根目录内的最大递归深度（游戏根为第 0 层，即最多深入 4 级子目录）：
    /// 覆盖 <c>Game\</c>（LoL）、<c>Binaries\Win64\</c>（UE）与 <c>live\ShooterGame\Binaries\Win64\</c>
    /// （VALORANT）三类常见布局，同时限制扫描规模。</summary>
    internal const int MaxScanDepth = 4;

    /// <summary>单个游戏根目录最多产出多少个候选（按文件大小降序保留，主进程几乎总是最大的可执行文件）。</summary>
    internal const int MaxCandidatesPerGameRoot = 8;

    /// <summary>
    /// 七个来源按固定优先级聚合（SCAN-01 / SCAN-02）：来源之间响应取消；逐来源枚举时
    /// 来源抛异常记录来源级错误并继续其余来源（取消除外 —— <see cref="OperationCanceledException"/>
    /// 原样上抛，已上报的进度仍有效）；每完成一个来源上报一次进度（顺序 = 本表顺序）。
    /// 无取消 / 无进度时与既有 <c>Scan()</c> 行为逐字一致。
    /// </summary>
    public GameScanResult Scan(CancellationToken cancellationToken = default, IProgress<GameScanProgress>? progress = null) =>
        AggregateSources(
            cancellationToken,
            progress,
            ("Epic 清单", ScanEpicManifests),
            ("Steam 库", ScanSteamLibraries),
            ("WeGame", ScanWeGameLibraries),
            ("Riot", ScanRiotGames),
            ("卸载注册表", ScanUninstallRegistry),
            ("Battle.net", ScanBattleNetGames),
            ("GOG", ScanGogGames));

    /// <summary>
    /// 来源聚合（internal：注入合成来源可直接测试取消与进度，不触碰真实注册表 / 安装状态）：
    /// 逐来源枚举，来源之间 <see cref="CancellationToken.ThrowIfCancellationRequested"/>；
    /// 来源抛异常时记录来源级错误并继续其余来源（迭代器的延迟执行在枚举时才抛出，由本方法捕获；
    /// <see cref="OperationCanceledException"/> 除外，原样上抛）；每完成一个来源上报一次进度，
    /// 来源级失败也上报（该来源候选数 0），进度不缺段。取消与进度为默认参数：
    /// 既有 <see cref="AggregateSources"/> 无参调用面（SCAN-01 边界用例）保持不变。
    /// </summary>
    internal static GameScanResult AggregateSources(
        CancellationToken cancellationToken = default,
        IProgress<GameScanProgress>? progress = null,
        params (string Name, Func<CancellationToken, IEnumerable<GameInstallCandidate>> Scan)[] sources)
    {
        var candidates = new List<GameInstallCandidate>();
        var errors = new List<string>();
        foreach (var (name, scan) in sources)
        {
            // SCAN-02：来源之间响应取消 —— 一个来源完成后立刻检查，不再开始下一个来源。
            cancellationToken.ThrowIfCancellationRequested();

            // SCAN-02：来源之间响应取消 —— 一个来源完成后立刻检查，不再开始下一个来源。


            var before = candidates.Count;
            try
            {
                candidates.AddRange(scan(cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // SCAN-01：来源失败不是"未发现"——结构化留痕，调用方把扫描失败与空结果分开呈现。
                errors.Add($"{name}来源扫描失败：{ex.Message}");
            }

            // SCAN-02：每完成一个来源上报一次；失败来源也上报（候选数 0），进度顺序 = 来源顺序。
            progress?.Report(new GameScanProgress(name, candidates.Count - before, candidates.Count));
        }

        return new GameScanResult(candidates, errors);
    }

    /// <summary>SCAN-01 边界用例的无参重载（默认取消令牌 + 无进度），委托到完整聚合。</summary>
    internal static GameScanResult AggregateSources(
        params (string Name, Func<CancellationToken, IEnumerable<GameInstallCandidate>> Scan)[] sources) =>
        AggregateSources(CancellationToken.None, null, sources);
}
