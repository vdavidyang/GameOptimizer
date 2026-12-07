using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Worker;

/// <summary>One-shot elevated broker server. It accepts exactly one validated request and exits.</summary>
internal sealed class NamedPipeBrokerServer
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IProcessPriorityStore _priorities;
    private readonly TimeProvider _clock;

    public NamedPipeBrokerServer(IProcessPriorityStore priorities, TimeProvider? clock = null)
    {
        _priorities = priorities;
        _clock = clock ?? TimeProvider.System;
    }

    public int Run()
    {
        using var server = CreatePipe();
        server.WaitForConnection();
        using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var line = reader.ReadLine();
        BrokerResponse response;
        if (string.IsNullOrWhiteSpace(line) || Encoding.UTF8.GetByteCount(line) > BrokerProtocol.MaxFrameBytes)
        {
            response = new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.InvalidRequest, "request frame is missing or too large");
        }
        else
        {
            BrokerRequest? request = null;
            try { request = JsonSerializer.Deserialize<BrokerRequest>(line, Json); }
            catch (JsonException) { }
            response = Handle(request);
        }
        writer.WriteLine(JsonSerializer.Serialize(response, Json));
        return response.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    private BrokerResponse Handle(BrokerRequest? request)
    {
        if (request is null)
        {
            return new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.InvalidRequest, "request is invalid JSON");
        }
        var invalid = BrokerRequestValidator.Validate(request, _clock.GetUtcNow());
        if (invalid is not null)
        {
            var code = request.ProtocolVersion == BrokerProtocol.CurrentVersion
                ? BrokerOutcomeCode.InvalidRequest
                : BrokerOutcomeCode.ProtocolMismatch;
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, code, invalid);
        }
        try
        {
            var result = _priorities.SetPriority(request.ProcessName, request.CpuPriority, request.IoPriority);
            return result.Succeeded
                ? new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Applied)
                : new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Failed, result.Error);
        }
        catch (Exception ex)
        {
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Failed, ex.Message);
        }
    }

    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        var authenticated = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        security.AddAccessRule(new PipeAccessRule(authenticated, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            BrokerProtocol.PipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.None,
            0,
            0,
            security,
            HandleInheritability.None);
    }
}
