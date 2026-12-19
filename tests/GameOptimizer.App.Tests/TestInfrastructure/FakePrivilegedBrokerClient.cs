using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.App.Tests.TestInfrastructure;

internal sealed class FakePrivilegedBrokerClient(GamePriorityService priorities) : IPrivilegedBrokerClient
{
    public List<(string ProcessName, CpuPriority CpuPriority, IoPriority IoPriority)> Requests { get; } = [];

    public BrokerResponse? ResponseOverride { get; set; }

    public Task<BrokerResponse> ApplyIfeoPriorityAsync(
        string processName,
        CpuPriority cpuPriority,
        IoPriority ioPriority,
        CancellationToken cancellationToken = default)
    {
        Requests.Add((processName, cpuPriority, ioPriority));
        if (ResponseOverride is not null)
        {
            return Task.FromResult(ResponseOverride);
        }

        var result = priorities.SetCustom(processName, cpuPriority, ioPriority);
        return Task.FromResult(new BrokerResponse(
            BrokerProtocol.CurrentVersion,
            Guid.NewGuid(),
            result.Status == GameOptimizer.Core.Operations.OperationStatus.Succeeded
                ? BrokerOutcomeCode.Applied
                : BrokerOutcomeCode.Failed,
            result.Message)
        {
            Baseline = result.Baseline,
        });
    }
}
