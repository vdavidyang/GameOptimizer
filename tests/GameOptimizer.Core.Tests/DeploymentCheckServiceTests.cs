using GameOptimizer.Core.Diagnostics;
using Xunit;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 部署体检（FEAT-33）的折算矩阵：诊断报告（假件注入各分节）→ 部署视角逐面结论的映射 ——
/// Worker 缺失 / 达标 / 分节失败、ACL 加固 / 漂移 / 目录缺失 / 查询失败、订阅四态与内容归属、
/// Defender 两项的通过与无法确认，逐面独立、互不传染。
/// </summary>
public sealed class DeploymentCheckServiceTests
{
    private const string WorkerPath = @"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe";

    [Fact]
    public void Run_AllHealthySections_AllFourChecksPass()
    {
        var service = new DeploymentCheckService(new FakeDiagnostics(Report()));

        var result = service.Run();

        Assert.Equal(4, result.Items.Count);
        Assert.All(result.Items, item => Assert.Equal(DeploymentCheckStatus.Pass, item.Status));
        Assert.True(result.HasNoActionRequired);
    }

    // —— Worker 与安装布局 ——

    [Fact]
    public void Run_WorkerMissing_ActionRequiredWithPath()
    {
        var service = new DeploymentCheckService(new FakeDiagnostics(Report(worker: new WorkerDiagnostics(WorkerPath, Exists: false))));

        var item = Find(service.Run(), DeploymentCheckKind.WorkerInstallation);

        Assert.Equal(DeploymentCheckStatus.ActionRequired, item.Status);
        Assert.Contains(item.Details, detail => detail.Contains(WorkerPath));
    }

    [Fact]
    public void Run_WorkerPresentWithVersion_PassAndCarriesVersionFact()
    {
        var worker = new WorkerDiagnostics(WorkerPath, Exists: true) { FileVersion = "1.2.3.0" };
        var service = new DeploymentCheckService(new FakeDiagnostics(Report(worker: worker)));

        var item = Find(service.Run(), DeploymentCheckKind.WorkerInstallation);

        Assert.Equal(DeploymentCheckStatus.Pass, item.Status);
        Assert.Contains(item.Details, detail => detail.Contains("1.2.3.0"));
    }

    [Fact]
    public void Run_WorkerSectionFailed_UnknownWithoutGuess()
    {
        var service = new DeploymentCheckService(new FakeDiagnostics(Report(workerSectionFailed: "查询异常")));

        var item = Find(service.Run(), DeploymentCheckKind.WorkerInstallation);

        Assert.Equal(DeploymentCheckStatus.Unknown, item.Status);
        Assert.Contains("查询异常", item.Details);
    }

    // —— 数据目录 ACL ——

    [Fact]
    public void Run_AclDrift_ActionRequiredWithGrantFacts()
    {
        var acl = ReportParts.HardenedAcl() with { UsersReadOnly = false, UnexpectedGrants = ["S-1-1-0:FullControl"] };
        var service = new DeploymentCheckService(new FakeDiagnostics(Report(dataDirectoryAcl: acl)));

        var item = Find(service.Run(), DeploymentCheckKind.DataDirectoryAcl);

        Assert.Equal(DeploymentCheckStatus.ActionRequired, item.Status);
        Assert.Contains(item.Details, detail => detail.Contains("S-1-1-0:FullControl"));
    }

    [Fact]
    public void Run_AclDirectoryMissing_ActionRequired()
    {
        var acl = ReportParts.HardenedAcl() with { DirectoryExists = false };
        var service = new DeploymentCheckService(new FakeDiagnostics(Report(dataDirectoryAcl: acl)));

        var item = Find(service.Run(), DeploymentCheckKind.DataDirectoryAcl);

        Assert.Equal(DeploymentCheckStatus.ActionRequired, item.Status);
    }

    [Fact]
    public void Run_AclQueryFailed_Unknown()
    {
        var service = new DeploymentCheckService(new FakeDiagnostics(
            Report(dataDirectoryAcl: DataDirectoryAclStatus.Failed("ACL 读取失败"))));

        var item = Find(service.Run(), DeploymentCheckKind.DataDirectoryAcl);

        Assert.Equal(DeploymentCheckStatus.Unknown, item.Status);
        Assert.Contains("ACL 读取失败", item.Details);
    }

    // —— WMI 订阅完整性（四条同口径，逐条断言一条 + 聚合断言） ——

    [Fact]
    public void Run_PartialSubscription_ActionRequiredWithPartsFact()
    {
        var partial = new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            ConsumerExists = false,
            BindingExists = false,
        };
        var service = new DeploymentCheckService(new FakeDiagnostics(Report(antiCheat: partial)));

        var item = Find(service.Run(), DeploymentCheckKind.SubscriptionCompleteness);

        Assert.Equal(DeploymentCheckStatus.ActionRequired, item.Status);
        Assert.Contains(item.Details, detail => detail.Contains("反作弊订阅") && detail.Contains("filter=True，consumer=False，binding=False"));
    }

    [Fact]
    public void Run_CompleteButForeignContent_ActionRequired()
    {
        var foreign = new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
            ContentCompleteness = WmiSubscriptionCompleteness.Foreign,
        };
        var service = new DeploymentCheckService(new FakeDiagnostics(Report(gameAffinity: foreign)));

        var item = Find(service.Run(), DeploymentCheckKind.SubscriptionCompleteness);

        Assert.Equal(DeploymentCheckStatus.ActionRequired, item.Status);
        Assert.Contains(item.Details, detail => detail.Contains("游戏相关性订阅") && detail.Contains("不是当前配置生成"));
    }

    [Fact]
    public void Run_AbsentSubscription_IsNormalNotFailure()
    {
        var absent = new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameExitWmiFilterName,
            ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
        };
        var service = new DeploymentCheckService(new FakeDiagnostics(Report(gameExit: absent)));

        var item = Find(service.Run(), DeploymentCheckKind.SubscriptionCompleteness);

        Assert.Equal(DeploymentCheckStatus.Pass, item.Status);
        Assert.Contains(item.Details, detail => detail.Contains("游戏退出还原订阅") && detail.Contains("不存在"));
    }

    [Fact]
    public void Run_SubscriptionQueryFailed_UnknownEvenWhenOthersPass()
    {
        var service = new DeploymentCheckService(new FakeDiagnostics(Report(
            gameLaunch: WmiSubscriptionState.Failed(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName, "WMI 不可用"))));

        var item = Find(service.Run(), DeploymentCheckKind.SubscriptionCompleteness);

        Assert.Equal(DeploymentCheckStatus.Unknown, item.Status);
        Assert.Contains(item.Details, detail => detail.Contains("游戏启动激活订阅") && detail.Contains("WMI 不可用"));
    }

    [Fact]
    public void Run_PartialAndUnknownSubscriptions_KeepUnknownAsMostSevere()
    {
        var partial = new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            ConsumerExists = false,
            BindingExists = false,
        };
        var failed = WmiSubscriptionState.Failed(
            KnownIdentifiers.GameAffinityWmiFilterName,
            KnownIdentifiers.GameAffinityWmiConsumerName,
            "WMI 不可用");

        var service = new DeploymentCheckService(new FakeDiagnostics(Report(antiCheat: partial, gameAffinity: failed)));

        var item = Find(service.Run(), DeploymentCheckKind.SubscriptionCompleteness);

        Assert.Equal(DeploymentCheckStatus.Unknown, item.Status);
        Assert.Contains(item.Details, detail => detail.Contains("订阅不完整"));
        Assert.Contains(item.Details, detail => detail.Contains("WMI 不可用"));
    }

    // —— Defender（信息性面：只呈现，永不需要处理） ——

    [Fact]
    public void Run_DefenderRealtimeOnWithoutExclusions_InformativePass()
    {
        var report = Report(systemHealth: new SystemHealthReport(
        [
            new(SystemHealthCheckIds.DefenderRealTimeProtection, SystemHealthCheckState.Attention, "实时防护开启"),
            new(SystemHealthCheckIds.DefenderExclusions, SystemHealthCheckState.Ok, "排除项 0 项"),
        ]));
        var service = new DeploymentCheckService(new FakeDiagnostics(report));

        var item = Find(service.Run(), DeploymentCheckKind.DefenderExclusion);

        Assert.Equal(DeploymentCheckStatus.Pass, item.Status);
        Assert.Contains(item.Details, detail => detail.Contains("实时防护"));
        Assert.Contains(item.Details, detail => detail.Contains("不收集路径"));
    }

    [Fact]
    public void Run_DefenderItemsUnknown_UnknownStatus()
    {
        var report = Report(systemHealth: new SystemHealthReport(
        [
            SystemHealthCheckItem.Unknown(SystemHealthCheckIds.DefenderRealTimeProtection, "读取失败"),
            SystemHealthCheckItem.Unknown(SystemHealthCheckIds.DefenderExclusions, null),
        ]));
        var service = new DeploymentCheckService(new FakeDiagnostics(report));

        var item = Find(service.Run(), DeploymentCheckKind.DefenderExclusion);

        Assert.Equal(DeploymentCheckStatus.Unknown, item.Status);
    }

    [Fact]
    public void Run_SystemHealthSectionFailed_Unknown()
    {
        var service = new DeploymentCheckService(new FakeDiagnostics(
            Report(systemHealthSectionFailed: "体检探针失败")));

        var item = Find(service.Run(), DeploymentCheckKind.DefenderExclusion);

        Assert.Equal(DeploymentCheckStatus.Unknown, item.Status);
        Assert.Contains("体检探针失败", item.Details);
    }

    private static DeploymentCheckItem Find(DeploymentCheckReport report, DeploymentCheckKind kind) =>
        Assert.Single(report.Items, item => item.Kind == kind);

    /// <summary>诊断报告快捷构造（默认全达标；未指定的订阅按"不存在"呈现）——与 FEAT-33 无关的分节给占位值。</summary>
    private static DiagnosticsReport Report(
        WmiSubscriptionState? antiCheat = null,
        WmiSubscriptionState? gameAffinity = null,
        WmiSubscriptionState? gameExit = null,
        WmiSubscriptionState? gameLaunch = null,
        DataDirectoryAclStatus? dataDirectoryAcl = null,
        WorkerDiagnostics? worker = null,
        string? workerSectionFailed = null,
        SystemHealthReport? systemHealth = null,
        string? systemHealthSectionFailed = null) => new()
    {
        Version = "1.0.0",
        GeneratedAt = DateTimeOffset.Now,
        UserName = "tester",
        IsElevated = true,
        DataDirectory = @"C:\ProgramData\GameOptimizer",
        System = DiagnosticsSection<SystemCapabilities>.Ok(new SystemCapabilities(16)),
        PowerSupply = DiagnosticsSection<PowerSupplyStatus>.Ok(new PowerSupplyStatus { State = PowerSupplyState.Ac }),
        ProcessorTopology = DiagnosticsSection<ProcessorTopology>.Ok(new ProcessorTopology()),
        AntiCheatWmi = antiCheat ?? Absent(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
        GameAffinityWmi = gameAffinity ?? Absent(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
        GameExitWmi = gameExit ?? Absent(KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName),
        GameLaunchWmi = gameLaunch ?? Absent(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName),
        PowerPlan = new PowerPlanStatus(),
        IfeoBackups = DiagnosticsSection<IReadOnlyList<string>>.Ok([]),
        IfeoOwnership = DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = true }),
        Worker = workerSectionFailed is not null
            ? DiagnosticsSection<WorkerDiagnostics>.Fail(workerSectionFailed)
            : DiagnosticsSection<WorkerDiagnostics>.Ok(worker ?? new WorkerDiagnostics(WorkerPath, Exists: true)),
        DataDirectoryAcl = dataDirectoryAcl ?? ReportParts.HardenedAcl(),
        Settings = DiagnosticsSection<SettingsDiagnostics>.Ok(new SettingsDiagnostics(SettingsSource.File, null, [], 2, 1)),
        SystemHealth = systemHealthSectionFailed is not null
            ? DiagnosticsSection<SystemHealthReport>.Fail(systemHealthSectionFailed)
            : DiagnosticsSection<SystemHealthReport>.Ok(systemHealth ?? new SystemHealthReport(
                [
                    new(SystemHealthCheckIds.DefenderRealTimeProtection, SystemHealthCheckState.Ok, null),
                    new(SystemHealthCheckIds.DefenderExclusions, SystemHealthCheckState.Ok, "排除项 2 项"),
                ])),
    };

    private static WmiSubscriptionState Absent(string filter, string consumer) => new()
    {
        FilterName = filter,
        ConsumerName = consumer,
        ContentCompleteness = WmiSubscriptionCompleteness.Absent,
    };

    /// <summary>诊断聚合假件：返回注入的报告（部署体检只消费报告，不再触系统）。</summary>
    private sealed class FakeDiagnostics(DiagnosticsReport report) : IDiagnosticsService
    {
        public DiagnosticsReport GetReport() => report;
    }
}

/// <summary>ACL 快捷构造（与 HealthRepairServiceTests 的 HardenedAcl 同型，独立维护）。</summary>
internal static class ReportParts
{
    public static DataDirectoryAclStatus HardenedAcl() => new()
    {
        DirectoryExists = true,
        InheritanceDisabled = true,
        SystemFullControl = true,
        AdministratorsFullControl = true,
        UsersReadOnly = true,
        GamesJson = new DataFileAclStatus { Exists = true, InheritsFromDirectory = true },
    };
}
