using System.Security.AccessControl;
using System.Security.Principal;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 数据目录加固基线的唯一来源（ACL-02）：SYSTEM / Administrators 完全控制、Users 只读 / 执行，
/// 三个主体都声明 <c>(OI)(CI)</c> 子对象继承。供应器按它构造 DACL，检查器按它判定达标 ——
/// 此前两处各写一份同一组 SID 与继承标志，只靠测试对齐，存在维护漂移面。
/// </summary>
internal static class DataDirectoryAclBaseline
{
    internal static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);

    internal static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    internal static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    /// <summary>
    /// 基线 ACE 声明 <c>(OI)(CI)</c>：缺了它子对象（games.json / logs / snapshots）就收不到加固 ACE。
    /// </summary>
    internal const InheritanceFlags ChildObjectInheritance =
        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    internal const PropagationFlags NoPropagation = PropagationFlags.None;

    /// <summary>基线 Allow 规则（顺序固定：SYSTEM、Administrators、Users）。</summary>
    internal static FileSystemAccessRule[] CreateAllowRules() =>
    [
        new FileSystemAccessRule(
            System,
            FileSystemRights.FullControl,
            ChildObjectInheritance,
            NoPropagation,
            AccessControlType.Allow),
        new FileSystemAccessRule(
            Administrators,
            FileSystemRights.FullControl,
            ChildObjectInheritance,
            NoPropagation,
            AccessControlType.Allow),
        // 普通用户只读（最小 ACL：可查看状态/诊断，不可写入）。
        new FileSystemAccessRule(
            Users,
            FileSystemRights.ReadAndExecute,
            ChildObjectInheritance,
            NoPropagation,
            AccessControlType.Allow),
    ];
}
