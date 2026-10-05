using System.Security.AccessControl;
using System.Security.Principal;
using GameOptimizer.Core.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Windows.IO;

/// <summary>数据目录创建结果（失败时 Error 非空，调用方如实报告）。</summary>
public sealed record ProvisioningResult(bool Succeeded, string? Error = null)
{
    public static readonly ProvisioningResult Ok = new(true);
}

/// <summary>
/// 数据目录供应：目录缺失时以最小 ACL 创建 —— SYSTEM 与 Administrators 完全控制、
/// Users 只读（禁用继承）。计划 §3 P2 的要求：普通用户不可篡改 SYSTEM 回调读取的机器级配置。
/// 已存在的目录不做改动（安装程序会统一加固 ACL；此处只兜底首次运行场景）。
/// </summary>
public sealed class DataDirectoryProvisioner
{
    private readonly ILogger<DataDirectoryProvisioner>? _logger;

    public DataDirectoryProvisioner(ILogger<DataDirectoryProvisioner>? logger = null) => _logger = logger;

    public ProvisioningResult EnsureDataDirectory(IGameDataLocations locations)
    {
        try
        {
            if (!Directory.Exists(locations.DataDirectory))
            {
                Directory.CreateDirectory(locations.DataDirectory);
                new DirectoryInfo(locations.DataDirectory).SetAccessControl(CreateHardenedSecurity());
                _logger?.LogInformation("已创建数据目录并加固 ACL：{DataDirectory}", locations.DataDirectory);
            }

            if (!Directory.Exists(locations.LogsDirectory))
            {
                Directory.CreateDirectory(locations.LogsDirectory);
            }

            return ProvisioningResult.Ok;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "创建数据目录失败：{DataDirectory}", locations.DataDirectory);
            return new ProvisioningResult(false, ex.Message);
        }
    }

    internal static DirectorySecurity CreateHardenedSecurity()
    {
        var security = new DirectorySecurity();
        // 禁用继承并移除继承的 ACE：默认 ProgramData 允许普通用户创建/改写文件，对本目录过宽。
        security.SetAccessRuleProtection(true, false);

        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        // 普通用户只读（最小 ACL：可查看状态/诊断，不可写入）。
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        return security;
    }
}
