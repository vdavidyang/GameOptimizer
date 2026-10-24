using System.Text.RegularExpressions;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Status;
using Microsoft.Win32;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>PerfOptions 单个注册表值的原始快照（值、类型；不存在则为 null）。</summary>
internal sealed record RegistryValueSnapshot(object Value, RegistryValueKind Kind);

/// <summary>空壳键清理结局（IFEO-02）：如实区分删除、已不存在、非空保留与"检查后删除前被他人重建"的跳过。</summary>
internal enum EmptyShellCleanupOutcome
{
    /// <summary>键存在且为空壳，已删除。</summary>
    Deleted,

    /// <summary>键已不存在（被外部删除），未做任何修改。</summary>
    AlreadyAbsent,

    /// <summary>键含子键或值（非空壳），按所有权边界保留，未做任何修改。</summary>
    NotEmpty,

    /// <summary>检查后删除前他人写入子键，删除被拒；按"已被他人重建"跳过，不视为恢复失败。</summary>
    RebuiltByOthers,
}

/// <summary>写入前记录的 PerfOptions 原始状态（键与两个目标值的存在性）。</summary>
internal sealed record PerfOptionsSnapshot
{
    public bool ProcessKeyExists { get; init; }
    public bool PerfOptionsKeyExists { get; init; }
    public RegistryValueSnapshot? Cpu { get; init; }
    public RegistryValueSnapshot? Io { get; init; }
}

/// <summary>
/// IFEO 优先级存储（HKLM\...\Image File Execution Options\&lt;进程&gt;\PerfOptions）。
/// 所有权边界（P1 定稿语义）：
/// - Set 前把原始值/类型/存在性记入 HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup（已有备份保留最初记录）；
/// - Remove 仅恢复/移除本工具写入的 CpuPriorityClass、IoPriority 两个值，按备份精确还原注册表类型；
/// - 仅当键由本工具创建（原始不存在）且现已为空时删除键；绝不递归删除整个进程键，
///   以保留 Debugger、GlobalFlag 等其他工具写入的值；无备份记录时返回 NotOwned 不做任何修改。
/// </summary>
/// <remarks>
/// 注册表访问面收敛为 <see cref="IIfeoRegistryRoot"/> 可替换接缝（评审 TEST-03），
/// 决策逻辑提取为 internal static 纯函数，由 IfeoPriorityStoreTests 以内存注册表替身
/// 在不触碰真实注册表的前提下锁定"写入 → 快照 → 还原 → 备份清理"全链路；
/// 真实实现 <see cref="IfeoRegistryAccess"/> 逐方法委托 Microsoft.Win32，语义不变。
/// </remarks>
public sealed class IfeoPriorityStore : IProcessPriorityStore
{
    private const string IfeoRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const string BackupRoot = @"SOFTWARE\GameOptimizer\PerfOptionsBackup";
    private const string CpuPriorityValueName = "CpuPriorityClass";
    private const string IoPriorityValueName = "IoPriority";

    private readonly IIfeoRegistryRoot _registry;

    public IfeoPriorityStore()
        : this(new IfeoRegistryAccess())
    {
    }

    /// <summary>测试接缝：注入可替换的注册表访问实现，确定性验证全链路（不触真实注册表）。</summary>
    internal IfeoPriorityStore(IIfeoRegistryRoot registry) => _registry = registry;

    /// <summary>
    /// 查询进程的 IFEO 优先级现网事实（IFEO-01）：两值的存在性与实际值、本工具快照备份是否存在。
    /// 所有权归类（Owned / Drift / Foreign / Missing）需要与当前配置比对，由 Core 用例
    /// （<see cref="GameOptimizer.Core.Status.GamePriorityStatus.Classify"/>）完成，适配器只提供事实。
    /// </summary>
    public GamePriorityStatus GetPriorityState(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return new GamePriorityStatus { Process = processName };
        }

        if (ContainsIllegalKeyNameChars(processName))
        {
            return new GamePriorityStatus
            {
                Process = processName,
                QuerySucceeded = false,
                Error = "进程名包含注册表键非法字符，已拒绝查询",
            };
        }

        var (cpuPresent, ioPresent, cpuValue, ioValue) = ReadPerfOptionsFacts(processName);
        return new GamePriorityStatus
        {
            Process = processName,
            CpuPresent = cpuPresent,
            IoPresent = ioPresent,
            CpuValue = cpuValue,
            IoValue = ioValue,
            OwnedBackup = BackupKeyExists(processName),
        };
    }

    public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return OperationResult.Fail("进程名不得为空");
        }

        if (ContainsIllegalKeyNameChars(processName))
        {
            return OperationResult.Fail("进程名包含注册表键非法字符，已拒绝写入");
        }

        try
        {
            // 写入前记录原始状态（已有备份则保留最初记录，避免把"我们写的值"当成原始值）。
            var snapshot = ReadSnapshot(processName);
            SaveSnapshot(processName, snapshot);

            using var perfKey = CreatePerfOptionsWritable(processName)
                ?? throw new InvalidOperationException($"无法打开或创建 {processName}\\PerfOptions");
            perfKey.SetValue(CpuPriorityValueName, (int)cpu, RegistryValueKind.DWord);
            perfKey.SetValue(IoPriorityValueName, (int)io, RegistryValueKind.DWord);
            return OperationResult.Ok;
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"写入 IFEO 优先级失败：{ex.Message}");
        }
    }

    public PriorityRemovalResult RemovePriority(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return PriorityRemovalResult.Fail("进程名不得为空");
        }

        if (ContainsIllegalKeyNameChars(processName))
        {
            return PriorityRemovalResult.Fail("进程名包含注册表键非法字符，已拒绝操作");
        }

        try
        {
            var backup = ReadPersistedSnapshot(processName);
            if (backup is null)
            {
                // 无本工具的设置记录：绝不递归删除他人的 IFEO 键/值（幂等无操作，不算失败）。
                return PriorityRemovalResult.NotOwned;
            }

            using var perfKey = OpenPerfOptionsWritableIfExisting(processName);
            if (perfKey is not null)
            {
                RestoreValue(perfKey, CpuPriorityValueName, backup.Cpu);
                RestoreValue(perfKey, IoPriorityValueName, backup.Io);
            }

            // 仅清理本工具创建（原始不存在）的键，且只在完全为空时删除；他人内容一律保留。
            // 并发重建（检查后删除前出现子键）由 DeleteKeyIfEmpty 按跳过区分，不折算为恢复失败（IFEO-02）。
            var processPath = $@"{IfeoRoot}\{processName}";
            var perfPath = $@"{processPath}\PerfOptions";
            foreach (var path in GetEmptyShellCleanupPaths(backup, processPath, perfPath))
            {
                _ = DeleteKeyIfEmpty(path);
            }

            DeleteBackupKey(processName);
            return PriorityRemovalResult.Removed;
        }
        catch (Exception ex)
        {
            return PriorityRemovalResult.Fail($"恢复 IFEO 优先级失败：{ex.Message}");
        }
    }

    /// <summary>注册表键名合法性判定：含文件系统路径样式或注册表键非法字符的进程名一律拒绝。</summary>
    internal static bool ContainsIllegalKeyNameChars(string name) =>
        name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0;

    /// <summary>注册表键名清洗（仅用于备份键命名；沿用旧版实现的清洗规则）。</summary>
    internal static string GetSafeKeyName(string name) =>
        Regex.Replace(name, @"[\\/:*?""<>|]", "_");

    /// <summary>快照对比（保存决策）：备份键已存在时保留最初记录，不把本工具已写入的值当成原始值。</summary>
    internal static bool ShouldSaveSnapshot(bool backupKeyExists) => !backupKeyExists;

    /// <summary>注册表类型名解析（恢复映射）：无法识别的类型名按 String 还原（兼容旧版备份）。</summary>
    internal static RegistryValueKind ParseValueKind(string? kindText) =>
        Enum.TryParse<RegistryValueKind>(kindText, out var parsed) ? parsed : RegistryValueKind.String;

    /// <summary>
    /// 恢复值与注册表类型的映射（备份记录 → 快照）：未记录存在或原始值缺失按"不存在"还原；
    /// 类型名经 <see cref="ParseValueKind"/> 解析。
    /// </summary>
    internal static RegistryValueSnapshot? MapPersistedValue(bool exists, object? rawValue, string? kindText)
    {
        if (!exists || rawValue is null)
        {
            return null;
        }

        return new RegistryValueSnapshot(rawValue, ParseValueKind(kindText));
    }

    /// <summary>空壳键判定：不含任何子键与值的键才是本工具可清理的空壳。</summary>
    internal static bool IsEmptyShell(int subKeyCount, int valueCount) => subKeyCount == 0 && valueCount == 0;

    /// <summary>备份键集合计算：优先取备份键内记录的原始进程名；旧版（PowerShell）备份无该值时回退清洗后的键名。</summary>
    internal static string ResolveBackedUpProcessName(string backupKeyName, string? recordedProcessName) =>
        string.IsNullOrWhiteSpace(recordedProcessName) ? backupKeyName : recordedProcessName;

    /// <summary>
    /// 仅删两值的键范围判定：按备份记录的存在性给出 Remove 可尝试清空的键路径（有序，
    /// 每路径只尝试一次（IFEO-02 去重）；路径仅在"完全为空"时才会被删除）。
    /// </summary>
    internal static IReadOnlyList<string> GetEmptyShellCleanupPaths(
        PerfOptionsSnapshot backup, string processPath, string perfPath)
    {
        List<string> paths = [];
        if (!backup.PerfOptionsKeyExists || !backup.ProcessKeyExists)
        {
            paths.Add(perfPath);
        }

        if (!backup.ProcessKeyExists)
        {
            paths.Add(processPath);
        }

        return paths;
    }

    private IRegistryKeyHandle? OpenPerfOptionsForRead(string processName)
    {
        using var processKey = _registry.OpenSubKey($@"{IfeoRoot}\{processName}", writable: false);
        return processKey?.OpenSubKey("PerfOptions", writable: false);
    }

    /// <summary>读取 PerfOptions 两值的存在性与实际值（PerfOptions 键不存在视为两值都不存在）。</summary>
    private (bool CpuPresent, bool IoPresent, int? CpuValue, int? IoValue) ReadPerfOptionsFacts(string processName)
    {
        using var perfKey = OpenPerfOptionsForRead(processName);
        if (perfKey is null)
        {
            return (false, false, null, null);
        }

        var cpu = ReadValueFact(perfKey, CpuPriorityValueName);
        var io = ReadValueFact(perfKey, IoPriorityValueName);
        return (cpu.Present, io.Present, cpu.Value, io.Value);
    }

    /// <summary>单值事实：存在性 + 整数值（DWord）；其他注册表类型只记存在性，值按不可比处理。</summary>
    internal static (bool Present, int? Value) ReadValueFact(IRegistryKeyHandle key, string valueName)
    {
        var raw = key.GetValue(valueName);
        return raw is null ? (false, null) : (true, raw is int value ? value : null);
    }

    /// <summary>本工具是否记录过该进程的 IFEO 快照（RemovePriority 的 NotOwned 依据同一备份键）。</summary>
    private bool BackupKeyExists(string processName)
    {
        using var backupKey = _registry.OpenSubKey($@"{BackupRoot}\{GetSafeKeyName(processName)}", writable: false);
        return backupKey is not null;
    }

    /// <summary>打开（必要时创建）PerfOptions 键供写入；进程键同样按需创建。</summary>
    private IRegistryKeyHandle? CreatePerfOptionsWritable(string processName)
    {
        using var processKey = _registry.CreateSubKey($@"{IfeoRoot}\{processName}", writable: true);
        return processKey.CreateSubKey("PerfOptions", writable: true);
    }

    /// <summary>PerfOptions 键已存在时以可写方式打开；不存在返回 null（Remove 不得凭空创建）。</summary>
    private IRegistryKeyHandle? OpenPerfOptionsWritableIfExisting(string processName)
    {
        using var processKey = _registry.OpenSubKey($@"{IfeoRoot}\{processName}", writable: true);
        return processKey?.OpenSubKey("PerfOptions", writable: true);
    }

    /// <summary>键存在性探测：探测句柄用毕即释，不在"OpenSubKey(...) is not null"形态中泄漏注册表句柄（RES-01）。</summary>
    private bool KeyExists(string path)
    {
        using var key = _registry.OpenSubKey(path, writable: false);
        return key is not null;
    }

    private PerfOptionsSnapshot ReadSnapshot(string processName)
    {
        var processKeyExists = KeyExists($@"{IfeoRoot}\{processName}");
        using var perfKey = OpenPerfOptionsForRead(processName);
        if (perfKey is null)
        {
            return new PerfOptionsSnapshot { ProcessKeyExists = processKeyExists, PerfOptionsKeyExists = false };
        }

        return new PerfOptionsSnapshot
        {
            ProcessKeyExists = processKeyExists,
            PerfOptionsKeyExists = true,
            Cpu = ReadValue(perfKey, CpuPriorityValueName),
            Io = ReadValue(perfKey, IoPriorityValueName),
        };
    }

    private static RegistryValueSnapshot? ReadValue(IRegistryKeyHandle key, string valueName)
    {
        var value = key.GetValue(valueName);
        if (value is null)
        {
            return null;
        }

        RegistryValueKind kind;
        try
        {
            kind = key.GetValueKind(valueName);
        }
        catch (Exception)
        {
            kind = RegistryValueKind.String;
        }

        return new RegistryValueSnapshot(value, kind);
    }

    private static void RestoreValue(IRegistryKeyHandle key, string valueName, RegistryValueSnapshot? snapshot)
    {
        if (snapshot is not null)
        {
            key.SetValue(valueName, snapshot.Value, snapshot.Kind);
        }
        else
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }

    /// <summary>把快照持久化到备份键（HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup）；已有备份保留最初记录。</summary>
    private void SaveSnapshot(string processName, PerfOptionsSnapshot snapshot)
    {
        var backupPath = $@"{BackupRoot}\{GetSafeKeyName(processName)}";
        if (!ShouldSaveSnapshot(KeyExists(backupPath)))
        {
            return;
        }

        using var backupKey = _registry.CreateSubKey(backupPath, writable: true);
        // 记录原始进程名（P4）：备份键名经过非法字符清洗，可能无法还原原名；卸载全量恢复时按此读取。
        backupKey.SetValue("ProcessName", processName, RegistryValueKind.String);
        backupKey.SetValue("ProcessKeyExists", snapshot.ProcessKeyExists ? 1 : 0, RegistryValueKind.DWord);
        backupKey.SetValue("PerfOptionsKeyExists", snapshot.PerfOptionsKeyExists ? 1 : 0, RegistryValueKind.DWord);
        SaveValueSnapshot(backupKey, "Cpu", snapshot.Cpu);
        SaveValueSnapshot(backupKey, "Io", snapshot.Io);
    }

    private static void SaveValueSnapshot(IRegistryKeyHandle backupKey, string prefix, RegistryValueSnapshot? snapshot)
    {
        backupKey.SetValue($"{prefix}Exists", snapshot is not null ? 1 : 0, RegistryValueKind.DWord);
        if (snapshot is null)
        {
            return;
        }

        backupKey.SetValue($"{prefix}Value", snapshot.Value, snapshot.Kind);
        backupKey.SetValue($"{prefix}Kind", snapshot.Kind.ToString(), RegistryValueKind.String);
    }

    /// <summary>读取持久化快照；无备份键返回 null（NotOwned 依据）。</summary>
    private PerfOptionsSnapshot? ReadPersistedSnapshot(string processName)
    {
        using var backupKey = _registry.OpenSubKey($@"{BackupRoot}\{GetSafeKeyName(processName)}", writable: false);
        if (backupKey is null)
        {
            return null;
        }

        return new PerfOptionsSnapshot
        {
            ProcessKeyExists = ReadFlag(backupKey, "ProcessKeyExists"),
            // 兼容旧 旧版实现备份：旧版把该标志写作 "PerfOptionsExists"（升级场景保留原记录语义）。
            PerfOptionsKeyExists = ReadFlag(backupKey, "PerfOptionsKeyExists") || ReadFlag(backupKey, "PerfOptionsExists"),
            Cpu = ReadPersistedValue(backupKey, "Cpu"),
            Io = ReadPersistedValue(backupKey, "Io"),
        };
    }

    /// <summary>
    /// 枚举备份根键下记录过的进程名（P4 卸载全量恢复）。
    /// 优先读备份键内记录的原始进程名；旧版（PowerShell）备份无该值时回退清洗后的键名
    /// （进程名不含非法字符时两者一致）。
    /// </summary>
    public IReadOnlyList<string> GetBackedUpProcessNames()
    {
        var names = new List<string>();
        using var root = _registry.OpenSubKey(BackupRoot, writable: false);
        if (root is null)
        {
            return names;
        }

        foreach (var keyName in root.GetSubKeyNames())
        {
            try
            {
                using var backupKey = root.OpenSubKey(keyName, writable: false);
                names.Add(ResolveBackedUpProcessName(keyName, backupKey?.GetValue("ProcessName") as string));
            }
            catch (Exception)
            {
                // 单个备份键读取失败不阻断其余条目的枚举。
            }
        }

        return names;
    }

    private static bool ReadFlag(IRegistryKeyHandle key, string name) =>
        key.GetValue(name) is int flag && flag != 0;

    private static RegistryValueSnapshot? ReadPersistedValue(IRegistryKeyHandle backupKey, string prefix)
    {
        if (!ReadFlag(backupKey, $"{prefix}Exists"))
        {
            return null;
        }

        return MapPersistedValue(
            exists: true,
            backupKey.GetValue($"{prefix}Value"),
            backupKey.GetValue($"{prefix}Kind") as string);
    }

    private void DeleteBackupKey(string processName)
    {
        try
        {
            _registry.DeleteSubKey($@"{BackupRoot}\{GetSafeKeyName(processName)}", throwOnMissingSubKey: false);
        }
        catch (Exception)
        {
            // 备份清理失败不影响移除结果本身（下次移除仍能按备份恢复）。
        }
    }

    /// <summary>
    /// 仅当键存在且不含任何子键与值时删除（清理本工具创建的空壳键）。
    /// 检查与删除之间他人写入子键时，<see cref="IIfeoRegistryRoot.DeleteSubKey"/> 会拒绝删除；
    /// 该竞争按"已被他人重建"跳过并返回 <see cref="EmptyShellCleanupOutcome.RebuiltByOthers"/>，
    /// 不向上抛成整体恢复失败（IFEO-02）。
    /// </summary>
    internal EmptyShellCleanupOutcome DeleteKeyIfEmpty(string path)
    {
        using var key = _registry.OpenSubKey(path, writable: true);
        if (key is null)
        {
            return EmptyShellCleanupOutcome.AlreadyAbsent;
        }

        if (!IsEmptyShell(key.SubKeyCount, key.ValueCount))
        {
            return EmptyShellCleanupOutcome.NotEmpty;
        }

        key.Close();
        try
        {
            _registry.DeleteSubKey(path, throwOnMissingSubKey: false);
            return EmptyShellCleanupOutcome.Deleted;
        }
        catch (InvalidOperationException)
        {
            // 键已含子键：检查与删除之间被他人重建 / 写入。键与其内容一律保留。
            return EmptyShellCleanupOutcome.RebuiltByOthers;
        }
    }
}
