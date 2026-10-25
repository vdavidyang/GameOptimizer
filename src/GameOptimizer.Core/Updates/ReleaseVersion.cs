namespace GameOptimizer.Core.Updates;

/// <summary>
/// 发布标签的版本解析口径（FEAT-10）：容忍一个前导 v / V（GitHub 标签惯例），
/// 其余必须是可比较的版本号（如 <c>v1.2.3</c> / <c>1.2.3</c>；<c>main</c> 等分支标签不可比较）。
/// 适配器用它筛选发布列表，用例用同一口径复核，避免两处判定漂移。
/// </summary>
public static class ReleaseVersion
{
    public static bool TryParseTag(string? tag, out Version version)
    {
        version = new Version();
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        var trimmed = tag.Trim();
        if (trimmed.Length > 1 && (trimmed[0] == 'v' || trimmed[0] == 'V'))
        {
            trimmed = trimmed[1..];
        }

        return Version.TryParse(trimmed, out version!);
    }
}
