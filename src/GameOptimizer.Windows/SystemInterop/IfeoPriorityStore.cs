using System.Text.RegularExpressions;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Status;
using Microsoft.Win32;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>PerfOptions 单个注册表值的原始快照（值、类型；不存在则为 null）。</summary>
internal sealed record RegistryValueSnapshot(object Value, RegistryValueKind Kind);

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
/// 所有权边界（P1 定稿语义，与 PS 版 core/Business.ps1 一致）：
/// - Set 前把原始值/类型/存在性记入 HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup（已有备份保留最初记录）；
/// - Remove 仅恢复/移除本工具写入的 CpuPriorityClass、IoPriority 两个值，按备份精确还原注册表类型；
/// - 仅当键由本工具创建（原始不存在）且现已为空时删除键；绝不递归删除整个进程键，
///   以保留 Debugger、GlobalFlag 等其他工具写入的值；无备份记录时返回 NotOwned 不做任何修改。
/// </summary>
public sealed class IfeoPriorityStore : IProcessPriorityStore
{
    private const string IfeoRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const string BackupRoot = @"SOFTWARE\GameOptimizer\PerfOptionsBackup";
    private const string CpuPriorityValueName = "CpuPriorityClass";
    private const string IoPriorityValueName = "IoPriority";

    /// <summary>查询进程的 IFEO 优先级写入状态（任一值存在即视为已写入；语义对齐 Get-GamePriorityState）。</summary>
    public GamePriorityStatus GetPriorityState(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return new GamePriorityStatus { Process = processName, On = false };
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

        using var perfKey = OpenPerfOptionsForRead(processName);
        if (perfKey is null)
        {
            return new GamePriorityStatus { Process = processName, On = false };
        }

        var on = perfKey.GetValue(CpuPriorityValueName) is not null || perfKey.GetValue(IoPriorityValueName) is not null;
        return new GamePriorityStatus { Process = processName, On = on };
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
            var processPath = $@"{IfeoRoot}\{processName}";
            var perfPath = $@"{processPath}\PerfOptions";
            if (!backup.PerfOptionsKeyExists)
            {
                DeleteKeyIfEmpty(perfPath);
            }

            if (!backup.ProcessKeyExists)
            {
                DeleteKeyIfEmpty(perfPath);
                DeleteKeyIfEmpty(processPath);
            }

            DeleteBackupKey(processName);
            return PriorityRemovalResult.Removed;
        }
        catch (Exception ex)
        {
            return PriorityRemovalResult.Fail($"恢复 IFEO 优先级失败：{ex.Message}");
        }
    }

    private static bool ContainsIllegalKeyNameChars(string name) =>
        name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0;

    private static RegistryKey? OpenPerfOptionsForRead(string processName)
    {
        using var processKey = Registry.LocalMachine.OpenSubKey($@"{IfeoRoot}\{processName}", writable: false);
        return processKey?.OpenSubKey("PerfOptions", writable: false);
    }

    /// <summary>打开（必要时创建）PerfOptions 键供写入；进程键同样按需创建。</summary>
    private static RegistryKey? CreatePerfOptionsWritable(string processName)
    {
        using var processKey = Registry.LocalMachine.CreateSubKey($@"{IfeoRoot}\{processName}", writable: true);
        return processKey.CreateSubKey("PerfOptions", writable: true);
    }

    /// <summary>PerfOptions 键已存在时以可写方式打开；不存在返回 null（Remove 不得凭空创建）。</summary>
    private static RegistryKey? OpenPerfOptionsWritableIfExisting(string processName)
    {
        using var processKey = Registry.LocalMachine.OpenSubKey($@"{IfeoRoot}\{processName}", writable: true);
        return processKey?.OpenSubKey("PerfOptions", writable: true);
    }

    private static PerfOptionsSnapshot ReadSnapshot(string processName)
    {
        var processKeyExists = Registry.LocalMachine.OpenSubKey($@"{IfeoRoot}\{processName}") is not null;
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

    private static RegistryValueSnapshot? ReadValue(RegistryKey key, string valueName)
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

    private static void RestoreValue(RegistryKey key, string valueName, RegistryValueSnapshot? snapshot)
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
    private static void SaveSnapshot(string processName, PerfOptionsSnapshot snapshot)
    {
        var backupPath = $@"{BackupRoot}\{GetSafeKeyName(processName)}";
        if (Registry.LocalMachine.OpenSubKey(backupPath) is not null)
        {
            return;
        }

        using var backupKey = Registry.LocalMachine.CreateSubKey(backupPath);
        // 记录原始进程名（P4）：备份键名经过非法字符清洗，可能无法还原原名；卸载全量恢复时按此读取。
        backupKey.SetValue("ProcessName", processName, RegistryValueKind.String);
        backupKey.SetValue("ProcessKeyExists", snapshot.ProcessKeyExists ? 1 : 0, RegistryValueKind.DWord);
        backupKey.SetValue("PerfOptionsKeyExists", snapshot.PerfOptionsKeyExists ? 1 : 0, RegistryValueKind.DWord);
        SaveValueSnapshot(backupKey, "Cpu", snapshot.Cpu);
        SaveValueSnapshot(backupKey, "Io", snapshot.Io);
    }

    private static void SaveValueSnapshot(RegistryKey backupKey, string prefix, RegistryValueSnapshot? snapshot)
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
    private static PerfOptionsSnapshot? ReadPersistedSnapshot(string processName)
    {
        using var backupKey = Registry.LocalMachine.OpenSubKey($@"{BackupRoot}\{GetSafeKeyName(processName)}");
        if (backupKey is null)
        {
            return null;
        }

        return new PerfOptionsSnapshot
        {
            ProcessKeyExists = ReadFlag(backupKey, "ProcessKeyExists"),
            // 兼容旧 PowerShell 版备份：旧版把该标志写作 "PerfOptionsExists"（升级场景保留原记录语义）。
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
        using var root = Registry.LocalMachine.OpenSubKey(BackupRoot);
        if (root is null)
        {
            return names;
        }

        foreach (var keyName in root.GetSubKeyNames())
        {
            try
            {
                using var backupKey = root.OpenSubKey(keyName);
                var original = backupKey?.GetValue("ProcessName") as string;
                names.Add(string.IsNullOrWhiteSpace(original) ? keyName : original);
            }
            catch (Exception)
            {
                // 单个备份键读取失败不阻断其余条目的枚举。
            }
        }

        return names;
    }

    private static bool ReadFlag(RegistryKey key, string name) =>
        key.GetValue(name) is int flag && flag != 0;

    private static RegistryValueSnapshot? ReadPersistedValue(RegistryKey backupKey, string prefix)
    {
        if (!ReadFlag(backupKey, $"{prefix}Exists"))
        {
            return null;
        }

        var value = backupKey.GetValue($"{prefix}Value");
        if (value is null)
        {
            return null;
        }

        var kindText = backupKey.GetValue($"{prefix}Kind") as string;
        var kind = Enum.TryParse<RegistryValueKind>(kindText, out var parsed) ? parsed : RegistryValueKind.String;
        return new RegistryValueSnapshot(value, kind);
    }

    private static void DeleteBackupKey(string processName)
    {
        try
        {
            Registry.LocalMachine.DeleteSubKey($@"{BackupRoot}\{GetSafeKeyName(processName)}", throwOnMissingSubKey: false);
        }
        catch (Exception)
        {
            // 备份清理失败不影响移除结果本身（下次移除仍能按备份恢复）。
        }
    }

    /// <summary>仅当键存在且不含任何子键与值时删除（清理本工具创建的空壳键）。</summary>
    private static void DeleteKeyIfEmpty(string path)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path, writable: true);
        if (key is null)
        {
            return;
        }

        if (key.SubKeyCount == 0 && key.ValueCount == 0)
        {
            key.Close();
            Registry.LocalMachine.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
    }

    /// <summary>注册表键名清洗（仅用于备份键命名；与 PS 版 Get-SafeRegistryKeyName 一致）。</summary>
    private static string GetSafeKeyName(string name) =>
        Regex.Replace(name, @"[\\/:*?""<>|]", "_");
}
