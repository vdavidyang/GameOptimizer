using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Windows.SystemInterop;
using Microsoft.Win32;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// IfeoPriorityStore 的确定性行为测试（评审 TEST-03）：经 <see cref="IIfeoRegistryRoot"/> 接缝注入
/// 内存注册表，在不触碰真实注册表的前提下锁定"写入 → 快照 → 还原 → 备份清理"全链路 ——
/// 冻结的备份格式（9 值）、快照保留最初记录、无备份不动（NotOwned）、只删本工具两值
/// （Debugger 等他人值保留）、原类型精确还原、空壳键清理范围与并发重建结局（IFEO-02）；另锁定提取的
/// internal static 纯函数。真实系统行为仍由 GAMEOPTIMIZER_ITEST=1 门控的只读集成用例
/// （SystemIntegrationTests）与隔离 VM 验收覆盖。
/// </summary>
public sealed class IfeoPriorityStoreTests
{
    private const string IfeoRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const string BackupRoot = @"SOFTWARE\GameOptimizer\PerfOptionsBackup";

    private readonly InMemoryRegistryRoot _registry = new();
    private readonly IfeoPriorityStore _store;

    public IfeoPriorityStoreTests() => _store = new IfeoPriorityStore(_registry);

    private static string ProcessPath(string process) => $@"{IfeoRoot}\{process}";

    private static string PerfPath(string process) => $@"{IfeoRoot}\{process}\PerfOptions";

    private IRegistryKeyHandle? Open(string path) => _registry.OpenSubKey(path, writable: false);

    // ---- 全链路：写入 → 快照 ----

    /// <summary>空系统写入：创建进程键与 PerfOptions，写入两个 DWord 值，并按冻结格式记录 9 值备份。</summary>
    [Fact]
    public void SetPriority_OnFreshProcess_WritesValuesAndSnapshotInFrozenFormat()
    {
        var result = _store.SetPriority("game.exe", CpuPriority.High, IoPriority.Normal);

        Assert.True(result.Succeeded, result.Error);
        using (var perf = Open(PerfPath("game.exe")))
        {
            Assert.NotNull(perf);
            Assert.Equal((int)CpuPriority.High, (int)perf!.GetValue("CpuPriorityClass")!);
            Assert.Equal(RegistryValueKind.DWord, perf.GetValueKind("CpuPriorityClass"));
            Assert.Equal((int)IoPriority.Normal, (int)perf.GetValue("IoPriority")!);
            Assert.Equal(RegistryValueKind.DWord, perf.GetValueKind("IoPriority"));
            Assert.Equal(2, perf.ValueCount); // 只写本工具的两个值
        }

        using (var backup = Open($@"{BackupRoot}\game.exe"))
        {
            Assert.NotNull(backup);
            // 冻结备份格式：ProcessName + 两键存在性 + 每目标值的 Exists（原始值不存在时不写 Value/Kind）。
            Assert.Equal(5, backup!.ValueCount);
            Assert.Equal("game.exe", backup.GetValue("ProcessName"));
            Assert.Equal(0, (int)backup.GetValue("ProcessKeyExists")!);
            Assert.Equal(0, (int)backup.GetValue("PerfOptionsKeyExists")!);
            Assert.Equal(0, (int)backup.GetValue("CpuExists")!);
            Assert.Null(backup.GetValue("CpuValue"));
            Assert.Null(backup.GetValue("CpuKind"));
            Assert.Equal(0, (int)backup.GetValue("IoExists")!);
            Assert.Null(backup.GetValue("IoValue"));
            Assert.Null(backup.GetValue("IoKind"));
        }

        Assert.True(_store.GetPriorityState("game.exe").On);
    }

    /// <summary>两次写入：备份保留最初记录（第二次写入不得把第一次写入的值当成原始值）。</summary>
    [Fact]
    public void SetPriority_Twice_KeepsFirstSnapshotRecord()
    {
        Assert.True(_store.SetPriority("game.exe", CpuPriority.Normal, IoPriority.Normal).Succeeded);
        Assert.True(_store.SetPriority("game.exe", CpuPriority.High, IoPriority.Low).Succeeded);

        using (var perf = Open(PerfPath("game.exe")))
        {
            Assert.Equal((int)CpuPriority.High, (int)perf!.GetValue("CpuPriorityClass")!); // 值随最后一次写入
        }

        using (var backup = Open($@"{BackupRoot}\game.exe"))
        {
            Assert.NotNull(backup);
            Assert.Equal(0, (int)backup!.GetValue("CpuExists")!); // 最初记录：两值原本不存在
            Assert.Equal(0, (int)backup.GetValue("IoExists")!);
            Assert.Null(backup.GetValue("CpuValue"));
            Assert.Null(backup.GetValue("IoValue"));
            Assert.Equal(0, (int)backup.GetValue("PerfOptionsKeyExists")!);
        }
    }

    [Fact]
    public void SetPriority_BlankName_FailsWithoutTouchingRegistry()
    {
        Assert.False(_store.SetPriority("", CpuPriority.High, IoPriority.Normal).Succeeded);
        Assert.False(_store.SetPriority("   ", CpuPriority.High, IoPriority.Normal).Succeeded);
        Assert.Null(Open(IfeoRoot));
        Assert.Null(Open(BackupRoot));
    }

    /// <summary>路径样式 / 非法字符进程名在写入前被拒绝：不建键、不写值、不记备份。</summary>
    [Fact]
    public void SetPriority_IllegalName_FailsWithoutWritingOrBackingUp()
    {
        var result = _store.SetPriority(@"..\evil\proc.exe", CpuPriority.High, IoPriority.Normal);

        Assert.False(result.Succeeded);
        Assert.Contains("拒绝写入", result.Error);
        Assert.Null(Open(IfeoRoot));
        Assert.Null(Open(BackupRoot));
    }

    /// <summary>
    /// 失败注入（ERR-04）：既有值的 kind 读取失败（GetValue 成功、GetValueKind 抛出 —— 模拟两步
    /// 之间值被外部改动的竞态）时，快照不得用猜测的类型静默落盘：整体失败、零写入、零备份，
    /// 既有值原样保留（原类型精确还原的备份语义不允许"猜一个 String"）。
    /// </summary>
    [Fact]
    public void SetPriority_ValueKindReadFails_FailsBeforeAnyWriteOrBackup()
    {
        using (var perf = _registry.CreateSubKey(PerfPath("game.exe"), writable: true))
        {
            perf.SetValue("CpuPriorityClass", 2, RegistryValueKind.DWord); // 他人写入的既有值
        }

        _registry.BreakValueKindForTest(PerfPath("game.exe"), "CpuPriorityClass");

        var result = _store.SetPriority("game.exe", CpuPriority.High, IoPriority.Normal);

        Assert.False(result.Succeeded);
        Assert.Null(Open($@"{BackupRoot}\game.exe")); // 备份未创建（快照先于一切写入）
        using (var after = Open(PerfPath("game.exe")))
        {
            Assert.NotNull(after);
            Assert.Equal(2, (int)after!.GetValue("CpuPriorityClass")!); // 既有值未被改写（值仍是原值 2，而非本次要写的 High）
            Assert.Equal(1, after.ValueCount); // 本工具的两个目标值一个都没写
        }
    }

    // ---- GetPriorityState ----

    [Fact]
    public void GetPriorityState_BlankName_ReturnsOffWithoutTouchingRegistry()
    {
        Assert.False(_store.GetPriorityState("").On);
        Assert.False(_store.GetPriorityState("   ").On);
        Assert.Null(Open(IfeoRoot));
    }

    [Fact]
    public void GetPriorityState_IllegalName_ReportsQueryFailure()
    {
        var state = _store.GetPriorityState(@"a\b.exe");

        Assert.False(state.QuerySucceeded);
        Assert.NotNull(state.Error);
        Assert.False(state.On);
    }

    [Fact]
    public void GetPriorityState_MissingProcess_ReturnsOff()
    {
        var state = _store.GetPriorityState("absent.exe");

        Assert.True(state.QuerySucceeded, state.Error);
        Assert.False(state.On);
    }

    // ---- 现网事实与所有权（IFEO-01）----

    /// <summary>本工具写入后的现网事实：两值存在、实际值与备份存在性齐全，On 为真。</summary>
    [Fact]
    public void GetPriorityState_AfterSetPriority_ReportsFactsAndOwnedBackup()
    {
        Assert.True(_store.SetPriority("game.exe", CpuPriority.High, IoPriority.Normal).Succeeded);

        var state = _store.GetPriorityState("game.exe");

        Assert.True(state.CpuPresent);
        Assert.True(state.IoPresent);
        Assert.Equal((int)CpuPriority.High, state.CpuValue);
        Assert.Equal((int)IoPriority.Normal, state.IoValue);
        Assert.True(state.OwnedBackup);
        Assert.True(state.On);
    }

    /// <summary>外部写入（无备份）：事实照报，但不属于本工具——On 为假，不再显示为"已写入"（IFEO-01）。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void GetPriorityState_ForeignValues_FactsReportedWithoutOwnedBackup(bool cpuPresent, bool ioPresent)
    {
        using (var perf = _registry.CreateSubKey(PerfPath("game.exe"), writable: true))
        {
            if (cpuPresent)
            {
                perf.SetValue("CpuPriorityClass", 2, RegistryValueKind.DWord);
            }

            if (ioPresent)
            {
                perf.SetValue("IoPriority", 2, RegistryValueKind.DWord);
            }
        }

        var state = _store.GetPriorityState("game.exe");

        Assert.Equal(cpuPresent, state.CpuPresent);
        Assert.Equal(ioPresent, state.IoPresent);
        Assert.False(state.OwnedBackup);
        Assert.False(state.On);
    }

    /// <summary>备份存在但现网值被外部清空：On 为假（移除入口按备份仍可用）。</summary>
    [Fact]
    public void GetPriorityState_OwnedBackupWithValuesRemovedExternally_NotOn()
    {
        Assert.True(_store.SetPriority("game.exe", CpuPriority.High, IoPriority.Normal).Succeeded);
        using (var perf = _registry.OpenSubKey(PerfPath("game.exe"), writable: true))
        {
            perf!.DeleteValue("CpuPriorityClass", throwOnMissingValue: false);
            perf.DeleteValue("IoPriority", throwOnMissingValue: false);
        }

        var state = _store.GetPriorityState("game.exe");

        Assert.False(state.CpuPresent);
        Assert.False(state.IoPresent);
        Assert.True(state.OwnedBackup);
        Assert.False(state.On);
    }

    /// <summary>非整数值（字符串等）：只记存在性，值按不可比处理（Core 归类为 Drift）。</summary>
    [Fact]
    public void GetPriorityState_NonIntegerValue_PresentButValueNotComparable()
    {
        using (var perf = _registry.CreateSubKey(PerfPath("game.exe"), writable: true))
        {
            perf.SetValue("CpuPriorityClass", "2", RegistryValueKind.String);
        }

        var state = _store.GetPriorityState("game.exe");

        Assert.True(state.CpuPresent);
        Assert.Null(state.CpuValue);
    }

    /// <summary>值事实纯函数：DWord 报实际值，字符串等其他类型只报存在性，缺失值报不存在。</summary>
    [Fact]
    public void ReadValueFact_MapsPresenceAndIntegerValueOnly()
    {
        using var perf = _registry.CreateSubKey(PerfPath("game.exe"), writable: true);
        perf.SetValue("CpuPriorityClass", 2, RegistryValueKind.DWord);
        perf.SetValue("IoPriority", "1", RegistryValueKind.String);

        var cpu = IfeoPriorityStore.ReadValueFact(perf, "CpuPriorityClass");
        Assert.True(cpu.Present);
        Assert.Equal(2, cpu.Value);

        var io = IfeoPriorityStore.ReadValueFact(perf, "IoPriority");
        Assert.True(io.Present);
        Assert.Null(io.Value);

        var absent = IfeoPriorityStore.ReadValueFact(perf, "Missing");
        Assert.False(absent.Present);
        Assert.Null(absent.Value);
    }

    /// <summary>
    /// 接管验收（IFEO-01）：对外部值写入时快照记录外部原值与类型；移除后逐字还原外部原值
    /// （他人内容保留、备份清理），随后回到"值在、备份不在"的外部状态。
    /// </summary>
    [Fact]
    public void TakeOver_ForeignValues_BackupRecordsOriginalsAndRemovalRestoresThem()
    {
        using (var processKey = _registry.CreateSubKey(ProcessPath("game.exe"), writable: true))
        {
            processKey.SetValue("GlobalFlag", 0x100, RegistryValueKind.DWord);
            using var perf = processKey.CreateSubKey("PerfOptions", writable: true);
            perf.SetValue("CpuPriorityClass", 2, RegistryValueKind.DWord);
            perf.SetValue("IoPriority", "1", RegistryValueKind.String);
        }

        // 接管：写入覆盖外部值，快照记录外部原值（含类型）。
        Assert.True(_store.SetPriority("game.exe", CpuPriority.Realtime, IoPriority.VeryLow).Succeeded);
        using (var backup = Open($@"{BackupRoot}\game.exe"))
        {
            Assert.NotNull(backup);
            Assert.Equal(1, (int)backup!.GetValue("CpuExists")!);
            Assert.Equal(2, (int)backup.GetValue("CpuValue")!);
            Assert.Equal("DWord", backup.GetValue("CpuKind"));
            Assert.Equal(1, (int)backup.GetValue("IoExists")!);
            Assert.Equal("1", backup.GetValue("IoValue"));
            Assert.Equal("String", backup.GetValue("IoKind"));
        }

        using (var perf = Open(PerfPath("game.exe")))
        {
            Assert.Equal((int)CpuPriority.Realtime, (int)perf!.GetValue("CpuPriorityClass")!);
        }

        // 恢复：外部原值逐字还原（类型精确），他人内容保留，备份清理。
        Assert.Equal(PriorityRemovalStatus.Removed, _store.RemovePriority("game.exe").Status);
        using (var perf = Open(PerfPath("game.exe")))
        {
            Assert.NotNull(perf);
            Assert.Equal(2, (int)perf!.GetValue("CpuPriorityClass")!);
            Assert.Equal(RegistryValueKind.DWord, perf.GetValueKind("CpuPriorityClass"));
            Assert.Equal("1", perf.GetValue("IoPriority"));
            Assert.Equal(RegistryValueKind.String, perf.GetValueKind("IoPriority"));
        }

        using (var process = Open(ProcessPath("game.exe")))
        {
            Assert.Equal(0x100, (int)process!.GetValue("GlobalFlag")!);
        }

        Assert.Null(Open($@"{BackupRoot}\game.exe"));

        // 接管并恢复后回到外部状态：现网值在、备份不在（Core 归类为 Foreign，开关显示为关）。
        var state = _store.GetPriorityState("game.exe");
        Assert.True(state.CpuPresent);
        Assert.True(state.IoPresent);
        Assert.False(state.OwnedBackup);
        Assert.False(state.On);
    }

    // ---- 全链路：还原 → 备份清理 ----

    /// <summary>本工具创建的空壳键全部清空壳删除，备份键删除，注册表回到写入前状态。</summary>
    [Fact]
    public void RemovePriority_FreshProcessChain_RestoresAndCleansBackupAndEmptyShells()
    {
        Assert.True(_store.SetPriority("game.exe", CpuPriority.High, IoPriority.Normal).Succeeded);

        var removal = _store.RemovePriority("game.exe");

        Assert.Equal(PriorityRemovalStatus.Removed, removal.Status);
        Assert.Null(Open(PerfPath("game.exe")));
        Assert.Null(Open(ProcessPath("game.exe")));
        Assert.Null(Open($@"{BackupRoot}\game.exe"));
        Assert.False(_store.GetPriorityState("game.exe").On);
    }

    /// <summary>无备份不动：无本工具记录时返回 NotOwned，他人键/值原样保留，不创建任何 GameOptimizer 键。</summary>
    [Fact]
    public void RemovePriority_WithoutOwnedBackup_ReturnsNotOwnedAndTouchesNothing()
    {
        SeedForeignContent("game.exe");

        var removal = _store.RemovePriority("game.exe");

        Assert.Equal(PriorityRemovalStatus.NotOwned, removal.Status);
        using (var process = Open(ProcessPath("game.exe")))
        {
            Assert.NotNull(process);
            Assert.Equal(1, process!.ValueCount);
            Assert.Equal(0x100, (int)process.GetValue("GlobalFlag")!);
        }

        using (var perf = Open(PerfPath("game.exe")))
        {
            Assert.NotNull(perf);
            Assert.Equal(1, perf!.ValueCount);
            Assert.Equal("windbg.exe", perf.GetValue("Debugger"));
        }

        Assert.Null(Open(BackupRoot));
    }

    /// <summary>原类型精确还原：混合 DWord / String 原值与 Debugger 他人值，移除后逐字还原、键壳保留、备份清理。</summary>
    [Fact]
    public void RemovePriority_RestoresOriginalValuesAndKindsExactly()
    {
        using (var processKey = _registry.CreateSubKey(ProcessPath("game.exe"), writable: true))
        {
            processKey.SetValue("GlobalFlag", 0x100, RegistryValueKind.DWord);
            using var perf = processKey.CreateSubKey("PerfOptions", writable: true);
            perf.SetValue("CpuPriorityClass", 2, RegistryValueKind.DWord);
            perf.SetValue("IoPriority", "1", RegistryValueKind.String);
            perf.SetValue("Debugger", "windbg.exe", RegistryValueKind.String);
        }

        Assert.True(_store.SetPriority("game.exe", CpuPriority.Realtime, IoPriority.VeryLow).Succeeded);

        using (var backup = Open($@"{BackupRoot}\game.exe"))
        {
            Assert.NotNull(backup);
            Assert.Equal(9, backup!.ValueCount); // 两原始值都有记录：基础 3 值 + 每值 Exists/Value/Kind
            Assert.Equal(1, (int)backup.GetValue("ProcessKeyExists")!);
            Assert.Equal(1, (int)backup.GetValue("PerfOptionsKeyExists")!);
            Assert.Equal("DWord", backup.GetValue("CpuKind"));
            Assert.Equal(2, (int)backup.GetValue("CpuValue")!);
            Assert.Equal("String", backup.GetValue("IoKind"));
            Assert.Equal("1", backup.GetValue("IoValue"));
        }

        var removal = _store.RemovePriority("game.exe");

        Assert.Equal(PriorityRemovalStatus.Removed, removal.Status);
        using (var perf = Open(PerfPath("game.exe")))
        {
            Assert.NotNull(perf); // 键原本存在 → 保留
            Assert.Equal(3, perf!.ValueCount); // Debugger 等他人值原样保留
            Assert.Equal(2, (int)perf.GetValue("CpuPriorityClass")!);
            Assert.Equal(RegistryValueKind.DWord, perf.GetValueKind("CpuPriorityClass"));
            Assert.Equal("1", perf.GetValue("IoPriority"));
            Assert.Equal(RegistryValueKind.String, perf.GetValueKind("IoPriority")); // 原类型精确还原
            Assert.Equal("windbg.exe", perf.GetValue("Debugger"));
        }

        using (var process = Open(ProcessPath("game.exe")))
        {
            Assert.NotNull(process);
            Assert.Equal(0x100, (int)process!.GetValue("GlobalFlag")!);
        }

        Assert.Null(Open($@"{BackupRoot}\game.exe"));
    }

    /// <summary>原本存在的空 PerfOptions 键：移除后键壳保留（仅本工具创建的键才允许清空壳删除）。</summary>
    [Fact]
    public void RemovePriority_OriginalEmptyPerfKey_ShellRemains()
    {
        using (var processKey = _registry.CreateSubKey(ProcessPath("game.exe"), writable: true))
        {
            processKey.CreateSubKey("PerfOptions", writable: true).Dispose();
        }

        Assert.True(_store.SetPriority("game.exe", CpuPriority.Normal, IoPriority.Normal).Succeeded);
        Assert.Equal(PriorityRemovalStatus.Removed, _store.RemovePriority("game.exe").Status);

        using var perf = Open(PerfPath("game.exe"));
        Assert.NotNull(perf);
        Assert.Equal(0, perf!.ValueCount); // 值已还原为"不存在"，键壳保留
    }

    /// <summary>进程键原本存在、PerfOptions 由本工具创建：移除后 PerfOptions 空壳删除，进程键与内容保留。</summary>
    [Fact]
    public void RemovePriority_ProcessKeyPreExisted_OwnCreatedPerfKeyCleaned()
    {
        using (var processKey = _registry.CreateSubKey(ProcessPath("game.exe"), writable: true))
        {
            processKey.SetValue("GlobalFlag", 0x100, RegistryValueKind.DWord);
        }

        Assert.True(_store.SetPriority("game.exe", CpuPriority.Normal, IoPriority.Normal).Succeeded);
        Assert.Equal(PriorityRemovalStatus.Removed, _store.RemovePriority("game.exe").Status);

        Assert.Null(Open(PerfPath("game.exe")));
        using var process = Open(ProcessPath("game.exe"));
        Assert.NotNull(process);
        Assert.Equal(0x100, (int)process!.GetValue("GlobalFlag")!);
    }

    /// <summary>幂等：第二次移除无备份记录，返回 NotOwned 且不再改动。</summary>
    [Fact]
    public void RemovePriority_Twice_SecondReturnNotOwned()
    {
        Assert.True(_store.SetPriority("game.exe", CpuPriority.Normal, IoPriority.Normal).Succeeded);

        Assert.Equal(PriorityRemovalStatus.Removed, _store.RemovePriority("game.exe").Status);
        Assert.Equal(PriorityRemovalStatus.NotOwned, _store.RemovePriority("game.exe").Status);
    }

    /// <summary>备份存在但现场已被外部删除：还原步骤跳过，不抛异常，备份仍被清理。</summary>
    [Fact]
    public void RemovePriority_SystemStateManuallyRemoved_StillRemovesBackup()
    {
        Assert.True(_store.SetPriority("game.exe", CpuPriority.Normal, IoPriority.Normal).Succeeded);
        _registry.RemoveTreeForTest(ProcessPath("game.exe"));

        var removal = _store.RemovePriority("game.exe");

        Assert.Equal(PriorityRemovalStatus.Removed, removal.Status);
        Assert.Null(Open($@"{BackupRoot}\game.exe"));
    }

    [Fact]
    public void RemovePriority_BlankOrIllegalName_FailsWithoutTouching()
    {
        Assert.Equal("进程名不得为空", _store.RemovePriority("").Error);
        var illegal = _store.RemovePriority(@"a\b.exe");
        Assert.Equal(PriorityRemovalStatus.Error, illegal.Status);
        Assert.Contains("拒绝操作", illegal.Error);
        Assert.Null(Open(IfeoRoot));
    }

    // ---- GetBackedUpProcessNames（P4 卸载全量恢复的枚举面）----

    [Fact]
    public void GetBackedUpProcessNames_NoBackupRoot_ReturnsEmpty()
    {
        Assert.Empty(_store.GetBackedUpProcessNames());
    }

    /// <summary>优先读记录的原始进程名（含清洗后键名无法还原的现场）；旧版备份无记录值时回退键名。</summary>
    [Fact]
    public void GetBackedUpProcessNames_ReadsRecordedNamesWithKeyFallback()
    {
        Assert.True(_store.SetPriority("game.exe", CpuPriority.Normal, IoPriority.Normal).Succeeded);
        using (var legacy = _registry.CreateSubKey($@"{BackupRoot}\legacytool", writable: true))
        {
            // 旧版（PowerShell）备份：无 ProcessName 记录值。
            legacy.SetValue("CpuExists", 1, RegistryValueKind.DWord);
        }

        using (var sanitized = _registry.CreateSubKey($@"{BackupRoot}\game_mode", writable: true))
        {
            // 键名经非法字符清洗、记录值保留原始进程名的现场。
            sanitized.SetValue("ProcessName", "game|mode.exe", RegistryValueKind.String);
        }

        var names = _store.GetBackedUpProcessNames();

        Assert.Equal(3, names.Count);
        Assert.Equal(
            new[] { "game.exe", "legacytool", "game|mode.exe" }.OrderBy(n => n, StringComparer.Ordinal),
            names.OrderBy(n => n, StringComparer.Ordinal));
    }

    /// <summary>单个备份键读取失败不阻断其余条目的枚举（替身模拟 OpenSubKey 抛出）。</summary>
    [Fact]
    public void GetBackedUpProcessNames_BrokenEntry_IsSkipped()
    {
        Assert.True(_store.SetPriority("ok1.exe", CpuPriority.Normal, IoPriority.Normal).Succeeded);
        Assert.True(_store.SetPriority("ok2.exe", CpuPriority.Normal, IoPriority.Normal).Succeeded);
        _registry.BreakKeyForTest($@"{BackupRoot}\ok1.exe");

        Assert.Equal(["ok2.exe"], _store.GetBackedUpProcessNames());
    }

    // ---- internal static 纯函数（TEST-03 提取的接缝）----

    [Theory]
    [InlineData("game.exe", false)]
    [InlineData("vgtray", false)]
    [InlineData(@"a\b", true)]
    [InlineData("a/b", true)]
    [InlineData("a:b", true)]
    [InlineData("a*b", true)]
    [InlineData("a?b", true)]
    [InlineData("a\"b", true)]
    [InlineData("a<b", true)]
    [InlineData("a>b", true)]
    [InlineData("a|b", true)]
    public void ContainsIllegalKeyNameChars_MatchesRegistryIllegalChars(string name, bool expected)
    {
        Assert.Equal(expected, IfeoPriorityStore.ContainsIllegalKeyNameChars(name));
    }

    [Theory]
    [InlineData("game.exe", "game.exe")]
    [InlineData("正常名字", "正常名字")]
    [InlineData(@"a|b:c*d?e""f<g>h\i/j", "a_b_c_d_e_f_g_h_i_j")]
    public void GetSafeKeyName_ReplacesIllegalCharsWithUnderscore(string name, string expected)
    {
        Assert.Equal(expected, IfeoPriorityStore.GetSafeKeyName(name));
    }

    /// <summary>快照对比：已有备份保留最初记录，无备份才允许记录。</summary>
    [Fact]
    public void ShouldSaveSnapshot_OnlyWithoutExistingBackup()
    {
        Assert.False(IfeoPriorityStore.ShouldSaveSnapshot(backupKeyExists: true));
        Assert.True(IfeoPriorityStore.ShouldSaveSnapshot(backupKeyExists: false));
    }

    [Theory]
    [InlineData("DWord", RegistryValueKind.DWord)]
    [InlineData("String", RegistryValueKind.String)]
    [InlineData("ExpandString", RegistryValueKind.ExpandString)]
    [InlineData("MultiString", RegistryValueKind.MultiString)]
    [InlineData("Binary", RegistryValueKind.Binary)]
    [InlineData("QWord", RegistryValueKind.QWord)]
    [InlineData("Unknown", RegistryValueKind.Unknown)] // 已定义成员，正常解析
    [InlineData("dword", RegistryValueKind.String)]    // Enum.TryParse 两参重载区分大小写
    [InlineData("Bogus", RegistryValueKind.String)]
    [InlineData("", RegistryValueKind.String)]
    [InlineData(null, RegistryValueKind.String)]
    public void ParseValueKind_FallsBackToStringOnUnrecognized(string? kindText, RegistryValueKind expected)
    {
        Assert.Equal(expected, IfeoPriorityStore.ParseValueKind(kindText));
    }

    [Fact]
    public void MapPersistedValue_NotRecordedOrMissingValue_MapsToAbsent()
    {
        Assert.Null(IfeoPriorityStore.MapPersistedValue(exists: false, 5, "DWord"));
        Assert.Null(IfeoPriorityStore.MapPersistedValue(exists: true, null, "DWord"));
    }

    [Fact]
    public void MapPersistedValue_RecordedValue_MapsRawValueAndKind()
    {
        var dword = IfeoPriorityStore.MapPersistedValue(exists: true, 2, "DWord");
        Assert.Equal(2, dword!.Value);
        Assert.Equal(RegistryValueKind.DWord, dword.Kind);

        var unknownKind = IfeoPriorityStore.MapPersistedValue(exists: true, "text", "Bogus");
        Assert.Equal("text", unknownKind!.Value);
        Assert.Equal(RegistryValueKind.String, unknownKind.Kind);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, 0, false)]
    [InlineData(0, 1, false)]
    [InlineData(2, 3, false)]
    public void IsEmptyShell_RequiresNoSubKeysAndNoValues(int subKeyCount, int valueCount, bool expected)
    {
        Assert.Equal(expected, IfeoPriorityStore.IsEmptyShell(subKeyCount, valueCount));
    }

    [Theory]
    [InlineData("key", "original", "original")]
    [InlineData("key", null, "key")]
    [InlineData("key", "", "key")]
    [InlineData("key", "   ", "key")]
    public void ResolveBackedUpProcessName_FallsBackToKeyNameOnMissingRecord(
        string backupKeyName, string? recorded, string expected)
    {
        Assert.Equal(expected, IfeoPriorityStore.ResolveBackedUpProcessName(backupKeyName, recorded));
    }

    /// <summary>仅删两值的键范围判定：只清"本工具创建（原始不存在）"的键；每路径只尝试一次（IFEO-02 去重）。</summary>
    [Theory]
    [InlineData(true, true, "")]           // 两键均原本存在：无清理范围
    [InlineData(false, true, "F")]         // PerfOptions 由本工具创建
    [InlineData(true, false, "F,P")]       // 进程键由本工具创建：先清 PerfOptions，再清进程键
    [InlineData(false, false, "F,P")]      // 两键均由本工具创建：每路径一次（不再重复尝试 PerfOptions）
    public void GetEmptyShellCleanupPaths_CoversOnlyKeysCreatedByThisTool(
        bool perfOptionsKeyExisted, bool processKeyExisted, string expectedPathShape)
    {
        var backup = new PerfOptionsSnapshot
        {
            ProcessKeyExists = processKeyExisted,
            PerfOptionsKeyExists = perfOptionsKeyExisted,
        };

        var paths = IfeoPriorityStore.GetEmptyShellCleanupPaths(backup, processPath: "P", perfPath: "F");

        Assert.Equal(expectedPathShape, string.Join(',', paths.Select(p => p == "F" ? "F" : "P")));
    }

    // ---- 空壳删除的并发重建（IFEO-02）----

    /// <summary>
    /// 检查与删除之间他人写入子键：删除被拒按"已被他人重建"跳过——恢复结局仍为 Removed
    /// （旧实现让异常冒到整体 catch 误报"恢复失败"），他人子键与键壳保留，备份照常清理。
    /// </summary>
    [Fact]
    public void RemovePriority_SubKeyRebuiltBetweenCheckAndDelete_SkipsShellCleanupWithoutFailing()
    {
        Assert.True(_store.SetPriority("game.exe", CpuPriority.High, IoPriority.Normal).Succeeded);
        var rebuilt = false;
        _registry.BeforeDeleteSubKey = path =>
        {
            if (rebuilt || path != PerfPath("game.exe"))
            {
                return;
            }

            rebuilt = true;
            using var child = _registry.CreateSubKey($@"{path}\ForeignChild", writable: true);
        };

        var removal = _store.RemovePriority("game.exe");

        Assert.Equal(PriorityRemovalStatus.Removed, removal.Status);
        using (var perf = Open(PerfPath("game.exe")))
        {
            Assert.NotNull(perf);
            Assert.False(IfeoPriorityStore.ReadValueFact(perf!, "CpuPriorityClass").Present); // 两值已还原为不存在
            Assert.False(IfeoPriorityStore.ReadValueFact(perf, "IoPriority").Present);
            Assert.Equal(["ForeignChild"], perf.GetSubKeyNames()); // 他人重建的子键原样保留
        }

        using (var process = Open(ProcessPath("game.exe")))
        {
            Assert.NotNull(process); // 内含他人重建的 PerfOptions，进程键壳一并保留
            Assert.Equal(["PerfOptions"], process!.GetSubKeyNames());
        }

        Assert.Null(Open($@"{BackupRoot}\game.exe"));
        Assert.Equal(0, _registry.LiveHandleCount);
    }

    /// <summary>空壳删除结局如实细分：不存在 / 非空 / 已删除 / 并发重建四种互不混淆（IFEO-02）。</summary>
    [Fact]
    public void DeleteKeyIfEmpty_DistinguishesCleanupOutcomes()
    {
        const string root = @"SOFTWARE\GameOptimizer-IFEO02-Probe";
        Assert.Equal(EmptyShellCleanupOutcome.AlreadyAbsent, _store.DeleteKeyIfEmpty($@"{root}\Absent"));

        using (var nonEmpty = _registry.CreateSubKey($@"{root}\NonEmpty", writable: true))
        {
            nonEmpty.SetValue("Debugger", "windbg.exe", RegistryValueKind.String);
        }

        Assert.Equal(EmptyShellCleanupOutcome.NotEmpty, _store.DeleteKeyIfEmpty($@"{root}\NonEmpty"));
        using (var nonEmptyAfter = Open($@"{root}\NonEmpty"))
        {
            Assert.NotNull(nonEmptyAfter); // 非空键不删除
        }

        using (var empty = _registry.CreateSubKey($@"{root}\Empty", writable: true))
        {
        }

        Assert.Equal(EmptyShellCleanupOutcome.Deleted, _store.DeleteKeyIfEmpty($@"{root}\Empty"));
        Assert.Null(Open($@"{root}\Empty"));

        using (var rebuilt = _registry.CreateSubKey($@"{root}\Rebuilt", writable: true))
        {
        }

        var injected = false;
        _registry.BeforeDeleteSubKey = path =>
        {
            if (injected || path != $@"{root}\Rebuilt")
            {
                return;
            }

            injected = true;
            using var child = _registry.CreateSubKey($@"{path}\Child", writable: true);
        };

        Assert.Equal(EmptyShellCleanupOutcome.RebuiltByOthers, _store.DeleteKeyIfEmpty($@"{root}\Rebuilt"));
        using (var rebuilt = Open($@"{root}\Rebuilt"))
        {
            Assert.NotNull(rebuilt);
            Assert.Equal(["Child"], rebuilt!.GetSubKeyNames());
        }

        Assert.Equal(0, _registry.LiveHandleCount);
    }

    // ---- 资源释放（RES-01）----

    /// <summary>
    /// 全链路操作不得泄漏注册表句柄（RES-01）：内存替身按"未 Dispose 的句柄数"计数，
    /// 覆盖快照探测 / 备份键探测两条旧实现中"OpenSubKey(...) is not null"形态的泄漏点
    /// （真实 RegistryKey 句柄只靠终结器兜底，长会话累积）。
    /// </summary>
    [Fact]
    public void SetGetRemoveCycle_LeavesNoRegistryHandlesOpen()
    {
        Assert.True(_store.SetPriority("game.exe", CpuPriority.High, IoPriority.Low).Succeeded);
        Assert.True(_store.GetPriorityState("game.exe").On);
        // 第二次写入命中"备份键已存在"的探测路径（旧实现在此泄漏句柄）。
        Assert.True(_store.SetPriority("game.exe", CpuPriority.Normal, IoPriority.Normal).Succeeded);
        Assert.Equal(PriorityRemovalStatus.Removed, _store.RemovePriority("game.exe").Status);
        _store.GetBackedUpProcessNames();

        Assert.Equal(0, _registry.LiveHandleCount);
    }

    /// <summary>查询与移除不触碰系统的路径（键不存在 / 外部值无备份）同样零句柄残留（RES-01）。</summary>
    [Fact]
    public void QueryAndRemoveWithoutOwnedBackup_LeaveNoRegistryHandlesOpen()
    {
        Assert.False(_store.GetPriorityState("absent.exe").On);
        Assert.Equal(PriorityRemovalStatus.NotOwned, _store.RemovePriority("absent.exe").Status);

        SeedForeignContent("foreign.exe");
        Assert.False(_store.GetPriorityState("foreign.exe").On);
        Assert.Equal(PriorityRemovalStatus.NotOwned, _store.RemovePriority("foreign.exe").Status);

        Assert.Equal(0, _registry.LiveHandleCount);
    }

    // ---- 现场构造 ----

    private void SeedForeignContent(string process)
    {
        using var processKey = _registry.CreateSubKey(ProcessPath(process), writable: true);
        processKey.SetValue("GlobalFlag", 0x100, RegistryValueKind.DWord);
        using var perf = processKey.CreateSubKey("PerfOptions", writable: true);
        perf.SetValue("Debugger", "windbg.exe", RegistryValueKind.String);
    }
}

/// <summary>
/// 内存注册表树（TEST-03 测试替身）：镜像 <see cref="IIfeoRegistryRoot"/> / <see cref="IRegistryKeyHandle"/>
/// 的使用面语义 —— 键名大小写不敏感、缺失值 GetValue 返回 null / GetValueKind 抛出、
/// DeleteValue / DeleteSubKey 的 throwOnMissing 语义、含子键的 DeleteSubKey 拒绝。
/// 另按"未 Dispose 的句柄数"计数（RES-01 泄漏回归）：操作完成后 <see cref="LiveHandleCount"/> 应归零。
/// </summary>
internal sealed class InMemoryRegistryRoot : IIfeoRegistryRoot
{
    private readonly Node _root = new();
    private int _liveHandles;

    /// <summary>当前已打开且尚未 Dispose 的键句柄数（真实 RegistryKey 句柄泄漏在此显形）。</summary>
    internal int LiveHandleCount => Volatile.Read(ref _liveHandles);

    /// <summary>测试辅助：每次 DeleteSubKey 调用前触发（模拟"检查与删除之间"的并发写入，IFEO-02）。</summary>
    internal Action<string>? BeforeDeleteSubKey { get; set; }

    public IRegistryKeyHandle? OpenSubKey(string path, bool writable)
    {
        var node = Navigate(path);
        return node is null ? null : OpenHandle(node, this);
    }

    public IRegistryKeyHandle CreateSubKey(string path, bool writable) => new Handle(NavigateOrCreate(path), this);

    public void DeleteSubKey(string path, bool throwOnMissingSubKey)
    {
        BeforeDeleteSubKey?.Invoke(path);
        var (parent, name) = SplitParent(path);
        if (parent is null || !parent.Children.TryGetValue(name, out var node))
        {
            if (throwOnMissingSubKey)
            {
                throw new ArgumentException($"注册表键不存在：{path}");
            }

            return;
        }

        if (node.Children.Count > 0)
        {
            // 镜像 RegistryKey.DeleteSubKey：目标含子键时抛出（与 throwOnMissingSubKey 无关）。
            throw new InvalidOperationException($"键含子键，拒绝删除：{path}");
        }

        parent.Children.Remove(name);
    }

    /// <summary>测试辅助：直接移除整棵子树（模拟"键被外部删除"的现场）。</summary>
    public void RemoveTreeForTest(string path)
    {
        var (parent, name) = SplitParent(path);
        parent?.Children.Remove(name);
    }

    /// <summary>测试辅助：标记键为"读取失败"（模拟 GetBackedUpProcessNames 的单键损坏现场）。</summary>
    public void BreakKeyForTest(string path)
    {
        var node = Navigate(path) ?? throw new ArgumentException($"测试辅助：键不存在 {path}");
        node.Broken = true;
    }

    /// <summary>
    /// 测试辅助：标记某个值为"kind 读取失败"（值本身仍可读）——
    /// 模拟 GetValue 与 GetValueKind 之间值被外部改动的竞态现场（ERR-04 失败注入）。
    /// </summary>
    public void BreakValueKindForTest(string path, string valueName)
    {
        var node = Navigate(path) ?? throw new ArgumentException($"测试辅助：键不存在 {path}");
        node.BrokenValueKinds.Add(valueName);
    }

    internal static IRegistryKeyHandle OpenHandle(Node node, InMemoryRegistryRoot root)
    {
        if (node.Broken)
        {
            throw new InvalidOperationException("模拟键读取失败");
        }

        return new Handle(node, root);
    }

    private Node? Navigate(string path)
    {
        var current = _root;
        foreach (var segment in SplitSegments(path))
        {
            if (current is null || !current.Children.TryGetValue(segment, out var next))
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    private Node NavigateOrCreate(string path)
    {
        var current = _root;
        foreach (var segment in SplitSegments(path))
        {
            if (!current.Children.TryGetValue(segment, out var next))
            {
                next = new Node();
                current.Children[segment] = next;
            }

            current = next;
        }

        return current;
    }

    private (Node? Parent, string Name) SplitParent(string path)
    {
        var segments = SplitSegments(path);
        var parent = segments.Length == 1 ? _root : Navigate(string.Join('\\', segments[..^1]));
        return (parent, segments[^1]);
    }

    private static string[] SplitSegments(string path) =>
        path.Split('\\', StringSplitOptions.RemoveEmptyEntries);

    internal sealed class Node
    {
        public bool Broken { get; set; }

        /// <summary>标记为"kind 读取失败"的值名（值本身仍可读；ERR-04 失败注入）。</summary>
        public HashSet<string> BrokenValueKinds { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, ValueEntry> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed record ValueEntry(object Value, RegistryValueKind Kind);

    private sealed class Handle : IRegistryKeyHandle
    {
        private readonly Node _node;
        private readonly InMemoryRegistryRoot _root;
        private int _disposed;

        public Handle(Node node, InMemoryRegistryRoot root)
        {
            _node = node;
            _root = root;
            Interlocked.Increment(ref root._liveHandles);
        }

        public object? GetValue(string name) =>
            _node.Values.TryGetValue(name, out var entry) ? entry.Value : null;

        public RegistryValueKind GetValueKind(string name) =>
            _node.BrokenValueKinds.Contains(name) ? throw new InvalidOperationException($"模拟值 kind 读取失败：{name}")
            : _node.Values.TryGetValue(name, out var entry)
                ? entry.Kind
                : throw new InvalidOperationException($"值不存在：{name}");

        public void SetValue(string name, object value, RegistryValueKind kind) =>
            _node.Values[name] = new ValueEntry(value, kind);

        public void DeleteValue(string name, bool throwOnMissingValue)
        {
            if (!_node.Values.Remove(name) && throwOnMissingValue)
            {
                throw new ArgumentException($"值不存在：{name}");
            }
        }

        public int SubKeyCount => _node.Children.Count;

        public int ValueCount => _node.Values.Count;

        public IReadOnlyList<string> GetSubKeyNames() => _node.Children.Keys.ToArray();

        public IRegistryKeyHandle? OpenSubKey(string name, bool writable) =>
            _node.Children.TryGetValue(name, out var child) ? InMemoryRegistryRoot.OpenHandle(child, _root) : null;

        public IRegistryKeyHandle CreateSubKey(string name, bool writable)
        {
            if (!_node.Children.TryGetValue(name, out var child))
            {
                child = new Node();
                _node.Children[name] = child;
            }

            return InMemoryRegistryRoot.OpenHandle(child, _root);
        }

        public void Close()
        {
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref _root._liveHandles);
            }
        }
    }
}
