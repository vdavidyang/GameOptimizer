using Microsoft.Win32;
using GameOptimizer.Core.Health;

namespace GameOptimizer.Windows.Health;

/// <summary>体检探针的注册表读取作用域（只读）。</summary>
internal enum SystemHealthRegistryHive
{
    CurrentUser,
    LocalMachine,
}

/// <summary>
/// 系统体检的只读注册表访问接缝（FEAT-29）：所有读取**永不抛出** —— 异常折算为
/// <see cref="SystemHealthRegistryRead.Failed"/>，由调用方逐项隔离（一项失败不影响其他项）。
/// 只读打开，不创建键值、不改任何注册表状态；存在性检查也不创建键。
/// </summary>
internal interface ISystemHealthRegistry
{
    /// <summary>
    /// 读取 DWORD 值：不存在 → Absent；存在且可读为整数 → Value；存在但类型 / 内容不可读为整数 → NonNumeric；
    /// 读取异常 → Failed。
    /// </summary>
    SystemHealthRegistryRead ReadDwordValue(SystemHealthRegistryHive hive, string keyPath, string valueName);

    /// <summary>检查子键存在性：存在 → Present；不存在 → Absent；检查异常 → Failed（不创建键）。</summary>
    SystemHealthRegistryRead SubKeyExists(SystemHealthRegistryHive hive, string keyPath);

    /// <summary>检查值存在且内容非空（空字符串 / 空数组视为不存在，如 PendingFileRenameOperations）。</summary>
    SystemHealthRegistryRead NonEmptyValueExists(SystemHealthRegistryHive hive, string keyPath, string valueName);

    /// <summary>统计子键下的值数量（子键不存在按 0 计，不是失败）；失败时 Succeeded=false。</summary>
    DefenderExclusionCounts CountValues(SystemHealthRegistryHive hive, IReadOnlyList<string> keyPaths);
}

/// <summary>真实注册表实现：逐次打开逐次关闭，异常全部折算为失败事实。</summary>
internal sealed class SystemHealthRegistryAccess : ISystemHealthRegistry
{
    public SystemHealthRegistryRead ReadDwordValue(SystemHealthRegistryHive hive, string keyPath, string valueName)
    {
        try
        {
            using var key = Open(hive, keyPath, writable: false);
            if (key is null)
            {
                return SystemHealthRegistryRead.Absent;
            }

            var value = key.GetValue(valueName);
            return value switch
            {
                null => SystemHealthRegistryRead.Absent,
                int number => SystemHealthRegistryRead.Value(number),
                // 32/64 位视图差异或被其他软件写成非标准类型时不猜测：存在但不可读为整数。
                _ => SystemHealthRegistryRead.NonNumeric,
            };
        }
        catch (Exception ex)
        {
            return SystemHealthRegistryRead.Failed(ex.Message);
        }
    }

    public SystemHealthRegistryRead SubKeyExists(SystemHealthRegistryHive hive, string keyPath)
    {
        try
        {
            using var key = Open(hive, keyPath, writable: false);
            return key is null ? SystemHealthRegistryRead.Absent : SystemHealthRegistryRead.Present;
        }
        catch (Exception ex)
        {
            return SystemHealthRegistryRead.Failed(ex.Message);
        }
    }

    public SystemHealthRegistryRead NonEmptyValueExists(SystemHealthRegistryHive hive, string keyPath, string valueName)
    {
        try
        {
            using var key = Open(hive, keyPath, writable: false);
            if (key is null)
            {
                return SystemHealthRegistryRead.Absent;
            }

            return HasContent(key.GetValue(valueName))
                ? SystemHealthRegistryRead.Present
                : SystemHealthRegistryRead.Absent;
        }
        catch (Exception ex)
        {
            return SystemHealthRegistryRead.Failed(ex.Message);
        }
    }

    public DefenderExclusionCounts CountValues(SystemHealthRegistryHive hive, IReadOnlyList<string> keyPaths)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var keyPath in keyPaths)
            {
                using var key = Open(hive, keyPath, writable: false);
                counts[keyPath] = key?.GetValueNames().Length ?? 0;
            }

            return new DefenderExclusionCounts
            {
                Paths = CountOf(counts, "Paths"),
                Extensions = CountOf(counts, "Extensions"),
                Processes = CountOf(counts, "Processes"),
            };
        }
        catch (Exception ex)
        {
            return new DefenderExclusionCounts { Succeeded = false, Error = ex.Message };
        }
    }

    /// <summary>按子键名尾部（Paths / Extensions / Processes）取计数；缺失按 0。</summary>
    private static int CountOf(Dictionary<string, int> counts, string leaf) =>
        counts.FirstOrDefault(item => item.Key.EndsWith("\\" + leaf, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>REG_MULTI_SZ / REG_SZ 的"有内容"判定：空串与空数组视为无内容。</summary>
    private static bool HasContent(object? value) => value switch
    {
        null => false,
        string text => text.Length > 0,
        string[] entries => entries.Length > 0,
        _ => true,
    };

    private static RegistryKey? Open(SystemHealthRegistryHive hive, string keyPath, bool writable)
    {
        var root = hive == SystemHealthRegistryHive.CurrentUser ? Registry.CurrentUser : Registry.LocalMachine;
        return root.OpenSubKey(keyPath, writable);
    }
}
