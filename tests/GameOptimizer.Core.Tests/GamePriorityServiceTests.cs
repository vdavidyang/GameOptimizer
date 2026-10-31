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

    // ---- SEC-05 运行时纵深防御：受保护进程与路径形态进程名绝不写 IFEO ----

    [Fact]
    public void SetSingle_ProtectedProcess_RejectedBeforeStoreCall()
    {
        var store = new FakeStore();
        var service = new GamePriorityService(store);

        var result = service.SetSingle(new GameDefinition
        {
            Name = "注入的登录进程",
            Process = "lsass.exe",
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
        });

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Contains("关键系统进程", result.Message);
        Assert.Empty(store.SetCalls);
    }

    [Fact]
    public void SetAll_MixedProtectedAndValidEntries_OnlyValidEntryWritten()
    {
        var store = new FakeStore();
        var service = new GamePriorityService(store);

        var result = service.SetAll([
            new GameDefinition { Name = "注入", Process = "csrss.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "安全", Process = "safe.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ]);

        Assert.Equal(1, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Contains("关键系统进程", result.Items.Single(i => i.Status == OperationStatus.Failed).Message);
        Assert.Equal(["safe.exe:3:3"], store.SetCalls);
    }

    [Theory]
    [InlineData(@"C:\Games\evil.exe")]
    [InlineData("evil:1.exe")]
    public void SetCustom_PathLikeProcess_RejectedBeforeStoreCall(string process)
    {
        var store = new FakeStore();
        var service = new GamePriorityService(store);

        var result = service.SetCustom(process, CpuPriority.High, IoPriority.High, "自定义");

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Contains("进程名不合法", result.Message);
        Assert.Empty(store.SetCalls);
    }

    [Fact]
    public void RemoveAll_ProtectedEntry_StillRemovesWithoutPolicyGate()
    {
        // 移除是恢复原状的收敛路径，不是新增写入面：手工写入过的受保护条目必须能被清理。
        var store = new FakeStore();
        var service = new GamePriorityService(store);

        var result = service.RemoveAll([
            new GameDefinition { Name = "注入", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ]);

        Assert.Equal(OperationStatus.Succeeded, result.Items.Single().Status);
        Assert.Equal(["lsass.exe"], store.RemoveCalls);
        Assert.Empty(store.SetCalls);
    }
}
