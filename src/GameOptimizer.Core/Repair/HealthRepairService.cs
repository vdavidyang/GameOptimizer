using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Repair;

/// <summary>
/// 健康中心 / 一键修复用例（FEAT-05）：把"诊断 → 修复计划 → 用户确认 → 执行 → 复检"做成闭环。
/// <para>计划由既有只读诊断报告（FEAT-04）推导。可自动修复的条目只复用既有修复路径 ——
/// WMI 订阅走四条订阅 Refresher 的核对收敛（FEAT-27：含退出还原 / 启动激活两条 opt-in 订阅，
/// "未开启 + Absent"是正常态不出修复项；WMI-01 事务化替换 + WMI-02 完整度分派：
/// 一致零写入 / 补齐 / 重建 / 空列表禁用），数据目录 ACL 走供应器的"校验 → 修复 → 复核"（ACL-01）。</para>
/// <para>边界：不自动修复 —— 执行必须由调用方显式传入用户勾选的条目；未经诊断确认可自动修复的问题
/// （Worker 缺失、配置不可读、同名电源计划冲突等）只进入手工处置建议（Findings），绝不写系统；
/// 不修改游戏文件与进程内存。计划过期是安全的：执行不回放计划快照，而是对每个勾选项重新走一遍
/// 现场核对 / 校验 —— 一致就零写入，漂移才收敛（与启动核对同一语义），失败时旧状态由
/// WMI-01 / ACL-01 的既有语义保留。</para>
/// </summary>
public sealed class HealthRepairService
{
    public const string AntiCheatWmiItemId = "anticheat-wmi";
    public const string GameAffinityWmiItemId = "game-affinity-wmi";
    public const string GameExitWmiItemId = "game-exit-wmi";
    public const string GameLaunchWmiItemId = "game-launch-wmi";
    public const string DataDirectoryAclItemId = "data-directory-acl";

    private const string AntiCheatSubject = "反作弊自动优化订阅";
    private const string GameAffinitySubject = "游戏相关性自动优化订阅";
    private const string GameExitSubject = "游戏退出还原订阅";
    private const string GameLaunchSubject = "游戏启动激活订阅";
    private const string AclSubject = "数据目录 ACL";
    private const string WorkerSubject = "Worker";
    private const string PowerPlanSubject = "游戏电源计划";
    private const string SettingsSubject = "games.json";

    private readonly IGameSettingsStore _settingsStore;
    private readonly AntiCheatSubscriptionRefresher _antiCheatRefresher;
    private readonly GameAffinitySubscriptionRefresher _gameAffinityRefresher;
    private readonly GameExitSubscriptionRefresher _gameExitRefresher;
    private readonly GameLaunchSubscriptionRefresher _gameLaunchRefresher;
    private readonly IDataDirectoryAclRepairer _aclRepairer;
    private readonly IGameDataLocations _locations;
    private readonly WorkerCallbackCommand _antiCheatCallback;
    private readonly WorkerCallbackCommand _gameAffinityCallback;
    private readonly WorkerCallbackCommand _gameExitCallback;
    private readonly WorkerCallbackCommand _gameLaunchCallback;

    public HealthRepairService(
        IGameSettingsStore settingsStore,
        WorkerInstallation worker,
        AntiCheatSubscriptionRefresher antiCheatRefresher,
        GameAffinitySubscriptionRefresher gameAffinityRefresher,
        GameExitSubscriptionRefresher gameExitRefresher,
        GameLaunchSubscriptionRefresher gameLaunchRefresher,
        IDataDirectoryAclRepairer aclRepairer,
        IGameDataLocations locations)
    {
        _settingsStore = settingsStore;
        _antiCheatRefresher = antiCheatRefresher;
        _gameAffinityRefresher = gameAffinityRefresher;
        _gameExitRefresher = gameExitRefresher;
        _gameLaunchRefresher = gameLaunchRefresher;
        _aclRepairer = aclRepairer;
        _locations = locations;
        _antiCheatCallback = WorkerCallbackCommand.Create(worker.ExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
        _gameAffinityCallback = WorkerCallbackCommand.Create(worker.ExePath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity);
        _gameExitCallback = WorkerCallbackCommand.Create(worker.ExePath, KnownIdentifiers.WorkerCommandRestorePowerPlan);
        _gameLaunchCallback = WorkerCallbackCommand.Create(worker.ExePath, KnownIdentifiers.WorkerCommandActivatePowerPlan);
    }

    /// <summary>
    /// 由一份只读诊断报告推导修复计划：只读（加载配置 + 读取报告字段），不写任何系统状态。
    /// 配置不可作为系统写入依据时（CFG-01）不生成订阅修复项 —— 核对需要按当前配置生成的期望内容，
    /// 按内置默认收敛会静默改写线上 WQL。
    /// </summary>
    public SystemChangePlan BuildPlan(DiagnosticsReport report)
    {
        var load = _settingsStore.Load();
        var items = new List<SystemChangeItem>();
        var findings = new List<SystemHealthFinding>();

        var configUsable = load.CanApplyToSystem;
        if (!configUsable)
        {
            findings.Add(new SystemHealthFinding(
                SystemHealthFindingKind.ConfigUnusable, SettingsSubject, DescribeLoadFallback(load)));
        }
        else if (report.Settings is { QuerySucceeded: false, Error: { } settingsError })
        {
            findings.Add(new SystemHealthFinding(
                SystemHealthFindingKind.ConfigQueryFailed, SettingsSubject, settingsError));
        }

        // SEC-05：目标计数与期望查询都按可监控目标计算 —— 受保护进程 / 不合法进程名不进入修复动作，
        // 全部被过滤时按空列表分派（执行将禁用订阅，而不是重建监控受保护进程的陈旧订阅）。
        CollectSubscription(
            items, findings, report.AntiCheatWmi, configUsable,
            AntiCheatSubscriptionService.SelectTargets(load.Settings.AntiCheat).Count,
            expectedQuery: AntiCheatSubscriptionService.BuildExpectedQuery(load.Settings.AntiCheat),
            expectedCommandLine: _antiCheatCallback.CommandLine,
            AntiCheatWmiItemId, AntiCheatSubject, SystemChangeKind.RepairAntiCheatSubscription);
        CollectSubscription(
            items, findings, report.GameAffinityWmi, configUsable,
            GameAffinitySubscriptionService.SelectTargets(load.Settings.Games).Count,
            expectedQuery: GameAffinitySubscriptionService.BuildExpectedQuery(load.Settings.Games),
            expectedCommandLine: _gameAffinityCallback.CommandLine,
            GameAffinityWmiItemId, GameAffinitySubject, SystemChangeKind.RepairGameAffinitySubscription);
        // FEAT-27：退出还原 / 启动激活两条 opt-in 订阅走同一 CollectSubscription 判定 ——
        // "未开启 + Absent"是正常态（Absent 完整度不落入修复项分支，不出项）；订阅存在但
        // 结构不完整 / 内容漂移才出项，执行经各自 Refresher 的既有核对路径收敛。
        CollectSubscription(
            items, findings, report.GameExitWmi, configUsable,
            GameExitSubscriptionService.SelectTargets(load.Settings.Games).Count,
            expectedQuery: GameExitSubscriptionService.BuildExpectedQuery(load.Settings.Games),
            expectedCommandLine: _gameExitCallback.CommandLine,
            GameExitWmiItemId, GameExitSubject, SystemChangeKind.RepairGameExitSubscription);
        CollectSubscription(
            items, findings, report.GameLaunchWmi, configUsable,
            GameLaunchSubscriptionService.SelectTargets(load.Settings.Games).Count,
            expectedQuery: GameLaunchSubscriptionService.BuildExpectedQuery(load.Settings.Games),
            expectedCommandLine: _gameLaunchCallback.CommandLine,
            GameLaunchWmiItemId, GameLaunchSubject, SystemChangeKind.RepairGameLaunchSubscription);

        CollectAcl(items, findings, report.DataDirectoryAcl);
        CollectWorker(findings, report.Worker);
        CollectPowerPlan(findings, report.PowerPlan);

        return new SystemChangePlan
        {
            CreatedAt = DateTimeOffset.Now,
            Items = items,
            Findings = findings,
        };
    }

    /// <summary>
    /// 执行用户勾选的修复项（逐项确认的落实：未勾选的条目绝不执行）。条目之间相互独立，
    /// 一项失败不阻断其余条目；每项结局如实返回，由调用方负责执行后的复检（重新生成诊断报告）。
    /// </summary>
    public SystemRepairExecutionResult Execute(SystemChangePlan plan, IReadOnlyList<string> selectedItemIds)
    {
        var selected = selectedItemIds.ToHashSet(StringComparer.Ordinal);
        var results = new List<SystemRepairItemResult>();
        foreach (var item in plan.Items)
        {
            if (selected.Contains(item.Id))
            {
                results.Add(ExecuteItem(item));
            }
        }

        return new SystemRepairExecutionResult(results);
    }

    private SystemRepairItemResult ExecuteItem(SystemChangeItem item)
    {
        try
        {
            return item.Kind switch
            {
                SystemChangeKind.RepairAntiCheatSubscription =>
                    // FEAT-21：手工修复是用户逐项确认的显式重建，显式旁路"Foreign 只报告"策略位。
                    RepairSubscription(item, load => _antiCheatRefresher.RefreshIfEnabled(load, _antiCheatCallback, respectForeignPolicy: false)),
                SystemChangeKind.RepairGameAffinitySubscription =>
                    RepairSubscription(item, load => _gameAffinityRefresher.RefreshIfEnabled(load, _gameAffinityCallback, respectForeignPolicy: false)),
                SystemChangeKind.RepairGameExitSubscription =>
                    RepairSubscription(item, load => _gameExitRefresher.RefreshIfEnabled(load, _gameExitCallback, respectForeignPolicy: false)),
                SystemChangeKind.RepairGameLaunchSubscription =>
                    RepairSubscription(item, load => _gameLaunchRefresher.RefreshIfEnabled(load, _gameLaunchCallback, respectForeignPolicy: false)),
                SystemChangeKind.RepairDataDirectoryAcl => RepairDataDirectoryAcl(item),
                _ => SystemRepairItemResult.Fail(item.Id, item.Kind, "未知的修复项类型，未执行"),
            };
        }
        catch (Exception ex)
        {
            return SystemRepairItemResult.Fail(item.Id, item.Kind, $"修复执行发生异常（目标保持原样）：{ex.Message}");
        }
    }

    /// <summary>订阅修复：以新鲜加载的配置驱动 Refresher 现场核对（配置不可用时 Refresher 拒绝写入，CFG-01）。</summary>
    private SystemRepairItemResult RepairSubscription(
        SystemChangeItem item,
        Func<SettingsLoadResult, WmiSubscriptionRefreshResult> refresh)
    {
        var result = refresh(_settingsStore.Load());
        return result.Succeeded
            ? SystemRepairItemResult.Success(item.Id, item.Kind, result.Message)
            : SystemRepairItemResult.Fail(
                item.Id,
                item.Kind,
                result.Error ?? "订阅修复失败",
                result.RestoreOutcome,
                result.ReasonCode);
    }

    private SystemRepairItemResult RepairDataDirectoryAcl(SystemChangeItem item)
    {
        var result = _aclRepairer.Repair(_locations);
        if (!result.Succeeded)
        {
            return SystemRepairItemResult.Fail(item.Id, item.Kind, $"数据目录修复失败（旧 ACL 保持不变）：{result.Error}");
        }

        if (result.AclAfter is { Hardened: false })
        {
            return SystemRepairItemResult.Fail(item.Id, item.Kind,
                "数据目录 ACL 修复执行完毕，但复核仍未达标（详见诊断报告与 gui.log）" + DescribeNotes(result.Warnings));
        }

        var repaired = new List<string>();
        if (result.DirectoryCreated)
        {
            repaired.Add("数据目录已创建并加固");
        }

        if (result.DirectoryAclRepaired)
        {
            repaired.Add("目录 DACL 已按基线重写");
        }

        if (result.GamesJsonAclRepaired)
        {
            repaired.Add("games.json 已恢复继承目录");
        }

        return SystemRepairItemResult.Success(
            item.Id, item.Kind,
            repaired.Count == 0 ? "数据目录 ACL 已达标（零写入）" : string.Join("；", repaired));
    }

    /// <summary>
    /// 单个订阅的修复项判定：查询失败 → 只给建议不生成修复项（未知状态上写入不安全）；
    /// 未开启 → 修复不负责启用（自动优化页的开关才是启用入口）；结构不完整 / 内容漂移 → 修复项
    /// （目标列表为空时执行将按空列表禁用，而不是重建）；齐全且内容与当前配置一致 → 健康。
    /// 诊断报告的订阅分节可能携带生成时的内容归类（FEAT-07 的 ContentCompleteness），
    /// 但计划一律按当前配置重新 <see cref="WmiSubscriptionState.Classify"/>，不信任过期结论。
    /// </summary>
    private static void CollectSubscription(
        List<SystemChangeItem> items,
        List<SystemHealthFinding> findings,
        WmiSubscriptionState state,
        bool configUsable,
        int targetCount,
        string expectedQuery,
        string expectedCommandLine,
        string id,
        string subject,
        SystemChangeKind kind)
    {
        if (!state.QuerySucceeded)
        {
            findings.Add(new SystemHealthFinding(SystemHealthFindingKind.SubscriptionQueryFailed, subject, state.Error));
            return;
        }

        if (!configUsable)
        {
            return;
        }

        switch (state.Completeness)
        {
            case WmiSubscriptionCompleteness.Partial:
                items.Add(new SystemChangeItem
                {
                    Id = id,
                    Kind = kind,
                    SubscriptionCompleteness = WmiSubscriptionCompleteness.Partial,
                    SubscriptionParts = state.DescribeParts(),
                    TargetCount = targetCount,
                });
                return;

            case WmiSubscriptionCompleteness.Complete
                when state.Classify(targetCount == 0 ? string.Empty : expectedQuery, expectedCommandLine)
                    != WmiSubscriptionCompleteness.Complete:
                items.Add(new SystemChangeItem
                {
                    Id = id,
                    Kind = kind,
                    SubscriptionCompleteness = WmiSubscriptionCompleteness.Complete,
                    // 空列表触发的是"应禁用"而不是内容漂移（呈现与执行动作都按空列表分派）。
                    IsContentDrift = targetCount > 0,
                    TargetCount = targetCount,
                });
                return;
        }
    }

    private static void CollectAcl(
        List<SystemChangeItem> items,
        List<SystemHealthFinding> findings,
        DataDirectoryAclStatus acl)
    {
        if (!acl.QuerySucceeded)
        {
            findings.Add(new SystemHealthFinding(SystemHealthFindingKind.AclQueryFailed, AclSubject, acl.Error));
            return;
        }

        if (!acl.DirectoryExists)
        {
            findings.Add(new SystemHealthFinding(SystemHealthFindingKind.DataDirectoryMissing, AclSubject, null));
            return;
        }

        if (!acl.Hardened)
        {
            items.Add(new SystemChangeItem
            {
                Id = DataDirectoryAclItemId,
                Kind = SystemChangeKind.RepairDataDirectoryAcl,
                DataDirectoryAcl = acl,
            });
        }
    }

    private static void CollectWorker(List<SystemHealthFinding> findings, DiagnosticsSection<WorkerDiagnostics> section)
    {
        if (!section.QuerySucceeded)
        {
            findings.Add(new SystemHealthFinding(SystemHealthFindingKind.WorkerQueryFailed, WorkerSubject, section.Error));
            return;
        }

        if (section.Value is { } worker && !worker.Exists)
        {
            findings.Add(new SystemHealthFinding(SystemHealthFindingKind.WorkerMissing, WorkerSubject, worker.ExePath));
        }
    }

    private static void CollectPowerPlan(List<SystemHealthFinding> findings, PowerPlanStatus plan)
    {
        if (!plan.QuerySucceeded)
        {
            findings.Add(new SystemHealthFinding(SystemHealthFindingKind.PowerPlanQueryFailed, PowerPlanSubject, plan.Error));
            return;
        }

        if (!plan.Exists && plan.ForeignSameNameGuid is { } foreign)
        {
            findings.Add(new SystemHealthFinding(SystemHealthFindingKind.PowerPlanNameConflict, PowerPlanSubject, foreign));
        }
    }

    private static string DescribeLoadFallback(SettingsLoadResult load) =>
        $"{load.Outcome.Describe()}：{load.FallbackReason}";

    private static string DescribeNotes(IReadOnlyList<string> notes) =>
        notes.Count == 0 ? string.Empty : $"（{string.Join("；", notes)}）";
}
