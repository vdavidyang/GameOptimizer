using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Snapshot;

namespace GameOptimizer.Core.Broker;

/// <summary>
/// Versioned local broker contract (FEAT-41). The UI never sends a path, command
/// line or registry key: the first slice accepts one fixed IFEO operation only.
/// </summary>
public static class BrokerProtocol
{
    public const int CurrentVersion = 1;
    public const string PipeNamePrefix = "GameOptimizer.Broker.v1";
    public const string ApplyIfeoPriorityCommand = "apply-ifeo-priority";
    public const int MaxFrameBytes = 64 * 1024;
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(10);

    public static string CreatePipeName() => $"{PipeNamePrefix}.{Guid.NewGuid():N}";

    public static bool IsValidPipeName(string? pipeName) =>
        pipeName is not null
        && pipeName.StartsWith($"{PipeNamePrefix}.", StringComparison.Ordinal)
        && Guid.TryParseExact(pipeName[(PipeNamePrefix.Length + 1)..], "N", out _);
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
    ClientIdentityMismatch,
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

    public BaselineSnapshotEnsureResult? Baseline { get; init; }
}

public enum BrokerRequestReplayStatus
{
    Accepted,
    ReplayRejected,
    Unavailable,
}

public sealed record BrokerRequestReplayResult(BrokerRequestReplayStatus Status, string? Error = null);

public interface IBrokerRequestReplayStore
{
    BrokerRequestReplayResult TryConsume(Guid requestId, DateTimeOffset now);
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
    Task<BrokerResponse> ApplyIfeoPriorityAsync(
        string processName,
        CpuPriority cpuPriority,
        IoPriority ioPriority,
        CancellationToken cancellationToken = default);
}
