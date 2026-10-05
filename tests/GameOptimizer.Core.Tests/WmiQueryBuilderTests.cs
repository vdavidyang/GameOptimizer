using GameOptimizer.Core.Optimization;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class WmiQueryBuilderTests
{
    /// <summary>多进程名 OR 拼接，格式与 PS 版 New-WmiProcessCreationQuery 语义一致（换行为确定的 '\n'）。</summary>
    [Fact]
    public void Build_MultipleNames_OrJoined()
    {
        var query = WmiQueryBuilder.BuildProcessCreationQuery(["SGuard.exe", "SGuard64.exe"]);

        Assert.Equal(
            "SELECT * FROM __InstanceCreationEvent WITHIN 5\n"
            + "WHERE TargetInstance ISA 'Win32_Process'\n"
            + "AND (TargetInstance.Name = 'SGuard.exe' OR TargetInstance.Name = 'SGuard64.exe')",
            query);
    }

    /// <summary>WQL 单引号转义（P1 纪律）。</summary>
    [Fact]
    public void Build_QuoteInName_Escaped()
    {
        var query = WmiQueryBuilder.BuildProcessCreationQuery(["evil'name.exe"]);

        Assert.Contains("TargetInstance.Name = 'evil''name.exe'", query);
    }

    [Fact]
    public void Build_SingleName_NoOrOperator()
    {
        var query = WmiQueryBuilder.BuildProcessCreationQuery(["game.exe"]);

        Assert.DoesNotContain(" OR ", query, StringComparison.Ordinal);
        Assert.Contains("TargetInstance.Name = 'game.exe'", query);
    }

    /// <summary>反作弊配置的进程名不带 .exe（如 "SGuard"），生成 WQL 前补齐（对齐旧版 PS 行为）。</summary>
    [Fact]
    public void Normalize_MissingExeSuffix_Appended()
    {
        Assert.Equal("SGuard.exe", WmiQueryBuilder.NormalizeProcessName("SGuard"));
        Assert.Equal("SGuard64.exe", WmiQueryBuilder.NormalizeProcessName("SGuard64.exe"));
        Assert.Equal("GAME.EXE", WmiQueryBuilder.NormalizeProcessName("GAME.EXE"));
    }
}
