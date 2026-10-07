// GameOptimizer VM-01 验收临时 harness：在与 App.xaml.cs 相同的接线方式下直接驱动
// 真实 Core 用例 + Windows 适配器（无 XAML、无 WinUI），用于无 GUI 的系统级验收。
// 仅存在于 temp/（不跟踪、不发布）；每次调用执行一个子命令并输出结构化结果文本。

using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.CrossClean;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.WriteLine("usage: AcceptanceHarness <command> [args...]");
            return 2;
        }

        var locations = new ProgramDataLocations();
        new DataDirectoryProvisioner().EnsureDataDirectory(locations);
        var settingsStore = new JsonGameSettingsStore(locations.GamesJsonPath);

        try
        {
            switch (args[0])
            {
                case "inspect":
                    PrintSubscription("反作弊", new WmiSubscriptionInspector().Inspect(
                        KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName));
                    PrintSubscription("相关性", new WmiSubscriptionInspector().Inspect(
                        KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName));
                    return 0;

                case "enable-anticheat":
                {
                    var settings = settingsStore.Load().Settings;
                    var result = new AntiCheatSubscriptionService(new WmiSubscriptionManager()).Enable(
                        settings.AntiCheat, WorkerCallbackCommand.Create(args[1], KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
                    Console.WriteLine($"enable-anticheat: Succeeded={result.Succeeded} Error={result.Error}");
                    return result.Succeeded ? 0 : 1;
                }

                case "disable-anticheat":
                {
                    var result = new AntiCheatSubscriptionService(new WmiSubscriptionManager()).Disable();
                    Console.WriteLine($"disable-anticheat: Succeeded={result.Succeeded} Error={result.Error}");
                    return result.Succeeded ? 0 : 1;
                }

                case "enable-affinity":
                {
                    var settings = settingsStore.Load().Settings;
                    var result = new GameAffinitySubscriptionService(new WmiSubscriptionManager()).Enable(
                        settings.Games, WorkerCallbackCommand.Create(args[1], KnownIdentifiers.WorkerCommandOptimizeGameAffinity));
                    Console.WriteLine($"enable-affinity: Succeeded={result.Succeeded} Error={result.Error}");
                    return result.Succeeded ? 0 : 1;
                }

                case "disable-affinity":
                {
                    var result = new GameAffinitySubscriptionService(new WmiSubscriptionManager()).Disable();
                    Console.WriteLine($"disable-affinity: Succeeded={result.Succeeded} Error={result.Error}");
                    return result.Succeeded ? 0 : 1;
                }

                case "worker-callback":
                {
                    var callback = WorkerCallbackCommand.Create(args[1], args[2]);
                    Console.WriteLine($"CommandLine={callback.CommandLine}");
                    Console.WriteLine($"WorkingDirectory={callback.WorkingDirectory}");
                    return 0;
                }

                case "ifeo-set":
                {
                    var result = new GamePriorityService(new IfeoPriorityStore()).SetCustom(
                        args[1], Enum.Parse<CpuPriority>(args[2], ignoreCase: true), Enum.Parse<IoPriority>(args[3], ignoreCase: true));
                    Console.WriteLine($"ifeo-set: Status={result.Status} Message={result.Message}");
                    return result.Status == OperationStatus.Succeeded ? 0 : 1;
                }

                case "ifeo-remove":
                {
                    var result = new IfeoPriorityStore().RemovePriority(args[1]);
                    Console.WriteLine($"ifeo-remove: Status={result.Status} Error={result.Error}");
                    return result.Status == PriorityRemovalStatus.Removed ? 0 : 1;
                }

                case "ifeo-state":
                {
                    var state = new IfeoPriorityStore().GetPriorityState(args[1]);
                    Console.WriteLine($"ifeo-state: Process={state.Process} On={state.On} QuerySucceeded={state.QuerySucceeded} Error={state.Error}");
                    return 0;
                }

                case "powerplan-create":
                {
                    var result = new PowerPlanService(new PowerPlanAdapter(), new PowerPlanStateStore()).CreateOrUpdate();
                    Console.WriteLine($"powerplan-create: Succeeded={result.Succeeded} Message={result.Message} Error={result.Error}");
                    return result.Succeeded ? 0 : 1;
                }

                case "powerplan-remove":
                {
                    var result = new PowerPlanService(new PowerPlanAdapter(), new PowerPlanStateStore()).Remove();
                    Console.WriteLine($"powerplan-remove: Succeeded={result.Succeeded} Message={result.Message} Restored={result.RestoredSchemeGuid} Error={result.Error}");
                    return result.Succeeded ? 0 : 1;
                }

                case "cross-clean":
                {
                    var result = new CrossCacheService(new LoLPathProber(), new RunningProcessScanner()).Clean(
                        new CrossCleanRequest
                        {
                            ManualInstallPath = args.Length > 1 ? args[1] : null,
                            IgnoreRunningProcesses = args.Length > 2 && args[2] == "ignore-running",
                        });
                    Console.WriteLine($"cross-clean: Succeeded={result.Succeeded} CrossPath={result.CrossPath} WasEmpty={result.WasEmpty}");
                    Console.WriteLine($"  Error={result.Error}");
                    Console.WriteLine($"  RunningProcesses=[{string.Join(", ", result.RunningProcesses)}]");
                    Console.WriteLine($"  FailedItems=[{string.Join(", ", result.FailedItems)}]");
                    return result.Succeeded ? 0 : 1;
                }

                case "add-test-processes":
                {
                    var load = settingsStore.Load();
                    var settings = load.Settings;
                    if (!settings.Games.Any(g => g.Process.Equals("goacc-game-target.exe", StringComparison.OrdinalIgnoreCase)))
                    {
                        settings.Games.Add(new GameDefinition { Name = "验收测试游戏", Process = "goacc-game-target.exe", Cpu = CpuPriority.High, Io = IoPriority.High });
                    }

                    if (!settings.Games.Any(g => g.Process.Equals("goacc-game-target2.exe", StringComparison.OrdinalIgnoreCase)))
                    {
                        settings.Games.Add(new GameDefinition { Name = "验收测试游戏仅核0", Process = "goacc-game-target2.exe", Cpu = CpuPriority.High, Io = IoPriority.High });
                    }

                    if (!settings.AntiCheat.Any(a => a.Process.Equals("goacc-anti-target.exe", StringComparison.OrdinalIgnoreCase)))
                    {
                        settings.AntiCheat.Add(new AntiCheatDefinition { Name = "验收测试反作弊", Process = "goacc-anti-target.exe", Priority = AntiCheatPriority.Idle });
                    }

                    var save = settingsStore.Save(settings);
                    Console.WriteLine($"add-test-processes: Save={save.Succeeded} {save.Error} games={settings.Games.Count} anticheat={settings.AntiCheat.Count}");
                    return save.Succeeded ? 0 : 1;
                }

                case "remove-test-processes":
                {
                    var load = settingsStore.Load();
                    var settings = load.Settings;
                    settings.Games.RemoveAll(g => g.Process.StartsWith("goacc-", StringComparison.OrdinalIgnoreCase));
                    settings.AntiCheat.RemoveAll(a => a.Process.StartsWith("goacc-", StringComparison.OrdinalIgnoreCase));
                    var save = settingsStore.Save(settings);
                    Console.WriteLine($"remove-test-processes: Save={save.Succeeded} {save.Error} games={settings.Games.Count} anticheat={settings.AntiCheat.Count}");
                    return save.Succeeded ? 0 : 1;
                }

                case "print-games-json":
                {
                    Console.WriteLine(File.Exists(locations.GamesJsonPath) ? File.ReadAllText(locations.GamesJsonPath) : "<games.json 不存在>");
                    return 0;
                }

                default:
                    Console.WriteLine($"unknown command: {args[0]}");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"HARNESS-EXCEPTION: {ex}");
            return 3;
        }
    }

    private static void PrintSubscription(string label, WmiSubscriptionState s)
    {
        Console.WriteLine($"[{label}] QuerySucceeded={s.QuerySucceeded} Error={s.Error}");
        Console.WriteLine($"  Filter={s.FilterName} Exists={s.FilterExists}");
        Console.WriteLine($"  Consumer={s.ConsumerName} Exists={s.ConsumerExists}");
        Console.WriteLine($"  BindingExists={s.BindingExists} IsComplete={s.IsComplete}");
        Console.WriteLine($"  FilterQuery={s.FilterQuery ?? "<null>"}");
        Console.WriteLine($"  ConsumerCommandLine={s.ConsumerCommandLine ?? "<null>"}");
    }
}
