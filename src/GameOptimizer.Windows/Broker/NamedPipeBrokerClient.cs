using System.Diagnostics;
using System.IO.Pipes;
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

    public NamedPipeBrokerClient(string workerPath, TimeSpan? connectTimeout = null)
    {
        _workerPath = Path.GetFullPath(workerPath);
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
    }

    public BrokerResponse ApplyIfeoPriority(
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

        try
        {
            using var client = new NamedPipeClientStream(".", BrokerProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            StartBrokerIfNeeded();
            client.ConnectAsync((int)_connectTimeout.TotalMilliseconds, cancellationToken).GetAwaiter().GetResult();
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var payload = JsonSerializer.Serialize(request, Json);
            if (Encoding.UTF8.GetByteCount(payload) > BrokerProtocol.MaxFrameBytes) {
                return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.InvalidRequest, "request is too large");
            }
            writer.WriteLine(payload);
            var responsePayload = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(responsePayload)) {
                return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, "broker returned no response");
            }
            return JsonSerializer.Deserialize<BrokerResponse>(responsePayload, Json)
                ?? new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, "broker response is invalid");
        }
        catch (OperationCanceledException)
        {
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, "broker request was cancelled");
        }
        catch (Exception ex)
        {
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, BrokerOutcomeCode.Unavailable, $"broker unavailable: {ex.Message}");
        }
    }

    private void StartBrokerIfNeeded()
    {
        if (string.IsNullOrWhiteSpace(_workerPath) || !File.Exists(_workerPath)) return;
        var start = new ProcessStartInfo
        {
            FileName = _workerPath,
            Arguments = "broker",
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Path.GetDirectoryName(_workerPath) ?? AppContext.BaseDirectory,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        try { Process.Start(start)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { /* UAC cancellation becomes structured pipe failure. */ }
    }
}
