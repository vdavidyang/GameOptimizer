using System.Security.AccessControl;
using System.Security.Principal;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 数据目录供应结果（ACL-01）。<see cref="Succeeded"/> 只表示"数据目录可用"（存在或已创建）；
/// ACL 是否达标由 <see cref="Acl"/> 的 <see cref="DataDirectoryAclStatus.Hardened"/> 与
/// <see cref="Warnings"/> 如实给出 —— 修不好不阻断回调，但绝不把未加固当成已加固。
/// </summary>
public sealed record ProvisioningResult
{
    public bool Succeeded { get; init; } = true;

    public string? Error { get; init; }

    public bool DirectoryCreated { get; init; }

    /// <summary>本次是否真的改写了目录 DACL（false = 校验后已达标，零写入）。</summary>
    public bool DirectoryAclRepaired { get; init; }

    /// <summary>本次是否真的改写了关键配置文件（games.json）的 DACL。</summary>
    public bool GamesJsonAclRepaired { get; init; }

    /// <summary>修复前的漂移项（ASCII 标记，语言无关），供调用方写日志 / 报告。</summary>
    public IReadOnlyList<string> Drift { get; init; } = [];

    /// <summary>供应 / 修复过程中的问题（读 ACL 失败、写 ACL 失败、文件修复失败等），逐条如实上报。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>修复后的最终状态；未执行检查时为 null（不臆测）。</summary>
    public DataDirectoryAclStatus? Acl { get; init; }

    public bool AclHardened => Acl?.Hardened == true;

    public static ProvisioningResult Failed(string error) => new() { Succeeded = false, Error = error };
}

/// <summary>
/// 数据目录供应（ACL-01）：**每次**调用都校验并修复 —— SYSTEM 与 Administrators 完全控制、
/// Users 只读（禁用继承）、无基线外授权，关键配置文件 games.json 仍继承该目录。
/// <para>计划 §3 P2 的要求是普通用户不可篡改 SYSTEM 回调读取的机器级配置；安装器 icacls 失败时
/// 应用首次运行会重试（这条承诺由本类的"校验 → 修复 → 复核"落实，而不只是"目录不存在才创建"）。
/// 已达标时零写入；修复只收敛到基线且**只收紧不放开**：移除基线外的 Allow 授权、补齐缺失的
/// 基线授权，Deny 规则一律保留——显式 Deny 原样带入，继承 Deny（如上级 GPO 施加）在禁用继承后
/// 回填为显式规则（ACL-02 定案：删除 Deny 等于放开权限，继承 Deny 也不随继承关闭一起消失）。</para>
/// </summary>
public sealed class DataDirectoryProvisioner
{
    private readonly ILogger<DataDirectoryProvisioner>? _logger;
    private readonly IAclWriter _aclWriter;
    private readonly IDataDirectoryAclInspector _inspector;

    public DataDirectoryProvisioner(ILogger<DataDirectoryProvisioner>? logger = null)
        : this(logger, new SystemAclWriter(), new DataDirectoryAclInspector())
    {
    }

    internal DataDirectoryProvisioner(
        ILogger<DataDirectoryProvisioner>? logger,
        IAclWriter aclWriter,
        IDataDirectoryAclInspector inspector)
    {
        _logger = logger;
        _aclWriter = aclWriter;
        _inspector = inspector;
    }

    public ProvisioningResult EnsureDataDirectory(IGameDataLocations locations)
    {
        try
        {
            var created = false;
            if (!Directory.Exists(locations.DataDirectory))
            {
                // ACL-01：以安全描述符一步创建（FileSystemAclExtensions 在创建时就带上 DACL）。
                // 先 CreateDirectory 再 SetAccessControl 会让"创建"与"加固"之间出现继承默认
                // ProgramData ACL 的窗口，这期间写入的文件不会被加固。
                new DirectoryInfo(locations.DataDirectory).Create(CreateHardenedSecurity());
                created = true;
                _logger?.LogInformation("已创建数据目录并加固 ACL：{DataDirectory}", locations.DataDirectory);
            }

            var drift = new List<string>();
            var warnings = new List<string>();
            var directoryRepaired = false;
            var gamesJsonRepaired = false;

            if (!Directory.Exists(locations.LogsDirectory))
            {
                // 日志目录按需继承数据目录的加固 ACL（不单独设 ACL）。建不出来不算供应失败 ——
                // 真正的写入方是日志提供器，它会自己报写入错误；这里只把权限问题提前留痕。
                try
                {
                    Directory.CreateDirectory(locations.LogsDirectory);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "创建日志目录失败：{LogsDirectory}", locations.LogsDirectory);
                    warnings.Add($"logs-directory-failed: {ex.Message}");
                }
            }

            var status = _inspector.Inspect(locations);
            if (!status.QuerySucceeded)
            {
                // 读不到 DACL 就不写（不在"旧状态未知"上改权限），按失败如实上报。
                warnings.Add($"acl-inspection-failed: {status.Error}");
            }
            else if (status.DirectoryExists && !status.DirectoryHardened)
            {
                drift.AddRange(DescribeDrift(status));
                directoryRepaired = TryRepairDirectory(locations.DataDirectory, warnings);

                // 结论按现网复核，而不是按"我们以为写了什么"（并发修复 / 系统规范化都会改变结果）。
                status = _inspector.Inspect(locations);
            }

            if (status.QuerySucceeded && status.GamesJson is { QuerySucceeded: true, Exists: true, Hardened: false })
            {
                if (!status.GamesJson.InheritsFromDirectory)
                {
                    drift.Add("games-json-protected-dacl");
                }

                drift.AddRange(status.GamesJson.UnexpectedGrants.Select(grant => "games-json-explicit-grant " + grant));
                gamesJsonRepaired = TryRepairFile(locations.GamesJsonPath, warnings);
                status = _inspector.Inspect(locations);
            }
            else if (status.QuerySucceeded && !status.GamesJson.QuerySucceeded)
            {
                warnings.Add($"games-json-inspection-failed: {status.GamesJson.Error}");
            }

            return new ProvisioningResult
            {
                Succeeded = true,
                DirectoryCreated = created,
                DirectoryAclRepaired = directoryRepaired,
                GamesJsonAclRepaired = gamesJsonRepaired,
                Drift = drift,
                Warnings = warnings,
                Acl = status,
            };
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "创建数据目录失败：{DataDirectory}", locations.DataDirectory);
            return ProvisioningResult.Failed(ex.Message);
        }
    }

    /// <summary>
    /// 把供应 / 修复结局写进调用方日志（App 与 Worker 共用一份文案）。修复动作、修复前审计与
    /// "修完仍不达标"都必须留痕：静默修复与静默失败同样不可接受。
    /// </summary>
    public static void LogResult(ILogger? logger, ProvisioningResult result, IGameDataLocations locations)
    {
        if (logger is null)
        {
            return;
        }

        if (!result.Succeeded)
        {
            logger.LogError("数据目录供应失败：{Error}（{DataDirectory}）", result.Error, locations.DataDirectory);
            return;
        }

        if (result.DirectoryCreated)
        {
            logger.LogInformation("数据目录已创建并加固 ACL：{DataDirectory}", locations.DataDirectory);
        }

        if (result.DirectoryAclRepaired)
        {
            // 修复前审计：旧 ACL 的漂移项留在日志里，事后能回答"原来给了谁什么权限"。
            logger.LogWarning("数据目录 ACL 未加固，已按基线修复：{DataDirectory}（修复前：{Drift}）",
                locations.DataDirectory, string.Join(", ", result.Drift));
        }

        if (result.GamesJsonAclRepaired)
        {
            logger.LogWarning("关键配置文件 ACL 漂移，已恢复继承数据目录：{Path}", locations.GamesJsonPath);
        }

        foreach (var warning in result.Warnings)
        {
            logger.LogWarning("数据目录 ACL 处理备注：{Note}", warning);
        }

        if (result.Acl is { Hardened: false } acl)
        {
            logger.LogError(
                "数据目录 ACL 仍未达标（普通用户可能仍可改写 SYSTEM 回调读取的配置）：{Detail}",
                DescribeVerdict(acl));
        }
    }

    /// <summary>数据目录加固 ACL：SYSTEM / Administrators 完全控制，Users 只读 / 执行，禁用继承。</summary>
    internal static DirectorySecurity CreateHardenedSecurity()
    {
        var security = new DirectorySecurity();
        // 禁用继承并移除继承的 Allow ACE：默认 ProgramData 允许普通用户创建/改写文件，对本目录过宽。
        // 新建目录以受保护 DACL 一步创建，上级继承 ACE 不参与；已存在目录的继承 Deny 由
        // CreateRepairSecurity 回填（ACL-02）。
        security.SetAccessRuleProtection(true, false);

        foreach (var rule in DataDirectoryAclBaseline.CreateAllowRules())
        {
            security.AddAccessRule(rule);
        }

        return security;
    }

    /// <summary>修复前的漂移项（ASCII 标记）：报告与日志共用同一口径。</summary>
    internal static IReadOnlyList<string> DescribeDrift(DataDirectoryAclStatus status)
    {
        var drift = new List<string>();
        if (!status.InheritanceDisabled)
        {
            drift.Add("inheritance-enabled");
        }

        if (!status.SystemFullControl)
        {
            drift.Add("system-not-full-control");
        }

        if (!status.AdministratorsFullControl)
        {
            drift.Add("administrators-not-full-control");
        }

        if (!status.UsersReadOnly)
        {
            drift.Add("users-not-read-only");
        }

        foreach (var grant in status.UnexpectedGrants)
        {
            drift.Add("unexpected-grant " + grant);
        }

        return drift;
    }

    private bool TryRepairDirectory(string path, List<string> warnings)
    {
        try
        {
            _aclWriter.SetDirectorySecurity(path, CreateRepairSecurity(path));
            _logger?.LogWarning("已按基线修复数据目录 ACL：{DataDirectory}", path);
            return true;
        }
        catch (Exception ex)
        {
            // SetAccessControl 失败时旧 DACL 原样保留 —— 这里只如实上报，不谎称已加固。
            _logger?.LogError(ex, "修复数据目录 ACL 失败（旧 ACL 保持不变）：{DataDirectory}", path);
            warnings.Add($"acl-repair-failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 修复用的 DACL：基线三条授权 + 现网的全部 Deny 规则。Allow 规则一律由基线取代
    /// （继承 Allow 与基线外的显式 Allow 因此消失）；Deny 规则保留——显式 Deny 原样带入，
    /// 继承 Deny 以显式规则回填（ACL-02：禁用继承后继承 ACE 不再生效，不回填等于把继承 Deny 一并删除）。
    /// </summary>
    private static DirectorySecurity CreateRepairSecurity(string path)
    {
        var security = CreateHardenedSecurity();
        var seen = new HashSet<(string Sid, FileSystemRights Rights, InheritanceFlags Inheritance, PropagationFlags Propagation)>();

        foreach (var rule in new DirectoryInfo(path).GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>())
        {
            if (rule.AccessControlType != AccessControlType.Deny)
            {
                continue;
            }

            // 规范化成新的显式规则（继承读回的 rule 不能直接复用），并按主体 / 权限 / 继承声明去重：
            // 显式 Deny 与完全同形的继承 Deny 同时存在时只写一条。
            if (!seen.Add((rule.IdentityReference.Value, rule.FileSystemRights,
                rule.InheritanceFlags, rule.PropagationFlags)))
            {
                continue;
            }

            security.AddAccessRule(new FileSystemAccessRule(
                rule.IdentityReference,
                rule.FileSystemRights,
                rule.InheritanceFlags,
                rule.PropagationFlags,
                AccessControlType.Deny));
        }

        return security;
    }

    private bool TryRepairFile(string path, List<string> warnings)
    {
        try
        {
            var security = new FileInfo(path).GetAccessControl();

            // 恢复继承（受保护 DACL 会一直压过目录后来收紧的基线），并移除全部显式 Allow 授权；
            // 显式 Deny 原样保留（同上：删 Deny 等于放开）。
            security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            foreach (var rule in security
                .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow))
            {
                security.RemoveAccessRule(rule);
            }

            _aclWriter.SetFileSecurity(path, security);
            _logger?.LogWarning("已修复关键配置文件 ACL（恢复继承数据目录）：{Path}", path);
            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "修复关键配置文件 ACL 失败（旧 ACL 保持不变）：{Path}", path);
            warnings.Add($"games-json-repair-failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>最终判定的可读摘要（全部 ASCII：主体 SID + 权限位 + 漂移标记）。</summary>
    private static string DescribeVerdict(DataDirectoryAclStatus acl)
    {
        var parts = new List<string>(DescribeDrift(acl));

        if (!acl.GamesJson.QuerySucceeded)
        {
            parts.Add($"games-json-inspection-failed {acl.GamesJson.Error}");
        }
        else if (acl.GamesJson.Exists)
        {
            if (!acl.GamesJson.InheritsFromDirectory)
            {
                parts.Add("games-json-protected-dacl");
            }

            parts.AddRange(acl.GamesJson.UnexpectedGrants.Select(grant => "games-json-explicit-grant " + grant));
        }

        return parts.Count == 0 ? "unknown" : string.Join(", ", parts);
    }
}

/// <summary>
/// ACL 写入接缝（内部）：让"修复失败必须保留旧 ACL 并如实上报"可以在确定性测试里注入，
/// 不必真的把临时目录的权限改坏。
/// </summary>
internal interface IAclWriter
{
    void SetDirectorySecurity(string path, DirectorySecurity security);

    void SetFileSecurity(string path, FileSecurity security);
}

/// <summary>BCL 实现：直接写 NTFS DACL（本适配器运行在 Windows 上）。</summary>
internal sealed class SystemAclWriter : IAclWriter
{
    public void SetDirectorySecurity(string path, DirectorySecurity security) =>
        new DirectoryInfo(path).SetAccessControl(security);

    public void SetFileSecurity(string path, FileSecurity security) =>
        new FileInfo(path).SetAccessControl(security);
}
