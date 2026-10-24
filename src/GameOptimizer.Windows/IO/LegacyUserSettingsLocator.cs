using GameOptimizer.Core.Settings;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 旧版用户级配置（P6 升级迁移）的只读探测：枚举各用户配置文件下的
/// %LocalAppData%\GameOptimizer\games.json —— 旧版 WPF 版按用户存放可写配置的位置
/// （见 P0 报告 §8.1），以及旧版安装目录中随包分发的 games.json 副本（脚本版用户编辑的那份）。
/// 不修改任何文件；无法访问的用户目录跳过，不阻断探测。
/// SEC-02：默认只返回**可信来源**（当前用户 + 安装目录）；其他本地用户的副本需要调用方显式开启，
/// 且探测只收集路径 / 属主 / 时间等元数据 —— 是否读取内容由导入器的信任边界决定。
/// </summary>
public sealed class LegacyUserSettingsLocator
{
    private readonly string _usersRoot;
    private readonly string _currentUserConfigPath;

    public LegacyUserSettingsLocator()
        : this(DefaultUsersRoot(), CurrentUserConfigPath())
    {
    }

    /// <summary>测试或特殊部署可显式指定用户配置文件根目录（如 C:\Users）。</summary>
    public LegacyUserSettingsLocator(string usersRoot)
        : this(usersRoot, CurrentUserConfigPath())
    {
    }

    /// <summary>
    /// 测试接缝：显式指定"当前用户配置路径"，使来源判定（当前用户 / 其他用户）可确定性验证，
    /// 不必依赖真实机器的 <c>%LocalAppData%</c>。
    /// </summary>
    internal LegacyUserSettingsLocator(string usersRoot, string currentUserConfigPath)
    {
        _usersRoot = usersRoot;
        _currentUserConfigPath = currentUserConfigPath;
    }

    /// <param name="includeCurrentUser">
    /// 是否附加当前用户的 LocalAppData（域/漫游配置文件的用户目录可能不在 Users 根下）。
    /// 测试使用固定根目录时传 false 以获得确定性结果。
    /// </param>
    /// <param name="installDirectory">
    /// 旧版安装目录（含随包分发的 games.json 副本 —— 脚本版用户直接编辑的就是这一份，
    /// 见 P0 报告 §8.3 的最低优先级来源）。为 null 或文件不存在时不参与合并。
    /// </param>
    /// <param name="includeOtherUserProfiles">
    /// 是否返回其他本地用户的副本（SEC-02）。默认 <c>false</c>：只有当前用户与安装目录属于可信来源。
    /// 开启时同样只收集元数据（不读内容），供调用方列出"待确认来源"；这些来源能否合并由
    /// <see cref="LegacyUserSettingsImporter.Import"/> 的显式确认开关决定。
    /// </param>
    public IReadOnlyList<LegacySettingsCandidate> FindCandidates(
        bool includeCurrentUser = true,
        string? installDirectory = null,
        bool includeOtherUserProfiles = false)
    {
        var results = new List<LegacySettingsCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var profile in EnumerateDirectoriesSafe(_usersRoot))
        {
            var filePath = Path.Combine(profile, "AppData", "Local", "GameOptimizer", "games.json");
            var source = IsCurrentUserConfig(filePath)
                ? LegacySettingsSource.CurrentUser
                : LegacySettingsSource.OtherUserProfile;

            if (source == LegacySettingsSource.OtherUserProfile && !includeOtherUserProfiles)
            {
                continue;
            }

            AddIfPresent(results, seen, filePath, Path.GetFileName(profile), source);
        }

        if (includeCurrentUser)
        {
            AddIfPresent(
                results, seen,
                _currentUserConfigPath,
                Environment.UserName,
                LegacySettingsSource.CurrentUser);
        }

        if (!string.IsNullOrWhiteSpace(installDirectory))
        {
            AddIfPresent(
                results, seen,
                Path.Combine(installDirectory, "games.json"),
                "安装目录",
                LegacySettingsSource.InstallDirectory);
        }

        return results;
    }

    /// <summary>该路径是否就是当前用户的配置文件（域 / 漫游配置文件的 profile 目录可能不在 Users 根下）。</summary>
    private bool IsCurrentUserConfig(string filePath) =>
        !string.IsNullOrEmpty(_currentUserConfigPath)
        && string.Equals(filePath, _currentUserConfigPath, StringComparison.OrdinalIgnoreCase);

    private static void AddIfPresent(
        List<LegacySettingsCandidate> results,
        HashSet<string> seen,
        string filePath,
        string owner,
        LegacySettingsSource source)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(owner) || !File.Exists(filePath) || !seen.Add(filePath))
            {
                return;
            }

            results.Add(new LegacySettingsCandidate(
                filePath, owner, File.GetLastWriteTimeUtc(filePath), source));
        }
        catch (Exception)
        {
            // 单个用户目录不可访问（权限/竞态）时跳过，其余候选继续。
        }
    }

    private static IEnumerable<string> EnumerateDirectoriesSafe(string root)
    {
        try
        {
            return Directory.Exists(root) ? Directory.EnumerateDirectories(root) : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static string CurrentUserConfigPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameOptimizer", "games.json");

    private static string DefaultUsersRoot()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var parent = string.IsNullOrEmpty(userProfile) ? null : Directory.GetParent(userProfile)?.FullName;
        var systemDriveRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        return parent ?? Path.Combine(systemDriveRoot, "Users");
    }
}
