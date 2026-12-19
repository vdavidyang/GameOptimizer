using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Domain;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class BrokerProtocolTests
{
    private static BrokerRequest Valid() => new(
        BrokerProtocol.CurrentVersion,
        Guid.NewGuid(),
        DateTimeOffset.UtcNow,
        BrokerProtocol.ApplyIfeoPriorityCommand,
        "game.exe",
        CpuPriority.High,
        IoPriority.High);

    [Fact]
    public void ValidRequest_IsAccepted()
    {
        Assert.Null(BrokerRequestValidator.Validate(Valid(), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void PipeNames_AreFreshAndMustMatchTheBrokerPrefix()
    {
        var first = BrokerProtocol.CreatePipeName();
        var second = BrokerProtocol.CreatePipeName();

        Assert.NotEqual(first, second);
        Assert.True(BrokerProtocol.IsValidPipeName(first));
        Assert.False(BrokerProtocol.IsValidPipeName(BrokerProtocol.PipeNamePrefix));
        Assert.False(BrokerProtocol.IsValidPipeName("GameOptimizer.Broker.v1.other"));
    }

    [Theory]
    [InlineData("C:\\game.exe")]
    [InlineData("game/name.exe")]
    [InlineData("game:exe")]
    public void PathLikeProcessNames_AreRejected(string processName)
    {
        var request = Valid() with { ProcessName = processName };
        Assert.Contains("forbidden", BrokerRequestValidator.Validate(request, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void StaleRequest_IsRejected()
    {
        var request = Valid() with { IssuedAt = DateTimeOffset.UtcNow - BrokerProtocol.RequestLifetime - TimeSpan.FromSeconds(1) };
        Assert.Contains("timestamp", BrokerRequestValidator.Validate(request, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void UnknownCommandAndProtocol_AreRejected()
    {
        var request = Valid() with { Command = "set-arbitrary-registry", ProtocolVersion = 99 };
        var error = BrokerRequestValidator.Validate(request, DateTimeOffset.UtcNow);
        Assert.Contains("protocol", error);
    }

    [Fact]
    public void ResponseSuccess_IsOnlyApplied()
    {
        Assert.True(new BrokerResponse(1, Guid.NewGuid(), BrokerOutcomeCode.Applied).Succeeded);
        Assert.False(new BrokerResponse(1, Guid.NewGuid(), BrokerOutcomeCode.Unavailable).Succeeded);
    }
}
