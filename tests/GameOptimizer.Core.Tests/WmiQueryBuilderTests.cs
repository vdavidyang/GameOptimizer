using GameOptimizer.Core.Optimization;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class WmiQueryBuilderTests
{
    /// <summary>多进程名 OR 拼接，格式沿用旧版实现的查询语义（换行为确定的 '\n'）。</summary>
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

    /// <summary>
    /// WMI-02：空集合过去会生成 <c>AND ()</c> —— 一条"看起来已启用、实际永不触发"的订阅。
    /// 目标为空时应禁用订阅，构造器必须明确拒绝而不是拼一个空查询。
    /// </summary>
    [Fact]
    public void Build_EmptyCollection_ThrowsWithoutQuery()
    {
        var error = Assert.Throws<ArgumentException>(() => WmiQueryBuilder.BuildProcessCreationQuery([]));

        Assert.Contains("进程列表为空", error.Message);
        Assert.DoesNotContain("AND (", error.Message);
    }

    /// <summary>SET-07：目标名按归一化进程名去重 —— "game" 与 "GAME.EXE" 同一映像只出现一条条件。</summary>
    [Fact]
    public void Build_NormalizesAndDeduplicatesNames()
    {
        var query = WmiQueryBuilder.BuildProcessCreationQuery(["game", "GAME.EXE", "other.exe"]);

        Assert.Equal(
            "SELECT * FROM __InstanceCreationEvent WITHIN 5\n"
            + "WHERE TargetInstance ISA 'Win32_Process'\n"
            + "AND (TargetInstance.Name = 'game.exe' OR TargetInstance.Name = 'other.exe')",
            query);
    }

    /// <summary>反作弊配置的进程名不带 .exe（如 "SGuard"），生成 WQL 前补齐（对齐旧版 PS 行为）。</summary>
    [Fact]
    public void Normalize_MissingExeSuffix_Appended()
    {
        Assert.Equal("SGuard.exe", WmiQueryBuilder.NormalizeProcessName("SGuard"));
        Assert.Equal("SGuard64.exe", WmiQueryBuilder.NormalizeProcessName("SGuard64.exe"));
        Assert.Equal("GAME.EXE", WmiQueryBuilder.NormalizeProcessName("GAME.EXE"));
    }

    /// <summary>
    /// FEAT-08：退出事件查询与创建事件共用同一套名称条件，但事件类换成
    /// <c>__InstanceDeletionEvent</c>，且轮询间隔取保守的 10 秒（计划 §9：不接受高频轮询）。
    /// </summary>
    [Fact]
    public void BuildDeletion_MultipleNames_UsesDeletionEventAndConservativeInterval()
    {
        var query = WmiQueryBuilder.BuildProcessDeletionQuery(["Game1.exe", "Game2.exe"]);

        Assert.Equal(
            "SELECT * FROM __InstanceDeletionEvent WITHIN 10\n"
            + "WHERE TargetInstance ISA 'Win32_Process'\n"
            + "AND (TargetInstance.Name = 'Game1.exe' OR TargetInstance.Name = 'Game2.exe')",
            query);
    }

    [Fact]
    public void BuildDeletion_QuoteInName_Escaped()
    {
        var query = WmiQueryBuilder.BuildProcessDeletionQuery(["evil'name.exe"]);

        Assert.Contains("TargetInstance.Name = 'evil''name.exe'", query);
    }

    /// <summary>与创建事件同一口径：空集合会拼出永不触发的订阅，必须明确拒绝。</summary>
    [Fact]
    public void BuildDeletion_EmptyCollection_ThrowsWithoutQuery()
    {
        var error = Assert.Throws<ArgumentException>(() => WmiQueryBuilder.BuildProcessDeletionQuery([]));

        Assert.Contains("进程列表为空", error.Message);
        Assert.DoesNotContain("AND (", error.Message);
    }
}
