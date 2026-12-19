using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Domain;

namespace GameOptimizer.Windows.Broker;

/// <summary>
/// Client for the one-shot elevated Worker broker. A missing broker is a
/// structured failure; this class never falls back to writing the registry in
/// the UI process.
/// </summary>
public sealed class NamedPipeBrokerClient : IPrivilegedBrokerClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _workerPath;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _responseTimeout;

    public NamedPipeBrokerClient(
        string workerPath,
        TimeSpan? connectTimeout = null,
        TimeSpan? responseTimeout = null)
    {
        _workerPath = Path.GetFullPath(workerPath);
        _connectTimeout = connectTimeout ?? BrokerProtocol.ConnectionTimeout;
        _responseTimeout = responseTimeout ?? BrokerProtocol.ResponseTimeout;
    }

    public async Task<BrokerResponse> ApplyIfeoPriorityAsync(
        string processName,
        CpuPriority cpuPriority,
        IoPriority ioPriority,
        CancellationToken cancellationToken = default)
    {
        var request = new BrokerRequest(
            BrokerProtocol.CurrentVersion,
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            BrokerProtocol.ApplyIfeoPriorityCommand,
            processName,
            cpuPriority,
            ioPriority);
        var invalid = BrokerRequestValidator.Validate(request, DateTimeOffset.UtcNow);
        if (invalid is not null)
        {
            return new BrokerResponse(BrokerProtocol.CurrentVersion, request.RequestId, BrokerOutcomeCode.InvalidRequest, invalid);
        }

        var clientSid = WindowsIdentity.GetCurrent().User?.Value;
        var pipeName = BrokerProtocol.CreatePipeName();
        if (string.IsNullOrWhiteSpace(clientSid))
        {
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, "client identity is unavailable");
        }

        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            if (!StartBrokerIfNeeded(pipeName, clientSid))
            {
                return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, "elevated broker could not be started");
            }

            await client.ConnectAsync((int)_connectTimeout.TotalMilliseconds, cancellationToken).ConfigureAwait(false);
            using var responseTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            responseTimeout.CancelAfter(_responseTimeout);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var payload = JsonSerializer.Serialize(request, Json);
            if (Encoding.UTF8.GetByteCount(payload) > BrokerProtocol.MaxFrameBytes)
            {
                return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.InvalidRequest, "request is too large");
            }
            await writer.WriteLineAsync(payload.AsMemory(), responseTimeout.Token).ConfigureAwait(false);
            await writer.FlushAsync(responseTimeout.Token).ConfigureAwait(false);
            var responsePayload = await reader.ReadLineAsync(responseTimeout.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(responsePayload)) {
                return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, "broker returned no response");
            }
            var response = JsonSerializer.Deserialize<BrokerResponse>(responsePayload, Json);
            if (response is null
                || response.ProtocolVersion != request.ProtocolVersion
                || response.RequestId != request.RequestId
                || !Enum.IsDefined(response.OutcomeCode))
            {
                return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, "broker response does not match the request");
            }

            return response;
        }
        catch (OperationCanceledException)
        {
            var detail = cancellationToken.IsCancellationRequested ? "broker request was cancelled" : "broker request timed out";
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, detail);
        }
        catch (Exception ex)
        {
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, $"broker unavailable: {ex.Message}");
        }
    }

    private bool StartBrokerIfNeeded(string pipeName, string clientSid)
    {
        if (string.IsNullOrWhiteSpace(_workerPath) || !File.Exists(_workerPath)) return false;
        var start = new ProcessStartInfo
        {
            FileName = _workerPath,
            Arguments = $"broker {pipeName} {clientSid}",
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Path.GetDirectoryName(_workerPath) ?? AppContext.BaseDirectory,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        try
        {
            using var process = Process.Start(start);
            return process is not null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // UAC cancellation becomes a structured unavailable result. The UI never writes directly.
            return false;
        }
    }
}
