using GameOptimizer.Core.Health;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 系统体检归类用例矩阵（FEAT-29）：探针替身注入原始事实，锁定逐项"正常 / 建议关注 / 无法确认"
/// 的判定 —— 读取失败绝不折算成开启或关闭、"值未设置按 Windows 文档默认折算"的映射集中在
/// 本用例（IFEO-01 同一纪律：适配器只报事实，Core 归类）。另以反射锁定体检面只含读取方法
/// （"断言不注入任何写接口"的验收项）。
/// </summary>
public sealed class SystemHealthCheckServiceTests
{
    // —— 固定集合与顺序 ——

    [Fact]
    public void Probe_DefaultFacts_ProducesNineItemsInFixedOrder()
    {
        var report = new SystemHealthCheckService(new FixedProbe(new SystemHealthProbeFacts())).Probe();

        var expectedIds = new[]
        {
            SystemHealthCheckIds.GameMode,
            SystemHealthCheckIds.GameBarBackgroundRecording,
            SystemHealthCheckIds.HardwareAcceleratedGpuScheduling,
            SystemHealthCheckIds.VirtualizationBasedSecurity,
            SystemHealthCheckIds.PendingReboot,
            SystemHealthCheckIds.DefenderRealTimeProtection,
            SystemHealthCheckIds.DefenderExclusions,
            SystemHealthCheckIds.PowerPlanDuplicateNames,
            SystemHealthCheckIds.HybridTopology,
        };
        Assert.Equal(expectedIds, report.Items.Select(item => item.Id));
    }

    // —— 游戏模式 ——

    [Fact]
    public void GameMode_ExplicitOnAndOff_MapToOkAndAttention()
    {
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts with { GameModeAllowAuto = SystemHealthRegistryRead.Value(1) }));
        var off = Check(facts => facts with { GameModeAllowAuto = SystemHealthRegistryRead.Value(0) });
        Assert.Equal(SystemHealthCheckState.Attention, off.State);
        Assert.Contains("已显式关闭", off.Detail);
    }

    [Fact]
    public void GameMode_ValueAbsent_FallsBackToDocumentedDefaultAsOk()
    {
        var item = Check(facts => facts);
        Assert.Equal(SystemHealthCheckState.Ok, item.State);
        Assert.Contains("未显式设置", item.Detail);
    }

    [Fact]
    public void GameMode_ReadFailed_IsUnknownWithReasonNeverGuessed()
    {
        var item = Check(facts => facts with { GameModeAllowAuto = SystemHealthRegistryRead.Failed("注册表读取被拒绝") });
        Assert.Equal(SystemHealthCheckState.Unknown, item.State);
        Assert.Contains("注册表读取被拒绝", item.Detail);
    }

    [Fact]
    public void GameMode_NonNumericValue_IsUnknownNotGuessed()
    {
        Assert.Equal(SystemHealthCheckState.Unknown, StateOf(facts => facts with { GameModeAllowAuto = SystemHealthRegistryRead.NonNumeric }));
    }

    // —— Game Bar 后台录制 ——

    [Fact]
    public void GameBarRecording_EitherExplicitZero_IsOk()
    {
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts with
        {
            GameDvrEnabled = SystemHealthRegistryRead.Value(0),
            GameDvrAppCapture = SystemHealthRegistryRead.Value(1),
        }, SystemHealthCheckIds.GameBarBackgroundRecording));
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts with
        {
            GameDvrEnabled = SystemHealthRegistryRead.Value(1),
            GameDvrAppCapture = SystemHealthRegistryRead.Value(0),
        }, SystemHealthCheckIds.GameBarBackgroundRecording));
    }

    [Fact]
    public void GameBarRecording_BothUnset_FallsBackToDocumentedDefaultAsAttention()
    {
        var item = Check(facts => facts, SystemHealthCheckIds.GameBarBackgroundRecording);
        Assert.Equal(SystemHealthCheckState.Attention, item.State);
        Assert.Contains("Windows 默认开启", item.Detail);
    }

    [Fact]
    public void GameBarRecording_ExplicitOn_IsAttention()
    {
        var item = Check(facts => facts with
        {
            GameDvrEnabled = SystemHealthRegistryRead.Value(1),
            GameDvrAppCapture = SystemHealthRegistryRead.Value(1),
        }, SystemHealthCheckIds.GameBarBackgroundRecording);
        Assert.Equal(SystemHealthCheckState.Attention, item.State);
        Assert.Contains("已显式开启", item.Detail);
    }

    [Fact]
    public void GameBarRecording_OneReadFailed_IsUnknownNamingTheFailedValue()
    {
        var item = Check(facts => facts with
        {
            GameDvrEnabled = SystemHealthRegistryRead.Value(1),
            GameDvrAppCapture = SystemHealthRegistryRead.Failed("访问被拒"),
        }, SystemHealthCheckIds.GameBarBackgroundRecording);
        Assert.Equal(SystemHealthCheckState.Unknown, item.State);
        Assert.Contains("AppCaptureEnabled", item.Detail);
        Assert.Contains("访问被拒", item.Detail);
    }

    // —— HAGS ——

    [Fact]
    public void GpuScheduling_ExplicitTwoAndOne_MapToOkAndAttention()
    {
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts with { HwSchMode = SystemHealthRegistryRead.Value(2) }, SystemHealthCheckIds.HardwareAcceleratedGpuScheduling));
        Assert.Equal(SystemHealthCheckState.Attention, StateOf(facts => facts with { HwSchMode = SystemHealthRegistryRead.Value(1) }, SystemHealthCheckIds.HardwareAcceleratedGpuScheduling));
    }

    [Fact]
    public void GpuScheduling_ValueAbsent_CannotBeConfirmed()
    {
        var item = Check(facts => facts, SystemHealthCheckIds.HardwareAcceleratedGpuScheduling);
        Assert.Equal(SystemHealthCheckState.Unknown, item.State);
        Assert.Contains("无法从注册表确认", item.Detail);
    }

    // —— VBS / 内存完整性 ——

    [Fact]
    public void Virtualization_HvciExplicitOneAndZero_MapToAttentionAndOk()
    {
        Assert.Equal(SystemHealthCheckState.Attention, StateOf(facts => facts with { HvciEnabled = SystemHealthRegistryRead.Value(1) }, SystemHealthCheckIds.VirtualizationBasedSecurity));
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts with
        {
            HvciEnabled = SystemHealthRegistryRead.Value(0),
            VbsEnabled = SystemHealthRegistryRead.Value(1),
        }, SystemHealthCheckIds.VirtualizationBasedSecurity));
    }

    [Fact]
    public void Virtualization_HvciUnset_FallsBackToVbsFact()
    {
        Assert.Equal(SystemHealthCheckState.Attention, StateOf(facts => facts with { VbsEnabled = SystemHealthRegistryRead.Value(1) }, SystemHealthCheckIds.VirtualizationBasedSecurity));
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts with { VbsEnabled = SystemHealthRegistryRead.Value(0) }, SystemHealthCheckIds.VirtualizationBasedSecurity));
        var unknown = Check(facts => facts with { VbsEnabled = SystemHealthRegistryRead.Failed("查询失败") }, SystemHealthCheckIds.VirtualizationBasedSecurity);
        Assert.Equal(SystemHealthCheckState.Unknown, unknown.State);
        Assert.Contains("查询失败", unknown.Detail);
    }

    // —— 待重启的更新 ——

    [Fact]
    public void PendingReboot_AnyPresentMark_IsAttentionWithNames()
    {
        var item = Check(facts => facts with { WuRebootRequired = SystemHealthRegistryRead.Present }, SystemHealthCheckIds.PendingReboot);
        Assert.Equal(SystemHealthCheckState.Attention, item.State);
        Assert.Contains("RebootRequired", item.Detail);
    }

    [Fact]
    public void PendingReboot_AllAbsent_IsOkAndOneFailed_IsUnknown()
    {
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts, SystemHealthCheckIds.PendingReboot));
        var unknown = Check(facts => facts with { CbsRebootPending = SystemHealthRegistryRead.Failed("枚举失败") }, SystemHealthCheckIds.PendingReboot);
        Assert.Equal(SystemHealthCheckState.Unknown, unknown.State);
        Assert.Contains("RebootPending", unknown.Detail);
    }

    // —— Defender ——

    [Fact]
    public void DefenderRealTime_Disabled_IsAttentionAndDefaultIsOk()
    {
        Assert.Equal(SystemHealthCheckState.Attention, StateOf(facts => facts with { DefenderDisableRealtime = SystemHealthRegistryRead.Value(1) }, SystemHealthCheckIds.DefenderRealTimeProtection));
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts with { DefenderDisableRealtime = SystemHealthRegistryRead.Value(0) }, SystemHealthCheckIds.DefenderRealTimeProtection));
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts, SystemHealthCheckIds.DefenderRealTimeProtection));
    }

    [Fact]
    public void DefenderExclusions_CountBreakdown_IsAttentionAndZeroIsOk()
    {
        var item = Check(facts => facts with { DefenderExclusions = new DefenderExclusionCounts { Paths = 2, Processes = 1 } }, SystemHealthCheckIds.DefenderExclusions);
        Assert.Equal(SystemHealthCheckState.Attention, item.State);
        Assert.Contains("3", item.Detail);
        Assert.Contains("路径 2", item.Detail);
        Assert.Equal(SystemHealthCheckState.Ok, StateOf(facts => facts, SystemHealthCheckIds.DefenderExclusions));
        Assert.Equal(SystemHealthCheckState.Unknown, StateOf(facts => facts with
        {
            DefenderExclusions = new DefenderExclusionCounts { Succeeded = false, Error = "拒绝访问" },
        }, SystemHealthCheckIds.DefenderExclusions));
    }

    // —— 电源方案同名冲突 ——

    [Fact]
    public void PowerPlanDuplicates_ListFailed_IsUnknown()
    {
        var item = Check(facts => facts with { PowerPlanListSucceeded = false, PowerPlanListError = "powercfg 超时" }, SystemHealthCheckIds.PowerPlanDuplicateNames);
        Assert.Equal(SystemHealthCheckState.Unknown, item.State);
        Assert.Contains("powercfg 超时", item.Detail);
    }

    [Fact]
    public void PowerPlanDuplicates_NamesCarriedIntoAttention()
    {
        var item = Check(facts => facts with
        {
            PowerPlanListSucceeded = true,
            DuplicatePowerPlanNames = ["高性能", "平衡"],
        }, SystemHealthCheckIds.PowerPlanDuplicateNames);
        Assert.Equal(SystemHealthCheckState.Attention, item.State);
        Assert.Contains("高性能", item.Detail);
        Assert.Contains("平衡", item.Detail);
    }

    // —— 拓扑 ——

    [Fact]
    public void Topology_ProbeFailureAndUnknownCoreInfo_AreUnknown()
    {
        var probeFailed = Check(facts => facts with { TopologyError = "探针异常" }, SystemHealthCheckIds.HybridTopology);
        Assert.Equal(SystemHealthCheckState.Unknown, probeFailed.State);
        Assert.Contains("探针异常", probeFailed.Detail);

        var queryFailed = Check(facts => facts with { Topology = ProcessorTopology.Failed("查询失败") }, SystemHealthCheckIds.HybridTopology);
        Assert.Equal(SystemHealthCheckState.Unknown, queryFailed.State);

        var noCores = Check(facts => facts with { Topology = new ProcessorTopology() }, SystemHealthCheckIds.HybridTopology);
        Assert.Equal(SystemHealthCheckState.Unknown, noCores.State);
    }

    [Fact]
    public void Topology_HybridAndUniform_MapsToOkWithFacts()
    {
        var hybrid = Check(facts => facts with
        {
            Topology = new ProcessorTopology
            {
                LogicalProcessorCount = 16,
                PhysicalCoreCount = 8,
                EfficiencyClasses = [0, 1],
                PerformanceCoreCount = 6,
                EfficiencyCoreCount = 2,
            },
        }, SystemHealthCheckIds.HybridTopology);
        Assert.Equal(SystemHealthCheckState.Ok, hybrid.State);
        Assert.Contains("性能核 6", hybrid.Detail);
        Assert.Contains("能效核 2", hybrid.Detail);

        var uniform = Check(facts => facts with
        {
            Topology = new ProcessorTopology
            {
                LogicalProcessorCount = 16,
                PhysicalCoreCount = 8,
                EfficiencyClasses = [0],
                PerformanceCoreCount = 8,
            },
        }, SystemHealthCheckIds.HybridTopology);
        Assert.Equal(SystemHealthCheckState.Ok, uniform.State);
        Assert.Contains("非混合架构", uniform.Detail);
    }

    // —— 整体失败 ——

    [Fact]
    public void Probe_ProbeThrows_PropagatesToCallerForOverallFailure()
    {
        // 整体失败的折算在调用方（页面提示 / 诊断分节），用例不吞探针异常 —— "整体查询失败不阻塞页面"
        // 由调用方的独占执行模板保证。
        Assert.Throws<InvalidOperationException>(() => new SystemHealthCheckService(new ThrowingProbe()).Probe());
    }

    // —— "不注入任何写接口"的验收项 ——

    [Fact]
    public void SystemHealthProbe_InterfaceExposesReadOnlySurfaceOnly()
    {
        var methods = typeof(ISystemHealthProbe).GetMethods()
            .Where(m => !m.IsSpecialName)
            .ToList();
        var read = Assert.Single(methods);
        Assert.Equal(nameof(ISystemHealthProbe.ReadFacts), read.Name);
        Assert.Equal(typeof(SystemHealthProbeFacts), read.ReturnType);
        Assert.Empty(typeof(ISystemHealthProbe).GetProperties());
    }

    [Fact]
    public void SystemHealthCheckService_DependsOnlyOnTheReadProbe()
    {
        var constructor = Assert.Single(typeof(SystemHealthCheckService).GetConstructors());
        Assert.All(constructor.GetParameters(), parameter => Assert.Equal(typeof(ISystemHealthProbe), parameter.ParameterType));
    }

    private static SystemHealthCheckItem Check(Func<SystemHealthProbeFacts, SystemHealthProbeFacts> configure, string id = SystemHealthCheckIds.GameMode)
    {
        var item = new SystemHealthCheckService(new FixedProbe(configure(new SystemHealthProbeFacts()))).Probe().Find(id);
        Assert.NotNull(item);
        return item;
    }

    private static SystemHealthCheckState StateOf(Func<SystemHealthProbeFacts, SystemHealthProbeFacts> configure, string id = SystemHealthCheckIds.GameMode) =>
        Check(configure, id).State;

    /// <summary>固定事实替身：整体返回同一份事实（默认构造 = 全部"未设置"）。</summary>
    private sealed class FixedProbe(SystemHealthProbeFacts facts) : ISystemHealthProbe
    {
        public SystemHealthProbeFacts ReadFacts() => facts;
    }

    private sealed class ThrowingProbe : ISystemHealthProbe
    {
        public SystemHealthProbeFacts ReadFacts() => throw new InvalidOperationException("探针不可用");
    }
}
