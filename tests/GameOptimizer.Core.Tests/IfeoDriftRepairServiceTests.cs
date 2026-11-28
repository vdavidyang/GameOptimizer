using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// IFEO 漂移自愈用例矩阵（FEAT-32）：开关关闭零调用（连配置都不读）、CFG-01 拒绝零查询、
/// Missing / Drift 经既有写入路径重写并复核、Foreign 零写入只报告、Owned 不动、查询失败与
/// 写失败逐项隔离、每次重写追加一条结构化事件（追加失败不打断修复）。
/// 假件记录调用并可注入失败；归类语义复用 IFEO-01 的 <see cref="GamePriorityStatus.Classify"/> 真实实现。
/// </summary>
public sealed class IfeoDriftRepairServiceTests
{
    [Fact]
    public void Repair_RecordsDecisionReasonsAndOneInvocationId_WithoutExtraWrites()
    {
        var priority = new FakePriorityStore();
        priority.SetFailOn.Add("failed.exe");
        priority.States["foreign.exe"] = new() { Process = "foreign.exe", CpuPresent = true, CpuValue = 1 };
        priority.States["unreadable.exe"] = new() { Process = "unreadable.exe", QuerySucceeded = false, Error = @"C:\private\secret" };
        var events = new FakeEventLog();
        var service = new IfeoDriftRepairService(new FakePreferences(true),
            new FakeStore(Load(Game("new.exe"), Game("failed.exe"), Game("foreign.exe"), Game("unreadable.exe"), Game("lsass.exe"))), priority, events);

        var result = service.Repair();

        Assert.Equal(2, priority.SetCalls.Count);
        Assert.Equal([OptimizationReason.Applied, OptimizationReason.WriteFailed, OptimizationReason.ForeignOwned,
            OptimizationReason.ReadFailed, OptimizationReason.TargetRejected], events.Appended.Select(row => row.Explanation?.Reason));
        Assert.Single(events.Appended.Select(row => row.CorrelationId).Distinct());
        Assert.All(events.Appended, row =>
        {
            Assert.Equal(OptimizationEventSource.App, row.Source);
            Assert.NotNull(row.Explanation?.DurationMs);
            Assert.DoesNotContain("secret", System.Text.Json.JsonSerializer.Serialize(row));
        });
        Assert.Equal(1, result.RewrittenCount);
        Assert.Equal(1, result.FailedCount);
    }

    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt)]
    [InlineData(SettingsLoadOutcome.Transient)]
    public void Repair_ConfigRefusalIsExplained_ButDisabledRunCreatesNoEvents(SettingsLoadOutcome outcome)
    {
        var store = new FakeStore(new() { Settings = new(), Outcome = outcome });
        var priority = new FakePriorityStore();
        var events = new FakeEventLog();
        new IfeoDriftRepairService(new FakePreferences(false), store, priority, events).Repair();
        Assert.Empty(events.Appended);
        Assert.Equal(0, store.LoadCalls);
        new IfeoDriftRepairService(new FakePreferences(true), store, priority, events).Repair();
        Assert.Equal(OptimizationReason.ConfigUnavailable, Assert.Single(events.Appended).Explanation?.Reason);
        Assert.Empty(priority.GetCalls);
        Assert.Empty(priority.SetCalls);
    }

    [Fact]
    public void LastRun_NewIdsSeparateNearbyInvocationsAndConfigFailureIsNotAWriteFailure()
    {
        var first = new OptimizationEventBatch(KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair, OptimizationEventSource.App);
        first.Add("a.exe", 0, OperationStatus.Succeeded, new() { Action = OptimizationAction.IfeoRepair, Reason = OptimizationReason.Applied });
        var second = new OptimizationEventBatch(KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair, OptimizationEventSource.App);
        second.Add("", 0, OperationStatus.Failed, new() { Action = OptimizationAction.LoadConfiguration, Reason = OptimizationReason.ConfigUnavailable });
        var run = IfeoDriftRepairEventQueries.LastRun([.. first.Complete(), .. second.Complete()]);
        Assert.Equal(0, run!.Rewritten);
        Assert.Equal(0, run.Failed);
    }

    [Theory]
    [InlineData("svchost.exe")]
    [InlineData("LSASS.EXE")]
    [InlineData(@"C:\games\game.exe")]
    [InlineData("")]
    public void Repair_RejectedTarget_MatchesNormalEntryAndNeverQueriesOrWrites(string process)
    {
        var priority = new FakePriorityStore();
        var game = Game(process);
        var normal = new GamePriorityService(priority);
        Assert.Equal(OperationStatus.Failed, normal.SetSingle(game).Status);
        Assert.Equal(OperationStatus.Failed, Assert.Single(normal.SetAll([game]).Items).Status);
        Assert.Equal(OperationStatus.Failed, normal.SetCustom(process, game.Cpu, game.Io).Status);

        var result = new IfeoDriftRepairService(new FakePreferences(true), new FakeStore(Load(game)), priority).Repair();

        Assert.Empty(priority.GetCalls);
        Assert.Empty(priority.SetCalls);
        Assert.NotNull(Assert.Single(result.Items).Error);
    }

    private static GameDefinition Game(string process, CpuPriority cpu = CpuPriority.High, IoPriority io = IoPriority.High) =>
        new() { Name = process, Process = process, Cpu = cpu, Io = io };

    private static SettingsLoadResult Load(params GameDefinition[] games) => new()
    {
        Settings = new OptimizerSettings { Games = [.. games] },
        Outcome = SettingsLoadOutcome.Ok,
    };

    private sealed class FakePreferences(bool enabled = false) : IIfeoDriftRepairPreferences
    {
        public int GetCalls { get; private set; }

        public bool GetEnabled()
        {
            GetCalls++;
            return enabled;
        }

        public void Save(bool enabled) => throw new NotSupportedException();
    }

    private sealed class FakeStore(SettingsLoadResult? result = null, Exception? throwOnLoad = null) : IGameSettingsStore
    {
        public int LoadCalls { get; private set; }

        public OptimizerSettings Current { get; set; } = new();

        public SettingsLoadResult Load()
        {
            LoadCalls++;
            if (throwOnLoad is not null)
            {
                throw throwOnLoad;
            }

            return result ?? new SettingsLoadResult { Settings = Current, Outcome = SettingsLoadOutcome.Ok };
        }

        public SettingsSaveResult Save(OptimizerSettings settings) => throw new NotSupportedException();

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => throw new NotSupportedException();
    }

    private sealed class FakePriorityStore : IProcessPriorityStore
    {
        public Dictionary<string, GamePriorityStatus> States { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> GetCalls { get; } = [];

        public List<(string Process, CpuPriority Cpu, IoPriority Io)> SetCalls { get; } = [];

        public OperationResult? NextSetResult { get; set; }

        /// <summary>只对这些进程的写入返回失败（其余进程照常成功，验证失败隔离）。</summary>
        public HashSet<string> SetFailOn { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>所有读取都抛出该异常（模拟记录 / 注册表访问受阻）。</summary>
        public Exception? GetThrows { get; set; }

        /// <summary>第 N 次读取之后的所有读取都抛出（模拟"写入成功但复核读取失败"）。</summary>
        public int ThrowAfterGetCalls { get; set; } = int.MaxValue;

        /// <summary>false = SetPriority 只记录调用、不改现网状态（模拟写入后立刻被并发改回）。</summary>
        public bool SetUpdatesState { get; set; } = true;

        public GamePriorityStatus GetPriorityState(string processName)
        {
            GetCalls.Add(processName);
            if (GetThrows is not null)
            {
                throw GetThrows;
            }

            if (GetCalls.Count > ThrowAfterGetCalls)
            {
                throw new InvalidOperationException("复核读取失败");
            }

            return States.TryGetValue(processName, out var state)
                ? state
                : new GamePriorityStatus { Process = processName };
        }

        public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io)
        {
            SetCalls.Add((processName, cpu, io));
            if (NextSetResult is { } failure || SetFailOn.Contains(processName))
            {
                return NextSetResult ?? OperationResult.Fail($"写入 IFEO 优先级失败：{processName} 被拒绝");
            }

            if (SetUpdatesState)
            {
                // 模拟既有写入语义：两值写为目标值（备份由真实适配器维护，这里恒代表"本工具已写入"）。
                States[processName] = new GamePriorityStatus
                {
                    Process = processName,
                    CpuPresent = true,
                    IoPresent = true,
                    CpuValue = (int)cpu,
                    IoValue = (int)io,
                    OwnedBackup = true,
                };
            }

            return OperationResult.Ok;
        }

        public PriorityRemovalResult RemovePriority(string processName) => PriorityRemovalResult.NotOwned;

        public IReadOnlyList<string> GetBackedUpProcessNames() => [.. States.Keys];
    }

    private sealed class FakeEventLog : IOptimizationEventLog
    {
        public List<OptimizationEvent> Appended { get; } = [];

        public Exception? FailWith { get; set; }

        public OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events)
        {
            if (FailWith is not null)
            {
                return new OptimizationEventAppendResult(false, FailWith.Message);
            }

            Appended.AddRange(events);
            return OptimizationEventAppendResult.Ok;
        }

        public IReadOnlyList<OptimizationEvent> ReadRecent(int maxCount) => throw new NotSupportedException();
    }

    // —— 开关门（验收面"关闭零调用"）——

    [Fact]
    public void Repair_Disabled_MakesZeroCalls()
    {
        var preferences = new FakePreferences(enabled: false);
        var store = new FakeStore();
        var priority = new FakePriorityStore();
        var eventLog = new FakeEventLog();

        var result = new IfeoDriftRepairService(preferences, store, priority, eventLog).Repair();

        Assert.False(result.EnabledRun);
        Assert.Empty(result.Items);
        Assert.Equal(0, store.LoadCalls);
        Assert.Equal(1, preferences.GetCalls);
        Assert.Empty(priority.GetCalls);
        Assert.Empty(priority.SetCalls);
        Assert.Empty(eventLog.Appended);
    }

    [Fact]
    public void Repair_ConfigUnusable_RefusesWithZeroQueries()
    {
        var store = new FakeStore(new SettingsLoadResult
        {
            Settings = new OptimizerSettings(),
            Outcome = SettingsLoadOutcome.Corrupt,
            FallbackReason = "配置损坏",
        });
        var priority = new FakePriorityStore();

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), store, priority).Repair();

        Assert.True(result.EnabledRun);
        Assert.False(result.ConfigUsable);
        Assert.Equal("配置损坏", result.RefusalReason);
        Assert.Empty(result.Items);
        Assert.Empty(priority.GetCalls);
        Assert.Empty(priority.SetCalls);
    }

    // —— 归属 × 动作矩阵 ——

    [Fact]
    public void Repair_MissingEntry_IsRewrittenWithFreshSnapshotSemanticsAndEventRow()
    {
        var game = Game("game-a.exe");
        var priority = new FakePriorityStore();
        var eventLog = new FakeEventLog();

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(game)), priority, eventLog).Repair();

        var item = Assert.Single(result.Items);
        Assert.Equal(IfeoDriftRepairItemAction.Rewritten, item.Action);
        Assert.Equal(IfeoPriorityOwnership.Missing, item.Before?.Ownership);
        Assert.Null(item.Note);
        var (process, cpu, io) = Assert.Single(priority.SetCalls);
        Assert.Equal("game-a.exe", process);
        Assert.Equal(CpuPriority.High, cpu);
        Assert.Equal(IoPriority.High, io);
        // 复核：写后重读一次，归类为 Owned。
        Assert.Equal(2, priority.GetCalls.Count);
        Assert.Equal(IfeoPriorityOwnership.Owned, item.After?.Ownership);
        var row = Assert.Single(eventLog.Appended);
        Assert.Equal(KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair, row.Operation);
        Assert.Equal("game-a.exe", row.Target);
        Assert.Equal(0, row.ProcessId);
        Assert.Equal(OperationStatus.Succeeded, row.Status);
    }

    [Fact]
    public void Repair_DriftedEntry_IsRewrittenToExpectedValues()
    {
        var game = Game("game-b.exe", CpuPriority.Normal, IoPriority.Normal);
        var priority = new FakePriorityStore();
        priority.States["game-b.exe"] = new GamePriorityStatus
        {
            Process = "game-b.exe",
            CpuPresent = true,
            IoPresent = true,
            CpuValue = (int)CpuPriority.High, // 与配置不一致 → Drift（有备份）
            IoValue = (int)IoPriority.High,
            OwnedBackup = true,
        };

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(game)), priority).Repair();

        var item = Assert.Single(result.Items);
        Assert.Equal(IfeoDriftRepairItemAction.Rewritten, item.Action);
        Assert.Equal(IfeoPriorityOwnership.Drift, item.Before?.Ownership);
        var (process, cpu, io) = Assert.Single(priority.SetCalls);
        Assert.Equal((CpuPriority.Normal, IoPriority.Normal), (cpu, io));
    }

    [Fact]
    public void Repair_ForeignEntry_IsNeverWritten()
    {
        var game = Game("game-c.exe");
        var priority = new FakePriorityStore();
        priority.States["game-c.exe"] = new GamePriorityStatus
        {
            Process = "game-c.exe",
            CpuPresent = true,
            IoPresent = true,
            CpuValue = (int)CpuPriority.Idle,
            IoValue = (int)IoPriority.Normal,
            OwnedBackup = false, // 有值无备份 = 外部写入
        };

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(game)), priority).Repair();

        var item = Assert.Single(result.Items);
        Assert.Equal(IfeoDriftRepairItemAction.SkippedForeign, item.Action);
        Assert.Equal(IfeoPriorityOwnership.Foreign, item.Before?.Ownership);
        Assert.Empty(priority.SetCalls);
        Assert.Single(priority.GetCalls);
    }

    [Fact]
    public void Repair_OwnedEntry_TakesNoAction()
    {
        var game = Game("game-d.exe", CpuPriority.High, IoPriority.High);
        var priority = new FakePriorityStore();
        priority.States["game-d.exe"] = new GamePriorityStatus
        {
            Process = "game-d.exe",
            CpuPresent = true,
            IoPresent = true,
            CpuValue = (int)CpuPriority.High,
            IoValue = (int)IoPriority.High,
            OwnedBackup = true,
        };

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(game)), priority).Repair();

        var item = Assert.Single(result.Items);
        Assert.Equal(IfeoDriftRepairItemAction.NoActionOwned, item.Action);
        Assert.Empty(priority.SetCalls);
    }

    // —— 失败隔离 ——

    [Fact]
    public void Repair_QueryFailures_AreSkippedWithoutWrites()
    {
        var games = new[] { Game("throws.exe"), Game("missing.exe") };
        var priority = new FakePriorityStore();
        priority.GetThrows = new UnauthorizedAccessException("拒绝访问");

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(games)), priority).Repair();

        // GetThrows 作用于所有读取：两项都跳过（查询失败不折算成 Missing，ERR-01 同口径）。
        Assert.All(result.Items, item => Assert.Equal(IfeoDriftRepairItemAction.SkippedQueryFailed, item.Action));
        Assert.All(result.Items, item => Assert.Contains("拒绝访问", item.Error));
        Assert.Empty(priority.SetCalls);
    }

    [Fact]
    public void Repair_WriteFailure_IsIsolatedFromOtherEntriesAndLoggedAsFailedEvent()
    {
        var games = new[] { Game("fails.exe"), Game("missing.exe") };
        var priority = new FakePriorityStore();
        priority.SetFailOn.Add("fails.exe");
        var eventLog = new FakeEventLog();

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(games)), priority, eventLog).Repair();

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(IfeoDriftRepairItemAction.RewriteFailed, result.Items[0].Action);
        Assert.Contains("fails.exe", result.Items[0].Error);
        Assert.Equal(IfeoDriftRepairItemAction.Rewritten, result.Items[1].Action);
        Assert.Equal(2, priority.SetCalls.Count); // 失败不中断其他条目
        Assert.Equal(2, eventLog.Appended.Count);
        Assert.Equal(OperationStatus.Failed, eventLog.Appended[0].Status);
        Assert.Equal(OperationStatus.Succeeded, eventLog.Appended[1].Status);
    }

    // —— 修复后复核 ——

    [Fact]
    public void Repair_RecheckDisagrees_KeepsSuccessWithNote()
    {
        var game = Game("raced.exe");
        var priority = new FakePriorityStore();
        priority.States["raced.exe"] = new GamePriorityStatus
        {
            Process = "raced.exe",
            CpuPresent = true,
            IoPresent = true,
            CpuValue = (int)CpuPriority.Idle, // 与配置（High）不一致 → Drift（有备份，本工具写入过）
            IoValue = (int)IoPriority.High,
            OwnedBackup = true,
        };
        priority.SetUpdatesState = false; // 模拟写入成功后立即被并发改回（复核读到改写后的 Drift 事实）

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(game)), priority).Repair();

        var item = Assert.Single(result.Items);
        Assert.Equal(IfeoDriftRepairItemAction.Rewritten, item.Action);
        Assert.Contains("仍与配置不一致", item.Note);
        Assert.NotNull(item.After);
        Assert.Equal(IfeoPriorityOwnership.Drift, item.After?.Ownership);
    }

    [Fact]
    public void Repair_RecheckReadFails_NotesFailureWithoutChangingOutcome()
    {
        var game = Game("vanishing.exe");
        var priority = new FakePriorityStore();
        priority.ThrowAfterGetCalls = 1; // 首次读取（Missing）成功，复核读取抛出
        var eventLog = new FakeEventLog();

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(game)), priority, eventLog).Repair();

        var item = Assert.Single(result.Items);
        Assert.Equal(IfeoDriftRepairItemAction.Rewritten, item.Action);
        Assert.Null(item.After);
        Assert.Contains("复核读取失败", item.Note);
        Assert.Equal(OperationStatus.Succeeded, Assert.Single(eventLog.Appended).Status);
    }

    // —— 事件追加失败不打断修复 ——

    [Fact]
    public void Repair_EventAppendFailure_IsCarriedWithoutChangingItems()
    {
        var game = Game("game-e.exe");
        var priority = new FakePriorityStore();
        var eventLog = new FakeEventLog { FailWith = new Exception("记录文件不可写") };

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(game)), priority, eventLog).Repair();

        Assert.Equal(IfeoDriftRepairItemAction.Rewritten, Assert.Single(result.Items).Action);
        Assert.Equal("记录文件不可写", result.EventAppendError);
        Assert.Empty(eventLog.Appended);
    }

    [Fact]
    public void Repair_NoRewrites_ExplainsAlreadyOwnedWithoutWriting()
    {
        var game = Game("owned.exe", CpuPriority.High, IoPriority.High);
        var priority = new FakePriorityStore();
        priority.States["owned.exe"] = new GamePriorityStatus
        {
            Process = "owned.exe",
            CpuPresent = true,
            IoPresent = true,
            CpuValue = (int)CpuPriority.High,
            IoValue = (int)IoPriority.High,
            OwnedBackup = true,
        };
        var eventLog = new FakeEventLog();

        var result = new IfeoDriftRepairService(new FakePreferences(enabled: true), new FakeStore(Load(game)), priority, eventLog).Repair();

        Assert.Equal(IfeoDriftRepairItemAction.NoActionOwned, Assert.Single(result.Items).Action);
        Assert.Equal(0, result.RewrittenCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(OptimizationReason.AlreadyTarget, Assert.Single(eventLog.Appended).Explanation?.Reason);
        Assert.Null(result.EventAppendError);
    }

    [Fact]
    public void LastRun_PicksTheNewestSessionOfRepairRows()
    {
        // 两次运行（间隔超过空闲窗口）+ 一条无关行：取最新一次，且无关行不计入。
        var run1 = new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);
        var run2 = new DateTimeOffset(2026, 11, 28, 18, 0, 0, TimeSpan.Zero);
        var repair = KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair;
        var tail = new List<OptimizationEvent>
        {
            new(run1, repair, "a.exe", 0, OperationStatus.Succeeded),
            new(run2, KnownIdentifiers.WorkerCommandOptimizeAntiCheat, "x", 0, OperationStatus.Succeeded),
            new(run2.AddSeconds(1), repair, "b.exe", 0, OperationStatus.Failed),
            new(run2.AddSeconds(2), repair, "c.exe", 0, OperationStatus.Succeeded),
        };

        var run = IfeoDriftRepairEventQueries.LastRun(tail);

        Assert.NotNull(run);
        Assert.Equal(run2.AddSeconds(1), run.StartedAt);
        Assert.Equal(1, run.Rewritten);
        Assert.Equal(1, run.Failed);
        Assert.Null(IfeoDriftRepairEventQueries.LastRun([]));
        Assert.Null(IfeoDriftRepairEventQueries.LastRun([new(run1, KnownIdentifiers.WorkerCommandOptimizeAntiCheat, "x", 0, OperationStatus.Succeeded)]));
    }
}
