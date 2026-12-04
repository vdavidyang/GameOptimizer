using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Maintenance;

/// <summary>部署体检单项结论（FEAT-33）：只读检查的分类 —— 达标 / 需要处理 / 无法确认。</summary>
public enum DeploymentCheckStatus
{
    /// <summary>该部署面达标（或该项只是信息性的，无需处理）。</summary>
    Pass,

    /// <summary>该部署面存在问题，需要按处理说明处置（体检不自动修复）。</summary>
    ActionRequired,

    /// <summary>读取失败或无法确认；绝不猜测为达标。</summary>
    Unknown,
}

/// <summary>部署体检的检查面标识（呈现层按 Kind 折算标题与处理说明；Core 不定文案）。</summary>
public enum DeploymentCheckKind
{
    /// <summary>Worker 可执行文件与安装布局（存在性 + 文件版本）。</summary>
    WorkerInstallation,

    /// <summary>机器级数据目录与关键配置文件的 ACL 加固状态。</summary>
    DataDirectoryAcl,

    /// <summary>四条 WMI 永久订阅的结构完整性（含按当前配置的内容归属）。</summary>
    SubscriptionCompleteness,

    /// <summary>Defender 实时防护与排除项计数（信息性：不收集路径、不建议自动修改）。</summary>
    DefenderExclusion,
}

/// <summary>
/// 单项检查结果：<see cref="Kind"/> + 分类 + 结构化明细（明细是事实文本，呈现层原样透传并按
/// 诊断报告同一口径脱敏）。处理说明（"怎么办"）由呈现层按 Kind / Status 单源折算，Core 不携带。
/// </summary>
public sealed record DeploymentCheckItem(DeploymentCheckKind Kind, DeploymentCheckStatus Status, IReadOnlyList<string> Details);

/// <summary>一次部署体检的完整结果（FEAT-33）：逐面独立，任一面失败只影响该面。</summary>
public sealed record DeploymentCheckReport(IReadOnlyList<DeploymentCheckItem> Items)
{
    /// <summary>没有任何"需要处理"项（未知项不算失败，但呈现层要如实标注"无法确认"）。</summary>
    public bool HasNoActionRequired => Items.All(item => item.Status != DeploymentCheckStatus.ActionRequired);
}

/// <summary>
/// 部署体检（FEAT-33 只读向导的数据面）：复用只读诊断聚合（FEAT-04）的现成检查面 —— Worker 可达性 /
/// 数据目录 ACL / 四条订阅完整性（含 FEAT-07 内容归属）/ 系统体检的 Defender 两项 —— 折算成部署视角
/// 的逐面结论。全程只读、零写入；不自动修复（修复入口是健康中心），不修改 Defender，无外发面。
/// </summary>
public sealed class DeploymentCheckService
{
    private readonly IDiagnosticsService _diagnostics;

    public DeploymentCheckService(IDiagnosticsService diagnostics)
    {
        _diagnostics = diagnostics;
    }

    public DeploymentCheckReport Run()
    {
        var report = _diagnostics.GetReport();
        return new DeploymentCheckReport(
        [
            BuildWorker(report),
            BuildAcl(report),
            BuildSubscriptions(report),
            BuildDefender(report),
        ]);
    }

    private static DeploymentCheckItem BuildWorker(DiagnosticsReport report)
    {
        if (report.Worker is not { QuerySucceeded: true, Value: { } worker })
        {
            return new DeploymentCheckItem(
                DeploymentCheckKind.WorkerInstallation, DeploymentCheckStatus.Unknown, [report.Worker.Error ?? "查询失败"]);
        }

        if (!worker.Exists)
        {
            return new DeploymentCheckItem(
                DeploymentCheckKind.WorkerInstallation,
                DeploymentCheckStatus.ActionRequired,
                [$"Worker 可执行文件缺失：{worker.ExePath ?? "（无法确定路径）"}"]);
        }

        // 文件版本读不出不是失败：存在性已达标的部署仍算通过，版本只是补充事实。
        var details = new List<string> { $"Worker 可执行文件存在：{worker.ExePath}" };
        if (!string.IsNullOrEmpty(worker.FileVersion))
        {
            details.Add($"文件版本：{worker.FileVersion}");
        }

        return new DeploymentCheckItem(DeploymentCheckKind.WorkerInstallation, DeploymentCheckStatus.Pass, details);
    }

    private static DeploymentCheckItem BuildAcl(DiagnosticsReport report)
    {
        var acl = report.DataDirectoryAcl;
        if (!acl.QuerySucceeded)
        {
            return new DeploymentCheckItem(
                DeploymentCheckKind.DataDirectoryAcl, DeploymentCheckStatus.Unknown, [acl.Error ?? "查询失败"]);
        }

        if (!acl.DirectoryExists)
        {
            return new DeploymentCheckItem(
                DeploymentCheckKind.DataDirectoryAcl,
                DeploymentCheckStatus.ActionRequired,
                ["机器级数据目录不存在（App / Worker 首次启动会以加固 ACL 一步创建；持续缺失说明创建失败）"]);
        }

        if (acl.Hardened)
        {
            return new DeploymentCheckItem(
                DeploymentCheckKind.DataDirectoryAcl, DeploymentCheckStatus.Pass, ["数据目录与关键配置文件均按基线加固"]);
        }

        var details = new List<string>();
        if (!acl.InheritanceDisabled)
        {
            details.Add("目录继承未关闭");
        }

        if (!acl.SystemFullControl || !acl.AdministratorsFullControl || !acl.UsersReadOnly)
        {
            details.Add("基线授权缺失（SYSTEM / Administrators 完全控制、Users 只读）");
        }

        if (acl.UnexpectedGrants.Count > 0)
        {
            details.Add($"基线之外的授权项：{string.Join("、", acl.UnexpectedGrants)}");
        }

        if (acl.GamesJson.Exists && !acl.GamesJson.Hardened)
        {
            details.Add("games.json 的 ACL 未继承数据目录（或存在显式授权）");
        }

        return new DeploymentCheckItem(DeploymentCheckKind.DataDirectoryAcl, DeploymentCheckStatus.ActionRequired, details);
    }

    private static DeploymentCheckItem BuildSubscriptions(DiagnosticsReport report)
    {
        var statuses = new List<(string Name, WmiSubscriptionState State)>
        {
            ("反作弊订阅", report.AntiCheatWmi),
            ("游戏相关性订阅", report.GameAffinityWmi),
            ("游戏退出还原订阅", report.GameExitWmi),
            ("游戏启动激活订阅", report.GameLaunchWmi),
        };

        var details = new List<string>();
        var status = DeploymentCheckStatus.Pass;
        foreach (var (name, state) in statuses)
        {
            if (!state.QuerySucceeded)
            {
                details.Add($"{name}：查询失败（{state.Error ?? "原因未知"}）");
                status = MoreSevere(status, DeploymentCheckStatus.Unknown);
                continue;
            }

            switch (state.Completeness)
            {
                case WmiSubscriptionCompleteness.Complete
                    when state.ContentCompleteness is WmiSubscriptionCompleteness.Foreign:
                    details.Add($"{name}：三要素齐全，但内容不是当前配置生成的（旧版本 / 其他工具接管）");
                    status = MoreSevere(status, DeploymentCheckStatus.ActionRequired);
                    break;
                case WmiSubscriptionCompleteness.Partial:
                    details.Add($"{name}：订阅不完整（{state.DescribeParts()}）");
                    status = MoreSevere(status, DeploymentCheckStatus.ActionRequired);
                    break;
                case WmiSubscriptionCompleteness.Unknown:
                    details.Add($"{name}：无法确认完整度");
                    status = MoreSevere(status, DeploymentCheckStatus.Unknown);
                    break;
                case WmiSubscriptionCompleteness.Absent:
                    details.Add($"{name}：不存在（未开启或配置为空 —— 正常态）");
                    break;
                default:
                    details.Add($"{name}：完整");
                    break;
            }
        }

        return new DeploymentCheckItem(DeploymentCheckKind.SubscriptionCompleteness, status, details);
    }

    /// <summary>聚合逐项结局时保留最严重状态：Unknown &gt; ActionRequired &gt; Pass。</summary>
    private static DeploymentCheckStatus MoreSevere(
        DeploymentCheckStatus current,
        DeploymentCheckStatus candidate) =>
        Rank(candidate) > Rank(current) ? candidate : current;

    private static int Rank(DeploymentCheckStatus status) => status switch
    {
        DeploymentCheckStatus.Unknown => 2,
        DeploymentCheckStatus.ActionRequired => 1,
        _ => 0,
    };

    private static DeploymentCheckItem BuildDefender(DiagnosticsReport report)
    {
        if (report.SystemHealth is not { QuerySucceeded: true, Value: { } health })
        {
            return new DeploymentCheckItem(
                DeploymentCheckKind.DefenderExclusion, DeploymentCheckStatus.Unknown, [report.SystemHealth.Error ?? "系统体检分节查询失败"]);
        }

        var realtime = health.Find(SystemHealthCheckIds.DefenderRealTimeProtection);
        var exclusions = health.Find(SystemHealthCheckIds.DefenderExclusions);
        var details = new List<string>();

        // 这一面是**信息性**的：体检不修改 Defender，也不建议盲目排除 —— 状态如实呈现，
        // 处理说明（呈现层折算）只讲"若安装文件被隔离该怎么办"。
        var status = DeploymentCheckStatus.Pass;
        if (realtime is null || realtime.State == SystemHealthCheckState.Unknown)
        {
            details.Add($"实时防护：{realtime?.Detail ?? "无法确认"}");
            status = DeploymentCheckStatus.Unknown;
        }
        else
        {
            details.Add($"实时防护：{(realtime.State == SystemHealthCheckState.Ok ? "开启" : "关闭")}{(realtime.Detail is null ? "" : $"（{realtime.Detail}）")}");
        }

        if (exclusions is null || exclusions.State == SystemHealthCheckState.Unknown)
        {
            details.Add($"扫描排除项：{exclusions?.Detail ?? "无法确认"}");
            status = DeploymentCheckStatus.Unknown;
        }
        else
        {
            details.Add($"扫描排除项：{exclusions.Detail ?? "（无补充说明）"}（只报数量，不收集路径）");
        }

        return new DeploymentCheckItem(DeploymentCheckKind.DefenderExclusion, status, details);
    }
}
