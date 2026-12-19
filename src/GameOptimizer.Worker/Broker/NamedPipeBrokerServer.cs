using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GameOptimizer.Core.Broker;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>One-shot elevated broker server. It accepts exactly one validated request and exits.</summary>
internal sealed class NamedPipeBrokerServer
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _pipeName;
    private readonly SecurityIdentifier _expectedClientSid;
    private readonly Func<BrokerRequest, BrokerResponse> _applyRequest;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _connectionTimeout;
    private readonly TimeSpan _requestTimeout;

    public NamedPipeBrokerServer(
        string pipeName,
        string expectedClientSid,
        Func<BrokerRequest, BrokerResponse> applyRequest,
        ILogger logger,
        TimeProvider? clock = null,
        TimeSpan? connectionTimeout = null,
        TimeSpan? requestTimeout = null)
    {
        _pipeName = pipeName;
        _expectedClientSid = new SecurityIdentifier(expectedClientSid);
        _applyRequest = applyRequest;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _connectionTimeout = connectionTimeout ?? BrokerProtocol.ConnectionTimeout;
        _requestTimeout = requestTimeout ?? BrokerProtocol.ResponseTimeout;
    }

    public async Task<int> RunAsync()
    {
        using var server = CreatePipe();
        using var connectTimeout = new CancellationTokenSource(_connectionTimeout);
        try
        {
            await server.WaitForConnectionAsync(connectTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Broker 管道连接超时：{PipeName}", _pipeName);
            return WorkerExitCodes.Failure;
        }

        string? clientSid = null;
        try
        {
            clientSid = GetClientSid(server);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Broker 无法读取客户端身份");
        }

        if (!string.Equals(clientSid, _expectedClientSid.Value, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Broker 拒绝客户端身份：预期 {ExpectedSid}，实际 {ClientSid}", _expectedClientSid.Value, clientSid ?? "unknown");
            await WriteResponseAsync(server,
                new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.ClientIdentityMismatch, "client identity does not match"),
                CancellationToken.None).ConfigureAwait(false);
            return WorkerExitCodes.Failure;
        }

        using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        string? line = null;
        BrokerResponse response;
        BrokerRequest? request = null;
        try
        {
            line = await ReadBoundedLineAsync(reader, BrokerProtocol.MaxFrameBytes, _requestTimeout).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
            {
                response = new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.InvalidRequest, "request frame is missing or too large");
            }
            else
            {
                try
                {
                    request = JsonSerializer.Deserialize<BrokerRequest>(line, Json);
                }
                catch (JsonException)
                {
                    // The invalid payload is reported below with a stable outcome code.
                }

                response = Handle(request);
            }
        }
        catch (OperationCanceledException)
        {
            response = new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.Empty, BrokerOutcomeCode.Unavailable, "broker request timed out");
        }

        _logger.LogInformation(
            "Broker 请求结束：{RequestId} {Command} {ProcessName} {CpuPriority} {IoPriority} {OutcomeCode}",
            request?.RequestId ?? response.RequestId,
            request?.Command ?? "unknown",
            request?.ProcessName ?? "unknown",
            request?.CpuPriority,
            request?.IoPriority,
            response.OutcomeCode);
        await WriteResponseAsync(server, response, CancellationToken.None).ConfigureAwait(false);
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
            return _applyRequest(request);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Broker 用例失败：{RequestId} {Command} {ProcessName}", request.RequestId, request.Command, request.ProcessName);
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Failed, "broker use case failed");
        }
    }

    private NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(_expectedClientSid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            0,
            security,
            HandleInheritability.None);
    }

    private static string? GetClientSid(NamedPipeServerStream server)
    {
        string? clientSid = null;
        server.RunAsClient(() => clientSid = WindowsIdentity.GetCurrent().User?.Value);
        return clientSid;
    }

    private static async Task<string?> ReadBoundedLineAsync(StreamReader reader, int maxBytes, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        var builder = new StringBuilder();
        var buffer = new char[1024];
        var totalBytes = 0;

        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), cancellation.Token).ConfigureAwait(false);
            if (read == 0)
            {
                return builder.Length == 0 ? null : builder.ToString();
            }

            var newline = Array.IndexOf(buffer, '\n', 0, read);
            var count = newline >= 0 ? newline : read;
            totalBytes += Encoding.UTF8.GetByteCount(buffer, 0, count);
            if (totalBytes > maxBytes)
            {
                return null;
            }

            builder.Append(buffer, 0, count);
            if (newline >= 0)
            {
                return builder.ToString().TrimEnd('\r');
            }
        }
    }

    private static async Task WriteResponseAsync(
        NamedPipeServerStream server,
        BrokerResponse response,
        CancellationToken cancellationToken)
    {
        using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(response, Json).AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
