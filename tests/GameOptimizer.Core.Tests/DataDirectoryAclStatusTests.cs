using GameOptimizer.Core.Diagnostics;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 数据目录 ACL 状态模型回归（ACL-01）：四项布尔之外的两种漂移 —— 基线外的 Allow 授权
/// （例如后来添加的 Everyone 写 ACE）与关键文件 games.json 的独立 ACL —— 都必须让
/// <see cref="DataDirectoryAclStatus.Hardened"/> 为假；文件不存在不算漂移。
/// </summary>
public sealed class DataDirectoryAclStatusTests
{
    [Fact]
    public void Hardened_BaselineOnly_IsTrue()
    {
        var status = Hardened();

        Assert.True(status.DirectoryHardened);
        Assert.True(status.Hardened);
    }

    [Fact]
    public void Hardened_UnexpectedGrant_IsFalse()
    {
        var status = Hardened() with { UnexpectedGrants = ["S-1-1-0:FullControl"] };

        Assert.False(status.DirectoryHardened);
        Assert.False(status.Hardened);
    }

    [Fact]
    public void Hardened_ProtectedOrExplicitGamesJsonAcl_IsFalse()
    {
        var protectedFile = Hardened() with
        {
            GamesJson = new DataFileAclStatus { Exists = true, InheritsFromDirectory = false },
        };
        var explicitGrant = Hardened() with
        {
            GamesJson = new DataFileAclStatus
            {
                Exists = true,
                InheritsFromDirectory = true,
                UnexpectedGrants = ["S-1-1-0:Write"],
            },
        };

        // 目录本身仍然达标，但"加固基线覆盖到关键文件"不成立。
        Assert.True(protectedFile.DirectoryHardened);
        Assert.False(protectedFile.Hardened);
        Assert.False(explicitGrant.Hardened);
    }

    [Fact]
    public void Hardened_AbsentOrInheritingGamesJson_IsTrue()
    {
        Assert.True((Hardened() with { GamesJson = new DataFileAclStatus() }).Hardened);
        Assert.True((Hardened() with
        {
            GamesJson = new DataFileAclStatus { Exists = true, InheritsFromDirectory = true },
        }).Hardened);
    }

    [Fact]
    public void Hardened_GamesJsonQueryFailure_IsFalse()
    {
        // "查不清"不能当成"已加固"。
        var status = Hardened() with { GamesJson = DataFileAclStatus.Failed("注入的文件 ACL 查询失败") };

        Assert.False(status.Hardened);
    }

    private static DataDirectoryAclStatus Hardened() => new()
    {
        DirectoryExists = true,
        InheritanceDisabled = true,
        SystemFullControl = true,
        AdministratorsFullControl = true,
        UsersReadOnly = true,
    };
}
