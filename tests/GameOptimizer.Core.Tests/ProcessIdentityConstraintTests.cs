using GameOptimizer.Core.Events;
using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 可选进程身份约束（FEAT-18）的确定性矩阵：约束校验 / 目录边界匹配（ProcessIdentityPolicy）、
/// 运行时两用例的 fail-closed 行为（不匹配 / 不可读 / 无端口一律跳过，绝不按名优化；无约束逐字节
/// 保持旧行为）、单目标失败不阻断其余目标。映像路径查询用假件注入；真实适配器由 Windows.Tests
/// 针对真实进程验证。
/// </summary>
public sealed class ProcessIdentityConstraintTests
{
    // ---- ProcessIdentityPolicy：约束校验矩阵 ----

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData(@"C:\Games\MyGame", true)]
    [InlineData(@"C:\Games\MyGame\", true)]
    [InlineData(@"C:\Games\MyGame/", true)]
    [InlineData(@"\\server\share\Game", true)]
    [InlineData(@"Games\MyGame", false)]
    [InlineData(@"..\Games", false)]
    [InlineData(@"C:\Games\My?Game", false)]
    [InlineData(@"C:\Games\My*Game", false)]
    [InlineData(@"C:\Games\<bad>", false)]
    public void IsValidInstallRoot_ClassifiesConstraintShapes(string? installRoot, bool expected) =>
        Assert.Equal(expected, ProcessIdentityPolicy.IsValidInstallRoot(installRoot));

    [Fact]
    public void DescribeRejection_AllowsNoConstraintAndRejectsInvalidShapes()
    {
        Assert.Null(ProcessIdentityPolicy.DescribeRejection(null));
        Assert.Null(ProcessIdentityPolicy.DescribeRejection(@"C:\Games\MyGame"));
        Assert.Null(ProcessIdentityPolicy.DescribeRejection(@"C:\Games\MyGame\"));

        var relative = ProcessIdentityPolicy.DescribeRejection(@"Games\MyGame");
        Assert.Contains("绝对路径", relative);

        var wildcard = ProcessIdentityPolicy.DescribeRejection(@"C:\Games\My*Game");
        Assert.Contains("不合法", wildcard);
    }

    // ---- ProcessIdentityPolicy：目录边界匹配矩阵 ----

    [Theory]
    [InlineData(null, @"D:\Anywhere\game.exe", true)] // 无约束恒匹配
    [InlineData("", @"D:\Anywhere\game.exe", true)]
    [InlineData(@"C:\Games\MyGame", @"C:\Games\MyGame\game.exe", true)]
    [InlineData(@"C:\Games\MyGame", @"C:\Games\MyGame\Binaries\Win64\game.exe", true)] // 子树命中
    [InlineData(@"c:\games\mygame", @"C:\GAMES\MyGame\game.exe", true)] // 大小写不敏感
    [InlineData(@"C:\Games\MyGame/", @"C:\Games\MyGame\game.exe", true)] // 尾分隔符归一
    [InlineData(@"C:/Games/MyGame", @"C:\Games\MyGame\game.exe", true)] // 正斜杠归一
    [InlineData(@"C:\Games\MyGame", @"C:\Games\MyGameEvil\game.exe", false)] // 目录边界越出
    [InlineData(@"C:\Games\MyGame", @"D:\Games\MyGame\game.exe", false)] // 盘符不同
    [InlineData(@"C:\Games\MyGame", null, false)] // 映像路径不可知
    [InlineData(@"C:\Games\MyGame", "", false)]
    [InlineData(@"C:\Games\My?Game", @"C:\Games\My?Game\game.exe", false)] // SEC-07：非法约束不命中
    [InlineData(@"C:\Games\My*Game", @"C:\Games\MyGame\game.exe", false)]
    [InlineData(@"C:\Games\<bad>", @"C:\Games\<bad>\game.exe", false)]
    [InlineData(@"C:\Games\My""Game", @"C:\Games\My""Game\game.exe", false)]
    [InlineData(@"Games\MyGame", @"Games\MyGame\game.exe", false)] // 相对路径约束不命中
    [InlineData(@"C:Games\MyGame", @"C:Games\MyGame\game.exe", false)] // 盘符相对形态不命中
    public void MatchesInstallRoot_EnforcesDirectoryBoundary(string? installRoot, string? imageFullPath, bool expected) =>
        Assert.Equal(expected, ProcessIdentityPolicy.MatchesInstallRoot(installRoot, imageFullPath));

    /// <summary>SEC-07：超长约束（保存入口拒绝的形态）在运行时同样不命中。</summary>
    [Fact]
    public void MatchesInstallRoot_OverlongConstraint_DoesNotMatch()
    {
        var overlong = @"C:\" + new string('a', ProcessIdentityPolicy.MaxInstallRootLength);

        Assert.False(ProcessIdentityPolicy.MatchesInstallRoot(overlong, overlong + @"\game.exe"));
    }

    // ---- 运行时优化（反作弊）：fail-closed 矩阵 ----

    private sealed class FakeVerifier(Func<int, (string? Path, string? Error)> responder) : IProcessIdentityVerifier
    {
        public List<int> Queries { get; } = [];

        public ProcessIdentityQueryResult GetImagePath(int processId)
        {
            Queries.Add(processId);
            var (path, error) = responder(processId);
            return error is not null ? ProcessIdentityQueryResult.Failed(error) : ProcessIdentityQueryResult.Ok(path!);
        }
    }

    private sealed class FakeController : IProcessController
    {
        private readonly Dictionary<string, List<RunningProcess>> _processes = [];
        private readonly Dictionary<int, long> _affinity = [];

        public List<string> Log { get; } = [];

        public void AddProcess(string name, int id, long affinity = 0b111111)
        {
            if (!_processes.TryGetValue(name, out var list))
            {
                _processes[name] = list = [];
            }

            list.Add(new RunningProcess(id, name));
            _affinity[id] = affinity;
        }

        public IReadOnlyList<RunningProcess> FindByName(string processName) =>
            _processes.TryGetValue(processName, out var list) ? list : [];

        public void SetPriority(int processId, ProcessPriorityClass priority) => Log.Add($"priority:{processId}");

        public long GetAffinityMask(int processId) => _affinity.GetValueOrDefault(processId);

        public void SetAffinityMask(int processId, long mask)
        {
            _affinity[processId] = mask;
            Log.Add($"affinity:{processId}");
        }
    }

    private sealed class FakeSystemInfo(int cpuCount) : ISystemInformation
    {
        public int GetLogicalProcessorCount() => cpuCount;
    }

    [Fact]
    public void OptimizeAntiCheat_WithoutConstraint_DoesNotQueryIdentityAndOptimizesByName()
    {
        // 无约束 = FEAT-18 之前的行为逐字节一致：零身份查询。
        var processes = new FakeController();
        processes.AddProcess("acA", 42);
        var verifier = new FakeVerifier(_ => ("C:\\Anywhere\\acA.exe", null));

        var result = new RuntimeOptimizationService(processes, new FakeSystemInfo(8), identityVerifier: verifier)
            .OptimizeAntiCheat([new() { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle }]);

        Assert.Empty(verifier.Queries);
        Assert.True(result.AnyProcessOptimized);
    }

    [Fact]
    public void OptimizeAntiCheat_ConstraintMatched_OptimizesThatProcess()
    {
        var processes = new FakeController();
        processes.AddProcess("acA", 42);
        var verifier = new FakeVerifier(_ => ("C:\\Games\\MyGame\\acA.exe", null));

        var result = new RuntimeOptimizationService(processes, new FakeSystemInfo(8), identityVerifier: verifier)
            .OptimizeAntiCheat([new() { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle, InstallRoot = @"C:\Games\MyGame" }]);

        Assert.Equal([42], verifier.Queries);
        Assert.True(result.AnyProcessOptimized);
        Assert.Contains("priority:42", processes.Log);
    }

    [Fact]
    public void OptimizeAntiCheat_ConstraintMismatched_SkipsWithReasonAndNeverTouchesProcess()
    {
        var processes = new FakeController();
        processes.AddProcess("acA", 42);
        var verifier = new FakeVerifier(_ => ("C:\\Other\\acA.exe", null));

        var result = new RuntimeOptimizationService(processes, new FakeSystemInfo(8), identityVerifier: verifier)
            .OptimizeAntiCheat([new() { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle, InstallRoot = @"C:\Games\MyGame" }]);

        Assert.False(result.AnyProcessOptimized);
        Assert.Empty(processes.Log);
        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
        Assert.Contains("身份约束不匹配", item.Message);
        Assert.Equal(OptimizationReason.IdentityRejected, Assert.Single(item.Actions).Explanation.Reason);
        Assert.DoesNotContain("C:\\Other", item.Message); // 跳过说明不回显路径（不给事件记录新增路径泄露面）
    }

    /// <summary>
    /// SEC-07：绕过保存校验的非法约束（快照 / 手工构造的内存条目）在运行时一律不命中 ——
    /// 即使映像路径字面上位于该"目录"内，也按不匹配跳过并留痕（fail-closed），
    /// 绝不因为约束不可用而退化为按进程名优化。
    /// </summary>
    [Theory]
    [InlineData(@"C:\Games\My?Game")]
    [InlineData(@"C:\Games\My*Game")]
    [InlineData(@"C:\Games\<bad>")]
    [InlineData(@"C:\Games\My""Game")]
    [InlineData(@"Games\MyGame")]
    public void OptimizeAntiCheat_InvalidConstraint_SkipsConservatively(string installRoot)
    {
        var processes = new FakeController();
        processes.AddProcess("acA", 42);
        var verifier = new FakeVerifier(_ => (installRoot + @"\acA.exe", null));

        var result = new RuntimeOptimizationService(processes, new FakeSystemInfo(8), identityVerifier: verifier)
            .OptimizeAntiCheat([new() { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle, InstallRoot = installRoot }]);

        Assert.False(result.AnyProcessOptimized);
        Assert.Empty(processes.Log);
        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
        Assert.Contains("身份约束不匹配", item.Message);
        Assert.Equal(OptimizationReason.IdentityRejected, Assert.Single(item.Actions).Explanation.Reason);
    }

    [Fact]
    public void OptimizeAntiCheat_PathQueryFails_SkipsConservatively()
    {
        var processes = new FakeController();
        processes.AddProcess("acA", 42);
        var verifier = new FakeVerifier(_ => (null, "OpenProcess 失败"));

        var result = new RuntimeOptimizationService(processes, new FakeSystemInfo(8), identityVerifier: verifier)
            .OptimizeAntiCheat([new() { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle, InstallRoot = @"C:\Games\MyGame" }]);

        Assert.False(result.AnyProcessOptimized);
        Assert.Empty(processes.Log);
        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
        Assert.Contains("无法读取进程映像路径", item.Message);
        Assert.Equal(OptimizationReason.AccessFailed, Assert.Single(item.Actions).Explanation.Reason);
    }

    [Fact]
    public void OptimizeAntiCheat_ConstraintWithoutVerifier_SkipsInsteadOfNameOnlyOptimization()
    {
        // 有约束但环境未装配核验端口：保守跳过 —— 绝不静默退化为按进程名优化。
        var processes = new FakeController();
        processes.AddProcess("acA", 42);

        var result = new RuntimeOptimizationService(processes, new FakeSystemInfo(8), identityVerifier: null)
            .OptimizeAntiCheat([new() { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle, InstallRoot = @"C:\Games\MyGame" }]);

        Assert.False(result.AnyProcessOptimized);
        Assert.Empty(processes.Log);
        Assert.Equal(OperationStatus.Skipped, Assert.Single(result.Items).Status);
    }

    [Fact]
    public void OptimizeAntiCheat_MultipleTargets_FailedConstraintDoesNotBlockOthers()
    {
        var processes = new FakeController();
        processes.AddProcess("acA", 42);
        processes.AddProcess("acB", 43);
        var verifier = new FakeVerifier(processId => processId == 42 ? ("C:\\Other\\acA.exe", null) : ("C:\\Games\\MyGame\\acB.exe", null));

        var result = new RuntimeOptimizationService(processes, new FakeSystemInfo(8), identityVerifier: verifier)
            .OptimizeAntiCheat(
            [
                new() { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle, InstallRoot = @"C:\Games\MyGame" },
                new() { Name = "反作弊B", Process = "acB.exe", Priority = AntiCheatPriority.Idle, InstallRoot = @"C:\Games\MyGame" },
            ]);

        // A 不匹配跳过、B 命中照常优化：逐目标隔离。
        Assert.False(result.AnyProcessOptimized is false && result.Items.All(i => i.Status == OperationStatus.Skipped));
        Assert.Contains(result.Items, i => i.Target == "反作弊B" && i.Status == OperationStatus.Succeeded);
        Assert.Contains(result.Items, i => i.Target == "反作弊A" && i.Status == OperationStatus.Skipped);
        Assert.Contains("priority:43", processes.Log);
        Assert.DoesNotContain("priority:42", processes.Log);
    }

    // ---- 运行时优化（游戏相关性）：同一 fail-closed 口径 ----

    [Fact]
    public void OptimizeRunningGames_ConstraintMatched_ClearsBit0()
    {
        var processes = new FakeController();
        processes.AddProcess("game1", 7, affinity: 0b1111);
        var verifier = new FakeVerifier(_ => ("C:\\Games\\MyGame\\game1.exe", null));

        var result = new GameAffinityService(processes, identityVerifier: verifier)
            .OptimizeRunningGames([new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High, InstallRoot = @"C:\Games\MyGame" }]);

        Assert.True(result.AnyProcessOptimized);
        Assert.Equal(0b1110, processes.GetAffinityMask(7));
    }

    [Fact]
    public void OptimizeRunningGames_ConstraintMismatched_SkipsWithoutTouchingAffinity()
    {
        var processes = new FakeController();
        processes.AddProcess("game1", 7, affinity: 0b1111);
        var verifier = new FakeVerifier(_ => ("C:\\Elsewhere\\game1.exe", null));

        var result = new GameAffinityService(processes, identityVerifier: verifier)
            .OptimizeRunningGames([new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High, InstallRoot = @"C:\Games\MyGame" }]);

        Assert.False(result.AnyProcessOptimized);
        Assert.Equal(0b1111, processes.GetAffinityMask(7));
        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
    }

    [Fact]
    public void OptimizeRunningGames_WithoutConstraint_ZeroIdentityQueries()
    {
        var processes = new FakeController();
        processes.AddProcess("game1", 7, affinity: 0b1111);
        var verifier = new FakeVerifier(_ => ("C:\\Anywhere\\game1.exe", null));

        var result = new GameAffinityService(processes, identityVerifier: verifier)
            .OptimizeRunningGames([new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }]);

        Assert.True(result.AnyProcessOptimized);
        Assert.Empty(verifier.Queries);
        Assert.Equal(0b1110, processes.GetAffinityMask(7));
    }
}
