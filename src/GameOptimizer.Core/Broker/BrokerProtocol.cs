using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Broker;

/// <summary>
/// Versioned local broker contract (FEAT-41). The UI never sends a path, command
/// line or registry key: the first slice accepts one fixed IFEO operation only.
/// </summary>
public static class BrokerProtocol
{
    public const int CurrentVersion = 1;
    public const string PipeName = "GameOptimizer.Broker.v1";
    public const string ApplyIfeoPriorityCommand = "apply-ifeo-priority";
    public const int MaxFrameBytes = 64 * 1024;
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromSeconds(30);
}

public sealed record BrokerRequest(
    int ProtocolVersion,
    Guid RequestId,
    DateTimeOffset IssuedAt,
    string Command,
    string ProcessName,
    CpuPriority CpuPriority,
    IoPriority IoPriority);

public enum BrokerOutcomeCode
{
    Applied,
    InvalidRequest,
    ProtocolMismatch,
    ReplayRejected,
    Unavailable,
    Failed,
}

public sealed record BrokerResponse(
    int ProtocolVersion,
    Guid RequestId,
    BrokerOutcomeCode OutcomeCode,
    string? Detail = null)
{
    public bool Succeeded => OutcomeCode == BrokerOutcomeCode.Applied;
}

public static class BrokerRequestValidator
{
    public static string? Validate(BrokerRequest? request, DateTimeOffset now)
    {
        if (request is null) return "request is missing";
        if (request.ProtocolVersion != BrokerProtocol.CurrentVersion) return "protocol version is unsupported";
        if (request.RequestId == Guid.Empty) return "request id is required";
        if (request.IssuedAt < now - BrokerProtocol.RequestLifetime
            || request.IssuedAt > now + TimeSpan.FromSeconds(5)) return "request timestamp is outside the acceptance window";
        if (!string.Equals(request.Command, BrokerProtocol.ApplyIfeoPriorityCommand, StringComparison.Ordinal)) return "command is not allow-listed";
        if (string.IsNullOrWhiteSpace(request.ProcessName) || request.ProcessName.Length > 255) return "process name is invalid";
        if (request.ProcessName.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0) return "process name contains a forbidden character";
        if (!Enum.IsDefined(request.CpuPriority) || !Enum.IsDefined(request.IoPriority)) return "priority value is invalid";
        return null;
    }
}

public interface IPrivilegedBrokerClient
{
    BrokerResponse ApplyIfeoPriority(string processName, CpuPriority cpuPriority, IoPriority ioPriority, CancellationToken cancellationToken = default);
}
