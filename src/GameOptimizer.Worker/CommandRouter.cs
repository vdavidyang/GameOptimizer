using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// Worker 退出码（唯一的出口值集合，由 <see cref="CommandRouter"/> 折算；
/// 约定与实现由 <c>GameOptimizer.Worker.Tests</c> 的退出码矩阵锁定）。
/// </summary>
internal static class WorkerExitCodes
{
    /// <summary>成功。</summary>
    public const int Success = 0;

    /// <summary>执行失败（用例如实报告失败或结构性拒绝）。</summary>
    public const int Failure = 1;

    /// <summary>
    /// 用法错误：未知命令，或参数不符合该命令的约定 —— 六个固定命令只接受命令本身；
    /// <c>export-state [路径]</c>、<c>restore-state &lt;路径&gt; [--dry-run] [--include-foreign]</c>、
    /// <c>verify-state &lt;路径&gt;</c> 按各自定义接受参数，无法识别 / 重复的参数同样折算为本值。
    /// </summary>
    public const int Usage = 2;
}

/// <summary>
/// 命令路由的可替换接缝（WORKER-01）。真实实现 <see cref="WorkerUseCases"/> 负责装配 Core 用例与
/// Windows 适配器；接缝只返回结果对象，日志与退出码折算留在 <see cref="CommandRouter"/>，
/// 使命令 × 分支的退出码矩阵（含快照命令的参数形态）可在测试中用假接缝锁定。
/// </summary>
internal interface IWorkerUseCases
{
    /// <summary>Worker 可执行文件绝对路径（<see cref="Environment.ProcessPath"/>；空表示无法确定）。</summary>
    string? WorkerPath { get; }

    /// <summary>加载机器级配置（回退与逐项警告由路由方如实记录）。</summary>
    SettingsLoadResult LoadSettings();

    /// <summary>反作弊进程即时优化。</summary>
    RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets);

    /// <summary>游戏进程 CPU 相关性即时优化。</summary>
    RuntimeOptimizationResult OptimizeGameAffinity(IReadOnlyList<GameDefinition> games);

    /// <summary>旧 PowerShell 订阅 → Worker 回调迁移。</summary>
    WmiMigrationResult MigrateWmi(string workerPath);

    /// <summary>卸载清理（订阅 / IFEO / 电源计划）。</summary>
    UninstallResult Uninstall();

    /// <summary>只读自检诊断报告（FEAT-04）：聚合 WMI 订阅 / IFEO 备份 / 电源计划 / Worker 可达性 / 数据目录 ACL / 配置来源。</summary>
    DiagnosticsReport SelfCheck();

    /// <summary>捕获系统状态快照并写入文件（FEAT-06；path 为空时写入数据目录 snapshots 下的默认路径）。</summary>
    StateSnapshotExportResult ExportState(string? path);

    /// <summary>按快照文件恢复系统状态（FEAT-06；dry-run 只产出计划不写系统）。</summary>
    StateSnapshotRestoreOutcome RestoreState(string path, StateRestoreOptions options);

    /// <summary>把现网状态与快照文件只读比对（FEAT-06）。</summary>
    StateSnapshotVerifyOutcome VerifyState(string path);
}

/// <summary>
/// Worker 命令分发与退出码折算（从 <c>Program.Main</c> 提取，WORKER-01）。
/// 六个固定命令只接受命令本身：多参 / 无参 / 未知命令 → <see cref="WorkerExitCodes.Usage"/>；
/// 快照三命令（FEAT-06）按各自定义接受路径与开关参数。命令语义经 Core 用例执行，用例如实失败 →
/// <see cref="WorkerExitCodes.Failure"/>；流程完成 → <see cref="WorkerExitCodes.Success"/>。
/// 两个 WMI 回调命令共用同一结果折算（结构性拒绝 → 1；单进程失败逐条记录但流程完成 → 0，
/// 即回调与进程启动的天然竞态常态），并在调用优化用例之前先用配置加载结局把关（配置不可读 → 1，
/// 且不触碰任何进程，CFG-01）。<c>verify-state</c> 是核对不是修复：发现差异退出 1（供脚本判定），
/// 用法错误仍是 2。
/// </summary>
internal sealed class CommandRouter
{
    private const string CommandVersion = "--version";
    private const string CommandSelfCheck = "selfcheck";
    private const string CommandMigrateWmi = "migrate-wmi";
    private const string CommandUninstall = "uninstall";
    private const string CommandExportState = "export-state";
    private const string CommandRestoreState = "restore-state";
    private const string CommandVerifyState = "verify-state";
    private const string FlagDryRun = "--dry-run";
    private const string FlagIncludeForeign = "--include-foreign";

    private static readonly string[] AllowedCommands =
    [
        CommandVersion,
        CommandSelfCheck,
        KnownIdentifiers.WorkerCommandOptimizeAntiCheat,
        KnownIdentifiers.WorkerCommandOptimizeGameAffinity,
        CommandMigrateWmi,
        CommandUninstall,
        CommandExportState,
        CommandRestoreState,
        CommandVerifyState,
    ];

    /// <summary>
    /// 一条回调命令的两种口径：`worker.log` 里的中文操作名（ERR-01 已锁定其呈现语义，一字不能改）
    /// 与优化事件记录里的命令名（字节稳定的 ASCII 标识，界面据此映射文案）。
    /// 两者成对出现，故绑成一个值传递，避免调用点把标签与命令名接反。
    /// </summary>
    private sealed record CallbackKind(string LogOperation, string EventOperation)
    {
        public static readonly CallbackKind AntiCheat =
            new("反作弊优化", KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

        public static readonly CallbackKind GameAffinity =
            new("游戏相关性", KnownIdentifiers.WorkerCommandOptimizeGameAffinity);
    }

    private readonly ILogger _logger;
    private readonly ProgramDataLocations _locations;
    private readonly IWorkerUseCases _useCases;
    private readonly IOptimizationEventLog _events;

    public CommandRouter(
        ILogger logger,
        ProgramDataLocations locations,
        IWorkerUseCases useCases,
        IOptimizationEventLog events)
    {
        _logger = logger;
        _locations = locations;
        _useCases = useCases;
        _events = events;
    }

    public int Run(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return UsageError("缺少命令");
        }

        switch (args[0])
        {
            case CommandVersion:
                if (args.Count != 1)
                {
                    return UsageError($"{CommandVersion} 不接受额外参数");
                }

                _logger.LogInformation("GameOptimizer.Worker 版本 {Version}", GetVersion());
                return WorkerExitCodes.Success;

            case CommandSelfCheck:
                if (args.Count != 1)
                {
                    return UsageError($"{CommandSelfCheck} 不接受额外参数");
                }

                _logger.LogInformation("selfcheck 开始：进程 {ProcessId}，版本 {Version}，用户 {User}，是否提升 {Elevated}",
                    Environment.ProcessId, GetVersion(), Environment.UserName, IsElevated());
                LogSelfCheckReport(_useCases.SelfCheck());
                _logger.LogInformation("selfcheck 完成：数据目录 {DataDir}，日志写入受 ACL 保护的 {LogPath}",
                    _locations.DataDirectory, _locations.WorkerLogPath);
                return WorkerExitCodes.Success;

            case KnownIdentifiers.WorkerCommandOptimizeAntiCheat:
                return RunCallback(CallbackKind.AntiCheat, args.Count);

            case KnownIdentifiers.WorkerCommandOptimizeGameAffinity:
                return RunCallback(CallbackKind.GameAffinity, args.Count);

            case CommandMigrateWmi:
                if (args.Count != 1)
                {
                    return UsageError($"{CommandMigrateWmi} 不接受额外参数");
                }

                return RunMigrateWmi();

            case CommandUninstall:
                if (args.Count != 1)
                {
                    return UsageError($"{CommandUninstall} 不接受额外参数");
                }

                return RunUninstall();

            case CommandExportState:
                return args.Count switch
                {
                    1 => RunExportState(null),
                    2 => RunExportState(args[1]),
                    _ => UsageError($"{CommandExportState} 只接受一个可选的快照文件路径参数"),
                };

            case CommandRestoreState:
                return RunRestoreState(args);

            case CommandVerifyState:
                if (args.Count != 2)
                {
                    return UsageError($"{CommandVerifyState} 需要恰好一个快照文件路径参数");
                }

                return RunVerifyState(args[1]);

            default:
                return UsageError($"未知命令：{args[0]}");
        }
    }

    /// <summary>统一用法错误出口：原因 + 允许的命令清单（含快照三命令的参数形态）。</summary>
    private int UsageError(string problem)
    {
        _logger.LogError(
            "用法错误：{Problem}。允许的命令：{AllowedCommands}；快照命令的参数形态："
            + $"{CommandExportState} [路径]、{CommandRestoreState} <路径> [{FlagDryRun}] [{FlagIncludeForeign}]、"
            + $"{CommandVerifyState} <路径>",
            problem, string.Join("、", AllowedCommands));
        return WorkerExitCodes.Usage;
    }

    /// <summary>
    /// 两个回调命令的共同入口（CFG-01）：先确认配置可以作为系统写入依据 —— 文件不存在时内置默认
    /// 就是本机基线；文件存在但读不到 / 损坏时本次回调不触碰任何进程，如实失败并留痕。
    /// 否则一次瞬时读取失败就会让用户已删除的游戏按内置默认重新被优化，界面上"删除"等于没生效。
    /// </summary>
    private int RunCallback(CallbackKind kind, int argumentCount)
    {
        if (argumentCount != 1)
        {
            return UsageError($"{kind.EventOperation} 不接受额外参数");
        }

        var load = _useCases.LoadSettings();
        LogSettingsLoad(load);

        if (!load.CanApplyToSystem)
        {
            _logger.LogError(
                "{Operation}未执行：配置不可作为系统写入依据（{Outcome}：{Reason}）。本次回调未触碰任何进程；"
                + "请检查 {Path} 后重新保存配置，下一次回调会重新收敛",
                kind.LogOperation, load.Outcome.Describe(), load.FallbackReason, _locations.GamesJsonPath);
            RecordCallbackFailure(kind.EventOperation);
            return WorkerExitCodes.Failure;
        }

        return kind == CallbackKind.AntiCheat
            ? RunOptimization(kind, _useCases.OptimizeAntiCheat(load.Settings.AntiCheat))
            : RunOptimization(kind, _useCases.OptimizeGameAffinity(load.Settings.Games));
    }

    /// <summary>
    /// 两个回调命令共用的结果折算（WORKER-01 对称化）：反作弊分支过去按
    /// <see cref="RuntimeOptimizationResult.EnvironmentSupported"/> 区分成功 / 失败，相关性分支恒返回 0；
    /// 现两分支同一路径——环境结构性拒绝即本次回调未完成任何优化 → 执行失败并记录原因。
    /// 结果同时写入优化事件记录（FEAT-01）供界面呈现。
    /// </summary>
    private int RunOptimization(CallbackKind kind, RuntimeOptimizationResult result)
    {
        var operation = kind.LogOperation;
        LogOptimizationItems(_logger, operation, result.Items);
        _logger.LogInformation(
            "{Operation}完成：环境支持={EnvironmentSupported}，成功 {Succeeded}，跳过 {Skipped}，失败 {Failed}",
            operation,
            result.EnvironmentSupported,
            result.AppliedCount,
            result.Items.Count(i => i.Status == OperationStatus.Skipped),
            result.Items.Count(i => i.Status.IsFailure()));

        RecordEvents(kind.EventOperation, result);

        if (!result.EnvironmentSupported)
        {
            _logger.LogError("{Operation}被结构性拒绝，本次回调未触碰任何进程：{Reason}",
                operation, result.UnsupportedReason);
            return WorkerExitCodes.Failure;
        }

        // 单个进程的退出 / 权限失败与进程枚举失败都已逐条留痕，回调流程本身完成 → 按成功退出。
        return WorkerExitCodes.Success;
    }

    /// <summary>
    /// 把回调结局写进机器级事件记录（FEAT-01 形态 B：字段取命令名、目标名与 <see cref="OperationStatus"/>，
    /// 不取上面的中文文案 —— 呈现文案留在界面侧）。结构性拒绝没有逐目标条目，记一条"回调整体"事件
    /// （目标为空），否则面板无法把"回调没跑"与"回调跑了但被环境拒绝"分开。
    /// 事件文件只是 <c>worker.log</c> 的镜像：写失败如实留痕，不改退出码。
    /// </summary>
    private void RecordEvents(string callbackCommand, RuntimeOptimizationResult result)
    {
        var entries = new List<OptimizationEvent>(result.Items.Count);
        if (result.EnvironmentSupported)
        {
            entries.AddRange(result.Items.Select(item =>
                new OptimizationEvent(DateTimeOffset.Now, callbackCommand, item.Target, item.ProcessId, item.Status)));
        }
        else
        {
            entries.Add(new OptimizationEvent(DateTimeOffset.Now, callbackCommand, string.Empty, 0, OperationStatus.Failed));
        }

        AppendEvents(entries);
    }

    /// <summary>
    /// 回调在触碰任何进程之前被跳过（CFG-01 配置不可用）时记一条"回调整体"失败事件：
    /// 与结构性拒绝同形（目标为空、PID 为 0），面板据此能把"回调没跑"与"回调跑了但没动任何进程"分开。
    /// </summary>
    private void RecordCallbackFailure(string callbackCommand) =>
        AppendEvents([new OptimizationEvent(DateTimeOffset.Now, callbackCommand, string.Empty, 0, OperationStatus.Failed)]);

    private void AppendEvents(IReadOnlyList<OptimizationEvent> entries)
    {
        var append = _events.Append(entries);
        if (!append.Succeeded)
        {
            _logger.LogWarning("优化事件记录写入失败（不影响本次回调结局）：{Error}", append.Error);
        }
    }

    /// <summary>
    /// 把诊断报告逐节写入 <c>worker.log</c>（FEAT-04）。selfcheck 是诊断不是修复：
    /// 报告产出即成功（退出码 0），分节失败只在日志里如实留痕，不翻转退出码；
    /// 分节查询失败按 Error 留痕，订阅三要素缺失 / ACL 未加固按 Warning 留痕，其余按 Information。
    /// </summary>
    private void LogSelfCheckReport(DiagnosticsReport report)
    {
        _logger.LogInformation("selfcheck[版本]：{Version}", report.Version);

        if (report.System is { QuerySucceeded: true, Value: { } system })
        {
            _logger.LogInformation("selfcheck[系统能力]：逻辑处理器 {Count}，反作弊末核绑定 {BindingSupport}",
                system.LogicalProcessorCount,
                system.Exceeds64LogicalProcessors ? "不支持（超过 64 逻辑处理器）" : "支持");
        }
        else
        {
            _logger.LogError("selfcheck[系统能力]：查询失败：{Error}", report.System.Error);
        }

        LogSelfCheckWmiSection("反作弊订阅", report.AntiCheatWmi);
        LogSelfCheckWmiSection("相关性订阅", report.GameAffinityWmi);

        if (report.PowerPlan.QuerySucceeded)
        {
            _logger.LogInformation("selfcheck[电源计划]：{State}",
                report.PowerPlan.Exists
                    ? (report.PowerPlan.IsActive == true ? "已创建并激活" : "已创建（未激活）")
                    : "未创建");

            // PWR-01 / FEAT-07 冲突检测：同名不同 GUID 的外部方案只报告 —— 不改名、不接管、不删除。
            if (!report.PowerPlan.Exists && report.PowerPlan.ForeignSameNameGuid is { } foreignSameName)
            {
                _logger.LogWarning("selfcheck[电源计划]：存在同名但 GUID 不同的外部方案（{Guid}），不属于本工具",
                    foreignSameName);
            }
        }
        else
        {
            _logger.LogError("selfcheck[电源计划]：查询失败：{Error}", report.PowerPlan.Error);
        }

        if (report.IfeoBackups is { QuerySucceeded: true, Value: { } backupNames })
        {
            if (backupNames.Count == 0)
            {
                _logger.LogInformation("selfcheck[IFEO 备份]：无备份记录");
            }
            else
            {
                _logger.LogInformation("selfcheck[IFEO 备份]：{Count} 个进程（{Names}）",
                    backupNames.Count, string.Join("、", backupNames));
            }
        }
        else
        {
            _logger.LogError("selfcheck[IFEO 备份]：查询失败：{Error}", report.IfeoBackups.Error);
        }

        LogSelfCheckIfeoOwnership(report.IfeoOwnership);

        if (report.Worker is { QuerySucceeded: true, Value: { } worker })
        {
            _logger.LogInformation("selfcheck[Worker]：{State}（{Path}）",
                worker.Exists ? "存在" : "缺失", worker.ExePath ?? "（无法确定路径）");
        }
        else
        {
            _logger.LogError("selfcheck[Worker]：查询失败：{Error}", report.Worker.Error);
        }

        if (report.DataDirectoryAcl.QuerySucceeded)
        {
            if (!report.DataDirectoryAcl.DirectoryExists)
            {
                _logger.LogWarning("selfcheck[数据目录 ACL]：目录不存在：{DataDir}", report.DataDirectory);
            }
            else
            {
                if (report.DataDirectoryAcl.DirectoryHardened)
                {
                    _logger.LogInformation("selfcheck[数据目录 ACL]：已加固（SYSTEM / Administrators 完全控制，Users 只读，继承已关闭）");
                }
                else if (!report.DataDirectoryAcl.InheritanceDisabled
                    || !report.DataDirectoryAcl.SystemFullControl
                    || !report.DataDirectoryAcl.AdministratorsFullControl
                    || !report.DataDirectoryAcl.UsersReadOnly)
                {
                    _logger.LogWarning(
                        "selfcheck[数据目录 ACL]：未加固：继承{Inheritance}，SYSTEM 完全控制={System}，Administrators 完全控制={Admins}，Users 只读={Users}",
                        report.DataDirectoryAcl.InheritanceDisabled ? "已关闭" : "未关闭",
                        report.DataDirectoryAcl.SystemFullControl,
                        report.DataDirectoryAcl.AdministratorsFullControl,
                        report.DataDirectoryAcl.UsersReadOnly);
                }

                // ACL-01：基线之外的授权项与关键文件的 ACL 都要单独留痕 —— 只报"四个布尔"无法
                // 说明"后来加的 Everyone 写 ACE"或"games.json 被设了独立 ACL"。
                if (report.DataDirectoryAcl.UnexpectedGrants.Count > 0)
                {
                    _logger.LogWarning("selfcheck[数据目录 ACL]：基线之外的授权：{Grants}",
                        string.Join("；", report.DataDirectoryAcl.UnexpectedGrants));
                }

                if (report.DataDirectoryAcl.GamesJson is { Exists: true } gamesJson)
                {
                    if (!gamesJson.Hardened)
                    {
                        _logger.LogWarning("selfcheck[数据目录 ACL]：games.json 文件 ACL 漂移：{Reason}",
                            gamesJson.InheritsFromDirectory
                                ? "显式授权：" + string.Join("；", gamesJson.UnexpectedGrants)
                                : "未继承数据目录");
                    }
                }
                else if (!report.DataDirectoryAcl.GamesJson.QuerySucceeded)
                {
                    _logger.LogError("selfcheck[数据目录 ACL]：games.json 查询失败：{Error}",
                        report.DataDirectoryAcl.GamesJson.Error);
                }
            }
        }
        else
        {
            _logger.LogError("selfcheck[数据目录 ACL]：查询失败：{Error}", report.DataDirectoryAcl.Error);
        }

        if (report.Settings is { QuerySucceeded: true, Value: { } settings })
        {
            _logger.LogInformation("selfcheck[配置]：来源 {Source}（游戏 {Games} 项，反作弊 {AntiCheat} 项）",
                settings.Source switch
                {
                    SettingsSource.File => "games.json",
                    SettingsSource.LastKnownGood => "上次读取成功的配置",
                    _ => "内置默认",
                },
                settings.GameCount, settings.AntiCheatCount);

            if (!settings.Outcome.CanApplyToSystem())
            {
                _logger.LogWarning(
                    "selfcheck[配置]：{Outcome}，自动优化已暂停（未按配置执行任何系统写入）",
                    settings.Outcome.Describe());
            }

            if (settings.FallbackReason is not null)
            {
                _logger.LogWarning("selfcheck[配置]：回退原因：{Reason}", settings.FallbackReason);
            }

            foreach (var warning in settings.Warnings)
            {
                _logger.LogWarning("selfcheck[配置]：警告：{Warning}", warning);
            }
        }
        else
        {
            _logger.LogError("selfcheck[配置]：查询失败：{Error}", report.Settings.Error);
        }
    }

    private void LogSelfCheckWmiSection(string section, WmiSubscriptionState state)
    {
        if (!state.QuerySucceeded)
        {
            _logger.LogError("selfcheck[{Section}]：查询失败：{Error}", section, state.Error);
        }
        else if (state.ContentCompleteness == WmiSubscriptionCompleteness.Foreign)
        {
            // FEAT-07 冲突检测：三要素齐全但内容不是当前配置写入的（同名订阅 / 旧版本残留 /
            // 回调指向非当前 Worker）。现网 WQL 与回调命令行原样留痕便于定位（WQL 是多行文本，
            // 拍平换行保持日志单行可检索）；冲突只报告，收敛由启动核对按既有语义执行。
            _logger.LogWarning(
                "selfcheck[{Section}]：三要素齐全，但内容不是当前配置写入的（同名订阅 / 旧版本残留 / 回调指向其他程序）：WQL={Query}，回调={CommandLine}",
                section, FlattenLogText(state.FilterQuery), FlattenLogText(state.ConsumerCommandLine));
        }
        else if (state.IsComplete)
        {
            _logger.LogInformation("selfcheck[{Section}]：filter / consumer / binding 三要素齐全", section);
        }
        else
        {
            _logger.LogWarning("selfcheck[{Section}]：三要素缺失：filter={Filter}，consumer={Consumer}，binding={Binding}",
                section, state.FilterExists, state.ConsumerExists, state.BindingExists);
        }
    }

    /// <summary>日志留痕用：把多行内容（WQL 查询文本）拍平为单行，保证日志行可检索。</summary>
    private static string? FlattenLogText(string? text) =>
        string.IsNullOrEmpty(text) ? text : text.Replace("\r", string.Empty).Replace("\n", " ");

    /// <summary>
    /// IFEO 归属分节（FEAT-07 冲突检测）：配置内游戏进程逐项按 IFEO-01 归类，
    /// 外部值与漂移按 Warning 留痕 —— 只报告，不接管、不删除（恢复路径的 NotOwned 语义不变）。
    /// </summary>
    private void LogSelfCheckIfeoOwnership(DiagnosticsSection<IfeoOwnershipDiagnostics> section)
    {
        if (section is not { QuerySucceeded: true, Value: { } ownership })
        {
            _logger.LogError("selfcheck[IFEO 归属]：查询失败：{Error}", section.Error);
            return;
        }

        if (!ownership.ConfigUsable)
        {
            _logger.LogWarning("selfcheck[IFEO 归属]：配置不可读，未按当前配置逐项归类");
            return;
        }

        if (ownership.Priorities.Count == 0)
        {
            _logger.LogInformation("selfcheck[IFEO 归属]：配置中没有游戏条目");
            return;
        }

        var owned = ownership.Priorities.Count(p => p.Ownership == IfeoPriorityOwnership.Owned);
        var missing = ownership.Priorities.Count(p => p.Ownership == IfeoPriorityOwnership.Missing);
        _logger.LogInformation("selfcheck[IFEO 归属]：已按当前配置归类 {Count} 项：已写入 {Owned} 项，未写入 {Missing} 项",
            ownership.Priorities.Count, owned, missing);

        foreach (var priority in ownership.Priorities)
        {
            if (!priority.QuerySucceeded)
            {
                _logger.LogWarning("selfcheck[IFEO 归属]：{Process}：查询失败：{Error}", priority.Process, priority.Error);
            }
            else if (priority.Ownership == IfeoPriorityOwnership.Foreign)
            {
                _logger.LogWarning("selfcheck[IFEO 归属]：{Process}：外部写入（非本工具）", priority.Process);
            }
            else if (priority.Ownership == IfeoPriorityOwnership.Drift)
            {
                _logger.LogWarning("selfcheck[IFEO 归属]：{Process}：已写入 IFEO（与当前配置不一致）", priority.Process);
            }
        }
    }

    // ---- FEAT-06：全量系统状态快照导出 / 恢复 / 核对 ----

    private int RunExportState(string? path)
    {
        _logger.LogInformation("状态快照导出开始：目标 {Target}", path is null ? "默认路径（数据目录 snapshots）" : path);
        var result = _useCases.ExportState(path);
        if (!result.Succeeded)
        {
            _logger.LogError("状态快照导出失败：{Error}", result.Error);
            return WorkerExitCodes.Failure;
        }

        LogSnapshotCapture(result.Snapshot!);
        _logger.LogInformation("状态快照导出完成：{Path}", result.Path);
        return WorkerExitCodes.Success;
    }

    private int RunRestoreState(IReadOnlyList<string> args)
    {
        if (args.Count < 2)
        {
            return UsageError($"{CommandRestoreState} 需要一个快照文件路径参数");
        }

        var dryRun = false;
        var includeForeign = false;
        foreach (var flag in args.Skip(2))
        {
            if (flag == FlagDryRun && !dryRun)
            {
                dryRun = true;
            }
            else if (flag == FlagIncludeForeign && !includeForeign)
            {
                includeForeign = true;
            }
            else
            {
                return UsageError($"无法识别或重复的参数：{flag}");
            }
        }

        var outcome = _useCases.RestoreState(args[1], new StateRestoreOptions(dryRun, includeForeign));
        if (!outcome.SnapshotLoaded)
        {
            _logger.LogError("读取状态快照失败：{Path}：{Error}", args[1], outcome.LoadError);
            return WorkerExitCodes.Failure;
        }

        var result = outcome.Restore!;
        _logger.LogInformation(
            "状态快照恢复开始：{Path}（dry-run={DryRun}，含外部对象={IncludeForeign}）",
            args[1], dryRun, includeForeign);
        foreach (var item in result.Items)
        {
            var level = item.Status == StateRestoreItemStatus.Failed ? LogLevel.Error : LogLevel.Information;
            _logger.Log(
                level, "恢复[{Target}]：{Status}{Detail}",
                item.Target, DescribeRestoreStatus(item.Status), FormatDetail(item.Detail));
        }

        if (result.DryRun)
        {
            _logger.LogInformation("状态快照恢复预览完成：{Count} 项待执行（dry-run 未写系统）", result.PlannedCount);
            return WorkerExitCodes.Success;
        }

        _logger.LogInformation(
            "状态快照恢复完成：执行 {Executed} 项，跳过 {Skipped} 项，失败 {Failed} 项",
            result.ExecutedCount, result.SkippedCount, result.FailedCount);
        return result.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    private int RunVerifyState(string path)
    {
        var outcome = _useCases.VerifyState(path);
        if (!outcome.SnapshotLoaded)
        {
            _logger.LogError("读取状态快照失败：{Path}：{Error}", path, outcome.LoadError);
            return WorkerExitCodes.Failure;
        }

        var verification = outcome.Verification!;
        _logger.LogInformation("状态快照核对开始：{Path}", path);
        _logger.LogInformation("状态核对[配置]：{Status}", DescribeVerification(verification.Settings));
        foreach (var entry in verification.Ifeo)
        {
            _logger.LogInformation("状态核对[IFEO {Process}]：{Status}", entry.Process, DescribeVerification(entry.Status));
        }

        foreach (var subscription in verification.Wmi)
        {
            _logger.LogInformation("状态核对[订阅 {Filter}]：{Status}", subscription.FilterName, DescribeVerification(subscription.Status));
        }

        _logger.LogInformation("状态核对[电源计划]：{Status}", DescribeVerification(verification.PowerPlan));

        // verify-state 是核对不是修复：发现差异退出 1，脚本据此判定"现网是否回到了快照状态"。
        if (verification.IsConsistent)
        {
            _logger.LogInformation("状态快照核对完成：现网与快照一致");
            return WorkerExitCodes.Success;
        }

        _logger.LogWarning(
            "状态快照核对完成：发现 {Differs} 处差异，{Unverifiable} 处无法核对",
            verification.DifferCount, verification.UnverifiableCount);
        return WorkerExitCodes.Failure;
    }

    private void LogSnapshotCapture(StateSnapshot snapshot)
    {
        var settings = snapshot.Settings.Outcome == SettingsLoadOutcome.Ok
            ? "已捕获（games.json 内容内嵌）"
            : $"未捕获内容（{snapshot.Settings.Outcome.Describe()}：{snapshot.Settings.FallbackReason}）";
        _logger.LogInformation("快照[配置]：{Settings}", settings);
        _logger.LogInformation("快照[IFEO]：{Count} 个进程", snapshot.Ifeo.Count);
        foreach (var subscription in snapshot.WmiSubscriptions)
        {
            _logger.LogInformation("快照[订阅 {Filter}]：{Completeness}", subscription.FilterName, subscription.Completeness);
        }

        _logger.LogInformation("快照[电源计划]：{Power}", snapshot.PowerPlan.QuerySucceeded
            ? snapshot.PowerPlan.Exists ? "已创建" : "未创建"
            : $"查询失败：{snapshot.PowerPlan.Error}");
    }

    private static string DescribeRestoreStatus(StateRestoreItemStatus status) => status switch
    {
        StateRestoreItemStatus.Planned => "计划",
        StateRestoreItemStatus.Executed => "完成",
        StateRestoreItemStatus.Skipped => "跳过",
        StateRestoreItemStatus.Failed => "失败",
        _ => status.ToString(),
    };

    private static string DescribeVerification(StateVerificationStatus status) => status switch
    {
        StateVerificationStatus.Match => "一致",
        StateVerificationStatus.Differs => "不一致",
        StateVerificationStatus.SnapshotUnknown => "快照未捕获（无法核对）",
        StateVerificationStatus.LiveQueryFailed => "现网查询失败（无法核对）",
        _ => status.ToString(),
    };

    private int RunMigrateWmi()
    {
        var workerPath = _useCases.WorkerPath;
        if (string.IsNullOrWhiteSpace(workerPath))
        {
            _logger.LogError("无法确定 Worker 可执行文件路径（Environment.ProcessPath 为空），迁移中止，旧订阅保留");
            return WorkerExitCodes.Failure;
        }

        var result = _useCases.MigrateWmi(workerPath);

        foreach (var note in result.Notes)
        {
            _logger.LogWarning("迁移备注：{Note}", note);
        }

        foreach (var item in result.Items)
        {
            _logger.LogInformation("迁移[{Kind}]：{Outcome}{Detail}", item.Kind, item.Outcome, FormatDetail(item.Detail));
        }

        if (result.StraysRemoved > 0)
        {
            _logger.LogInformation("已精确清理散落旧订阅 {Count} 条", result.StraysRemoved);
        }

        if (result.Succeeded)
        {
            _logger.LogInformation("旧 WMI 订阅迁移完成");
            return WorkerExitCodes.Success;
        }

        _logger.LogError("旧 WMI 订阅迁移失败：{Error}", result.Error);
        return WorkerExitCodes.Failure;
    }

    private int RunUninstall()
    {
        var result = _useCases.Uninstall();

        foreach (var step in result.Steps)
        {
            if (step.Succeeded)
            {
                _logger.LogInformation("卸载清理[{Step}]：完成{Detail}", step.Step, FormatDetail(step.Detail));
            }
            else
            {
                _logger.LogError("卸载清理[{Step}]：失败{Detail}", step.Step, FormatDetail(step.Detail));
            }
        }

        return result.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    /// <summary>
    /// 把配置回退与逐项警告如实写入日志（沿用原 <c>Program.LoadSettings</c> 语义）。
    /// "文件不存在 → 内置默认"按警告留痕；"存在但读不到 / 损坏"的结局由调用方的拒绝日志说明，
    /// 避免同一件事写成两条互相矛盾的结论。
    /// </summary>
    private void LogSettingsLoad(SettingsLoadResult load)
    {
        if (load.Outcome == SettingsLoadOutcome.Missing)
        {
            _logger.LogWarning("设置加载回退内置默认：{Reason}", load.FallbackReason);
        }

        foreach (var warning in load.Warnings)
        {
            _logger.LogWarning("设置警告：{Warning}", warning);
        }
    }

    private static void LogOptimizationItems(
        ILogger logger, string operation, IReadOnlyList<ProcessOptimizationResult> items)
    {
        foreach (var item in items)
        {
            // 枚举失败按失败留痕：它的"未找到"文案是错的，只有异常原因可信（ERR-01）。
            if (item.Status.IsFailure())
            {
                logger.LogWarning("{Operation}失败：{Target}（PID {ProcessId}）：{Message}",
                    operation, item.Target, item.ProcessId, item.Message);
            }
            else
            {
                logger.LogInformation("{Operation}[{Status}]：{Target}（PID {ProcessId}）：{Message}",
                    operation, item.Status, item.Target, item.ProcessId, item.Message);
            }
        }
    }

    private static string FormatDetail(string? detail) =>
        string.IsNullOrEmpty(detail) ? string.Empty : $" —— {detail}";

    private static string GetVersion() =>
        typeof(CommandRouter).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
}
