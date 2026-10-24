using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.IO;

namespace GameOptimizer.Core.Repair;

/// <summary>
/// 数据目录 ACL 的一次修复结果（由 Windows 适配器从 <c>ProvisioningResult</c> 映射而来）：
/// <see cref="Succeeded"/> 只表示数据目录可用；ACL 是否达标由 <see cref="AclAfter"/> 如实给出。
/// </summary>
public sealed record DataDirectoryRepairResult(
    bool Succeeded,
    bool DirectoryCreated,
    bool DirectoryAclRepaired,
    bool GamesJsonAclRepaired,
    IReadOnlyList<string> Drift,
    IReadOnlyList<string> Warnings,
    DataDirectoryAclStatus? AclAfter,
    string? Error)
{
    public static DataDirectoryRepairResult Fail(string error) =>
        new(false, false, false, false, [], [], null, error);
}

/// <summary>
/// 修复数据目录 ACL 的端口（FEAT-05）：实现位于 GameOptimizer.Windows，
/// 委托数据目录供应器的同一条"校验 → 修复 → 复核"路径（ACL-01）—— 已达标零写入，
/// 修复失败时旧 DACL 原样保留并如实上报。Core 侧不感知注册表 / ACL 的平台细节。
/// </summary>
public interface IDataDirectoryAclRepairer
{
    DataDirectoryRepairResult Repair(IGameDataLocations locations);
}
