using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// SEC-05 共享进程准入策略：关键系统进程与进程名形状的唯一判定实现。
/// 断言锁定"哪些进程绝不得写入配置 / 作为优化目标"，以及整份配置过滤与拒绝原因文案。
/// </summary>
public sealed class ProcessTargetPolicyTests
{
    [Theory]
    [InlineData("smss")]
    [InlineData("csrss.exe")]
    [InlineData("LSASS.EXE")]
    [InlineData("  winlogon.exe  ")]
    [InlineData("services")]
    [InlineData("lsaiso")]
    [InlineData("svchost.exe")]
    [InlineData("system")]
    [InlineData("idle")]
    [InlineData("registry")]
    [InlineData("memory compression")]
    public void IsProtectedProcess_KnownSystemProcesses_True(string process)
    {
        Assert.True(ProcessTargetPolicy.IsProtectedProcess(process));
        Assert.False(ProcessTargetPolicy.IsEligibleTarget(process));
    }

    [Theory]
    [InlineData("game.exe")]
    [InlineData("SGuard64")]
    [InlineData("svchostx.exe")]
    [InlineData("systemd.exe")]
    public void IsProtectedProcess_OrdinaryProcess_False(string process)
    {
        Assert.False(ProcessTargetPolicy.IsProtectedProcess(process));
        Assert.True(ProcessTargetPolicy.IsEligibleTarget(process));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\Windows\System32\game.exe")]
    [InlineData(@"sub\game.exe")]
    [InlineData("/usr/bin/game.exe")]
    [InlineData("game:1.exe")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(".exe")]
    public void IsValidProcessName_EmptyOrPathLike_False(string? process)
    {
        Assert.False(ProcessTargetPolicy.IsValidProcessName(process));
        Assert.False(ProcessTargetPolicy.IsEligibleTarget(process));
        Assert.NotNull(ProcessTargetPolicy.DescribeRejection(process));
    }

    [Fact]
    public void IsValidProcessName_TooLong_False()
    {
        var name = new string('a', ProcessTargetPolicy.MaxProcessNameLength + 1);

        Assert.False(ProcessTargetPolicy.IsValidProcessName(name));
    }

    [Fact]
    public void DescribeRejection_EligibleTarget_Null()
    {
        Assert.Null(ProcessTargetPolicy.DescribeRejection("game.exe"));
        Assert.Null(ProcessTargetPolicy.DescribeRejection("SGuard64"));
    }

    [Fact]
    public void DescribeRejection_ProtectedProcess_NamesProcessAndReason()
    {
        var reason = ProcessTargetPolicy.DescribeRejection("lsass.exe");

        Assert.NotNull(reason);
        Assert.Contains("关键系统进程", reason);
        Assert.Contains("lsass.exe", reason);
    }

    [Fact]
    public void DescribeRejection_PathLikeProcess_NamesProcessAndReason()
    {
        var reason = ProcessTargetPolicy.DescribeRejection(@"C:\Games\evil.exe");

        Assert.NotNull(reason);
        Assert.Contains("进程名不合法", reason);
        Assert.Contains(@"C:\Games\evil.exe", reason);
    }

    [Fact]
    public void FilterSettings_RemovesProtectedAndPathEntries_PreservingValidOnes()
    {
        var source = new OptimizerSettings
        {
            Games =
            [
                new() { Name = "安全游戏", Process = "game.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
                new() { Name = "注入登录进程", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
                new() { Name = "路径形态", Process = @"C:\Games\evil.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            ],
            AntiCheat =
            [
                new() { Name = "安全反作弊", Process = "ac.exe", Priority = AntiCheatPriority.Idle },
                new() { Name = "注入服务控制", Process = "services", Priority = AntiCheatPriority.Idle },
                new() { Name = "再次注入", Process = "LSASS.EXE", Priority = AntiCheatPriority.Idle },
            ],
        };

        var (filtered, rejected) = ProcessTargetPolicy.FilterSettings(source);

        Assert.Equal(["game.exe"], filtered.Games.Select(g => g.Process));
        Assert.Equal(["ac.exe"], filtered.AntiCheat.Select(a => a.Process));
        Assert.Equal(["lsass.exe", @"C:\Games\evil.exe", "services"], rejected);
        Assert.Equal(source.SchemaVersion, filtered.SchemaVersion);
        // 原对象不被修改：过滤只产生副本。
        Assert.Equal(3, source.Games.Count);
        Assert.Equal(3, source.AntiCheat.Count);
    }

    [Fact]
    public void FilterSettings_AllEntriesProtected_ReturnsEmptySettingsWithRejections()
    {
        var source = new OptimizerSettings
        {
            Games = [new() { Name = "注入", Process = "csrss.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = [new() { Name = "注入", Process = "wininit", Priority = AntiCheatPriority.Idle }],
        };

        var (filtered, rejected) = ProcessTargetPolicy.FilterSettings(source);

        Assert.Empty(filtered.Games);
        Assert.Empty(filtered.AntiCheat);
        Assert.Equal(["csrss.exe", "wininit"], rejected);
    }

    [Fact]
    public void CollectRejectedTargets_DeduplicatesCaseInsensitively_AndMarksEmpty()
    {
        var rejected = ProcessTargetPolicy.CollectRejectedTargets(["lsass.exe", "LSASS.EXE", "game.exe", "", @"C:\x.exe"]);

        Assert.Equal(["lsass.exe", "(空)", @"C:\x.exe"], rejected);
    }

    [Fact]
    public void DescribeNoEligibleTargets_ListsNameAndRejectedValues()
    {
        var message = ProcessTargetPolicy.DescribeNoEligibleTargets("游戏列表", ["lsass.exe", "csrss.exe"]);

        Assert.Contains("游戏列表中没有可监控的目标", message);
        Assert.Contains("lsass.exe", message);
        Assert.Contains("csrss.exe", message);
        Assert.Contains("订阅应保持禁用", message);
    }
}
