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
    private readonly IGameSettingsStore _settingsStore;

    public OptimizerStatusService(
        IWmiSubscriptionInspector wmiInspector,
        IPowerPlanInspector powerPlanInspector,
        IProcessPriorityInspector priorityInspector,
        IGameSettingsStore settingsStore)
    {
        _wmiInspector = wmiInspector;
        _powerPlanInspector = powerPlanInspector;
        _priorityInspector = priorityInspector;
        _settingsStore = settingsStore;
    }

    public OptimizerStatus GetStatus(StatusRequest request)
    {
        var settingsResult = _settingsStore.Load();

        var antiCheatWmi = Inspect(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        var gameAffinityWmi = Inspect(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        var powerPlan = InspectPowerPlan();

        var priorities = new List<GamePriorityStatus>();
        if (request.IncludeGamePriorities)
        {
            foreach (var game in settingsResult.Settings.Games)
            {
                priorities.Add(InspectPriority(game.Process));
            }
        }

        return new OptimizerStatus
        {
            AntiCheatWmi = antiCheatWmi,
            GameAffinityWmi = gameAffinityWmi,
            PowerPlan = powerPlan,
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

    private GamePriorityStatus InspectPriority(string processName)
    {
        try
        {
            return _priorityInspector.GetPriorityState(processName);
        }
        catch (Exception ex)
        {
            return new GamePriorityStatus { Process = processName, QuerySucceeded = false, Error = ex.Message };
        }
    }
}

/// <summary>只读状态查询入口（同步操作由调用方决定是否放到线程池执行）。</summary>
public interface IOptimizerStatusService
{
    OptimizerStatus GetStatus(StatusRequest request);
}
