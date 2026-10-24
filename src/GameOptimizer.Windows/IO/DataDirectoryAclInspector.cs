using System.Security.AccessControl;
using System.Security.Principal;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.IO;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 数据目录 ACL 只读检查（FEAT-04 / ACL-01）：判定目录存在性、继承关闭、SYSTEM / Administrators
/// 完全控制、Users 只读，并以**白名单**枚举所有 Allow ACE —— 基线（三个 SID + <c>(OI)(CI)</c> 继承声明）
/// 之外的任何授权项都计入 <see cref="DataDirectoryAclStatus.UnexpectedGrants"/>；
/// 关键配置文件 <c>games.json</c> 单独判定是否仍然继承该目录。
/// 只读 —— 仅读取 DACL，不修改任何 ACE（修复在 <see cref="DataDirectoryProvisioner"/>）。
/// </summary>
public sealed class DataDirectoryAclInspector : IDataDirectoryAclInspector
{
    public DataDirectoryAclStatus Inspect(IGameDataLocations locations)
    {
        try
        {
            var directory = new DirectoryInfo(locations.DataDirectory);
            if (!directory.Exists)
            {
                return new DataDirectoryAclStatus { DirectoryExists = false };
            }

            var security = directory.GetAccessControl();
            return Evaluate(
                directoryExists: true,
                rulesProtected: security.AreAccessRulesProtected,
                rules: ReadAccessRules(security)) with { GamesJson = InspectFile(locations.GamesJsonPath) };
        }
        catch (Exception ex)
        {
            return DataDirectoryAclStatus.Failed(ex.Message);
        }
    }

    /// <summary>关键配置文件：不存在不算漂移；读不到按失败上报（不把"查不清"当成"已加固"）。</summary>
    private static DataFileAclStatus InspectFile(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return new DataFileAclStatus();
            }

            var security = file.GetAccessControl();
            return EvaluateFile(
                exists: true,
                rulesProtected: security.AreAccessRulesProtected,
                rules: ReadAccessRules(security));
        }
        catch (Exception ex)
        {
            return DataFileAclStatus.Failed(ex.Message);
        }
    }

    private static IEnumerable<FileSystemAccessRule> ReadAccessRules(FileSystemSecurity security) =>
        security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>();

    /// <summary>
    /// 目录 ACE 判定（internal 纯函数，确定性测试用它对齐 <see cref="DataDirectoryProvisioner.CreateHardenedSecurity"/>
    /// 的加固基线）：只认 Allow 规则；SYSTEM / Administrators 需 FullControl；Users 需有读权且无任何写权
    /// （写含 Modify / FullControl / Delete / ChangePermissions / TakeOwnership 等提升权）；
    /// 三个基线主体之外的主体的 Allow 规则、以及基线主体缺少 <c>(OI)(CI)</c> 继承声明的 Allow 规则，
    /// 一律计入额外授权（ACL-01：白名单校验所有 ACE）。主体与继承声明取自
    /// <see cref="DataDirectoryAclBaseline"/>，与供应器共用同一来源（ACL-02）。
    /// </summary>
    internal static DataDirectoryAclStatus Evaluate(bool directoryExists, bool rulesProtected, IEnumerable<FileSystemAccessRule> rules)
    {
        var system = DataDirectoryAclBaseline.System;
        var administrators = DataDirectoryAclBaseline.Administrators;
        var users = DataDirectoryAclBaseline.Users;

        var systemFullControl = false;
        var administratorsFullControl = false;
        var usersCanRead = false;
        var usersCanWrite = false;
        var unexpectedGrants = new List<string>();

        foreach (var rule in rules)
        {
            // Deny 不授予任何权限：既不算漂移，也不在修复中删除（删 Deny 等于放开）——
            // 显式 Deny 与继承 Deny 都由修复路径保留（ACL-02）。
            if (rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            var isSystem = rule.IdentityReference.Equals(system);
            var isAdministrators = rule.IdentityReference.Equals(administrators);
            var isUsers = rule.IdentityReference.Equals(users);

            if (!isSystem && !isAdministrators && !isUsers)
            {
                unexpectedGrants.Add(Describe(rule, inheritanceMissing: false));
                continue;
            }

            // 基线 ACE 声明 (OI)(CI)：缺了它子对象（games.json / logs）就收不到加固 ACE。
            if (!DeclaresContainerAndObjectInheritance(rule))
            {
                unexpectedGrants.Add(Describe(rule, inheritanceMissing: true));
            }

            if (isSystem)
            {
                systemFullControl |= rule.FileSystemRights.HasFlag(FileSystemRights.FullControl);
            }
            else if (isAdministrators)
            {
                administratorsFullControl |= rule.FileSystemRights.HasFlag(FileSystemRights.FullControl);
            }
            else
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
            UnexpectedGrants = unexpectedGrants,
        };
    }

    /// <summary>
    /// 关键文件 ACE 判定（internal 纯函数）：文件必须仍然继承父目录 —— DACL 未被保护，
    /// 且没有任何显式 Allow 授权（显式项会一直压过目录后来收紧的基线）。
    /// </summary>
    internal static DataFileAclStatus EvaluateFile(bool exists, bool rulesProtected, IEnumerable<FileSystemAccessRule> rules)
    {
        if (!exists)
        {
            return new DataFileAclStatus();
        }

        var explicitGrants = rules
            .Where(rule => rule.AccessControlType == AccessControlType.Allow && !rule.IsInherited)
            .Select(rule => Describe(rule, inheritanceMissing: false))
            .ToList();

        return new DataFileAclStatus
        {
            Exists = true,
            InheritsFromDirectory = !rulesProtected,
            UnexpectedGrants = explicitGrants,
        };
    }

    private static bool DeclaresContainerAndObjectInheritance(FileSystemAccessRule rule) =>
        rule.InheritanceFlags == DataDirectoryAclBaseline.ChildObjectInheritance
        && rule.PropagationFlags == DataDirectoryAclBaseline.NoPropagation;

    /// <summary>授权项的稳定描述（SID + 权限位，语言无关）：报告与日志共用，不翻译主体名称。</summary>
    internal static string Describe(FileSystemAccessRule rule, bool inheritanceMissing) =>
        $"{rule.IdentityReference.Value}:{rule.FileSystemRights}"
        + (inheritanceMissing ? NoInheritanceSuffix : string.Empty);

    /// <summary>基线主体缺少 (OI)(CI) 的后缀标记（报告原样呈现，便于对照 icacls 输出）。</summary>
    internal const string NoInheritanceSuffix = ":no-inherit";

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
