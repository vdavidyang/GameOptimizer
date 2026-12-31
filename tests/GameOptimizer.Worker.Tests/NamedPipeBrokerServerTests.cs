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
        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(ValidRequest(), Json));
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

    [Fact]
    public async Task RunAsync_RejectsMatchingSidClientWhenIntegrityCheckFails()
    {
        var pipeName = BrokerProtocol.CreatePipeName();
        var clientSid = WindowsIdentity.GetCurrent().User!.Value;
        var callCount = 0;
        var server = CreateServer(pipeName, clientSid, _ =>
        {
            callCount++;
            return new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.Applied);
        }, clientTrustEvaluator: _ => false);
        var serverTask = server.RunAsync();

        using var client = await ConnectAsync(pipeName);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(ValidRequest(), Json));
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        var response = await ReadResponseAsync(reader);

        Assert.Equal(BrokerOutcomeCode.ClientIdentityMismatch, response!.OutcomeCode);
        Assert.Equal(WorkerExitCodes.Failure, await serverTask);
        Assert.Equal(0, callCount);
    }

    [Fact]
    public async Task RunAsync_IdentityResolutionTimeout_ReturnsUnavailableWithinBoundedTime()
    {
        var pipeName = BrokerProtocol.CreatePipeName();
        var clientSid = WindowsIdentity.GetCurrent().User!.Value;
        var callCount = 0;
        var slowResolverStarted = new ManualResetEventSlim(false);
        var server = new NamedPipeBrokerServer(
            pipeName,
            clientSid,
            _ =>
            {
                callCount++;
                return new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.Applied);
            },
            NullLogger<NamedPipeBrokerServer>.Instance,
            connectionTimeout: TimeSpan.FromSeconds(5),
            identityTimeout: TimeSpan.FromMilliseconds(200),
            clientSidResolver: _ =>
            {
                slowResolverStarted.Set();
                Thread.Sleep(TimeSpan.FromSeconds(10));
                return clientSid;
            });
        var serverTask = server.RunAsync();

        using var client = await ConnectAsync(pipeName);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(ValidRequest()));
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        var readTask = ReadResponseAsync(reader);

        var completed = await Task.WhenAny(readTask, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(readTask, completed);
        var response = await readTask;
        Assert.Equal(BrokerOutcomeCode.Unavailable, response!.OutcomeCode);
        Assert.Equal(WorkerExitCodes.Failure, await serverTask.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(0, callCount);
    }

    [Fact]
    public async Task RunAsync_ProductionDefaultResolvers_RejectMediumIntegritySameUserClientEndToEnd()
    {
        // 非提升测试主机上：DACL 允许同用户客户端连接，但生产默认令牌校验必须识别出客户端
        // 并非 High IL / 已提升，拒绝写请求并给出结构化 ClientIdentityMismatch，用例零调用。
        var principal = new WindowsPrincipal(WindowsIdentity.GetCurrent());
        if (principal.IsInRole(WindowsBuiltInRole.Administrator))
        {
            // 提升主机上正向路径由 App（提升）→ Broker（提升）覆盖，此处只跑非提升身份边界。
            return;
        }

        var pipeName = BrokerProtocol.CreatePipeName();
        var clientSid = WindowsIdentity.GetCurrent().User!.Value;
        var callCount = 0;
        var server = new NamedPipeBrokerServer(
            pipeName,
            clientSid,
            request =>
            {
                callCount++;
                return new BrokerResponse(BrokerProtocol.CurrentVersion, request.RequestId, BrokerOutcomeCode.Applied);
            },
            NullLogger<NamedPipeBrokerServer>.Instance,
            connectionTimeout: TimeSpan.FromSeconds(5));
        var serverTask = server.RunAsync();

        using var client = await ConnectAsync(pipeName);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(ValidRequest()));
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        var response = await ReadResponseAsync(reader);

        Assert.NotNull(response);
        Assert.Equal(BrokerOutcomeCode.ClientIdentityMismatch, response!.OutcomeCode);
        Assert.Equal(WorkerExitCodes.Failure, await serverTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, callCount);
    }

    [Fact]
    public void BuildPipeSecurity_GrantsOnlyExpectedSidWithoutEveryoneOrUsers()
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        var security = NamedPipeBrokerServer.BuildPipeSecurity(sid);
        var sddl = security.GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access);

        Assert.Contains($"(A;;GA;;;{sid})", sddl, StringComparison.Ordinal);
        Assert.DoesNotContain(";;;WD", sddl, StringComparison.Ordinal);
        Assert.DoesNotContain(";;;BU", sddl, StringComparison.Ordinal);
    }

    private static NamedPipeBrokerServer CreateServer(
        string pipeName,
        string clientSid,
        Func<BrokerRequest, BrokerResponse> applyRequest,
        TimeSpan? connectionTimeout = null,
        TimeSpan? requestTimeout = null,
        string? actualClientSid = null,
        Func<NamedPipeServerStream, bool>? clientTrustEvaluator = null) =>
        new(
            pipeName,
            clientSid,
            applyRequest,
            NullLogger<NamedPipeBrokerServer>.Instance,
            connectionTimeout: connectionTimeout,
            requestTimeout: requestTimeout,
            clientSidResolver: _ => actualClientSid ?? clientSid,
            clientTrustEvaluator: clientTrustEvaluator);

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
