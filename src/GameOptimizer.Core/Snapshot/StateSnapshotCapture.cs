using System.Reflection;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 快照捕获（只读，MAINT-05 自 <see cref="StateSnapshotService"/> 拆出）。
/// 各分节独立容错（与诊断聚合同一取向）：任一分节失败只影响该节，
/// 快照仍完整产出并如实记录失败原因。配置分节按 <see cref="SettingsLoadOutcome"/> 分档 ——
/// 只有 Ok 内嵌内容；IFEO 分节的进程集合在配置可用时取"配置游戏 ∪ 本工具备份的进程"，
/// 配置不可用时只取备份进程（内置默认是展示兜底，不代表用户列表，CFG-01）。
/// </summary>
internal sealed class StateSnapshotCapture
{
    private readonly IGameSettingsStore _settingsStore;
    private readonly IProcessPriorityStore _ifeo;
    private readonly IWmiSubscriptionManager _wmi;
    private readonly IPowerPlanAdapter _powerAdapter;

    public StateSnapshotCapture(
        IGameSettingsStore settingsStore,
        IProcessPriorityStore ifeo,
        IWmiSubscriptionManager wmi,
        IPowerPlanAdapter powerAdapter)
    {
        _settingsStore = settingsStore;
        _ifeo = ifeo;
        _wmi = wmi;
        _powerAdapter = powerAdapter;
    }

    public StateSnapshot Capture()
    {
        var (section, load) = CaptureSettings();
        return new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            ToolVersion = ResolveVersion(),
            Settings = section,
            Ifeo = CaptureIfeo(load),
            WmiSubscriptions = CaptureWmi(),
            PowerPlan = CapturePowerPlan(),
        };
    }

    private (SnapshotSettingsSection Section, SettingsLoadResult? Load) CaptureSettings()
    {
        try
        {
            var load = _settingsStore.Load();
            var section = new SnapshotSettingsSection
            {
                Outcome = load.Outcome,
                Content = load.Outcome == SettingsLoadOutcome.Ok ? JsonGameSettingsStore.Serialize(load.Settings) : null,
                FallbackReason = load.FallbackReason,
            };
            return (section, load);
        }
        catch (Exception ex)
        {
            return (new SnapshotSettingsSection
            {
                Outcome = SettingsLoadOutcome.Transient,
                FallbackReason = $"捕获配置分节时发生异常：{ex.Message}",
            }, null);
        }
    }

    private List<SnapshotIfeoEntry> CaptureIfeo(SettingsLoadResult? load)
    {
        var configured = new Dictionary<string, GameDefinition>(StringComparer.OrdinalIgnoreCase);
        if (load is not null && load.CanApplyToSystem)
        {
            foreach (var game in load.Settings.Games)
            {
                if (!string.IsNullOrWhiteSpace(game.Process))
                {
                    configured.TryAdd(game.Process, game);
                }
            }
        }

        var processes = new List<string>(configured.Keys);
        try
        {
            foreach (var name in _ifeo.GetBackedUpProcessNames())
            {
                if (!string.IsNullOrWhiteSpace(name)
                    && !configured.ContainsKey(name)
                    && !processes.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    processes.Add(name);
                }
            }
        }
        catch
        {
            // 备份枚举失败不阻断捕获：已收集的配置进程仍然快照。
        }

        var entries = new List<SnapshotIfeoEntry>();
        foreach (var process in processes)
        {
            try
            {
                var status = _ifeo.GetPriorityState(process);
                configured.TryGetValue(process, out var game);
                entries.Add(MapIfeoEntry(status, game));
            }
            catch (Exception ex)
            {
                entries.Add(new SnapshotIfeoEntry
                {
                    Process = process,
                    QuerySucceeded = false,
                    Error = ex.Message,
                });
            }
        }

        return entries;
    }

    private List<SnapshotWmiSubscription> CaptureWmi() =>
    [
        CaptureSubscription(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
        CaptureSubscription(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
        // FEAT-08：默认关的退出还原订阅也属于本工具拥有的系统对象；存在时如实纳入快照。
        CaptureSubscription(KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName),
        // FEAT-13：启动激活订阅同一口径；存在时如实纳入快照。
        CaptureSubscription(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName),
    ];

    private SnapshotWmiSubscription CaptureSubscription(string filterName, string consumerName)
    {
        try
        {
            return SnapshotWmiSubscription.FromState(_wmi.Inspect(filterName, consumerName));
        }
        catch (Exception ex)
        {
            return SnapshotWmiSubscription.FromState(WmiSubscriptionState.Failed(filterName, consumerName, ex.Message));
        }
    }

    private SnapshotPowerPlan CapturePowerPlan()
    {
        try
        {
            var list = _powerAdapter.ListSchemes();
            if (!list.Succeeded)
            {
                return new SnapshotPowerPlan { QuerySucceeded = false, Error = list.Error };
            }

            var plan = list.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);
            bool? isActive = null;
            string? activeSchemeGuid = null;
            try
            {
                var active = _powerAdapter.GetActiveScheme();
                if (active.Succeeded && !string.IsNullOrEmpty(active.Guid))
                {
                    activeSchemeGuid = active.Guid;
                    isActive = plan is not null
                        && string.Equals(active.Guid, plan.Guid, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                // 活动方案读取失败：保持 null，恢复只保证方案存在性。
            }

            return new SnapshotPowerPlan
            {
                Exists = plan is not null,
                Name = plan?.Name,
                IsActive = isActive,
                ActiveSchemeGuid = activeSchemeGuid,
            };
        }
        catch (Exception ex)
        {
            return new SnapshotPowerPlan { QuerySucceeded = false, Error = ex.Message };
        }
    }

    private static SnapshotIfeoEntry MapIfeoEntry(GamePriorityStatus status, GameDefinition? configured) => new()
    {
        Process = status.Process,
        QuerySucceeded = status.QuerySucceeded,
        Error = status.Error,
        CpuPresent = status.CpuPresent,
        IoPresent = status.IoPresent,
        CpuValue = status.CpuValue,
        IoValue = status.IoValue,
        OwnedBackup = status.OwnedBackup,
        Ownership = configured is not null && status.QuerySucceeded
            ? status.Classify(configured.Cpu, configured.Io).Ownership
            : null,
    };

    private static string ResolveVersion() =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3)
        ?? typeof(StateSnapshotCapture).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";
}
