using GameOptimizer.Core.IO;
using GameOptimizer.Core.Repair;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 健康中心的 ACL 修复端口实现（FEAT-05）：委托数据目录供应器的"校验 → 修复 → 复核"路径
/// （ACL-01 —— 已达标零写入，修复失败旧 DACL 原样保留并如实上报），把供应结果映射为 Core 的修复结果。
/// 本适配器只做映射，不引入新的 ACL 语义。
/// </summary>
public sealed class DataDirectoryAclRepairer : IDataDirectoryAclRepairer
{
    private readonly DataDirectoryProvisioner _provisioner;

    public DataDirectoryAclRepairer(DataDirectoryProvisioner? provisioner = null) =>
        _provisioner = provisioner ?? new DataDirectoryProvisioner();

    public DataDirectoryRepairResult Repair(IGameDataLocations locations)
    {
        var result = _provisioner.EnsureDataDirectory(locations);
        if (!result.Succeeded)
        {
            return DataDirectoryRepairResult.Fail(result.Error ?? "数据目录供应失败");
        }

        return new DataDirectoryRepairResult(
            result.Succeeded,
            result.DirectoryCreated,
            result.DirectoryAclRepaired,
            result.GamesJsonAclRepaired,
            result.Drift,
            result.Warnings,
            result.Acl,
            result.Error);
    }
}
