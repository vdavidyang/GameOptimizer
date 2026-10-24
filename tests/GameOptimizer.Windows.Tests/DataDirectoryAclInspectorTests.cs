using System.Security.AccessControl;
using System.Security.Principal;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 数据目录 ACL 只读检查回归（FEAT-04 / ACL-01）：ACE 判定纯函数对齐
/// <see cref="DataDirectoryProvisioner.CreateHardenedSecurity"/> 的加固基线，覆盖未加固 / Users 可写 /
/// 目录缺失 / 查询失败分支，并锁定"白名单校验所有授权项"（基线外主体的 Allow、基线主体缺少
/// (OI)(CI) 声明）与关键文件 games.json 的继承判定。判定函数为纯函数，Inspect 只触碰用例自建的临时目录。
/// </summary>
public sealed class DataDirectoryAclInspectorTests
{
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);

    [Fact]
    public void Evaluate_HardenedBaselineRules_AreRecognizedAsHardened()
    {
        // 直接取 DataDirectoryProvisioner 的加固 ACL 作为输入，保证"判定"与"加固"不会各自漂移。
        var security = DataDirectoryProvisioner.CreateHardenedSecurity();

        var status = DataDirectoryAclInspector.Evaluate(
            directoryExists: true,
            rulesProtected: security.AreAccessRulesProtected,
            rules: security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());

        Assert.True(status.Hardened);
        Assert.True(status.DirectoryExists);
        Assert.True(status.InheritanceDisabled);
        Assert.True(status.SystemFullControl);
        Assert.True(status.AdministratorsFullControl);
        Assert.True(status.UsersReadOnly);
        Assert.Empty(status.UnexpectedGrants);
    }

    [Fact]
    public void Evaluate_UsersWritable_IsNotHardened()
    {
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var rules = new[]
        {
            new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow),
            new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, AccessControlType.Allow),
            // Users 追加一条可写规则：只读判定必须失效（防止把"可读"误判为"只读"）。
            new FileSystemAccessRule(users, FileSystemRights.Write, AccessControlType.Allow),
        };

        var status = DataDirectoryAclInspector.Evaluate(true, rulesProtected: true, rules);

        Assert.False(status.UsersReadOnly);
        Assert.False(status.Hardened);
    }

    [Fact]
    public void Evaluate_InheritanceEnabled_IsNotHardened()
    {
        var status = DataDirectoryAclInspector.Evaluate(
            directoryExists: true,
            rulesProtected: false,
            HardenedRules());

        Assert.False(status.InheritanceDisabled);
        Assert.False(status.Hardened);
    }

    [Fact]
    public void Evaluate_MissingSystemOrAdminsFullControl_IsNotHardened()
    {
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var rules = new[]
        {
            new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, AccessControlType.Allow),
        };

        var status = DataDirectoryAclInspector.Evaluate(true, rulesProtected: true, rules);

        Assert.False(status.SystemFullControl);
        Assert.False(status.AdministratorsFullControl);
        Assert.False(status.Hardened);
    }

    /// <summary>
    /// ACL-01：四项布尔全绿也可能是未加固 —— 后来添加的 Everyone 写 ACE 必须被报告，
    /// 否则"普通用户可改写 SYSTEM 回调读取的配置"这条风险在报告里完全不可见。
    /// </summary>
    [Fact]
    public void Evaluate_ForeignAllowGrant_IsReportedAndBlocksHardened()
    {
        var rules = HardenedRules().Append(new FileSystemAccessRule(
            Everyone,
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        var status = DataDirectoryAclInspector.Evaluate(true, rulesProtected: true, rules);

        Assert.True(status.SystemFullControl);
        Assert.True(status.AdministratorsFullControl);
        Assert.True(status.UsersReadOnly);
        Assert.False(status.DirectoryHardened);
        Assert.False(status.Hardened);
        var grant = Assert.Single(status.UnexpectedGrants);
        Assert.StartsWith("S-1-1-0:", grant);
        Assert.Contains("Modify", grant);
    }

    /// <summary>基线主体缺少 (OI)(CI)：目录本身"看起来"对，但子对象收不到加固 ACE，同样算漂移。</summary>
    [Fact]
    public void Evaluate_BaselineGrantWithoutPropagation_IsReported()
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var rules = new[]
        {
            new FileSystemAccessRule(
                system,
                FileSystemRights.FullControl,
                InheritanceFlags.None,
                PropagationFlags.None,
                AccessControlType.Allow),
        };

        var status = DataDirectoryAclInspector.Evaluate(true, rulesProtected: true, rules);

        Assert.True(status.SystemFullControl);
        Assert.False(status.DirectoryHardened);
        var grant = Assert.Single(status.UnexpectedGrants);
        Assert.Equal("S-1-5-18:FullControl" + DataDirectoryAclInspector.NoInheritanceSuffix, grant);
    }

    [Fact]
    public void Evaluate_DenyGrant_IsNotTreatedAsDrift()
    {
        // Deny 不授予任何权限；把它算成漂移会导致修复去"删 Deny"，等于放开权限。
        var rules = HardenedRules().Append(new FileSystemAccessRule(
            Everyone,
            FileSystemRights.Write,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Deny));

        var status = DataDirectoryAclInspector.Evaluate(true, rulesProtected: true, rules);

        Assert.Empty(status.UnexpectedGrants);
        Assert.True(status.DirectoryHardened);
    }

    [Fact]
    public void EvaluateFile_AbsentFile_NeedsNoCheck()
    {
        var status = DataDirectoryAclInspector.EvaluateFile(exists: false, rulesProtected: true, rules: []);

        Assert.False(status.Exists);
        Assert.True(status.Hardened);
    }

    [Fact]
    public void EvaluateFile_NoExplicitRules_IsHardened()
    {
        // 规则列表里没有显式授权项（真实读回的继承规则 IsInherited=true，不会进来）：
        // 文件的 DACL 完全由父目录继承决定，与目录同一口径。
        var status = DataDirectoryAclInspector.EvaluateFile(exists: true, rulesProtected: false, rules: []);

        Assert.True(status.Exists);
        Assert.True(status.InheritsFromDirectory);
        Assert.Empty(status.UnexpectedGrants);
        Assert.True(status.Hardened);
    }

    [Fact]
    public void EvaluateFile_ExplicitGrantOrProtectedDacl_IsDrift()
    {
        var explicitGrant = new FileSystemAccessRule(
            Everyone,
            FileSystemRights.Read,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Allow);

        var withExplicit = DataDirectoryAclInspector.EvaluateFile(exists: true, rulesProtected: false, rules: [explicitGrant]);
        Assert.True(withExplicit.InheritsFromDirectory);
        Assert.Single(withExplicit.UnexpectedGrants);
        Assert.False(withExplicit.Hardened);

        var protectedDacl = DataDirectoryAclInspector.EvaluateFile(exists: true, rulesProtected: true, rules: []);
        Assert.False(protectedDacl.InheritsFromDirectory);
        Assert.False(protectedDacl.Hardened);
    }

    [Fact]
    public void Inspect_MissingDirectory_ReportsNotExistsWithoutFailure()
    {
        var inspector = new DataDirectoryAclInspector();
        var locations = new ProgramDataLocations(
            Path.Combine(Path.GetTempPath(), $"GameOptimizer.AclMissing.{Guid.NewGuid():N}"));

        var status = inspector.Inspect(locations);

        Assert.True(status.QuerySucceeded);
        Assert.False(status.DirectoryExists);
        Assert.False(status.Hardened);
    }

    [Fact]
    public void Inspect_ExistingDefaultTempDirectory_SucceedsAndReportsUnhardened()
    {
        var inspector = new DataDirectoryAclInspector();
        var directory = Path.Combine(Path.GetTempPath(), $"GameOptimizer.AclTests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var status = inspector.Inspect(new ProgramDataLocations(directory));

            // 临时目录继承默认 ACL：查询成功但一定不满足"继承关闭"的加固口径。
            Assert.True(status.QuerySucceeded);
            Assert.True(status.DirectoryExists);
            Assert.False(status.InheritanceDisabled);
            Assert.False(status.Hardened);
            // games.json 尚未生成：不算漂移。
            Assert.False(status.GamesJson.Exists);
            Assert.True(status.GamesJson.Hardened);
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void Inspect_ExistingGamesJson_IsCheckedAlongsideTheDirectory()
    {
        var inspector = new DataDirectoryAclInspector();
        var directory = Path.Combine(Path.GetTempPath(), $"GameOptimizer.AclFile.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var gamesJson = Path.Combine(directory, "games.json");
        File.WriteAllText(gamesJson, "{}");
        try
        {
            var status = inspector.Inspect(new ProgramDataLocations(directory));

            Assert.True(status.GamesJson.Exists);
            // 临时目录未加固，但文件本身仍是从父目录继承的 —— 目录未达标、文件不算独立漂移。
            Assert.True(status.GamesJson.InheritsFromDirectory);
            Assert.Empty(status.GamesJson.UnexpectedGrants);

            var file = new FileInfo(gamesJson);
            var security = file.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(Everyone, FileSystemRights.Write, AccessControlType.Allow));
            file.SetAccessControl(security);

            var drifted = inspector.Inspect(new ProgramDataLocations(directory));
            Assert.False(drifted.GamesJson.InheritsFromDirectory);
            Assert.False(drifted.GamesJson.Hardened);
            Assert.False(drifted.Hardened);
        }
        finally
        {
            var file = new FileInfo(gamesJson);
            if (file.Exists)
            {
                var security = file.GetAccessControl();
                security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                file.SetAccessControl(security);
            }

            Directory.Delete(directory, recursive: true);
        }
    }

    private static IEnumerable<FileSystemAccessRule> HardenedRules()
    {
        var security = DataDirectoryProvisioner.CreateHardenedSecurity();
        return security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
    }
}
