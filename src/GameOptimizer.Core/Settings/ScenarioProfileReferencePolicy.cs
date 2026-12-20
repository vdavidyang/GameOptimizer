namespace GameOptimizer.Core.Settings;

/// <summary>FEAT-45 场景档引用的纯字符串准入规则。</summary>
public static class ScenarioProfileReferencePolicy
{
    public const int MaxLength = 64;

    public static bool IsValid(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return true;
        }

        var trimmed = id.Trim();
        return trimmed.Length <= MaxLength
            && trimmed.IndexOfAny(new[] { (char)92, '/', ':' }) < 0;
    }
}
