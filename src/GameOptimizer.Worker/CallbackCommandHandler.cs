using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using Microsoft.Extensions.Logging;
using GameOptimizer.Windows.IO;

namespace GameOptimizer.Worker;

internal sealed class CallbackCommandHandler
{
    private readonly ILogger _logger;
    private readonly ProgramDataLocations _locations;
    private readonly IWorkerUseCases _useCases;
    private readonly IOptimizationEventLog _events;

    public CallbackCommandHandler(WorkerCommandContext context)
    {
        _logger = context.Logger;
        _locations = context.Locations;
        _useCases = context.UseCases;
        _events = context.Events;
    }

    public int RunAntiCheat() => RunCallback(CallbackKind.AntiCheat);
    public int RunGameAffinity() => RunCallback(CallbackKind.GameAffinity);
    public int RunRestorePowerPlan() => RunCallback(CallbackKind.RestorePowerPlan);
    public int RunActivatePowerPlan() => RunCallback(CallbackKind.ActivatePowerPlan);

    private sealed record CallbackKind(string LogOperation, string EventOperation)
    {
        public static readonly CallbackKind AntiCheat =
            new("反作弊优化", KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

        public static readonly CallbackKind GameAffinity =
            new("游戏相关性", KnownIdentifiers.WorkerCommandOptimizeGameAffinity);

        public static readonly CallbackKind RestorePowerPlan =
            new("游戏退出还原", KnownIdentifiers.WorkerCommandRestorePowerPlan);

        public static readonly CallbackKind ActivatePowerPlan =
            new("游戏启动激活", KnownIdentifiers.WorkerCommandActivatePowerPlan);
    }
    private int RunCallback(CallbackKind kind)
    {
        var batch = new OptimizationEventBatch(kind.EventOperation, OptimizationEventSource.Worker);
        var started = Stopwatch.GetTimestamp();
        var load = _useCases.LoadSettings();
        LogSettingsLoad(load);

        if (!load.CanApplyToSystem)
        {
            _logger.LogError(
                "{Operation}未执行：配置不可作为系统写入依据（{Outcome}：{Reason}）。本次回调未触碰任何系统状态；"
                + "请修复或恢复 {Path} 为有效配置；若文件暂时无法读取，请先排除占用或权限问题。下一次回调会重新收敛",
                kind.LogOperation, load.Outcome.Describe(), load.FallbackReason, _locations.GamesJsonPath);
            batch.Add(string.Empty, 0, OperationStatus.Failed,
                OptimizationExplanation.Measured(OptimizationAction.LoadConfiguration, OptimizationReason.ConfigUnavailable, started));
            AppendEvents(batch.Complete());
            return WorkerExitCodes.Failure;
        }

        if (kind == CallbackKind.AntiCheat)
        {
            return RunOptimization(kind, _useCases.OptimizeAntiCheat(load.Settings.AntiCheat), batch, started);
        }

        if (kind == CallbackKind.GameAffinity)
        {
            return RunOptimization(kind, _useCases.OptimizeGameAffinity(load.Settings.Games), batch, started);
        }

        return kind == CallbackKind.RestorePowerPlan
            ? RunPowerPlanRestore(kind, load.Settings.Games, batch)
            : RunPowerPlanActivation(kind, batch);
    }

    /// <summary>
    /// 游戏退出还原回调的结算（FEAT-08）：Core 用例已完成"全部游戏退出 + 当前是游戏方案"的安全判定，
    /// 这里只做留痕与退出码折算 —— 恢复成功 / 确认无需处理 → 0，安全检查或写入失败 → 1。
    /// 逐条警告（原方案记录不可用、回退“平衡”等）如实写入日志，事件记录只留结构化结局。
    /// </summary>
    private int RunPowerPlanRestore(CallbackKind kind, IReadOnlyList<GameDefinition> games, OptimizationEventBatch batch)
    {
        var started = Stopwatch.GetTimestamp();
        var result = _useCases.RestorePowerPlanOnGameExit(games);
        var operationOutcome = result.ToOutcome();
        var duration = OptimizationExplanation.Measured(OptimizationAction.RestorePowerPlan, result.Reason, started);

        foreach (var warning in result.WarningList)
        {
            _logger.LogWarning("{Operation}警告：{Warning}", kind.LogOperation, warning);
        }

        if (result.Succeeded)
        {
            _logger.LogInformation("{Operation}完成[{OutcomeStatus}/{Outcome}]：{Message}",
                kind.LogOperation, operationOutcome.Status, result.Outcome, result.Message);
        }
        else
        {
            _logger.LogError("{Operation}失败[{OutcomeStatus}/{Outcome}]：{Message}",
                kind.LogOperation, operationOutcome.Status, result.Outcome, result.Message);
        }

        batch.Add(
            string.Empty,
            0,
            result.Outcome switch
            {
                GameExitPowerPlanOutcome.Failed => OperationStatus.Failed,
                GameExitPowerPlanOutcome.Restored or GameExitPowerPlanOutcome.RestoredBalanced
                    => OperationStatus.Succeeded,
                _ => OperationStatus.Skipped,
            }, duration);
        AppendEvents(batch.Complete());

        return result.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    /// <summary>
    /// 游戏启动激活回调的结算（FEAT-13）：Core 用例已完成"方案存在 + 当前不是游戏方案"的安全判定，
    /// 这里只做留痕与退出码折算 —— 激活成功 / 确认无需处理 → 0，查询失败或激活失败 → 1。
    /// 逐条警告（原方案记录失败等）如实写入日志，事件记录只留结构化结局。
    /// 激活失败不重试、不阻塞游戏：下一次启动事件重新收敛（FEAT-13 定案）。
    /// </summary>
    private int RunPowerPlanActivation(CallbackKind kind, OptimizationEventBatch batch)
    {
        var started = Stopwatch.GetTimestamp();
        var result = _useCases.ActivatePowerPlanOnGameLaunch();
        var operationOutcome = result.ToOutcome();
        var duration = OptimizationExplanation.Measured(OptimizationAction.ActivatePowerPlan, result.Reason, started);

        foreach (var warning in result.WarningList)
        {
            _logger.LogWarning("{Operation}警告：{Warning}", kind.LogOperation, warning);
        }

        if (result.Succeeded)
        {
            _logger.LogInformation("{Operation}完成[{OutcomeStatus}/{Outcome}]：{Message}",
                kind.LogOperation, operationOutcome.Status, result.Outcome, result.Message);
        }
        else
        {
            _logger.LogError("{Operation}失败[{OutcomeStatus}/{Outcome}]：{Message}",
                kind.LogOperation, operationOutcome.Status, result.Outcome, result.Message);
        }

        batch.Add(
            string.Empty,
            0,
            result.Outcome switch
            {
                GameLaunchPowerPlanOutcome.Failed => OperationStatus.Failed,
                GameLaunchPowerPlanOutcome.Activated => OperationStatus.Succeeded,
                _ => OperationStatus.Skipped,
            }, duration);
        AppendEvents(batch.Complete());

        return result.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    /// <summary>
    /// 两个回调命令共用的结果折算（WORKER-01 对称化）：反作弊分支过去按
    /// <see cref="RuntimeOptimizationResult.EnvironmentSupported"/> 区分成功 / 失败，相关性分支恒返回 0；
    /// 现两分支同一路径——环境结构性拒绝即本次回调未完成任何优化 → 执行失败并记录原因。
    /// 结果同时写入优化事件记录（FEAT-01）供界面呈现。
    /// </summary>
    private int RunOptimization(CallbackKind kind, RuntimeOptimizationResult result, OptimizationEventBatch batch, long started)
    {
        var operation = kind.LogOperation;
        var operationOutcome = result.ToOutcome();
        LogOptimizationItems(_logger, operation, result.Items);
        // FEAT-15：请求的混合架构感知策略回退现行规则时如实留痕（生效策略本身在逐条目消息里）。
        if (result.PolicyNote is { } policyNote)
        {
            _logger.LogWarning("{Operation}亲和性策略：{PolicyNote}", operation, policyNote);
        }

        // FEAT-31：调度提示（电源节流 / 内存优先级）的逐进程留痕 —— 建议性提示，不改回调结局、
        // 退出码与事件记录；失败逐条 Warning，能力不支持 / 已是默认按 Information 留痕。
        foreach (var hint in result.SchedulingHints)
        {
            var (outcome, detail) = hint.Outcome switch
            {
                ProcessSchedulingHintOutcomeKind.Applied => ("已应用", string.Empty),
                ProcessSchedulingHintOutcomeKind.SkippedAlreadyNormal => ("已是默认（零写入）", string.Empty),
                ProcessSchedulingHintOutcomeKind.SkippedUnsupported => ("不支持（跳过）", string.Empty),
                _ => ("失败", hint.Error ?? "未知原因"),
            };
            var hintName = hint.Hint == ProcessSchedulingHintKind.PowerThrottling ? "电源节流关断" : "内存优先级提升";
            _logger.Log(
                hint.Outcome == ProcessSchedulingHintOutcomeKind.Failed ? LogLevel.Warning : LogLevel.Information,
                "{Operation}调度提示[{Outcome}]：{Hint}（PID {ProcessId}）{Detail}",
                operation, outcome, hintName, hint.ProcessId, detail.Length == 0 ? string.Empty : $"：{detail}");
        }

        _logger.LogInformation(
            "{Operation}完成[{OutcomeStatus}]：环境支持={EnvironmentSupported}，成功 {Succeeded}，跳过 {Skipped}，失败 {Failed}",
            operation,
            operationOutcome.Status,
            result.EnvironmentSupported,
            result.AppliedCount,
            result.Items.Count(i => i.Status == OperationStatus.Skipped),
            result.Items.Count(i => i.Status.IsFailure()));

        RecordEvents(result, batch, started);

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
    private void RecordEvents(RuntimeOptimizationResult result, OptimizationEventBatch batch, long started)
    {
        if (!result.EnvironmentSupported)
        {
            batch.Add(string.Empty, 0, OperationStatus.Failed,
                OptimizationExplanation.Measured(OptimizationAction.Callback, OptimizationReason.Unsupported, started));
        }
        else
        {
            foreach (var item in result.Items)
            {
                if (item.Actions.Count == 0)
                {
                    // A custom/older producer supplied only an outcome. Do not guess its reason.
                    batch.Add(item.Target, item.ProcessId, item.Status, new() { SchedulingPolicyReason = result.SchedulingPolicyReason });
                }
                foreach (var action in item.Actions)
                {
                    batch.Add(item.Target, item.ProcessId, action.Status,
                        action.Explanation with { SchedulingPolicyReason = result.SchedulingPolicyReason });
                }
            }
            foreach (var hint in result.SchedulingHints)
            {
                batch.Add(result.Items.FirstOrDefault(item => item.ProcessId == hint.ProcessId)?.Target ?? string.Empty, hint.ProcessId,
                    hint.Outcome == ProcessSchedulingHintOutcomeKind.Applied ? OperationStatus.Succeeded
                        : hint.Outcome == ProcessSchedulingHintOutcomeKind.Failed ? OperationStatus.Failed : OperationStatus.Skipped,
                    new()
                    {
                        Action = hint.Hint == ProcessSchedulingHintKind.PowerThrottling ? OptimizationAction.PowerThrottling : OptimizationAction.MemoryPriority,
                        Reason = hint.Outcome switch
                        {
                            ProcessSchedulingHintOutcomeKind.Applied => OptimizationReason.Applied,
                            ProcessSchedulingHintOutcomeKind.SkippedAlreadyNormal => OptimizationReason.AlreadyTarget,
                            ProcessSchedulingHintOutcomeKind.SkippedUnsupported => OptimizationReason.Unsupported,
                            _ => OptimizationReason.AccessFailed,
                        },
                        DurationMs = hint.DurationMs,
                        PolicySource = OptimizationPolicySource.Global,
                    });
            }
        }
        AppendEvents(batch.Complete());
    }

    private void AppendEvents(IReadOnlyList<OptimizationEvent> entries)
    {
        try
        {
            var append = _events.Append(entries);
            if (!append.Succeeded)
            {
                _logger.LogWarning("优化事件记录写入失败（不影响本次回调结局）：{Error}", append.Error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "优化事件记录写入失败（不影响本次回调结局）");
        }
    }

    private void LogSettingsLoad(SettingsLoadResult load)
    {
        if (load.Outcome == SettingsLoadOutcome.Missing)
        {
            _logger.LogWarning("设置加载回退内置默认：{Reason}", load.FallbackReason);
            _logger.LogInformation("设置加载结果 code={ReasonCode}", load.EffectiveReasonCode);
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

}
