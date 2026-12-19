using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.Worker.Tests;

public sealed class NamedPipeBrokerServerTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task RunAsync_AppliesOneFreshRequestThenClosesThePipe()
    {
        var pipeName = BrokerProtocol.CreatePipeName();
        var clientSid = WindowsIdentity.GetCurrent().User!.Value;
        var request = ValidRequest();
        var callCount = 0;
        var server = CreateServer(pipeName, clientSid, _ =>
        {
            callCount++;
            return new BrokerResponse(BrokerProtocol.CurrentVersion, request.RequestId, BrokerOutcomeCode.Applied);
        });
        var serverTask = server.RunAsync();

        using (var client = await ConnectAsync(pipeName))
        {
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            await writer.WriteLineAsync(JsonSerializer.Serialize(request, Json).AsMemory());

            var response = await ReadResponseAsync(reader);
            Assert.Equal(BrokerOutcomeCode.Applied, response!.OutcomeCode);
            Assert.Equal(request.RequestId, response.RequestId);
        }

        Assert.Equal(WorkerExitCodes.Success, await serverTask);
        Assert.Equal(1, callCount);

        using var replay = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Assert.ThrowsAnyAsync<Exception>(() => replay.ConnectAsync(100));
        Assert.Equal(1, callCount);
    }

    [Fact]
    public async Task RunAsync_RejectsAClientWhoseTokenDoesNotMatchThePipeSid()
    {
        var pipeName = BrokerProtocol.CreatePipeName();
        var usersGroupSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Value;
        var callCount = 0;
        var server = CreateServer(pipeName, usersGroupSid, _ =>
        {
            callCount++;
            return new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.Applied);
        }, actualClientSid: WindowsIdentity.GetCurrent().User!.Value);
        var serverTask = server.RunAsync();

        using var client = await ConnectAsync(pipeName);
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        var response = await ReadResponseAsync(reader);

        Assert.Equal(BrokerOutcomeCode.ClientIdentityMismatch, response!.OutcomeCode);
        Assert.Equal(WorkerExitCodes.Failure, await serverTask);
        Assert.Equal(0, callCount);
    }

    [Fact]
    public async Task RunAsync_RequestTimeoutReturnsUnavailableWithoutApplying()
    {
        var pipeName = BrokerProtocol.CreatePipeName();
        var clientSid = WindowsIdentity.GetCurrent().User!.Value;
        var callCount = 0;
        var server = CreateServer(
            pipeName,
            clientSid,
            _ =>
            {
                callCount++;
                return new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.Applied);
            },
            requestTimeout: TimeSpan.FromMilliseconds(100));
        var serverTask = server.RunAsync();

        using var client = await ConnectAsync(pipeName);
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        var response = await ReadResponseAsync(reader);

        Assert.Equal(BrokerOutcomeCode.Unavailable, response!.OutcomeCode);
        Assert.Equal(WorkerExitCodes.Failure, await serverTask);
        Assert.Equal(0, callCount);
    }

    [Fact]
    public async Task RunAsync_ConnectionTimeoutReturnsFailureWithoutApplying()
    {
        var callCount = 0;
        var server = CreateServer(
            BrokerProtocol.CreatePipeName(),
            WindowsIdentity.GetCurrent().User!.Value,
            _ =>
            {
                callCount++;
                return new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.Applied);
            },
            connectionTimeout: TimeSpan.FromMilliseconds(100));

        Assert.Equal(WorkerExitCodes.Failure, await server.RunAsync());
        Assert.Equal(0, callCount);
    }

    private static NamedPipeBrokerServer CreateServer(
        string pipeName,
        string clientSid,
        Func<BrokerRequest, BrokerResponse> applyRequest,
        TimeSpan? connectionTimeout = null,
        TimeSpan? requestTimeout = null,
        string? actualClientSid = null) =>
        new(
            pipeName,
            clientSid,
            applyRequest,
            NullLogger<NamedPipeBrokerServer>.Instance,
            connectionTimeout: connectionTimeout,
            requestTimeout: requestTimeout,
            clientSidResolver: _ => actualClientSid ?? clientSid);

    private static async Task<NamedPipeClientStream> ConnectAsync(string pipeName)
    {
        var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        return client;
    }

    private static async Task<BrokerResponse> ReadResponseAsync(StreamReader reader)
    {
        var payload = await reader.ReadLineAsync();
        Assert.False(string.IsNullOrWhiteSpace(payload));
        return JsonSerializer.Deserialize<BrokerResponse>(payload!, Json)
            ?? throw new InvalidDataException("broker response is invalid JSON");
    }

    private static BrokerRequest ValidRequest() => new(
        BrokerProtocol.CurrentVersion,
        Guid.NewGuid(),
        DateTimeOffset.UtcNow,
        BrokerProtocol.ApplyIfeoPriorityCommand,
        "game.exe",
        CpuPriority.High,
        IoPriority.High);
}
