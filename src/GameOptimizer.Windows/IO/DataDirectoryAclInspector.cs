using System.Security.AccessControl;
using System.Security.Principal;
using GameOptimizer.Core.Diagnostics;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 数据目录 ACL 只读检查（FEAT-04）：判定目录存在性、继承关闭、SYSTEM / Administrators
/// 完全控制与 Users 只读四项（与安装器 icacls / <see cref="DataDirectoryProvisioner"/> 的加固
/// 基线同一口径）。只读 —— 仅读取 DACL，不修改任何 ACE。
/// </summary>
public sealed class DataDirectoryAclInspector : IDataDirectoryAclInspector
{
    public DataDirectoryAclStatus Inspect(string dataDirectory)
    {
        try
        {
            var directory = new DirectoryInfo(dataDirectory);
            if (!directory.Exists)
            {
                return new DataDirectoryAclStatus { DirectoryExists = false };
            }

            var security = directory.GetAccessControl();
            return Evaluate(
                directoryExists: true,
                rulesProtected: security.AreAccessRulesProtected,
                rules: security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                    .Cast<FileSystemAccessRule>());
        }
        catch (Exception ex)
        {
            return DataDirectoryAclStatus.Failed(ex.Message);
        }
    }

    /// <summary>
    /// ACE 判定（internal 纯函数，确定性测试用它对齐 CreateHardenedSecurity 的加固基线）：
    /// 只认 Allow 规则；SYSTEM / Administrators 需 FullControl；Users 需有读权且无任何写权
    /// （写含 Modify / FullControl / Delete / ChangePermissions / TakeOwnership 等提升权）。
    /// </summary>
    internal static DataDirectoryAclStatus Evaluate(bool directoryExists, bool rulesProtected, IEnumerable<FileSystemAccessRule> rules)
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        var systemFullControl = false;
        var administratorsFullControl = false;
        var usersCanRead = false;
        var usersCanWrite = false;

        foreach (var rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            if (rule.IdentityReference.Equals(system))
            {
                systemFullControl |= rule.FileSystemRights.HasFlag(FileSystemRights.FullControl);
            }
            else if (rule.IdentityReference.Equals(administrators))
            {
                administratorsFullControl |= rule.FileSystemRights.HasFlag(FileSystemRights.FullControl);
            }
            else if (rule.IdentityReference.Equals(users))
            {
                usersCanRead |= HasReadRights(rule.FileSystemRights);
                usersCanWrite |= HasWriteRights(rule.FileSystemRights);
            }
        }

        return new DataDirectoryAclStatus
        {
            DirectoryExists = directoryExists,
            InheritanceDisabled = rulesProtected,
            SystemFullControl = systemFullControl,
            AdministratorsFullControl = administratorsFullControl,
            UsersReadOnly = usersCanRead && !usersCanWrite,
        };
    }

    private static bool HasReadRights(FileSystemRights rights) =>
        (rights & (FileSystemRights.Read | FileSystemRights.ReadAndExecute | FileSystemRights.ReadData
            | FileSystemRights.ReadExtendedAttributes | FileSystemRights.ReadAttributes | FileSystemRights.ReadPermissions)) != 0;

    /// <summary>
    /// 写权判定只展开原始位，不含 Modify / FullControl 这类组合值 —— 组合值携带
    /// Synchronize 等附带位，会把"ReadAndExecute, Synchronize"（icacls 的标准只读项）误判成可写。
    /// Modify / FullControl 均含 WriteData，走原始位同样命中。
    /// </summary>
    private static bool HasWriteRights(FileSystemRights rights) =>
        (rights & (FileSystemRights.WriteData | FileSystemRights.AppendData
            | FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes
            | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)) != 0;
}
