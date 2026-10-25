using System.Security.AccessControl;
using System.Security.Principal;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.IO;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 数据目录供应 / ACL 修复回归（ACL-01）：已存在但未加固的目录被修复、额外 Everyone 授权被移除并上报、
/// 关键文件 games.json 的显式 ACL 被恢复成继承、已加固时零写入、修复写入失败时旧 ACL 原样保留且如实上报。
/// 每个用例只在自建临时目录上操作（用例进程是目录所有者，清理时先恢复继承再删除）。
/// </summary>
public sealed class DataDirectoryProvisionerTests
{
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);

    // 用于携带 Deny 规则（ACL-02）：测试进程不属于 Guests，Deny 不影响用例自身的读写。
    private static readonly SecurityIdentifier Guests = new(WellKnownSidType.BuiltinGuestsSid, null);

    [Fact]
    public void EnsureDataDirectory_MissingDirectory_IsCreatedAlreadyHardened()
    {
        using var temp = new TempDataDirectory();

        var result = new DataDirectoryProvisioner().EnsureDataDirectory(temp);

        Assert.True(result.Succeeded, result.Error);
        Assert.True(result.DirectoryCreated, result.Error);
        Assert.True(result.AclHardened, Describe(result));
        Assert.True(Directory.Exists(temp.DataDirectory));
        // 创建即带加固 ACL（不是"先建再收权"）：不需要再来一次"修复"。
        Assert.False(result.DirectoryAclRepaired);
        Assert.Empty(result.Drift);
    }

    /// <summary>
    /// 安装器 icacls 失败的机器（或升级前遗留的目录）就是这种现场：目录在、ACL 继承默认
    /// ProgramData 权限。旧实现只在目录不存在时加固，这里锁定"每次启动校验并修复"。
    /// </summary>
    [Fact]
    public void EnsureDataDirectory_ExistingLooseDirectory_IsRepaired()
    {
        using var temp = new TempDataDirectory();
        Directory.CreateDirectory(temp.DataDirectory);

        var inspector = new DataDirectoryAclInspector();
        Assert.False(inspector.Inspect(temp).DirectoryHardened);

        var result = new DataDirectoryProvisioner().EnsureDataDirectory(temp);

        Assert.True(result.Succeeded);
        Assert.False(result.DirectoryCreated);
        Assert.True(result.DirectoryAclRepaired);
        Assert.True(result.AclHardened);
        Assert.Contains("inheritance-enabled", result.Drift);
        Assert.True(inspector.Inspect(temp).Hardened);
    }

    [Fact]
    public void EnsureDataDirectory_HardenedDirectory_IsLeftUntouched()
    {
        using var temp = new TempDataDirectory();
        Directory.CreateDirectory(temp.DataDirectory);
        var writer = new RecordingAclWriter();
        var provisioner = new DataDirectoryProvisioner(logger: null, writer, new DataDirectoryAclInspector());

        Assert.True(provisioner.EnsureDataDirectory(temp).DirectoryAclRepaired);

        var second = provisioner.EnsureDataDirectory(temp);

        Assert.True(second.Succeeded);
        Assert.True(second.AclHardened);
        // 已达标时零写入（不是"再写一遍同样的 ACL"）。
        Assert.False(second.DirectoryAclRepaired);
        Assert.False(second.GamesJsonAclRepaired);
        Assert.Empty(second.Drift);
        Assert.Equal(1, writer.DirectoryWrites);
    }

    [Fact]
    public void EnsureDataDirectory_ExtraForeignGrant_IsRemovedAndReported()
    {
        using var temp = new TempDataDirectory();
        var provisioner = new DataDirectoryProvisioner();
        Assert.True(provisioner.EnsureDataDirectory(temp).AclHardened);

        var directory = new DirectoryInfo(temp.DataDirectory);
        var security = directory.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            Everyone,
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        directory.SetAccessControl(security);

        var result = provisioner.EnsureDataDirectory(temp);

        Assert.True(result.DirectoryAclRepaired);
        Assert.Contains(result.Drift, drift => drift.StartsWith("unexpected-grant S-1-1-0:", StringComparison.Ordinal));
        Assert.True(result.AclHardened);
        Assert.DoesNotContain(
            new DataDirectoryAclInspector().Inspect(temp).UnexpectedGrants,
            grant => grant.StartsWith("S-1-1-0:", StringComparison.Ordinal));
    }

    /// <summary>
    /// ACL-02 定案：修复在禁用继承时，上级继承的 Deny（例如 GPO 施加）必须回填为同主体 / 同权限的
    /// 显式规则继续生效——否则"修复"反而放开权限；继承 Allow 仍按基线清零（只收紧不放开）。
    /// </summary>
    [Fact]
    public void EnsureDataDirectory_InheritedDeny_IsPreservedAsExplicitRule()
    {
        var root = Path.Combine(Path.GetTempPath(), $"GameOptimizer.AclInheritedDeny.{Guid.NewGuid():N}");
        var dataDirectory = Path.Combine(root, "data");
        Directory.CreateDirectory(root);
        try
        {
            var rootInfo = new DirectoryInfo(root);
            var rootSecurity = rootInfo.GetAccessControl();
            rootSecurity.AddAccessRule(new FileSystemAccessRule(
                Guests,
                FileSystemRights.FullControl,
                DataDirectoryAclBaseline.ChildObjectInheritance,
                DataDirectoryAclBaseline.NoPropagation,
                AccessControlType.Deny));
            rootInfo.SetAccessControl(rootSecurity);

            Directory.CreateDirectory(dataDirectory);
            var inheritedDeny = Assert.Single(ReadRules(dataDirectory), rule =>
                rule.AccessControlType == AccessControlType.Deny
                && rule.IdentityReference.Equals(Guests));
            Assert.True(inheritedDeny.IsInherited, "用例前置：Deny 应来自上级目录的继承");

            var locations = new ProgramDataLocations(dataDirectory);
            var result = new DataDirectoryProvisioner().EnsureDataDirectory(locations);

            Assert.True(result.Succeeded, result.Error);
            Assert.True(result.AclHardened, Describe(result));

            var repaired = ReadRules(dataDirectory);
            // 继承已关闭：DACL 中不再有继承 ACE；继承 Deny 已回填为显式 Deny。
            Assert.DoesNotContain(repaired, rule => rule.IsInherited);
            var preserved = Assert.Single(repaired, rule =>
                rule.AccessControlType == AccessControlType.Deny
                && rule.IdentityReference.Equals(Guests));
            Assert.Equal(FileSystemRights.FullControl, preserved.FileSystemRights);
            Assert.Equal(DataDirectoryAclBaseline.ChildObjectInheritance, preserved.InheritanceFlags);
            Assert.Equal(DataDirectoryAclBaseline.NoPropagation, preserved.PropagationFlags);
            // 继承 Allow 不在结果里（基线取代全部授权项）。
            Assert.Empty(new DataDirectoryAclInspector().Inspect(locations).UnexpectedGrants);
        }
        finally
        {
            ResetAclForCleanup(dataDirectory);
            ResetAclForCleanup(root);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>ACL-02：显式 Deny 在修复后仍然是显式 Deny（不被继承关闭一并抹掉）。</summary>
    [Fact]
    public void EnsureDataDirectory_ExplicitDeny_IsPreserved()
    {
        using var temp = new TempDataDirectory();
        Directory.CreateDirectory(temp.DataDirectory);
        var directory = new DirectoryInfo(temp.DataDirectory);
        var security = directory.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            Guests,
            FileSystemRights.Delete,
            DataDirectoryAclBaseline.ChildObjectInheritance,
            DataDirectoryAclBaseline.NoPropagation,
            AccessControlType.Deny));
        directory.SetAccessControl(security);

        var result = new DataDirectoryProvisioner().EnsureDataDirectory(temp);

        Assert.True(result.DirectoryAclRepaired);
        Assert.True(result.AclHardened, Describe(result));
        var preserved = Assert.Single(ReadRules(temp.DataDirectory), rule =>
            rule.AccessControlType == AccessControlType.Deny
            && rule.IdentityReference.Equals(Guests));
        Assert.Equal(FileSystemRights.Delete, preserved.FileSystemRights);
        Assert.False(preserved.IsInherited);
    }

    [Fact]
    public void EnsureDataDirectory_GamesJsonExplicitAcl_IsRepairedToInherit()
    {
        using var temp = new TempDataDirectory();
        Directory.CreateDirectory(temp.DataDirectory);
        var gamesJson = new FileInfo(temp.GamesJsonPath);
        File.WriteAllText(gamesJson.FullName, "{}");
        // 文件被设成独立 / 受保护的 DACL 并追加 Everyone 写权：目录后来收紧的基线压不住它。
        var security = gamesJson.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(Everyone, FileSystemRights.Write, AccessControlType.Allow));
        gamesJson.SetAccessControl(security);

        var result = new DataDirectoryProvisioner().EnsureDataDirectory(temp);

        Assert.True(result.DirectoryAclRepaired);
        Assert.True(result.GamesJsonAclRepaired);
        Assert.True(result.AclHardened, Describe(result));
        Assert.Contains(result.Drift, drift => drift.StartsWith("games-json-", StringComparison.Ordinal));

        var repaired = new DataDirectoryAclInspector().Inspect(temp);
        Assert.True(repaired.GamesJson.Hardened);
        Assert.True(repaired.GamesJson.InheritsFromDirectory);
        Assert.Empty(repaired.GamesJson.UnexpectedGrants);
    }

    /// <summary>
    /// 修复写入失败时：旧 ACL 原样保留、结构化结果如实报失败、目录仍被视为"可用"（不阻断回调），
    /// 但绝不谎称已加固。
    /// </summary>
    [Fact]
    public void EnsureDataDirectory_RepairWriteFails_KeepsOldAclAndReportsFailure()
    {
        using var temp = new TempDataDirectory();
        Directory.CreateDirectory(temp.DataDirectory);
        var writer = new RecordingAclWriter { Failure = new UnauthorizedAccessException("注入的 ACL 写入失败") };
        var provisioner = new DataDirectoryProvisioner(logger: null, writer, new DataDirectoryAclInspector());

        var result = provisioner.EnsureDataDirectory(temp);

        Assert.True(result.Succeeded);
        Assert.False(result.DirectoryAclRepaired);
        Assert.False(result.AclHardened);
        Assert.Contains(result.Warnings, warning => warning.StartsWith("acl-repair-failed:", StringComparison.Ordinal));
        // 旧 ACL 未被改动：仍然是继承状态。
        Assert.False(new DataDirectoryAclInspector().Inspect(temp).InheritanceDisabled);
    }

    [Fact]
    public void EnsureDataDirectory_UnprovidablePath_ReportsFailure()
    {
        using var temp = new TempDataDirectory();
        Directory.CreateDirectory(Path.GetDirectoryName(temp.DataDirectory)!);
        // 数据目录的位置被一个同名文件占住：无法创建目录，必须如实失败（调用方据此退出）。
        File.WriteAllText(temp.DataDirectory, "not a directory");
        try
        {
            var result = new DataDirectoryProvisioner().EnsureDataDirectory(temp);

            Assert.False(result.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
            Assert.False(result.AclHardened);
        }
        finally
        {
            File.Delete(temp.DataDirectory);
        }
    }

    [Fact]
    public void LogResult_RepairIsLoggedWithAuditAndNeverSilent()
    {
        using var temp = new TempDataDirectory();
        Directory.CreateDirectory(temp.DataDirectory);
        var logger = new CapturingLogger();
        var result = new DataDirectoryProvisioner(logger).EnsureDataDirectory(temp);

        DataDirectoryProvisioner.LogResult(logger, result, temp);

        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Warning && entry.Message.Contains("已按基线修复", StringComparison.Ordinal));
        // 修复没有失败时不应出现"仍未达标"。
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("仍未达标", StringComparison.Ordinal));

        DataDirectoryProvisioner.LogResult(logger, result with { Acl = null }, temp);
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("仍未达标", StringComparison.Ordinal));
    }

    [Fact]
    public void LogResult_StillUnhardened_IsLoggedAsError()
    {
        var logger = new CapturingLogger();
        using var temp = new TempDataDirectory();
        var result = new ProvisioningResult
        {
            Acl = new DataDirectoryAclStatus
            {
                DirectoryExists = true,
                InheritanceDisabled = true,
                SystemFullControl = true,
                AdministratorsFullControl = true,
                UsersReadOnly = false,
            },
        };

        DataDirectoryProvisioner.LogResult(logger, result, temp);

        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Error && entry.Message.Contains("users-not-read-only", StringComparison.Ordinal));
    }

    private static List<FileSystemAccessRule> ReadRules(string path) =>
        new DirectoryInfo(path).GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();

    /// <summary>清理时先恢复继承（并移除显式规则）再删除：加固后的 DACL 对测试进程只给读权。</summary>
    private static void ResetAclForCleanup(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        var directory = new DirectoryInfo(path);
        var security = directory.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
        foreach (var rule in security
            .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>())
        {
            security.RemoveAccessRule(rule);
        }

        directory.SetAccessControl(security);
    }

    private static string Describe(ProvisioningResult result) => result.Acl is not { } acl
        ? "（无 ACL 状态）"
        : $"dir={acl.DirectoryHardened} exists={acl.DirectoryExists} inherit={acl.InheritanceDisabled} "
          + $"system={acl.SystemFullControl} admins={acl.AdministratorsFullControl} users={acl.UsersReadOnly} "
          + $"grants=[{string.Join("; ", acl.UnexpectedGrants)}] "
          + $"file={acl.GamesJson.Hardened}/{acl.GamesJson.Exists}/{acl.GamesJson.InheritsFromDirectory} "
          + $"drift=[{string.Join("; ", result.Drift)}] warnings=[{string.Join("; ", result.Warnings)}]";

    /// <summary>ACL 写入副作用的计数器 / 失败注入（ACL-01：零写入与写失败都必须可断言）。</summary>
    private sealed class RecordingAclWriter : IAclWriter
    {
        private readonly SystemAclWriter _inner = new();

        public int DirectoryWrites { get; private set; }

        public int FileWrites { get; private set; }

        public Exception? Failure { get; init; }

        public void SetDirectorySecurity(string path, DirectorySecurity security)
        {
            DirectoryWrites++;
            if (Failure is not null)
            {
                throw Failure;
            }

            _inner.SetDirectorySecurity(path, security);
        }

        public void SetFileSecurity(string path, FileSecurity security)
        {
            FileWrites++;
            if (Failure is not null)
            {
                throw Failure;
            }

            _inner.SetFileSecurity(path, security);
        }
    }

    private sealed class CapturingLogger : ILogger<DataDirectoryProvisioner>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    /// <summary>
    /// 用例自建的机器级数据目录。清理时先把 ACL 恢复成继承 %TEMP%：加固后的 DACL 里没有测试进程
    /// （非管理员账号只落在 Users 组，没有删除权），而创建者 / 所有者始终拥有隐式 WRITE_DAC。
    /// </summary>
    private sealed class TempDataDirectory : IGameDataLocations, IDisposable
    {
        private readonly ProgramDataLocations _locations;

        public TempDataDirectory()
        {
            _locations = new ProgramDataLocations(
                Path.Combine(Path.GetTempPath(), $"GameOptimizer.AclProvisioning.{Guid.NewGuid():N}"));
        }

        public string DataDirectory => _locations.DataDirectory;

        public string GamesJsonPath => _locations.GamesJsonPath;

        public string ProfilesJsonPath => _locations.ProfilesJsonPath;

        public string LogsDirectory => _locations.LogsDirectory;

        public string GuiLogPath => _locations.GuiLogPath;

        public string WorkerLogPath => _locations.WorkerLogPath;

        public string OptimizationEventsPath => _locations.OptimizationEventsPath;

        public void Dispose()
        {
            if (!Directory.Exists(DataDirectory))
            {
                return;
            }

            ResetAclTree(DataDirectory);
            Directory.Delete(DataDirectory, recursive: true);
        }

        private static void ResetAclTree(string path)
        {
            ResetDirectoryAcl(path);
            foreach (var file in Directory.EnumerateFiles(path))
            {
                ResetFileAcl(file);
            }

            foreach (var directory in Directory.EnumerateDirectories(path))
            {
                ResetAclTree(directory);
            }
        }

        private static void ResetDirectoryAcl(string path)
        {
            var directory = new DirectoryInfo(path);
            var security = directory.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            RemoveExplicitRules(security);
            directory.SetAccessControl(security);
        }

        private static void ResetFileAcl(string path)
        {
            var file = new FileInfo(path);
            var security = file.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            RemoveExplicitRules(security);
            file.SetAccessControl(security);
        }

        private static void RemoveExplicitRules(FileSystemSecurity security)
        {
            foreach (var rule in security
                .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>())
            {
                security.RemoveAccessRule(rule);
            }
        }
    }
}
