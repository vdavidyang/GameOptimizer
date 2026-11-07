using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Status;

/// <summary>
/// 只读状态查询用例（P2 纵向链路的 Core 一环）：编排设置存储与系统检查器接口，
/// 汇总为结构化 <see cref="OptimizerStatus"/>。Core 不直接触碰 WMI/注册表/powercfg。
/// 任一检查器失败只影响对应分节（QuerySucceeded=false + Error），不影响其余分节。
/// </summary>
public sealed class OptimizerStatusService : IOptimizerStatusService
{
    private readonly IWmiSubscriptionInspector _wmiInspector;
    private readonly IPowerPlanInspector _powerPlanInspector;
    private readonly IProcessPriorityInspector _priorityInspector;
    private readonly ISystemHardwareInspector _hardwareInspector;
    private readonly IGameSettingsStore _settingsStore;

    public OptimizerStatusService(
        IWmiSubscriptionInspector wmiInspector,
        IPowerPlanInspector powerPlanInspector,
        IProcessPriorityInspector priorityInspector,
        ISystemHardwareInspector hardwareInspector,
        IGameSettingsStore settingsStore)
    {
        _wmiInspector = wmiInspector;
        _powerPlanInspector = powerPlanInspector;
        _priorityInspector = priorityInspector;
        _hardwareInspector = hardwareInspector;
        _settingsStore = settingsStore;
    }

    public OptimizerStatus GetStatus(StatusRequest request)
    {
        var settingsResult = _settingsStore.Load();

        var antiCheatWmi = Inspect(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        var gameAffinityWmi = Inspect(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        // FEAT-13：启动激活订阅默认关、独立生命周期，与另两条订阅同一套只读检查（查询失败只影响本分节）。
        var gameLaunchWmi = Inspect(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName);
        var powerPlan = InspectPowerPlan();
        var powerSupply = InspectPowerSupply();
        var topology = InspectTopology();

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
}

/// <summary>只读状态查询入口（同步操作由调用方决定是否放到线程池执行）。</summary>
public interface IOptimizerStatusService
{
    OptimizerStatus GetStatus(StatusRequest request);
}
