using System.Security.AccessControl;
using System.Security.Principal;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 数据目录 ACL 只读检查回归（FEAT-04）：ACE 判定纯函数对齐
/// <see cref="DataDirectoryProvisioner.CreateHardenedSecurity"/> 的加固基线，
/// 并覆盖未加固 / Users 可写 / 目录缺失 / 查询失败分支。判定函数为纯函数，
/// Inspect 只触碰用例自建的临时目录。
/// </summary>
public sealed class DataDirectoryAclInspectorTests
{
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

    [Fact]
    public void Inspect_MissingDirectory_ReportsNotExistsWithoutFailure()
    {
        var inspector = new DataDirectoryAclInspector();
        var missing = Path.Combine(Path.GetTempPath(), $"GameOptimizer.AclMissing.{Guid.NewGuid():N}");

        var status = inspector.Inspect(missing);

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
            var status = inspector.Inspect(directory);

            // 临时目录继承默认 ACL：查询成功但一定不满足"继承关闭"的加固口径。
            Assert.True(status.QuerySucceeded);
            Assert.True(status.DirectoryExists);
            Assert.False(status.InheritanceDisabled);
            Assert.False(status.Hardened);
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    private static IEnumerable<FileSystemAccessRule> HardenedRules()
    {
        var security = DataDirectoryProvisioner.CreateHardenedSecurity();
        return security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
    }
}
