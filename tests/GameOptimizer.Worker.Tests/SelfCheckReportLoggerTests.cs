using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using GameOptimizer.Worker.Tests.TestInfrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GameOptimizer.Worker.Tests;

/// <summary>
/// MAINT-04：诊断报告渲染器的直接用例 —— 注入纯结构化 <see cref="DiagnosticsReport"/> 断言日志行与级别，
/// 不经过命令路由。锁定命令路由用例未覆盖的分支：四项布尔部分未达标、`games.json` 文件 ACL 查询失败、
/// IFEO 归属不可归类 / 无条目、配置不可用与回退原因 / 逐项警告。
/// </summary>
public sealed class SelfCheckReportLoggerTests
{
    private static CollectingLogger Log(DiagnosticsReport report)
    {
        var logger = new CollectingLogger();
        new SelfCheckReportLogger(logger).Log(report);
        return logger;
    }

    [Fact]
    public void Log_AclPartiallyHardened_ReportsWarningWithoutHardenedClaim()
    {
        var logger = Log(FakeWorkerUseCases.HealthySelfCheck(acl: new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = false,
            UsersReadOnly = true,
            GamesJson = new DataFileAclStatus { Exists = false },
        }));

        Assert.True(logger.Has(LogLevel.Warning,
            "selfcheck[数据目录 ACL]：未加固：继承已关闭，SYSTEM 完全控制=True，Administrators 完全控制=False，Users 只读=True"),
            string.Join(" | ", logger.Entries));
        // 未达标时不能输出互相矛盾的"已加固"行；文件未生成也不算文件漂移。
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("已加固（SYSTEM / Administrators", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("文件 ACL 漂移", StringComparison.Ordinal));
    }

    [Fact]
    public void Log_UnreadableGamesJsonAcl_ReportsError()
    {
        var logger = Log(FakeWorkerUseCases.HealthySelfCheck(acl: new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
            GamesJson = DataFileAclStatus.Failed("注入的文件 ACL 查询失败"),
        }));

        Assert.True(logger.Has(LogLevel.Error,
            "selfcheck[数据目录 ACL]：games.json 查询失败：注入的文件 ACL 查询失败"),
            string.Join(" | ", logger.Entries));
    }

    /// <summary>PWR-04：供电与拓扑行如实留痕；电池 / 混合架构按 Warning，交流 / 非混合按 Information。</summary>
    [Fact]
    public void Log_PowerSupplyAndTopology_ReportStateAndWarnings()
    {
        var ac = Log(FakeWorkerUseCases.HealthySelfCheck());
        Assert.True(
            ac.Has(LogLevel.Information, "selfcheck[供电状态]：交流电供电，电池 100%，游戏电源计划按交流（AC）列生效"),
            string.Join(" | ", ac.Entries));
        Assert.True(
            ac.Has(LogLevel.Information, "selfcheck[核心拓扑]：非混合架构，物理核心 8，逻辑处理器 16"),
            string.Join(" | ", ac.Entries));

        var battery = Log(FakeWorkerUseCases.HealthySelfCheck(
            powerSupply: DiagnosticsSection<PowerSupplyStatus>.Ok(new PowerSupplyStatus
            {
                State = PowerSupplyState.Battery,
                HasBattery = true,
                BatteryPercent = 30,
            }),
            processorTopology: DiagnosticsSection<ProcessorTopology>.Ok(new ProcessorTopology
            {
                LogicalProcessorCount = 24,
                PhysicalCoreCount = 16,
                EfficiencyClasses = [0, 1],
                PerformanceCoreCount = 8,
                EfficiencyCoreCount = 8,
                ProcessorGroupCount = 1,
                MaxProcessorsPerGroup = 64,
                CurrentProcessAffinityMask = 0xFFFFFF,
                CurrentAffinityKnown = true,
            })));

        Assert.True(
            battery.Has(LogLevel.Warning,
                "selfcheck[供电状态]：电池供电，电池 30%，游戏电源计划按电池（DC）列生效（10 项降级为 Windows 节能默认值）"),
            string.Join(" | ", battery.Entries));
        Assert.True(
            battery.Has(LogLevel.Warning, "selfcheck[核心拓扑]：混合架构（性能核 8 / 能效核 8，EfficiencyClass 0 / 1），物理核心 16"),
            string.Join(" | ", battery.Entries));
    }

    [Fact]
    public void Log_PowerSupplyAndTopologyFailures_AreErrors()
    {
        var logger = Log(FakeWorkerUseCases.HealthySelfCheck(
            powerSupply: DiagnosticsSection<PowerSupplyStatus>.Fail("注入的供电查询失败"),
            processorTopology: DiagnosticsSection<ProcessorTopology>.Fail("注入的拓扑查询失败")));

        Assert.True(logger.Has(LogLevel.Error, "selfcheck[供电状态]：查询失败：注入的供电查询失败"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Error, "selfcheck[核心拓扑]：查询失败：注入的拓扑查询失败"),
            string.Join(" | ", logger.Entries));
    }

    [Fact]
    public void Log_IfeoOwnershipUnclassifiableOrEmpty_IsReportedAsSuch()
    {
        var unusable = Log(FakeWorkerUseCases.HealthySelfCheck(ifeoOwnership:
            DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = false })));

        Assert.True(unusable.Has(LogLevel.Warning, "selfcheck[IFEO 归属]：配置不可读，未按当前配置逐项归类"),
            string.Join(" | ", unusable.Entries));
        Assert.DoesNotContain(unusable.Entries, entry => entry.Message.Contains("配置中没有游戏条目", StringComparison.Ordinal));

        var empty = Log(FakeWorkerUseCases.HealthySelfCheck(ifeoOwnership:
            DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = true })));

        Assert.True(empty.Has(LogLevel.Information, "selfcheck[IFEO 归属]：配置中没有游戏条目"),
            string.Join(" | ", empty.Entries));
    }

    [Fact]
    public void Log_UnusableSettings_ReportsPausedSourceAndFallbackDetails()
    {
        var logger = Log(FakeWorkerUseCases.HealthySelfCheck(settings:
            DiagnosticsSection<SettingsDiagnostics>.Ok(
                new SettingsDiagnostics(SettingsSource.LastKnownGood, "注入的回退原因", ["注入的逐项警告"], 0, 0)
                {
                    Outcome = SettingsLoadOutcome.Transient,
                })));

        Assert.True(logger.Has(LogLevel.Information, "selfcheck[配置]：来源 上次读取成功的配置（游戏 0 项，反作弊 0 项）"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[配置]：配置读取失败，自动优化已暂停（未按配置执行任何系统写入）"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[配置]：回退原因：注入的回退原因"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Warning, "selfcheck[配置]：警告：注入的逐项警告"),
            string.Join(" | ", logger.Entries));
    }

    // ---- FEAT-27：四条订阅统一进 selfcheck ----

    [Fact]
    public void Log_AbsentOptInSubscriptions_InformationNotWarning()
    {
        // opt-in 订阅"未开启 + Absent"是正常态（FEAT-27 定案）：Information 留痕，不按断链告警；
        // 健康现场里创建订阅齐全（Information），退出还原 / 启动激活默认关（缺省即 Absent）。
        var logger = Log(FakeWorkerUseCases.HealthySelfCheck());

        Assert.True(logger.Has(LogLevel.Information, "selfcheck[退出还原订阅]：未开启（三要素均不存在，属正常状态）"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[启动激活订阅]：未开启（三要素均不存在，属正常状态）"),
            string.Join(" | ", logger.Entries));
        Assert.DoesNotContain(logger.Entries,
            entry => entry.Level == LogLevel.Warning && entry.Message.Contains("退出还原订阅", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries,
            entry => entry.Level == LogLevel.Warning && entry.Message.Contains("启动激活订阅", StringComparison.Ordinal));
    }

    [Fact]
    public void Log_PartialOptInSubscription_StillWarnsAsBrokenChain()
    {
        // 结构不完整是断链（无论是否 opt-in）：照常 Warning 留痕；退出还原订阅齐全时 Information。
        var logger = Log(FakeWorkerUseCases.HealthySelfCheck(gameExitWmi: new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameExitWmiFilterName,
            ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
            FilterExists = true,
        }));

        Assert.True(logger.Has(LogLevel.Warning,
                "selfcheck[退出还原订阅]：三要素缺失：filter=True，consumer=False，binding=False"),
            string.Join(" | ", logger.Entries));
        Assert.True(logger.Has(LogLevel.Information, "selfcheck[启动激活订阅]：未开启（三要素均不存在，属正常状态）"),
            string.Join(" | ", logger.Entries));
    }
}
