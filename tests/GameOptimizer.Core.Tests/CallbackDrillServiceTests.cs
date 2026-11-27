using Xunit;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 受控自检演练（FEAT-33）的步骤矩阵：全绿四步 / 创建失败（后续跳过、清理仍执行）/ 回读不完整 /
/// Worker 退出码非 0 / 清理失败的单列呈现；并锁定演练请求的三个定案事实 —— 临时对象用登记名、
/// WQL 经生产构造器生成且只匹配合成进程名、回调命令行与生产同型。
/// </summary>
public sealed class CallbackDrillServiceTests
{
    private static readonly WorkerCallbackCommand ProductionCallback =
        WorkerCallbackCommand.Create(@"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe",
            KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
    private static readonly WorkerInstallation Worker = new(@"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe");

    [Fact]
    public void Run_AllStepsSucceed_FourStepsWithDrillRequestFacts()
    {
        var manager = new FakeDrillManager();
        var runner = new FakeDrillRunner();
        var service = new CallbackDrillService(manager, runner);

        var result = service.Run(ProductionCallback, Worker);

        Assert.Equal(4, result.Steps.Count);
        Assert.All(result.Steps, step => Assert.True(step.Succeeded));
        Assert.True(result.DrillSucceeded);

        // 定案事实：登记的临时名 + 生产构造器生成的 WQL（只含合成进程名）+ 生产同型回调命令行。
        var request = Assert.Single(manager.CreateCalls);
        Assert.Equal(KnownIdentifiers.DeploymentDrillWmiFilterName, request.FilterName);
        Assert.Equal(KnownIdentifiers.DeploymentDrillWmiConsumerName, request.ConsumerName);
        Assert.Contains($"'{KnownIdentifiers.DeploymentDrillTargetProcessName}'", request.Query);
        Assert.StartsWith("SELECT * FROM __InstanceCreationEvent WITHIN", request.Query);
        Assert.Equal(ProductionCallback.CommandLine, request.ConsumerCommandLineTemplate);
        Assert.Equal(ProductionCallback.WorkingDirectory, request.WorkingDirectory);

        // 清理按精确名执行；试运行拿到的是 Worker 安装路径 + 只读 selfcheck 命令。
        Assert.Equal([(request.FilterName, request.ConsumerName)], manager.RemoveCalls);
        Assert.Equal([$"{Worker.ExePath} {KnownIdentifiers.WorkerCommandSelfCheck}"], runner.Calls);
    }

    [Fact]
    public void Run_CreateFails_VerifyAndWorkerSkipped_CleanupStillExecutes()
    {
        var manager = new FakeDrillManager { CreateError = "预创建校验失败（注入）" };
        var runner = new FakeDrillRunner();
        var service = new CallbackDrillService(manager, runner);

        var result = service.Run(ProductionCallback, Worker);

        Assert.False(result.DrillSucceeded);
        Assert.Equal(
            [CallbackDrillStepKind.CreateSubscription, CallbackDrillStepKind.Cleanup],
            result.Steps.Select(step => step.Kind).ToList());
        Assert.False(result.Steps[0].Succeeded);
        Assert.Contains("预创建校验失败", result.Steps[0].Error);
        Assert.True(result.CleanupStep.Succeeded); // 清理保证执行（此时"清理"= 确认本来就没有残留）。
        Assert.Empty(runner.Calls); // Worker 试运行不发生。
    }

    [Fact]
    public void Run_VerifyIncomplete_WorkerSkipped_CleanupStillExecutes()
    {
        var manager = new FakeDrillManager { IncompleteInspect = true };
        var runner = new FakeDrillRunner();
        var service = new CallbackDrillService(manager, runner);

        var result = service.Run(ProductionCallback, Worker);

        Assert.False(result.DrillSucceeded);
        Assert.Equal(
            [CallbackDrillStepKind.CreateSubscription, CallbackDrillStepKind.VerifySubscription, CallbackDrillStepKind.Cleanup],
            result.Steps.Select(step => step.Kind).ToList());
        Assert.False(result.Steps[1].Succeeded);
        Assert.Contains("回读不完整", result.Steps[1].Error);
        Assert.True(result.CleanupStep.Succeeded);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void Run_WorkerExitsNonZero_DrillFailsButCleanupSucceeds()
    {
        var manager = new FakeDrillManager();
        var service = new CallbackDrillService(manager, new FakeDrillRunner { ExitCode = 1 });

        var result = service.Run(ProductionCallback, Worker);

        Assert.False(result.DrillSucceeded);
        var runStep = result.Steps.Single(step => step.Kind == CallbackDrillStepKind.RunWorker);
        Assert.False(runStep.Succeeded);
        Assert.Contains("退出码 1", runStep.Error);
        Assert.True(result.CleanupStep.Succeeded);
        Assert.True(result.Steps.Single(step => step.Kind == CallbackDrillStepKind.CreateSubscription).Succeeded);
    }

    [Fact]
    public void Run_CleanupFails_CarriedSeparatelyFromDrillVerdict()
    {
        var manager = new FakeDrillManager { RemoveError = "移除后仍残留对象：filter=True" };
        var service = new CallbackDrillService(manager, new FakeDrillRunner());

        var result = service.Run(ProductionCallback, Worker);

        // 链路验收（创建 / 验证 / 试运行）成立，清理失败单独呈现 —— 不谎报零残留。
        Assert.True(result.DrillSucceeded);
        Assert.False(result.CleanupStep.Succeeded);
        Assert.Contains("残留", result.CleanupStep.Error);
    }

    /// <summary>演练管理器假件：记录创建 / 清理调用，可注入失败与"回读不完整"。</summary>
    private sealed class FakeDrillManager : IWmiSubscriptionManager
    {
        public string? CreateError { get; set; }

        /// <summary>true 时回读只给 filter（结构不完整）；false 时按三要素齐全返回。</summary>
        public bool IncompleteInspect { get; set; }

        public string? RemoveError { get; set; }

        public List<WmiSubscriptionRequest> CreateCalls { get; } = [];
        public List<(string FilterName, string ConsumerName)> RemoveCalls { get; } = [];

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreateCalls.Add(request);
            return CreateError is null ? WmiOperationResult.Ok : WmiOperationResult.Fail(CreateError);
        }

        public WmiSubscriptionState Inspect(string filterName, string consumerName) => new()
        {
            FilterName = filterName,
            ConsumerName = consumerName,
            FilterExists = !IncompleteInspect,
            ConsumerExists = !IncompleteInspect,
            BindingExists = !IncompleteInspect,
        };

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemoveCalls.Add((filterName, consumerName));
            return RemoveError is null ? WmiOperationResult.Ok : WmiOperationResult.Fail(RemoveError);
        }
    }

    /// <summary>试运行假件：可编程退出码 / 失败原因，记录调用路径，不启动任何真实进程。</summary>
    private sealed class FakeDrillRunner : IWorkerProcessRunner
    {
        public int? ExitCode { get; set; }

        public string? FailWith { get; set; }

        public List<string> Calls { get; } = [];

        public WorkerProcessRunResult Run(string exePath, string arguments)
        {
            Calls.Add($"{exePath} {arguments}");
            return FailWith is not null ? WorkerProcessRunResult.Fail(FailWith) : WorkerProcessRunResult.Ok(ExitCode ?? 0);
        }
    }
}
