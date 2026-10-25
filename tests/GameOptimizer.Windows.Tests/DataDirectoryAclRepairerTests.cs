using System.Security.AccessControl;
using GameOptimizer.Core.IO;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 健康中心 ACL 修复端口的适配器回归（FEAT-05）：<see cref="DataDirectoryAclRepairer"/> 只做
/// ProvisioningResult → Core 修复结果的映射，修复语义本身由供应器用例（ACL-01）锁定。
/// 这里锁定三类映射：漂移被修复并如实携带复核状态、已达标零写入、供应失败如实失败。
/// 每个用例只在自建临时目录上操作（清理时先恢复继承再删除）。
/// </summary>
public sealed class DataDirectoryAclRepairerTests
{
    [Fact]
    public void Repair_DriftedDirectory_RestoresBaselineAndMapsPostState()
    {
        using var locations = new TempLocations();
        Directory.CreateDirectory(locations.DataDirectory);
        Assert.False(new DataDirectoryAclInspector().Inspect(locations).DirectoryHardened);

        var result = new DataDirectoryAclRepairer().Repair(locations);

        Assert.True(result.Succeeded);
        Assert.False(result.DirectoryCreated);
        Assert.True(result.DirectoryAclRepaired);
        Assert.False(result.GamesJsonAclRepaired);
        Assert.NotNull(result.AclAfter);
        Assert.True(result.AclAfter!.Hardened, "修复后复核仍未达标");
        Assert.Contains("inheritance-enabled", result.Drift);
    }

    [Fact]
    public void Repair_HardenedDirectory_ReportsZeroWrite()
    {
        using var locations = new TempLocations();
        var provisioner = new DataDirectoryProvisioner();
        Assert.True(provisioner.EnsureDataDirectory(locations).AclHardened);

        var result = new DataDirectoryAclRepairer().Repair(locations);

        Assert.True(result.Succeeded);
        Assert.False(result.DirectoryCreated);
        Assert.False(result.DirectoryAclRepaired);
        Assert.True(result.AclAfter!.Hardened);
    }

    [Fact]
    public void Repair_UnprovidablePath_MapsFailure()
    {
        var locations = new TempLocations(invalidRoot: true);

        var result = new DataDirectoryAclRepairer().Repair(locations);

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
        Assert.Null(result.AclAfter);
    }

    /// <summary>自建临时根目录（可注入非法路径形态驱动供应失败）。</summary>
    private sealed class TempLocations(bool invalidRoot = false) : IGameDataLocations, IDisposable
    {
        private readonly ProgramDataLocations _locations = new(
            invalidRoot
                ? $"{Path.GetTempPath()}GameOptimizer.AclRepair.<>|{Guid.NewGuid():N}"
                : Path.Combine(Path.GetTempPath(), $"GameOptimizer.AclRepair.{Guid.NewGuid():N}"));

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

            // 硬化目录禁止普通删除：先恢复继承再删（与供应器测试的清理一致）。
            var directory = new DirectoryInfo(DataDirectory);
            var security = directory.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            directory.SetAccessControl(security);
            Directory.Delete(DataDirectory, recursive: true);
        }
    }
}
