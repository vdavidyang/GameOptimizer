using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 游戏自动发现用例（FEAT-16）：准入过滤（SEC-05 复用）、按进程名去重（大小写不敏感、保留首现）、
/// 已在当前列表的折算、配置不可用时的整体拒绝（CFG-01——不把内置回退列表当作"现有列表"比对）。
/// 扫描源为内存假件；真实注册表 / 目录枚举的解析行为由 Windows.Tests 锁定。
/// </summary>
public sealed class GameDiscoveryServiceTests
{
    private static GameInstallCandidate Candidate(string name, string process, string source = "Steam") =>
        new(name, process, source, $@"C:\Games\{name}");

    private static (GameDiscoveryService Service, FakeScanner Scanner) CreateService(
        OptimizerSettings? settings = null, SettingsLoadOutcome outcome = SettingsLoadOutcome.Ok)
    {
        var scanner = new FakeScanner();
        var store = new FakeStore(settings ?? new OptimizerSettings(), outcome);
        return (new GameDiscoveryService(scanner, store), scanner);
    }

    [Fact]
    public void Discover_EmptyScan_ReturnsSuccessWithNothingToAdd()
    {
        var (service, _) = CreateService();

        var result = service.Discover();

        Assert.True(result.Succeeded);
        Assert.Empty(result.Addable);
        Assert.Empty(result.AlreadyListed);
        Assert.Empty(result.Rejected);
    }

    [Fact]
    public void Discover_SourceErrorsFromScanner_AreCarriedThroughAsSourceWarnings()
    {
        // SCAN-01：来源级失败不吞掉 —— 随折算结果透传，调用方把"来源失败"与"未发现"分开呈现。
        var scanner = new FakeScanner { SourceErrors = ["Steam 库来源扫描失败：注入的来源级失败"] };
        var service = new GameDiscoveryService(scanner, new FakeStore(new OptimizerSettings(), SettingsLoadOutcome.Ok));

        var result = service.Discover();

        Assert.True(result.Succeeded);
        Assert.Equal(["Steam 库来源扫描失败：注入的来源级失败"], result.SourceWarnings);
    }

    [Fact]
    public void Discover_CandidatesPassThroughWithSourceAndLocation()
    {
        var steam = Candidate("Counter-Strike 2", "cs2.exe", "Steam");
        var epic = Candidate("Fortnite", "FortniteClient-Win64-Shipping.exe", "Epic");
        var scanner = new FakeScanner { Found = [steam, epic] };
        var service = new GameDiscoveryService(scanner, new FakeStore(new OptimizerSettings(), SettingsLoadOutcome.Ok));

        var result = service.Discover();

        Assert.Equal([steam, epic], result.Addable);
    }

    [Fact]
    public void Discover_RejectsProtectedAndInvalidProcesses()
    {
        var scanner = new FakeScanner
        {
            Found =
            [
                Candidate("系统服务", "svchost.exe"),
                Candidate("路径形态", @"C:\Games\evil.exe"),
                Candidate("空进程名", ""),
                Candidate("正常游戏", "cs2.exe"),
            ],
        };
        var service = new GameDiscoveryService(scanner, new FakeStore(new OptimizerSettings(), SettingsLoadOutcome.Ok));

        var result = service.Discover();

        Assert.True(result.Succeeded);
        Assert.Single(result.Addable);
        Assert.Equal("cs2.exe", result.Addable[0].Process);
        // 拒绝值按出现顺序去重，保留原始文本供提示回显。
        Assert.Equal(["svchost.exe", @"C:\Games\evil.exe", ""], result.Rejected);
    }

    [Fact]
    public void Discover_SameProcessFromDifferentSources_KeepsFirstOccurrenceCaseInsensitive()
    {
        var scanner = new FakeScanner
        {
            Found =
            [
                Candidate("Steam 名", "cs2.exe", "Steam"),
                Candidate("卸载注册表名", "CS2.EXE", "卸载注册表"),
                Candidate("WeGame 名", "Cs2.exe", "WeGame"),
            ],
        };
        var service = new GameDiscoveryService(scanner, new FakeStore(new OptimizerSettings(), SettingsLoadOutcome.Ok));

        var result = service.Discover();

        Assert.Single(result.Addable);
        Assert.Equal("Steam", result.Addable[0].Source);
        Assert.Equal("cs2.exe", result.Addable[0].Process);
    }

    [Fact]
    public void Discover_ProcessesAlreadyConfigured_AreReportedAsAlreadyListed()
    {
        var settings = new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = [new AntiCheatDefinition { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
        };
        var scanner = new FakeScanner
        {
            Found =
            [
                Candidate("大写形态", "GAME1.EXE"),
                Candidate("反作弊进程", "Sguard.exe", "WeGame"),
                Candidate("新游戏", "cs2.exe"),
            ],
        };
        var service = new GameDiscoveryService(scanner, new FakeStore(settings, SettingsLoadOutcome.Ok));

        var result = service.Discover();

        Assert.True(result.Succeeded);
        Assert.Single(result.Addable);
        Assert.Equal("cs2.exe", result.Addable[0].Process);
        Assert.Equal(["GAME1.EXE", "Sguard.exe"], result.AlreadyListed.Select(candidate => candidate.Process));
    }

    /// <summary>SET-07：配置里的裸进程名与扫描到的 .exe 名指向同一映像，不能重复列入候选。</summary>
    [Fact]
    public void Discover_ConfiguredWithoutExeSuffix_MatchesScannedExeName()
    {
        var settings = new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "游戏一", Process = "game1", Cpu = CpuPriority.High, Io = IoPriority.High }],
        };
        var scanner = new FakeScanner { Found = [Candidate("扫描到", "game1.exe")] };
        var service = new GameDiscoveryService(scanner, new FakeStore(settings, SettingsLoadOutcome.Ok));

        var result = service.Discover();

        Assert.Empty(result.Addable);
        Assert.Equal("game1.exe", Assert.Single(result.AlreadyListed).Process);
    }

    [Fact]
    public void Discover_SameImageWithAndWithoutExeSuffix_KeepsFirstOccurrence()
    {
        var scanner = new FakeScanner
        {
            Found =
            [
                Candidate("裸名来源", "cs2", "Steam"),
                Candidate("Exe 来源", "cs2.exe", "卸载注册表"),
            ],
        };
        var service = new GameDiscoveryService(scanner, new FakeStore(new OptimizerSettings(), SettingsLoadOutcome.Ok));

        var result = service.Discover();

        Assert.Single(result.Addable);
        Assert.Equal("cs2", result.Addable[0].Process);
        Assert.Equal("Steam", result.Addable[0].Source);
    }

    /// <summary>CFG-01：配置损坏 / 暂不可读时不把内置回退列表当作"现有列表"比对，整次折算按失败返回。</summary>
    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt)]
    [InlineData(SettingsLoadOutcome.Transient)]
    public void Discover_ConfigNotApplicable_FailsWithoutScanning(SettingsLoadOutcome outcome)
    {
        var (service, scanner) = CreateService(new OptimizerSettings(), outcome);

        var result = service.Discover();

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Addable);
        Assert.Empty(result.AlreadyListed);
        Assert.Empty(result.Rejected);
        Assert.Equal(0, scanner.Calls);
    }

    /// <summary>CFG-01：Missing（首次运行）时内置默认列表是合法基线，扫描照常折算。</summary>
    [Fact]
    public void Discover_MissingConfig_IsApplicable()
    {
        var (service, _) = CreateService(outcome: SettingsLoadOutcome.Missing);

        var result = service.Discover();

        Assert.True(result.Succeeded);
    }

    /// <summary>扫描保持出现顺序（源顺序即优先级），不做重排。</summary>
    [Fact]
    public void Discover_PreservesScanOrder()
    {
        var scanner = new FakeScanner
        {
            Found =
            [
                Candidate("Epic 游戏", "a.exe", "Epic"),
                Candidate("Steam 游戏", "b.exe", "Steam"),
                Candidate("WeGame 游戏", "c.exe", "WeGame"),
                Candidate("Riot 游戏", "d.exe", "Riot"),
                Candidate("卸载注册表游戏", "e.exe", "卸载注册表"),
            ],
        };
        var service = new GameDiscoveryService(scanner, new FakeStore(new OptimizerSettings(), SettingsLoadOutcome.Ok));

        var result = service.Discover();

        Assert.Equal(["a.exe", "b.exe", "c.exe", "d.exe", "e.exe"], result.Addable.Select(candidate => candidate.Process));
        Assert.Equal(["Epic", "Steam", "WeGame", "Riot", "卸载注册表"], result.Addable.Select(candidate => candidate.Source));
    }

    /// <summary>内存扫描假件：只返回注入的候选并计数。</summary>
    private sealed class FakeScanner : IGameInstallationScanner
    {
        public List<GameInstallCandidate> Found { get; init; } = [];

        public int Calls { get; private set; }

        public List<string> SourceErrors { get; init; } = [];

        // SCAN-02：接口带取消与进度参数（假件零取消、零进度，语义与无参调用一致）。
        public GameScanResult Scan(CancellationToken cancellationToken = default, IProgress<GameScanProgress>? progress = null)
        {
            Calls++;
            return new GameScanResult(Found, SourceErrors);
        }
    }

    /// <summary>内存存储：结果可注入（Outcome 驱动 CFG-01 各分支）。</summary>
    private sealed class FakeStore(OptimizerSettings settings, SettingsLoadOutcome outcome) : IGameSettingsStore
    {
        public SettingsLoadResult Load() => new()
        {
            Settings = settings,
            Outcome = outcome,
            Source = outcome == SettingsLoadOutcome.Ok ? SettingsSource.File : SettingsSource.Defaults,
            FallbackReason = outcome == SettingsLoadOutcome.Ok ? null : "注入的不可用原因",
        };

        public SettingsSaveResult Save(OptimizerSettings _) => throw new InvalidOperationException("扫描用例不应写入配置");

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => Save(settings);
    }
}
