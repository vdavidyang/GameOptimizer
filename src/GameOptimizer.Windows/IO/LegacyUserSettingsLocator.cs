using GameOptimizer.Core.Settings;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 旧版用户级配置（P6 升级迁移）的只读探测：枚举各用户配置文件下的
/// %LocalAppData%\GameOptimizer\games.json —— 旧版 WPF 版按用户存放可写配置的位置
/// （见 P0 报告 §8.1），以及旧版安装目录中随包分发的 games.json 副本（脚本版用户编辑的那份）。
/// 不修改任何文件；无法访问的用户目录跳过，不阻断探测。
/// </summary>
public sealed class LegacyUserSettingsLocator
{
    private readonly string _usersRoot;

    public LegacyUserSettingsLocator()
        : this(DefaultUsersRoot())
    {
    }

    /// <summary>测试或特殊部署可显式指定用户配置文件根目录（如 C:\Users）。</summary>
    public LegacyUserSettingsLocator(string usersRoot) => _usersRoot = usersRoot;

    /// <param name="includeCurrentUser">
    /// 是否附加当前用户的 LocalAppData（域/漫游配置文件的用户目录可能不在 Users 根下）。
    /// 测试使用固定根目录时传 false 以获得确定性结果。
    /// </param>
    /// <param name="installDirectory">
    /// 旧版安装目录（含随包分发的 games.json 副本 —— 脚本版用户直接编辑的就是这一份，
    /// 见 P0 报告 §8.3 的最低优先级来源）。为 null 或文件不存在时不参与合并。
    /// </param>
    public IReadOnlyList<LegacySettingsCandidate> FindCandidates(
        bool includeCurrentUser = true, string? installDirectory = null)
    {
        var results = new List<LegacySettingsCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var profile in EnumerateDirectoriesSafe(_usersRoot))
        {
            AddIfPresent(
                results, seen,
                Path.Combine(profile, "AppData", "Local", "GameOptimizer", "games.json"),
                Path.GetFileName(profile));
        }

        if (includeCurrentUser)
        {
            AddIfPresent(
                results, seen,
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "GameOptimizer", "games.json"),
                Environment.UserName);
        }

        if (!string.IsNullOrWhiteSpace(installDirectory))
        {
            AddIfPresent(results, seen, Path.Combine(installDirectory, "games.json"), "安装目录");
        }

        return results;
    }

    private static void AddIfPresent(
        List<LegacySettingsCandidate> results, HashSet<string> seen, string filePath, string owner)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(owner) || !File.Exists(filePath) || !seen.Add(filePath))
            {
                return;
            }

            results.Add(new LegacySettingsCandidate(filePath, owner, File.GetLastWriteTimeUtc(filePath)));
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

    private static string DefaultUsersRoot()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var parent = string.IsNullOrEmpty(userProfile) ? null : Directory.GetParent(userProfile)?.FullName;
        var systemDriveRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        return parent ?? Path.Combine(systemDriveRoot, "Users");
    }
}
