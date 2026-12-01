namespace GameOptimizer.Core.Settings;

/// <summary>
/// 进程身份约束（FEAT-18）：配置条目可选的安装目录约束。约束存在时，运行时优化在改变
/// 优先级 / 亲和性之前先核对目标进程的映像路径 —— 位于约束目录内（含子目录）才优化；
/// 映像路径不可读或不匹配时跳过该进程并如实留痕，**绝不静默退化为按进程名优化**。
/// <para>纯字符串运算，Core 保持零 Windows 依赖；映像路径查询由 Windows 适配器实现
/// （<c>GameOptimizer.Core.Optimization.IProcessIdentityVerifier</c> 端口）。</para>
/// <para>IFEO 边界（写实，不得含糊）：Windows IFEO 本身按映像名生效，身份约束不能把 IFEO 键
/// 变成"路径专属"—— 约束只阻止不符合约束的**运行时**优化，同名进程仍会读取同一 IFEO 键。
/// 配置页与文档必须如实说明这一点。</para>
/// <para>比较语义（匹配与校验共用一份归一化，不可能漂移）：大小写不敏感；目录边界对齐
/// （<c>C:\Games\X</code> 不匹配 <c>C:\Games\XEvil\game.exe</code>）；正斜杠归一为反斜杠；
/// 尾部分隔符在比较前剥离；约束值与映像路径都不做存在性假设（映像可能来自已卸载的目录）。</para>
/// </summary>
public static class ProcessIdentityPolicy
{
    /// <summary>安装目录约束的实用上限（Windows MAX_PATH 上限放宽一倍，贴边路径不值得支持）。</summary>
    public const int MaxInstallRootLength = 512;

    /// <summary>约束值是否合法：null / 空白 = 无约束（合法）；其余必须是绝对路径形态、不含非法字符与通配符。</summary>
    public static bool IsValidInstallRoot(string? installRoot)
    {
        if (!TryNormalizeRoot(installRoot, out var normalized))
        {
            return false;
        }

        return normalized is null || IsAbsoluteRooted(normalized);
    }

    /// <summary>
    /// 约束值不允许时的明确原因（保存入口直接展示）；无约束或合法时返回 null。
    /// 不用泛化的"条目无效"掩盖配置错误 —— 约束写错等于该游戏永远不被优化，必须当场指出。
    /// </summary>
    public static string? DescribeRejection(string? installRoot)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
        {
            return null;
        }

        if (!TryNormalizeRoot(installRoot, out var normalized))
        {
            var trimmedLength = installRoot.Trim().Length;
            return trimmedLength > MaxInstallRootLength
                ? $"安装目录约束超长（{trimmedLength} 字符，上限 {MaxInstallRootLength}）"
                : $"安装目录约束不合法：{installRoot.Trim()}（不得包含路径非法字符或通配符）";
        }

        if (normalized is null || IsAbsoluteRooted(normalized))
        {
            return null;
        }

        return $"安装目录约束必须是绝对路径（如 C:\\Games\\MyGame）：{installRoot.Trim()}";
    }

    /// <summary>
    /// 映像路径是否满足安装目录约束：<see cref="installRoot"/> 为 null / 空 = 无约束（恒匹配）；
    /// 否则映像路径必须位于约束目录内（含子目录，目录边界对齐）。比较大小写不敏感、
    /// 正斜杠归一、尾部分隔符剥离 —— 归一化与 <see cref="IsValidInstallRoot"/> 共用同一实现。
    /// SEC-07：非法约束（保存入口本应拒绝，但快照 / 手工构造的内存条目可绕过）一律**不命中** ——
    /// fail-closed，与 <see cref="TryNormalizeRoot"/> 的注释契约一致；绝不因约束不可用而退化为按进程名优化。
    /// </summary>
    public static bool MatchesInstallRoot(string? installRoot, string? imageFullPath)
    {
        if (!TryNormalizeRoot(installRoot, out var root))
        {
            return false;
        }

        if (root is null)
        {
            return true;
        }

        // 相对路径约束（含形如 C:relative 的形态）在运行时同样不命中：约束语义要求绝对目录。
        if (!IsAbsoluteRooted(root))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(imageFullPath)
            || !TryNormalizeRoot(imageFullPath, out var image)
            || image is null
            || !IsAbsoluteRooted(image))
        {
            return false;
        }

        // 目录边界对齐：约束目录本身或其子树内的映像都算命中；前缀命中但越出目录边界（XEvil）不算。
        return image.Equals(root, StringComparison.OrdinalIgnoreCase)
            || image.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 两个身份约束是否语义等价（SET-07 的配置语义相等单点）：null / 空白 = 无约束；
    /// 其余按与匹配相同的归一化比较（去两端空白、正斜杠归一、尾部分隔符剥离、大小写不敏感）。
    /// 非法值（保存入口本应拒绝，手工条目可绕过）退化为逐字比较，不把两个不同的非法值说成等价。
    /// </summary>
    public static bool AreEquivalentRoots(string? left, string? right)
    {
        if (!TryNormalizeRoot(left, out var normalizedLeft) || !TryNormalizeRoot(right, out var normalizedRight))
        {
            return string.Equals(left, right, StringComparison.Ordinal);
        }

        return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 归一化：去两端空白、正斜杠归一为反斜杠、剥尾部分隔符；结果为空返回 null（= 无约束）。
    /// 返回 false 表示值不可用（含非法路径字符、通配符、引号或超长）—— 保存入口拒绝、
    /// 运行时按不匹配处理（手工编辑 games.json 也不能绕过校验语义）。
    /// </summary>
    private static bool TryNormalizeRoot(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var trimmed = value.Trim().Replace('/', '\\').TrimEnd('\\');
        if (trimmed.Length == 0)
        {
            return true;
        }

        if (trimmed.Length > MaxInstallRootLength || ContainsInvalidRootChars(trimmed))
        {
            return false;
        }

        normalized = trimmed;
        return true;
    }

    /// <summary>
    /// 目录约束的显式非法字符集（不取自 <see cref="Path.GetInvalidPathChars"/> —— 其取值随平台变化，
    /// Core 需要确定性；引号 / 重定向符 / 通配符 / 控制字符都不允许出现在安装目录里）。
    /// </summary>
    private static bool ContainsInvalidRootChars(string trimmed) =>
        trimmed.IndexOfAny(['"', '<', '>', '|', '*', '?']) >= 0
        || trimmed.Any(char.IsControl);

    /// <summary>绝对路径形态：以盘符（<c>X:\</c> 或 <c>X:</c> 相对当前目录的形态一律要求带分隔符）或 UNC 根开头。</summary>
    private static bool IsAbsoluteRooted(string normalized)
    {
        var rootedByDrive = normalized.Length >= 3
            && char.IsAsciiLetter(normalized[0])
            && normalized[1] == ':'
            && normalized[2] == '\\';
        var rootedByUnc = normalized.StartsWith(@"\\", StringComparison.Ordinal);
        return rootedByDrive || rootedByUnc;
    }
}
