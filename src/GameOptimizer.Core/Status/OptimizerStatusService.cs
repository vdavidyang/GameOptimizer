using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Status;

/// <summary>
/// 只读状态查询用例（P2 纵向链路的 Core 一环）：编排设置存储与系统检查器接口，
/// 汇总为结构化 <see cref="OptimizerStatus"/>。Core 不直接触碰 WMI/注册表/powercfg。
/// 任一检查器失败只影响对应分节（QuerySucceeded=false + Error），不影响其余分节。
/// FEAT-24：健康提醒判定与状态查询合并为同一次编排（不新增第二诊断入口）——
/// 订阅状态本就是本用例的查询产物，额外补一次只读 ACL 检查与 Worker 回调期望值，
/// 由 <see cref="EvaluateHealthAttention"/> 推导"健康中心会提供修复项"的主题清单。
/// </summary>
public sealed class OptimizerStatusService : IOptimizerStatusService
{
    private readonly IWmiSubscriptionInspector _wmiInspector;
    private readonly IPowerPlanInspector _powerPlanInspector;
    private readonly IProcessPriorityInspector _priorityInspector;
    private readonly ISystemHardwareInspector _hardwareInspector;
    private readonly IGameSettingsStore _settingsStore;
    private readonly IDataDirectoryAclInspector _aclInspector;
    private readonly IGameDataLocations _locations;
    private readonly WorkerInstallation _worker;

    public OptimizerStatusService(
        IWmiSubscriptionInspector wmiInspector,
        IPowerPlanInspector powerPlanInspector,
        IProcessPriorityInspector priorityInspector,
        ISystemHardwareInspector hardwareInspector,
        IGameSettingsStore settingsStore,
        IDataDirectoryAclInspector aclInspector,
        IGameDataLocations locations,
        WorkerInstallation worker)
    {
        _wmiInspector = wmiInspector;
        _powerPlanInspector = powerPlanInspector;
        _priorityInspector = priorityInspector;
        _hardwareInspector = hardwareInspector;
        _settingsStore = settingsStore;
        _aclInspector = aclInspector;
        _locations = locations;
        _worker = worker;
    }

    public OptimizerStatus GetStatus(StatusRequest request)
    {
        var settingsResult = _settingsStore.Load();

        var antiCheatWmi = Inspect(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        var gameAffinityWmi = Inspect(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        // FEAT-27：退出还原订阅纳入只读状态面（健康提醒判定消费）；状态页仍不呈现本订阅（FEAT-08 呈现边界不变）。
        var gameExitWmi = Inspect(KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName);
        // FEAT-13：启动激活订阅默认关、独立生命周期，与另几条订阅同一套只读检查（查询失败只影响本分节）。
        var gameLaunchWmi = Inspect(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName);
        var powerPlan = InspectPowerPlan();
        var powerSupply = InspectPowerSupply();
        var topology = InspectTopology();
        var healthAttention = EvaluateHealthAttention(settingsResult, antiCheatWmi, gameAffinityWmi, gameExitWmi, gameLaunchWmi);

        var priorities = new List<GamePriorityStatus>();
        if (request.IncludeGamePriorities)
        {
            foreach (var game in settingsResult.Settings.Games)
            {
                priorities.Add(InspectPriority(game));
            }
        }

        return new OptimizerStatus
        {
            AntiCheatWmi = antiCheatWmi,
            GameAffinityWmi = gameAffinityWmi,
            GameExitWmi = gameExitWmi,
            GameLaunchWmi = gameLaunchWmi,
            PowerPlan = powerPlan,
            PowerSupply = powerSupply,
            Topology = topology,
            GameListCount = settingsResult.Settings.Games.Count,
            Games = settingsResult.Settings.Games,
            SettingsSource = settingsResult.Source,
            SettingsOutcome = settingsResult.Outcome,
            SettingsFallbackReason = settingsResult.FallbackReason,
            SettingsWarnings = settingsResult.Warnings,
            GamePriorities = priorities,
            HealthAttention = healthAttention,
        };
    }

    private WmiSubscriptionState Inspect(string filterName, string consumerName)
    {
        try
        {
            return _wmiInspector.Inspect(filterName, consumerName);
        }
        catch (Exception ex)
        {
            return WmiSubscriptionState.Failed(filterName, consumerName, ex.Message);
        }
    }

    private PowerPlanStatus InspectPowerPlan()
    {
        try
        {
            return _powerPlanInspector.GetStatus();
        }
        catch (Exception ex)
        {
            return PowerPlanStatus.Failed(ex.Message);
        }
    }

    private PowerSupplyStatus InspectPowerSupply()
    {
        try
        {
            return _hardwareInspector.GetPowerSupply();
        }
        catch (Exception ex)
        {
            return PowerSupplyStatus.Failed(ex.Message);
        }
    }

    private ProcessorTopology InspectTopology()
    {
        try
        {
            return _hardwareInspector.GetProcessorTopology();
        }
        catch (Exception ex)
        {
            return ProcessorTopology.Failed(ex.Message);
        }
    }

    /// <summary>
    /// 逐游戏检查并归类 IFEO 所有权（IFEO-01）：适配器只返回现网事实（两值存在性 / 实际值 /
    /// 本工具备份存在性），这里用该游戏的当前配置期望值归类 Owned / Drift / Foreign / Missing，
    /// 因此消费方拿到的一律是已归类状态。
    /// </summary>
    private GamePriorityStatus InspectPriority(GameDefinition game)
    {
        try
        {
            return _priorityInspector.GetPriorityState(game.Process).Classify(game.Cpu, game.Io);
        }
        catch (Exception ex)
        {
            return new GamePriorityStatus { Process = game.Process, QuerySucceeded = false, Error = ex.Message };
        }
    }

    /// <summary>
    /// 健康提醒判定（FEAT-24；FEAT-27 扩为四条订阅）：与健康修复计划（FEAT-05）的"可修复项"同向 ——
    /// 订阅 Partial 补齐、内容漂移（齐全但 WQL / 回调与当前配置期望不一致）重建、数据目录 ACL 漂移修复。
    /// opt-in 订阅（退出还原 / 启动激活）"未开启 + Absent"是正常态，不出主题（沿 FEAT-05 规则）。
    /// 与修复计划的两处刻意差异：查询失败与配置不可用折算为 <see cref="HealthAttentionStatus.Unavailable"/>
    /// （修复计划会把查询失败记为 finding，提醒卡宁缺勿滥 —— 状态卡已如实显示失败）；空列表"应禁用"
    /// 不进提醒面（启动核对自动收敛，不需要用户感知）。SEC-05：期望查询与目标计数按可监控目标计算，
    /// 与 <see cref="HealthRepairService.BuildPlan"/> 同一口径。
    /// </summary>
    private HealthAttentionStatus EvaluateHealthAttention(
        SettingsLoadResult load,
        WmiSubscriptionState antiCheatWmi,
        WmiSubscriptionState gameAffinityWmi,
        WmiSubscriptionState gameExitWmi,
        WmiSubscriptionState gameLaunchWmi)
    {
        // CFG-01：配置不可作为健康判定依据（核对 / 修复都需要按当前配置生成的期望内容）—— 不出卡。
        if (!load.CanApplyToSystem)
        {
            return HealthAttentionStatus.Unavailable;
        }

        var acl = InspectAcl();
        // 任一相关查询失败 → 无法确认"没有可修复项"：保守折算为不出卡（不猜、不误报）。
        if (!antiCheatWmi.QuerySucceeded || !gameAffinityWmi.QuerySucceeded
            || !gameExitWmi.QuerySucceeded || !gameLaunchWmi.QuerySucceeded || !acl.QuerySucceeded)
        {
            return HealthAttentionStatus.Unavailable;
        }

        var subjects = new List<string>();
        CollectAttentionSubject(
            subjects, antiCheatWmi, "反作弊自动优化订阅",
            AntiCheatSubscriptionService.SelectTargets(load.Settings.AntiCheat).Count,
            AntiCheatSubscriptionService.BuildExpectedQuery(load.Settings.AntiCheat),
            WorkerCallbackCommand.Create(_worker.ExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat).CommandLine);
        CollectAttentionSubject(
            subjects, gameAffinityWmi, "游戏相关性自动优化订阅",
            GameAffinitySubscriptionService.SelectTargets(load.Settings.Games).Count,
            GameAffinitySubscriptionService.BuildExpectedQuery(load.Settings.Games),
            WorkerCallbackCommand.Create(_worker.ExePath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity).CommandLine);
        CollectAttentionSubject(
            subjects, gameExitWmi, "游戏退出还原订阅",
            GameExitSubscriptionService.SelectTargets(load.Settings.Games).Count,
            GameExitSubscriptionService.BuildExpectedQuery(load.Settings.Games),
            WorkerCallbackCommand.Create(_worker.ExePath, KnownIdentifiers.WorkerCommandRestorePowerPlan).CommandLine);
        CollectAttentionSubject(
            subjects, gameLaunchWmi, "游戏启动激活订阅",
            GameLaunchSubscriptionService.SelectTargets(load.Settings.Games).Count,
            GameLaunchSubscriptionService.BuildExpectedQuery(load.Settings.Games),
            WorkerCallbackCommand.Create(_worker.ExePath, KnownIdentifiers.WorkerCommandActivatePowerPlan).CommandLine);
        if (!acl.Hardened)
        {
            subjects.Add("数据目录 ACL");
        }

        return new HealthAttentionStatus(true, subjects.Count > 0, subjects);
    }

    private static void CollectAttentionSubject(
        List<string> subjects, WmiSubscriptionState state, string subject,
        int targetCount, string expectedQuery, string expectedCommandLine)
    {
        switch (state.Completeness)
        {
            case WmiSubscriptionCompleteness.Partial:
                subjects.Add(subject);
                return;
            case WmiSubscriptionCompleteness.Complete:
                // 齐全但内容与当前配置期望不一致 = 内容漂移（旧版本 / 其他工具）；
                // 空列表触发的"应禁用"不提醒（启动核对自动收敛）。
                if (targetCount > 0
                    && state.Classify(expectedQuery, expectedCommandLine) != WmiSubscriptionCompleteness.Complete)
                {
                    subjects.Add(subject);
                }

                return;
        }
    }

    private DataDirectoryAclStatus InspectAcl()
    {
        try
        {
            return _aclInspector.Inspect(_locations);
        }
        catch (Exception ex)
        {
            return DataDirectoryAclStatus.Failed(ex.Message);
        }
    }
}

/// <summary>只读状态查询入口（同步操作由调用方决定是否放到线程池执行）。</summary>
public interface IOptimizerStatusService
{
    OptimizerStatus GetStatus(StatusRequest request);
}
