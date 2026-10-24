using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>IFEO 优先级用例（P3-1）：以假存储验证编排与统计语义（NotOwned 不算失败等）。</summary>
public sealed class GamePriorityServiceTests
{
    private sealed class FakeStore : IProcessPriorityStore
    {
        public Func<string, OperationResult> OnSet { get; set; } = _ => OperationResult.Ok;
        public Func<string, PriorityRemovalResult> OnRemove { get; set; } = _ => PriorityRemovalResult.Removed;

        public List<string> SetCalls { get; } = [];
        public List<string> RemoveCalls { get; } = [];

        public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io)
        {
            SetCalls.Add($"{processName}:{(int)cpu}:{(int)io}");
            return OnSet(processName);
        }

        public PriorityRemovalResult RemovePriority(string processName)
        {
            RemoveCalls.Add(processName);
            return OnRemove(processName);
        }

        public GamePriorityStatus GetPriorityState(string processName)
        {
            var written = SetCalls.Any(c => c.StartsWith(processName + ":", StringComparison.Ordinal));
            return new GamePriorityStatus
            {
                Process = processName,
                CpuPresent = written,
                IoPresent = written,
                CpuValue = written ? (int)CpuPriority.High : null,
                IoValue = written ? (int)IoPriority.Normal : null,
                OwnedBackup = written,
            };
        }

        public IReadOnlyList<string> GetBackedUpProcessNames() => RemoveCalls.ToList();
    }

    private static readonly GameDefinition[] Games =
    [
        new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new() { Name = "游戏二", Process = "game2.exe", Cpu = CpuPriority.Idle, Io = IoPriority.VeryLow },
    ];

    [Fact]
    public void SetAll_AllSucceed_ReportsSuccessPerGame()
    {
        var store = new FakeStore();
        var service = new GamePriorityService(store);

        var result = service.SetAll(Games);

        Assert.Equal(2, result.SucceededCount);
        Assert.False(result.HasFailures);
        Assert.Equal(["game1.exe:3:3", "game2.exe:1:0"], store.SetCalls);
    }

    [Fact]
    public void SetAll_PartialFailure_ReportsBothOutcomes()
    {
        var store = new FakeStore { OnSet = p => p == "game2.exe" ? OperationResult.Fail("拒绝访问") : OperationResult.Ok };
        var service = new GamePriorityService(store);

        var result = service.SetAll(Games);

        Assert.Equal(1, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Contains("拒绝访问", result.Items.Single(i => i.Status == OperationStatus.Failed).Message);
    }

    [Fact]
    public void SetCustom_InvalidInput_RejectedBeforeStoreCall()
    {
        var store = new FakeStore();
        var service = new GamePriorityService(store);

        var result = service.SetCustom("", CpuPriority.High, IoPriority.High);

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Empty(store.SetCalls);
    }

    [Fact]
    public void SetCustom_ValidInput_WritesStore()
    {
        var store = new FakeStore();
        var service = new GamePriorityService(store);

        var result = service.SetCustom("custom.exe", CpuPriority.AboveNormal, IoPriority.Normal);

        Assert.Equal(OperationStatus.Succeeded, result.Status);
        Assert.Equal(["custom.exe:6:2"], store.SetCalls);
    }

    [Fact]
    public void RemoveAll_NotOwned_CountsAsSkippedNotFailed()
    {
        var store = new FakeStore { OnRemove = p => PriorityRemovalResult.NotOwned };
        var service = new GamePriorityService(store);

        var result = service.RemoveAll(Games);

        Assert.False(result.HasFailures);
        Assert.Equal(2, result.SkippedCount);
        Assert.All(result.Items, i => Assert.Contains("未设置过", i.Message));
    }

    [Fact]
    public void RemoveAll_MixedOutcomes_CountedCorrectly()
    {
        var store = new FakeStore
        {
            OnRemove = p => p switch
            {
                "game1.exe" => PriorityRemovalResult.Removed,
                "game2.exe" => PriorityRemovalResult.Fail("注册表访问失败"),
                _ => PriorityRemovalResult.NotOwned,
            },
        };
        var service = new GamePriorityService(store);

        var result = service.RemoveAll(Games);

        Assert.Equal(1, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.True(result.HasFailures);
    }
}
