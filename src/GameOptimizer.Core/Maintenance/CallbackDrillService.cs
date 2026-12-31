using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Maintenance;

/// <summary>演练步骤标识（呈现层按 Kind 折算标题；顺序即执行顺序）。</summary>
public enum CallbackDrillStepKind
{
    /// <summary>在临时命名下创建三要素订阅（经既有 WMI-01 事务与全局互斥）。</summary>
    CreateSubscription,

    /// <summary>回读临时订阅并确认三要素完整。</summary>
    VerifySubscription,

    /// <summary>以只读 selfcheck 命令启动一次真实 Worker 进程并要求退出码 0。</summary>
    RunWorker,

    /// <summary>按精确名删除临时订阅并核实零残留（失败路径下也尽力执行）。</summary>
    Cleanup,
}

/// <summary>单个演练步骤的结局：成功 / 失败（Error 为原因；失败不阻断后续清理）。</summary>
public sealed record CallbackDrillStep(CallbackDrillStepKind Kind, bool Succeeded, string? Error = null);

/// <summary>一次受控自检演练的完整结局：只包含**已执行**的步骤（未执行的步骤不在列表里，呈现层据失败位置说明）。</summary>
public sealed record CallbackDrillResult(IReadOnlyList<CallbackDrillStep> Steps)
{
    /// <summary>没有任何非清理步骤失败（清理步骤的失败单独呈现 —— 它不影响"链路验收"本身，但必须如实显示）。</summary>
    public bool DrillSucceeded => Steps.Where(step => step.Kind != CallbackDrillStepKind.Cleanup).All(step => step.Succeeded);

    /// <summary>清理步骤的结局（保证存在：无论成功失败，演练结束都会执行清理）。</summary>
    public CallbackDrillStep CleanupStep => Steps.First(step => step.Kind == CallbackDrillStepKind.Cleanup);
}

/// <summary>启动一次外部进程并等待退出的端口（演练的 Worker 执行步骤用；Windows 适配器实现）。</summary>
public interface IWorkerProcessRunner
{
    /// <summary>启动 <paramref name="exePath"/>（携带 <paramref name="arguments"/>，不重定向输入），等待退出并返回退出码；超时按整棵进程树终止并折算为结构化失败。</summary>
    WorkerProcessRunResult Run(string exePath, string arguments);

    /// <summary>
    /// 带取消令牌的运行重载：取消时按整棵进程树终止并返回结构化失败（不抛取消异常）。
    /// 默认接口实现转发到无令牌版本，既有 fake / 实现无需改动即可继续编译。
    /// </summary>
    WorkerProcessRunResult Run(string exePath, string arguments, CancellationToken cancellationToken) =>
        Run(exePath, arguments);
}

/// <summary>一次进程启动的结局：退出码，或超时 / 启动失败的结构化原因。</summary>
public sealed record WorkerProcessRunResult(
    bool Succeeded,
    int? ExitCode = null,
    string? Error = null,
    ProcessTerminationOutcome? TerminationOutcome = null,
    int? ProcessId = null)
{
    /// <summary>已捕获的 stdout 尾部（有界保留；超时 / 取消杀树后同样回填）。</summary>
    public string? StandardOutput { get; init; }

    /// <summary>已捕获的 stderr 尾部（有界保留；超时 / 取消杀树后同样回填）。</summary>
    public string? StandardError { get; init; }

    public static WorkerProcessRunResult Ok(int exitCode) => new(true, exitCode);
    public static WorkerProcessRunResult Fail(
        string error,
        ProcessTerminationOutcome? terminationOutcome = null,
        int? processId = null) => new(
            false,
            Error: error,
            TerminationOutcome: terminationOutcome,
            ProcessId: processId);
}

/// <summary>
/// 受控自检演练（FEAT-33，定案如下）：验证"这台机器的 WMI 接受生产同型的三要素订阅 +
/// Worker 可执行并退出 0 + 临时对象零残留"。演练**不等待真实事件、不优化任何真实进程**——
/// 临时订阅的 WQL 匹配一个没有任何真实进程会用的合成进程名（永不触发），其回调命令行却与生产
/// 订阅逐字节同型（真实 Worker 路径 + 真实命令），因此"接受"结论对生产订阅同样成立。事件真实
/// 触发到回调执行的完整链路属隔离 VM 取证面，不在此模拟。
/// <para>清理纪律：无论前面步骤成败，结束都执行一次精确名清理并核实零残留（复用 <see
/// cref="IWmiSubscriptionManager.Remove"/> 的"残留即失败"语义）；清理失败在结果中单独呈现，
/// 重跑演练即可收敛（创建是幂等事务、删除按精确名）。全部写入走既有管理器单例 —— 进程内门闩
/// + 跨进程互斥量（LIFECYCLE-01）一个都不绕过；Worker 进程启动是只读命令，不参与该锁。</para>
/// </summary>
public sealed class CallbackDrillService
{
    private readonly IWmiSubscriptionManager _manager;
    private readonly IWorkerProcessRunner _workerRunner;

    public CallbackDrillService(IWmiSubscriptionManager manager, IWorkerProcessRunner workerRunner)
    {
        _manager = manager;
        _workerRunner = workerRunner;
    }

    /// <summary>
    /// 执行演练。<paramref name="productionCallback"/> 是当前配置生成的生产回调命令行（演练消费者
    /// 与它同型）；<paramref name="worker"/> 提供演练要真实启动的 Worker 可执行文件路径。
    /// </summary>
    public CallbackDrillResult Run(WorkerCallbackCommand productionCallback, WorkerInstallation worker)
    {
        var request = new WmiSubscriptionRequest
        {
            FilterName = KnownIdentifiers.DeploymentDrillWmiFilterName,
            ConsumerName = KnownIdentifiers.DeploymentDrillWmiConsumerName,
            // 演练 WQL 经生产同一构造器生成（零漂移），目标进程名是永不触发的合成名。
            Query = WmiQueryBuilder.BuildProcessCreationQuery([KnownIdentifiers.DeploymentDrillTargetProcessName]),
            ConsumerCommandLineTemplate = productionCallback.CommandLine,
            WorkingDirectory = productionCallback.WorkingDirectory,
        };

        var steps = new List<CallbackDrillStep>();
        var create = _manager.Create(request);
        steps.Add(new CallbackDrillStep(
            CallbackDrillStepKind.CreateSubscription, create.Succeeded, create.Error));

        if (create.Succeeded)
        {
            var state = _manager.Inspect(request.FilterName, request.ConsumerName);
            steps.Add(new CallbackDrillStep(
                CallbackDrillStepKind.VerifySubscription,
                state.QuerySucceeded && state.Completeness == WmiSubscriptionCompleteness.Complete,
                state.QuerySucceeded && state.Completeness != WmiSubscriptionCompleteness.Complete
                    ? $"回读不完整：{state.DescribeParts()}"
                    : state.Error));
        }

        if (steps.All(step => step.Succeeded))
        {
            // 只读命令 selfcheck（FEAT-29 的体检链路）：既验证"这台机器能执行 Worker"，
            // 又不写任何系统状态 —— 退出码 0 才算通过（Worker 的退出码契约见 CommandRouter）。
            var run = _workerRunner.Run(worker.ExePath, KnownIdentifiers.WorkerCommandSelfCheck);
            steps.Add(new CallbackDrillStep(
                CallbackDrillStepKind.RunWorker,
                run.Succeeded && run.ExitCode == 0,
                run.Error ?? (run.ExitCode is { } code ? $"Worker 退出码 {code}（要求 0）" : null)));
        }

        // 清理保证执行：创建 / 验证 / 启动任何一步失败后仍要清掉已创建的对象（或确认本来就没有）。
        var cleanup = _manager.Remove(request.FilterName, request.ConsumerName);
        steps.Add(new CallbackDrillStep(
            CallbackDrillStepKind.Cleanup, cleanup.Succeeded, cleanup.Error));

        return new CallbackDrillResult(steps);
    }
}
