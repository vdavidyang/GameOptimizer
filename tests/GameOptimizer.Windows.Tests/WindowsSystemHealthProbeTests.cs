using GameOptimizer.Core.Health;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.Health;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 系统体检探针的事实映射回归（FEAT-29）：注册表 / 拓扑 / powercfg 以替身注入，锁定
/// "请求了哪些键值路径"（注册表路径即探针契约）与逐项失败折算 —— 探针不抛出、不猜测，
/// 任一项失败只落在该项自己的失败通道。注册表真实实现的"缺失 = Absent"折算另有确定性用例
/// （真实只读打开，键不存在即可判定，无需提升权限）。
/// </summary>
public sealed class WindowsSystemHealthProbeTests
{
    [Fact]
    public void ReadFacts_RequestsExactlyTheDocumentedKeyPaths()
    {
        var registry = new FakeRegistry();
        var probe = CreateProbe(registry, hardware: new FixedHardware(new ProcessorTopology()), runner: ListRunner());

        probe.ReadFacts();

        Assert.Equal(
        [
            (SystemHealthRegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode", FakeRegistry.Kind.Dword),
            (SystemHealthRegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", FakeRegistry.Kind.Dword),
            (SystemHealthRegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", FakeRegistry.Kind.Dword),
            (SystemHealthRegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", FakeRegistry.Kind.Dword),
            (SystemHealthRegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity", FakeRegistry.Kind.Dword),
            (SystemHealthRegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", FakeRegistry.Kind.Dword),
            (SystemHealthRegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending", string.Empty, FakeRegistry.Kind.SubKey),
            (SystemHealthRegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired", string.Empty, FakeRegistry.Kind.SubKey),
            (SystemHealthRegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager", "PendingFileRenameOperations", FakeRegistry.Kind.NonEmptyValue),
            (SystemHealthRegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection", "DisableRealTimeMonitoring", FakeRegistry.Kind.Dword),
        ], registry.Requests.Where(request => request.ReadKind != FakeRegistry.Kind.Count).ToList());

        Assert.Equal(
        [
            @"SOFTWARE\Microsoft\Windows Defender\Exclusions\Paths",
            @"SOFTWARE\Microsoft\Windows Defender\Exclusions\Extensions",
            @"SOFTWARE\Microsoft\Windows Defender\Exclusions\Processes",
        ], registry.Requests.Where(request => request.ReadKind == FakeRegistry.Kind.Count).Select(request => request.KeyPath));
    }

    [Fact]
    public void ReadFacts_MapsRegistryValuesIntoFacts()
    {
        var registry = new FakeRegistry();
        registry.DwordValues[@"Software\Microsoft\GameBar\AllowAutoGameMode"] = 1;
        registry.DwordValues[@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode"] = 2;
        registry.SubKeys.Add(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        registry.NonEmptyValues.Add(@"SYSTEM\CurrentControlSet\Control\Session Manager\PendingFileRenameOperations");
        registry.ExclusionCounts[@"SOFTWARE\Microsoft\Windows Defender\Exclusions\Paths"] = 2;
        registry.ExclusionCounts[@"SOFTWARE\Microsoft\Windows Defender\Exclusions\Extensions"] = 1;
        registry.ExclusionCounts[@"SOFTWARE\Microsoft\Windows Defender\Exclusions\Processes"] = 3;
        var probe = CreateProbe(registry, new FixedHardware(new ProcessorTopology()), ListRunner());

        var facts = probe.ReadFacts();

        Assert.Equal(1, facts.GameModeAllowAuto.Dword);
        Assert.Equal(2, facts.HwSchMode.Dword);
        Assert.True(facts.CbsRebootPending.ValuePresent);
        Assert.False(facts.WuRebootRequired.ValuePresent);
        Assert.True(facts.PendingFileRename.ValuePresent);
        // 未配置的值如实呈"不存在"，不猜成默认值（默认折算在 Core 归类）。
        Assert.False(facts.DefenderDisableRealtime.ValuePresent);
        Assert.Null(facts.DefenderDisableRealtime.Dword);
        Assert.True(facts.DefenderExclusions.Succeeded);
        Assert.Equal(6, facts.DefenderExclusions.Total);
    }

    [Fact]
    public void ReadFacts_MissingSubKeys_CountAsZeroExclusionsWithoutFailure()
    {
        var probe = CreateProbe(new FakeRegistry(), new FixedHardware(new ProcessorTopology()), ListRunner());

        var facts = probe.ReadFacts();

        Assert.True(facts.DefenderExclusions.Succeeded);
        Assert.Equal(0, facts.DefenderExclusions.Total);
    }

    [Fact]
    public void ReadFacts_TopologyProbeResult_IsCarriedIntoFacts()
    {
        var topology = new ProcessorTopology
        {
            LogicalProcessorCount = 16,
            PhysicalCoreCount = 8,
            EfficiencyClasses = [0, 1],
            PerformanceCoreCount = 6,
            EfficiencyCoreCount = 2,
        };
        var probe = CreateProbe(new FakeRegistry(), new FixedHardware(topology), ListRunner());

        var facts = probe.ReadFacts();

        Assert.Same(topology, facts.Topology);
        Assert.Null(facts.TopologyError);
    }

    [Fact]
    public void ReadFacts_TopologyProbeThrows_IsFoldedIntoTopologyErrorWithoutThrowing()
    {
        var probe = CreateProbe(new FakeRegistry(), new ThrowingHardware(), ListRunner());

        var facts = probe.ReadFacts();

        Assert.Null(facts.Topology);
        Assert.Contains("拓扑不可用", facts.TopologyError);
    }

    [Fact]
    public void ReadFacts_PowerCfgListOutput_DuplicateNamesAreReported()
    {
        var output = string.Join(Environment.NewLine,
            "电源方案 GUID: 11111111-2222-3333-4444-555555555555  (高性能) *",
            "电源方案 GUID: 22222222-3333-4444-5555-666666666666  (高性能)",
            "电源方案 GUID: 33333333-4444-5555-6666-777777777777  (平衡)");
        var probe = CreateProbe(new FakeRegistry(), new FixedHardware(new ProcessorTopology()), ListRunner(new(0, output, string.Empty)));

        var facts = probe.ReadFacts();

        Assert.True(facts.PowerPlanListSucceeded);
        var duplicates = Assert.Single(facts.DuplicatePowerPlanNames);
        Assert.Equal("高性能", duplicates);
    }

    [Fact]
    public void ReadFacts_PowerCfgFails_IsFoldedIntoListFailure()
    {
        var probe = CreateProbe(
            new FakeRegistry(), new FixedHardware(new ProcessorTopology()),
            ListRunner(new PowerCfgRunResult(1, string.Empty, "拒绝访问")));

        var facts = probe.ReadFacts();

        Assert.False(facts.PowerPlanListSucceeded);
        Assert.Contains("powercfg /list 退出码 1", facts.PowerPlanListError);
        Assert.Empty(facts.DuplicatePowerPlanNames);
    }

    // —— 真实注册表实现的缺失折算（只读、确定性：不存在的键不会创建）——

    [Fact]
    public void RegistryAccess_MissingKeys_ReadAsAbsentWithoutCreatingThem()
    {
        var access = new SystemHealthRegistryAccess();
        var missingPath = $@"Software\GameOptimizer\HealthProbeMissing_{Guid.NewGuid():N}";

        Assert.False(access.ReadDwordValue(SystemHealthRegistryHive.CurrentUser, missingPath, "Any").ValuePresent);
        Assert.False(access.SubKeyExists(SystemHealthRegistryHive.CurrentUser, missingPath).ValuePresent);
        Assert.False(access.NonEmptyValueExists(SystemHealthRegistryHive.CurrentUser, missingPath, "Any").ValuePresent);

        var counts = access.CountValues(SystemHealthRegistryHive.LocalMachine,
            [$@"SOFTWARE\GameOptimizer\HealthProbeMissing_{Guid.NewGuid():N}\Paths"]);
        Assert.True(counts.Succeeded);
        Assert.Equal(0, counts.Total);
    }

    // —— "不注入任何写接口"的验收项（适配器侧构造参数锁定）——

    [Fact]
    public void Probe_PublicConstructor_TakesOnlyTheReadOnlyHardwareInspector()
    {
        var constructor = Assert.Single(typeof(WindowsSystemHealthProbe).GetConstructors(),
            c => c.IsPublic);
        Assert.Equal([typeof(ISystemHardwareInspector)], constructor.GetParameters().Select(p => p.ParameterType));
    }

    private static WindowsSystemHealthProbe CreateProbe(
        FakeRegistry registry,
        ISystemHardwareInspector hardware,
        Func<IReadOnlyList<string>, PowerCfgRunResult> runner) => new(registry, hardware, runner);

    private static Func<IReadOnlyList<string>, PowerCfgRunResult> ListRunner(PowerCfgRunResult? result = null) =>
        _ => result ?? new PowerCfgRunResult(0, string.Empty, string.Empty);

    /// <summary>内存注册表假件：记录请求（hive + 路径 + 读取种类），按字典回放值。</summary>
    private sealed class FakeRegistry : ISystemHealthRegistry
    {
        internal enum Kind { Dword, SubKey, NonEmptyValue, Count, }

        public readonly List<(SystemHealthRegistryHive Hive, string KeyPath, string ValueName, Kind ReadKind)> Requests = [];
        public readonly Dictionary<string, int> DwordValues = [];
        public readonly HashSet<string> SubKeys = [];
        public readonly HashSet<string> NonEmptyValues = [];
        public readonly Dictionary<string, int> ExclusionCounts = [];

        public SystemHealthRegistryRead ReadDwordValue(SystemHealthRegistryHive hive, string keyPath, string valueName)
        {
            Requests.Add((hive, keyPath, valueName, Kind.Dword));
            var path = $"{keyPath}\\{valueName}";
            return DwordValues.TryGetValue(path, out var value)
                ? SystemHealthRegistryRead.Value(value)
                : SystemHealthRegistryRead.Absent;
        }

        public SystemHealthRegistryRead SubKeyExists(SystemHealthRegistryHive hive, string keyPath)
        {
            Requests.Add((hive, keyPath, string.Empty, Kind.SubKey));
            return SubKeys.Contains(keyPath) ? SystemHealthRegistryRead.Present : SystemHealthRegistryRead.Absent;
        }

        public SystemHealthRegistryRead NonEmptyValueExists(SystemHealthRegistryHive hive, string keyPath, string valueName)
        {
            Requests.Add((hive, keyPath, valueName, Kind.NonEmptyValue));
            return NonEmptyValues.Contains($"{keyPath}\\{valueName}")
                ? SystemHealthRegistryRead.Present
                : SystemHealthRegistryRead.Absent;
        }

        public DefenderExclusionCounts CountValues(SystemHealthRegistryHive hive, IReadOnlyList<string> keyPaths)
        {
            foreach (var keyPath in keyPaths)
            {
                ExclusionCounts.TryGetValue(keyPath, out var count);
                Requests.Add((hive, keyPath, string.Empty, Kind.Count));
            }

            return new DefenderExclusionCounts
            {
                Paths = ExclusionCounts.GetValueOrDefault(keyPaths[0]),
                Extensions = ExclusionCounts.GetValueOrDefault(keyPaths.ElementAtOrDefault(1) ?? string.Empty),
                Processes = ExclusionCounts.GetValueOrDefault(keyPaths.ElementAtOrDefault(2) ?? string.Empty),
            };
        }
    }

    private sealed class FixedHardware(ProcessorTopology topology) : ISystemHardwareInspector
    {
        public PowerSupplyStatus GetPowerSupply() => new();

        public ProcessorTopology GetProcessorTopology() => topology;
    }

    private sealed class ThrowingHardware : ISystemHardwareInspector
    {
        public PowerSupplyStatus GetPowerSupply() => new();

        public ProcessorTopology GetProcessorTopology() => throw new InvalidOperationException("拓扑不可用");
    }
}
