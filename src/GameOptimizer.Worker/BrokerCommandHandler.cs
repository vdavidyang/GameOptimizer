using System.Security.Principal;
using GameOptimizer.Core.Broker;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

internal sealed class BrokerCommandHandler
{
    private readonly ILogger _logger;
    private readonly IWorkerUseCases _useCases;
    private readonly Func<string, int> _usageError;

    public BrokerCommandHandler(WorkerCommandContext context)
    {
        _logger = context.Logger;
        _useCases = context.UseCases;
        _usageError = context.UsageError;
    }

    public int Run(IReadOnlyList<string> args)
    {
        if (args.Count != 3
            || !BrokerProtocol.IsValidPipeName(args[1])
            || !IsValidSid(args[2]))
        {
            return _usageError("broker 需要一次性管道名和客户端 SID");
        }

        if (!IsElevated())
        {
            _logger.LogError("Broker 必须在提升权限下运行；请求未执行");
            return WorkerExitCodes.Failure;
        }

        _logger.LogInformation("Broker 一次性请求服务开始");
        var result = new NamedPipeBrokerServer(
            args[1],
            args[2],
            _useCases.ApplyBrokerIfeoPriority,
            _logger).RunAsync().GetAwaiter().GetResult();
        _logger.LogInformation("Broker 一次性请求服务结束：退出码 {ExitCode}", result);
        return result;
    }

    private static bool IsValidSid(string value)
    {
        try
        {
            _ = new SecurityIdentifier(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
}
