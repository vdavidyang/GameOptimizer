using System.Text.RegularExpressions;
using GameOptimizer.Core.Concurrency;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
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

    /// <summary>检查后删除前他人写入子键或值（删除被拒或复核发现键被重建），按"已被他人重建"跳过，不视为恢复失败。</summary>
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
/// - Set 前把原始值/类型/存在性记入 HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup（已有完整备份保留最初记录；
///   新建备份最后写入 <c>SnapshotComplete=1</c> 完成标记并做读回校验，无标记/残缺备份拒绝盲目覆盖或按之恢复）；
/// - Set 写入任一值或写后读回失败时，按写前快照补偿回滚两值并清理本次新建的空壳键，读回验证一致才声明"已回滚"；
///   回滚无法验证一致时以 <see cref="IfeoCompensation.IncompleteMarker"/> 显式标注部分/未知状态；
/// - Remove 仅恢复/移除本工具写入的 CpuPriorityClass、IoPriority 两个值，按备份精确还原注册表类型；
/// - 仅当键由本工具创建（原始不存在）且现已为空时删除键；绝不递归删除整个进程键，
///   以保留 Debugger、GlobalFlag 等其他工具写入的值；无完整备份记录时返回 NotOwned（残缺备份 fail closed 报 Error）；
/// - Set / Remove 写临界区经 <see cref="ISystemStateLock"/> 跨进程串行化（未注入时默认 <see cref="GlobalSystemStateLock"/>）。
/// </summary>
/// <remarks>
/// 注册表访问面收敛为 <see cref="IIfeoRegistryRoot"/> 可替换接缝（TEST-03），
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

    /// <summary>快照完成标记值名（DWord=1）：备份全部字段写入并读回校验前不作为完整备份使用；恢复只读取固定字段，忽略该值。</summary>
    internal const string SnapshotCompleteValueName = "SnapshotComplete";

    private readonly IIfeoRegistryRoot _registry;
    private readonly ISystemStateLock _stateLock;

    public IfeoPriorityStore(ISystemStateLock? stateLock = null)
        : this(new IfeoRegistryAccess(), stateLock)
    {
    }

    /// <summary>测试接缝：注入可替换的注册表访问实现与可选跨进程锁（锁为 null 时使用默认全局互斥锁）。</summary>
    internal IfeoPriorityStore(IIfeoRegistryRoot registry, ISystemStateLock? stateLock = null)
    {
        _registry = registry;
        _stateLock = stateLock ?? new GlobalSystemStateLock();
    }

    /// <summary>
    /// 查询进程的 IFEO 优先级现网事实（IFEO-01）：两值的存在性与实际值、本工具完整快照备份是否存在。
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
            OwnedBackup = CompleteBackupExists(processName),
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

        if (!TryEnterWriteLock(out var lease, out var lockError))
        {
            return OperationResult.Fail($"写入 IFEO 优先级未执行（未获取到跨进程写入锁，零写入）：{lockError}");
        }

        using (lease)
        {
            return SetPriorityCore(processName, cpu, io);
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

        if (!TryEnterWriteLock(out var lease, out var lockError))
        {
            return PriorityRemovalResult.Fail($"恢复 IFEO 优先级未执行（未获取到跨进程写入锁，零写入）：{lockError}");
        }

        using (lease)
        {
            return RemovePriorityCore(processName);
        }
    }

    private bool TryEnterWriteLock(out SystemStateLockLease? lease, out string? error)
    {
        try
        {
            var acquired = _stateLock.TryEnter(SystemStateLockDefaults.WaitTimeout);
            if (acquired.IsAcquired)
            {
                lease = acquired;
                error = null;
                return true;
            }

            error = acquired.Error;
            acquired.Dispose();
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        lease = null;
        return false;
    }

    private OperationResult SetPriorityCore(string processName, CpuPriority cpu, IoPriority io)
    {
        PerfOptionsSnapshot snapshot;
        bool createdBackup;
        try
        {
            // 写入前记录原始状态（已有完整备份则保留最初记录；残缺备份拒绝盲目覆盖，在任何 IFEO 写入前失败）。
            snapshot = ReadSnapshot(processName);
            createdBackup = SaveSnapshot(processName, snapshot);
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"写入 IFEO 优先级失败（快照备份未完成，未写入 IFEO 值）：{ex.Message}");
        }

        try
        {
            using (var perfKey = CreatePerfOptionsWritable(processName)
                ?? throw new InvalidOperationException($"无法打开或创建 {processName}\\PerfOptions"))
            {
                perfKey.SetValue(CpuPriorityValueName, (int)cpu, RegistryValueKind.DWord);
                perfKey.SetValue(IoPriorityValueName, (int)io, RegistryValueKind.DWord);
            }

            // 写后读回核对：两值均为目标 DWord 才算成功，读回不一致视同写入失败并进入补偿回滚。
            VerifyTargetValuesOrThrow(processName, cpu, io);
            return OperationResult.Ok;
        }
        catch (Exception writeEx)
        {
            var rollback = TryRollbackToSnapshot(processName, snapshot);
            string? backupCleanupError = null;
            if (rollback.Succeeded && createdBackup && !TryDeleteOwnNewBackup(processName, snapshot, out backupCleanupError))
            {
                backupCleanupError ??= "备份清理未确认";
            }

            if (rollback.Succeeded && backupCleanupError is null)
            {
                return OperationResult.Fail($"写入 IFEO 优先级失败（已补偿回滚并读回验证写前状态）：{writeEx.Message}");
            }

            var detail = rollback.Succeeded
                ? $"目标值已回滚并验证，但本次新建的快照备份未清理干净（{backupCleanupError}）"
                : $"自动补偿回滚未完全生效（{rollback.Detail}）";
            return OperationResult.Fail(
                $"{IfeoCompensation.IncompleteMarker} 写入 IFEO 优先级失败：{detail}，现网 IFEO 可能处于部分写入或未知状态；"
                + $"原始失败：{writeEx.Message}。请重试移除/恢复该进程 IFEO 或执行快照恢复并核对。");
        }
    }

    private PriorityRemovalResult RemovePriorityCore(string processName)
    {
        PerfOptionsSnapshot? backup;
        try
        {
            backup = ReadPersistedSnapshot(processName);
        }
        catch (Exception ex)
        {
            // 残缺 / 损坏备份 fail closed：绝不把缺失标志默认为 false 去删除现网原值，也不删除备份。
            return PriorityRemovalResult.Fail(
                $"恢复 IFEO 优先级失败（备份不完整或不可读，未修改任何 IFEO 值，备份已保留）：{ex.Message}");
        }

        if (backup is null)
        {
            // 无本工具的完整设置记录：绝不递归删除他人的 IFEO 键/值（幂等无操作，不算失败）。
            return PriorityRemovalResult.NotOwned;
        }

        try
        {
            using (var perfKey = OpenPerfOptionsWritableIfExisting(processName))
            {
                if (perfKey is not null)
                {
                    RestoreValue(perfKey, CpuPriorityValueName, backup.Cpu);
                    RestoreValue(perfKey, IoPriorityValueName, backup.Io);
                }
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
            return PriorityRemovalResult.Fail(
                $"恢复 IFEO 优先级失败（可能已部分恢复，原始备份已保留，重试移除可按备份继续收敛）：{ex.Message}");
        }
    }

    /// <summary>注册表键名合法性判定：含文件系统路径样式或注册表键非法字符的进程名一律拒绝。</summary>
    internal static bool ContainsIllegalKeyNameChars(string name) =>
        name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0;

    /// <summary>注册表键名清洗（仅用于备份键命名；沿用旧版实现的清洗规则）。</summary>
    internal static string GetSafeKeyName(string name) =>
        Regex.Replace(name, @"[\\/:*?""<>|]", "_");

    /// <summary>快照保存决策（纯函数）：仅当不存在"完整"备份时返回 true；存在但未完成的备份需另行 fail-closed 处理，不盲目覆盖。</summary>
    internal static bool ShouldSaveSnapshot(bool backupKeyExists, bool backupComplete) =>
        !(backupKeyExists && backupComplete);

    /// <summary>注册表类型名解析（恢复映射）：无法识别的类型名按 String 还原（兼容旧版备份）。</summary>
    internal static RegistryValueKind ParseValueKind(string? kindText) =>
        Enum.TryParse<RegistryValueKind>(kindText, out var parsed) ? parsed : RegistryValueKind.String;

    /// <summary>
    /// 恢复值与注册表类型的映射（备份记录 → 快照）：未记录存在或原始值缺失按"不存在"还原；
    /// 类型名经 <see cref="ParseValueKind"/> 解析。持久化恢复路径在调用前先做严格完整性校验（见 <see cref="ReadPersistedValue"/>）。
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

    /// <summary>本工具是否存在可安全恢复依据的完整快照（含完成标记或完整旧版格式）；残缺无标记备份不计入 OwnedBackup。</summary>
    private bool CompleteBackupExists(string processName)
    {
        using var backupKey = _registry.OpenSubKey($@"{BackupRoot}\{GetSafeKeyName(processName)}", writable: false);
        return backupKey is not null && IsCompleteBackup(backupKey);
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

        // kind 读取失败不猜测类型（ERR-04 审计定案）：猜测会把错误的注册表类型静默持久化进备份，
        // 违背"按原始 kind 精确还原"。此刻写入尚未开始，异常进入 SetPriority 的整体失败（零修改）。
        return new RegistryValueSnapshot(value, key.GetValueKind(valueName));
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

    private void VerifyTargetValuesOrThrow(string processName, CpuPriority cpu, IoPriority io)
    {
        using var perfKey = OpenPerfOptionsForRead(processName)
            ?? throw new InvalidOperationException("写入后读回未找到 PerfOptions 键");
        VerifySingleTargetValue(perfKey, CpuPriorityValueName, (int)cpu);
        VerifySingleTargetValue(perfKey, IoPriorityValueName, (int)io);
    }

    private static void VerifySingleTargetValue(IRegistryKeyHandle perfKey, string name, int expected)
    {
        var raw = perfKey.GetValue(name);
        if (raw is not int actual || actual != expected || perfKey.GetValueKind(name) != RegistryValueKind.DWord)
        {
            throw new InvalidOperationException($"写入后读回 {name} 与目标 DWord {expected} 不一致（实际：{raw ?? "null"}）");
        }
    }

    /// <summary>按写前内存快照补偿回滚两值与本次新建的空壳键，并读回验证；任何一步失败都尽力继续其余恢复并如实汇总。</summary>
    private (bool Succeeded, string Detail) TryRollbackToSnapshot(string processName, PerfOptionsSnapshot snapshot)
    {
        var errors = new List<string>();
        try
        {
            using var perfKey = OpenPerfOptionsWritableIfExisting(processName);
            if (perfKey is not null)
            {
                try { RestoreValue(perfKey, CpuPriorityValueName, snapshot.Cpu); }
                catch (Exception ex) { errors.Add($"CpuPriorityClass 回滚失败：{ex.Message}"); }

                try { RestoreValue(perfKey, IoPriorityValueName, snapshot.Io); }
                catch (Exception ex) { errors.Add($"IoPriority 回滚失败：{ex.Message}"); }
            }
            else if (snapshot.PerfOptionsKeyExists || snapshot.Cpu is not null || snapshot.Io is not null)
            {
                errors.Add("PerfOptions 键不存在，无法恢复原始目标值");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"打开 PerfOptions 回滚失败：{ex.Message}");
        }

        var processPath = $@"{IfeoRoot}\{processName}";
        var perfPath = $@"{processPath}\PerfOptions";
        foreach (var path in GetEmptyShellCleanupPaths(snapshot, processPath, perfPath))
        {
            try
            {
                _ = DeleteKeyIfEmpty(path);
            }
            catch (Exception ex)
            {
                errors.Add($"空壳键清理异常（{path}）：{ex.Message}");
            }
        }

        try
        {
            var after = ReadSnapshot(processName);
            if (!SnapshotsEqual(snapshot, after))
            {
                errors.Add("回滚后读回状态与写入前快照不一致");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"回滚后读回验证失败：{ex.Message}");
        }

        return errors.Count == 0
            ? (true, "已回滚并验证")
            : (false, string.Join("；", errors));
    }

    private bool TryDeleteOwnNewBackup(string processName, PerfOptionsSnapshot snapshot, out string? error)
    {
        var backupPath = $@"{BackupRoot}\{GetSafeKeyName(processName)}";
        try
        {
            using (var backupKey = _registry.OpenSubKey(backupPath, writable: false))
            {
                if (backupKey is null)
                {
                    error = null;
                    return true;
                }

                if (!IsCompleteBackup(backupKey) || !PersistedMatchesSnapshot(backupKey, snapshot))
                {
                    error = "备份内容与本次写前快照不一致，保留未删";
                    return false;
                }
            }

            DeleteBackupKey(processName);
            if (KeyExists(backupPath))
            {
                error = "备份键删除后仍存在";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool SnapshotsEqual(PerfOptionsSnapshot expected, PerfOptionsSnapshot actual) =>
        expected.ProcessKeyExists == actual.ProcessKeyExists
        && expected.PerfOptionsKeyExists == actual.PerfOptionsKeyExists
        && SnapshotValueEquals(expected.Cpu, actual.Cpu)
        && SnapshotValueEquals(expected.Io, actual.Io);

    private static bool SnapshotValueEquals(RegistryValueSnapshot? expected, RegistryValueSnapshot? actual)
    {
        if (expected is null || actual is null)
        {
            return expected is null && actual is null;
        }

        return expected.Kind == actual.Kind && RawValueEquals(expected.Value, actual.Value);
    }

    private static bool RawValueEquals(object? left, object? right)
    {
        if (left is byte[] lb && right is byte[] rb)
        {
            return lb.AsSpan().SequenceEqual(rb);
        }

        if (left is string[] ls && right is string[] rs)
        {
            return ls.SequenceEqual(rs, StringComparer.Ordinal);
        }

        return Equals(left, right);
    }

    /// <summary>
    /// 把快照持久化到备份键（HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup）：
    /// 已有完整备份保留最初记录并返回 false；本次新建写入全部字段后最后写 <see cref="SnapshotCompleteValueName"/> 标记，
    /// 再做读回校验（校验失败清理本次新建备份并抛异常），成功返回 true。
    /// 已存在但不完整（无完成标记/字段缺失）的备份绝不盲目覆盖，直接抛出（调用方在任何 IFEO 写入前失败）。
    /// </summary>
    private bool SaveSnapshot(string processName, PerfOptionsSnapshot snapshot)
    {
        var backupPath = $@"{BackupRoot}\{GetSafeKeyName(processName)}";
        bool keyExists;
        bool complete;
        using (var existing = _registry.OpenSubKey(backupPath, writable: false))
        {
            keyExists = existing is not null;
            complete = existing is not null && IsCompleteBackup(existing);
        }

        if (!ShouldSaveSnapshot(keyExists, complete))
        {
            return false;
        }

        if (keyExists)
        {
            throw new InvalidOperationException(
                $"已存在未完成的快照备份（缺少 {SnapshotCompleteValueName} 完成标记或必需字段缺失），拒绝覆盖以免丢失原始状态记录");
        }

        try
        {
            using (var backupKey = _registry.CreateSubKey(backupPath, writable: true))
            {
                // 记录原始进程名（P4）：备份键名经过非法字符清洗，可能无法还原原名；卸载全量恢复时按此读取。
                backupKey.SetValue("ProcessName", processName, RegistryValueKind.String);
                backupKey.SetValue("ProcessKeyExists", snapshot.ProcessKeyExists ? 1 : 0, RegistryValueKind.DWord);
                backupKey.SetValue("PerfOptionsKeyExists", snapshot.PerfOptionsKeyExists ? 1 : 0, RegistryValueKind.DWord);
                SaveValueSnapshot(backupKey, "Cpu", snapshot.Cpu);
                SaveValueSnapshot(backupKey, "Io", snapshot.Io);
                backupKey.SetValue(SnapshotCompleteValueName, 1, RegistryValueKind.DWord);
            }

            using var verifyKey = _registry.OpenSubKey(backupPath, writable: false);
            if (verifyKey is null || !IsCompleteBackup(verifyKey) || !PersistedMatchesSnapshot(verifyKey, snapshot))
            {
                throw new InvalidOperationException("快照备份写入后读回校验不一致");
            }

            return true;
        }
        catch
        {
            // 快照尚未验证完整且 PerfOptions 尚未写入：尽力清理本次新建备份；若清理失败，留下的也是无完成标记的残缺备份，
            // 后续 Save / Remove 都会 fail closed（拒绝覆盖或拒绝按残缺备份恢复），绝不误删现网原值。
            DeleteBackupKey(processName);
            throw;
        }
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

    /// <summary>完整性判定：新格式要求完成标记=1 + 全部必需标志 + Exists=1 时 Value/Kind 齐全；旧版 PowerShell 格式要求 PerfOptionsExists 及各标志/值齐全。</summary>
    private static bool IsCompleteBackup(IRegistryKeyHandle backupKey)
    {
        if (backupKey.GetValue(SnapshotCompleteValueName) is int marker && marker != 0)
        {
            return TryReadRequiredFlag(backupKey, "ProcessKeyExists", out _)
                && TryReadRequiredFlag(backupKey, "PerfOptionsKeyExists", out _)
                && TryReadRequiredFlag(backupKey, "CpuExists", out _)
                && TryReadRequiredFlag(backupKey, "IoExists", out _)
                && HasValidPersistedValueIfPresent(backupKey, "Cpu")
                && HasValidPersistedValueIfPresent(backupKey, "Io");
        }

        // 兼容旧版（PowerShell）完整备份：写作 PerfOptionsExists、无新格式 PerfOptionsKeyExists 字段。
        // 新格式备份在标记写入前崩溃时会留下 PerfOptionsKeyExists 而无标记 → 落入不了本分支，按残缺拒绝恢复。
        return backupKey.GetValue("PerfOptionsKeyExists") is null
            && TryReadRequiredFlag(backupKey, "PerfOptionsExists", out _)
            && TryReadRequiredFlag(backupKey, "CpuExists", out _)
            && TryReadRequiredFlag(backupKey, "IoExists", out _)
            && HasValidPersistedValueIfPresent(backupKey, "Cpu")
            && HasValidPersistedValueIfPresent(backupKey, "Io");
    }

    private static bool TryReadRequiredFlag(IRegistryKeyHandle key, string name, out int flag)
    {
        if (key.GetValue(name) is int value)
        {
            flag = value;
            return true;
        }

        flag = 0;
        return false;
    }

    private static bool HasValidPersistedValueIfPresent(IRegistryKeyHandle backupKey, string prefix) =>
        TryReadPersistedSnapshotValue(backupKey, prefix, out _);

    private static bool TryReadPersistedSnapshotValue(IRegistryKeyHandle backupKey, string prefix, out RegistryValueSnapshot? snapshot)
    {
        snapshot = null;
        if (!TryReadRequiredFlag(backupKey, $"{prefix}Exists", out var exists))
        {
            return false;
        }

        if (exists == 0)
        {
            return true;
        }

        var rawValue = backupKey.GetValue($"{prefix}Value");
        var kindText = backupKey.GetValue($"{prefix}Kind") as string;
        if (rawValue is null || kindText is null || !Enum.TryParse<RegistryValueKind>(kindText, out var kind))
        {
            return false;
        }

        snapshot = new RegistryValueSnapshot(rawValue, kind);
        return true;
    }

    private static bool PersistedMatchesSnapshot(IRegistryKeyHandle backupKey, PerfOptionsSnapshot snapshot) =>
        TryReadRequiredFlag(backupKey, "ProcessKeyExists", out var processKeyFlag)
        && (processKeyFlag != 0) == snapshot.ProcessKeyExists
        && TryReadRequiredFlag(backupKey, "PerfOptionsKeyExists", out var perfKeyFlag)
        && (perfKeyFlag != 0) == snapshot.PerfOptionsKeyExists
        && PersistedValueMatches(backupKey, "Cpu", snapshot.Cpu)
        && PersistedValueMatches(backupKey, "Io", snapshot.Io);

    private static bool PersistedValueMatches(IRegistryKeyHandle backupKey, string prefix, RegistryValueSnapshot? expected) =>
        TryReadPersistedSnapshotValue(backupKey, prefix, out var actual)
        && SnapshotValueEquals(expected, actual)
        && (expected is null || string.Equals(backupKey.GetValue($"{prefix}Kind") as string, expected.Kind.ToString(), StringComparison.Ordinal));

    /// <summary>读取持久化快照；无备份键返回 null（NotOwned 依据）；备份键存在但不完整则抛异常（fail closed）。</summary>
    private PerfOptionsSnapshot? ReadPersistedSnapshot(string processName)
    {
        using var backupKey = _registry.OpenSubKey($@"{BackupRoot}\{GetSafeKeyName(processName)}", writable: false);
        if (backupKey is null)
        {
            return null;
        }

        if (!IsCompleteBackup(backupKey)
            || !TryReadRequiredFlag(backupKey, "CpuExists", out var cpuExists)
            || !TryReadRequiredFlag(backupKey, "IoExists", out var ioExists))
        {
            throw new InvalidOperationException(
                $"缺少 {SnapshotCompleteValueName} 完成标记或必需标志不完整（拒绝把缺失标志当作 0 去删除现网值）");
        }

        return new PerfOptionsSnapshot
        {
            ProcessKeyExists = TryReadRequiredFlag(backupKey, "ProcessKeyExists", out var pk) && pk != 0,
            // 兼容旧版实现备份：旧版把该标志写作 "PerfOptionsExists"（升级场景保留原记录语义）。
            PerfOptionsKeyExists = (TryReadRequiredFlag(backupKey, "PerfOptionsKeyExists", out var pf) && pf != 0)
                || (TryReadRequiredFlag(backupKey, "PerfOptionsExists", out var legacyPf) && legacyPf != 0),
            Cpu = ReadPersistedValue(backupKey, "Cpu", cpuExists),
            Io = ReadPersistedValue(backupKey, "Io", ioExists),
        };
    }

    /// <summary>
    /// 枚举备份根键下记录过的进程名（P4 卸载全量恢复）。
    /// 优先读备份键内记录的原始进程名；旧版（PowerShell）备份无该值时回退清洗后的键名
    /// （进程名不含非法字符时两者一致）。残缺备份键仍列出，由 RemovePriority fail-closed 报错、阻止卸载假装已还原。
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

    private static RegistryValueSnapshot? ReadPersistedValue(IRegistryKeyHandle backupKey, string prefix, int existsFlag)
    {
        if (existsFlag == 0)
        {
            return null;
        }

        // Exists=1 必须 Value 与可解析 Kind 同时存在；缺任何一个都抛异常 fail closed，绝不返回 null 让上层 DeleteValue。
        if (backupKey.GetValue($"{prefix}Value") is not { } rawValue
            || backupKey.GetValue($"{prefix}Kind") is not string kindText
            || !Enum.TryParse<RegistryValueKind>(kindText, out var kind))
        {
            throw new InvalidOperationException($"备份记录 {prefix}Exists=1 但缺少有效的 Value/Kind，拒绝按缺失值删除现网值");
        }

        return new RegistryValueSnapshot(rawValue, kind);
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
    /// 可写句柄保持打开直至删除调用结束（不再先 Close 再按路径删除），删除前复核子键/值计数，删除后按新句柄复核；
    /// 含子键时系统 <see cref="IIfeoRegistryRoot.DeleteSubKey"/> 原子拒绝（InvalidOperationException），
    /// 该竞争按"已被他人重建"跳过并返回 <see cref="EmptyShellCleanupOutcome.RebuiltByOthers"/>，不向上抛成整体恢复失败（IFEO-02）。
    /// 跨进程 GameOptimizer 写者已由公共写入口的 <see cref="ISystemStateLock"/> 串行化。
    /// </summary>
    internal EmptyShellCleanupOutcome DeleteKeyIfEmpty(string path)
    {
        const int maxAttempts = 3;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            using (var key = _registry.OpenSubKey(path, writable: true))
            {
                if (key is null)
                {
                    return EmptyShellCleanupOutcome.AlreadyAbsent;
                }

                if (!IsEmptyShell(key.SubKeyCount, key.ValueCount))
                {
                    return EmptyShellCleanupOutcome.NotEmpty;
                }

                try
                {
                    _registry.DeleteSubKey(path, throwOnMissingSubKey: false);
                }
                catch (InvalidOperationException)
                {
                    // 键已含子键：检查与删除之间被他人重建 / 写入。键与其内容一律保留。
                    return EmptyShellCleanupOutcome.RebuiltByOthers;
                }
            }

            using var verify = _registry.OpenSubKey(path, writable: false);
            if (verify is null)
            {
                return EmptyShellCleanupOutcome.Deleted;
            }

            if (!IsEmptyShell(verify.SubKeyCount, verify.ValueCount))
            {
                return EmptyShellCleanupOutcome.RebuiltByOthers;
            }
        }

        return EmptyShellCleanupOutcome.RebuiltByOthers;
    }
}
