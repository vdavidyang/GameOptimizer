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
                    Console.WriteLine(
                        $"ifeo-state: Process={state.Process} On={state.On} CpuPresent={state.CpuPresent} CpuValue={state.CpuValue?.ToString() ?? "-"} "
                        + $"IoPresent={state.IoPresent} IoValue={state.IoValue?.ToString() ?? "-"} OwnedBackup={state.OwnedBackup} "
                        + $"QuerySucceeded={state.QuerySucceeded} Error={state.Error}");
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
                    // 两阶段（CROSS-01）：不带 confirm 只预览（零删除），带 confirm 才真正删除。
                    var request = new CrossCleanRequest
                    {
                        ManualInstallPath = args.Length > 1 ? args[1] : null,
                        IgnoreRunningProcesses = args.Any(a => a == "ignore-running"),
                        Confirmed = args.Any(a => a == "confirm"),
                    };
                    var result = new CrossCacheService(new LoLPathProber(), new RunningProcessScanner()).Clean(request);
                    Console.WriteLine($"cross-clean: Succeeded={result.Succeeded} CrossPath={result.CrossPath} WasEmpty={result.WasEmpty} "
                        + $"RequiresConfirmation={result.RequiresConfirmation} EntryCount={result.EntryCount} TotalBytes={result.TotalBytes} DeletedCount={result.DeletedCount}");
                    Console.WriteLine($"  Error={result.Error}");
                    Console.WriteLine($"  RunningProcesses=[{string.Join(", ", result.RunningProcesses)}]");
                    Console.WriteLine($"  FailedItems=[{string.Join(", ", result.FailedItems)}]");
                    Console.WriteLine($"  SkippedReparsePoints=[{string.Join(", ", result.SkippedReparsePoints)}]");
                    Console.WriteLine($"  UnreadableItems=[{string.Join(", ", result.UnreadableItems)}]");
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
                    if (settings.Games.Count == 0 && settings.AntiCheat.Count == 0)
                    {
                        // 清空守卫（2026-11-22 VM-04 执行轮）：测试进程名前缀与旧版迁移链的条目同名
                        // （goacc-legacy-*），全部移除后会写出零条目文档——下游按 CFG-01 归类 Corrupt，
                        // migrate-wmi 拒绝重建。宁可少清一轮测试条目，也不落盘"解析后无有效条目"。
                        Console.WriteLine("remove-test-processes: Skipped — 移除后为零条目配置，不落盘空文档（goacc-* 与迁移链条目同名）");
                        return 0;
                    }

                    var save = settingsStore.Save(settings);
                    Console.WriteLine($"remove-test-processes: Save={save.Succeeded} {save.Error} games={settings.Games.Count} anticheat={settings.AntiCheat.Count}");
                    return save.Succeeded ? 0 : 1;
                }

                case "print-games-json":
                {
                    Console.WriteLine(File.Exists(locations.GamesJsonPath) ? File.ReadAllText(locations.GamesJsonPath) : "<games.json 不存在>");
                    return 0;
                }

                // FEAT-03：配置导出 / 导入的机器级验收入口（与 App 页按钮同一条 Core 用例路径）。
                // export  = 生成导出内容并写入指定路径（预览与写入同一文本）；
                // preview = 只算差异预览并打印逐条分类，不写任何文件；
                // import  = 应用导入（备份现文件 → 合并写回 → 按实际导入分节核对关联订阅），打印结局与备份路径。
                case "config-export":
                {
                    var transfer = NewTransfer(settingsStore);
                    var exported = transfer.BuildExportContent(settingsStore.Load().Settings);
                    var write = transfer.WriteExport(args[1], exported);
                    Console.WriteLine($"config-export: Succeeded={write.Succeeded} Path={args[1]} games={exported.GamesExported} anticheat={exported.AntiCheatExported}");
                    Console.WriteLine($"  Error={write.Error}");
                    return write.Succeeded ? 0 : 1;
                }

                case "config-preview":
                {
                    var preview = NewTransfer(settingsStore).PreviewImport(args[1]);
                    Console.WriteLine($"config-preview: Succeeded={preview.Succeeded} Source={preview.SourcePath}");
                    Console.WriteLine($"  Error={preview.Error}");
                    Console.WriteLine($"  Added={preview.AddedCount} Overwrite={preview.OverwriteCount} Unchanged={preview.UnchangedCount} Invalid={preview.InvalidCount} Writable={preview.WritableCount}");
                    foreach (var item in preview.Items.Items)
                    {
                        Console.WriteLine($"  [{item.Status}] {item.Target}: {item.Message}");
                    }

                    return preview.Succeeded ? 0 : 1;
                }

                case "config-import":
                {
                    var transfer = NewTransfer(settingsStore);
                    var preview = transfer.PreviewImport(args[1]);
                    if (!preview.Succeeded)
                    {
                        Console.WriteLine($"config-import: preview failed: {preview.Error}");
                        return 1;
                    }

                    var applied = transfer.ApplyImport(preview);
                    Console.WriteLine($"config-import: Performed={applied.Performed} Reason={applied.Reason}");
                    Console.WriteLine($"  Added={applied.AddedCount} Overwritten={applied.OverwrittenCount} Backup={applied.BackupPath}");
                    foreach (var note in applied.Notes)
                    {
                        Console.WriteLine($"  Note: {note}");
                    }

                    return applied.Performed ? 0 : 1;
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

    private static void PrintSubscription(string label, WmiSubscriptionState s)    {
        Console.WriteLine($"[{label}] QuerySucceeded={s.QuerySucceeded} Error={s.Error}");
        Console.WriteLine($"  Filter={s.FilterName} Exists={s.FilterExists}");
        Console.WriteLine($"  Consumer={s.ConsumerName} Exists={s.ConsumerExists}");
        Console.WriteLine($"  BindingExists={s.BindingExists} IsComplete={s.IsComplete}");
        Console.WriteLine($"  FilterQuery={s.FilterQuery ?? "<null>"}");
        Console.WriteLine($"  ConsumerCommandLine={s.ConsumerCommandLine ?? "<null>"}");
    }

    /// <summary>配置导出 / 导入用例的真实装配（与 App.xaml.cs 组合根同一批依赖；RECON-01 起经协调器）。</summary>
    private static SettingsTransferService NewTransfer(IGameSettingsStore settingsStore)
    {
        var manager = new WmiSubscriptionManager();
        var worker = WorkerInstallation.FromAppBase();
        var reconciler = new SubscriptionReconciliationCoordinator(
            new AntiCheatSubscriptionRefresher(manager),
            new GameAffinitySubscriptionRefresher(manager),
            new GameExitSubscriptionRefresher(manager),
            new GameLaunchSubscriptionRefresher(manager),
            worker);
        return new SettingsTransferService(settingsStore, reconciler);
    }
}
