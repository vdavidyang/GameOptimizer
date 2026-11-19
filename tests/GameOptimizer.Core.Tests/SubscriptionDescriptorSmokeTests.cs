using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// MAINT-06 描述符扩展点冒烟：用测试内的**假订阅类别**（FakeTarget / 假固定名 / 假参与谓词）驱动
/// 描述符消费实现，验证"登记一份描述符即获得完整 Service / Refresher 语义"——
/// 不产生第五条真实订阅、不触碰 KnownIdentifiers 的固定名登记；四条真实订阅的契约矩阵
/// 由各自既有用例零修改锁定，这里只证明扩展点本身可用。
/// </summary>
public sealed class SubscriptionDescriptorSmokeTests
{
    private sealed record FakeTarget(string Process, bool Participates);

    private const string FilterName = "FakeFilterName";
    private const string ConsumerName = "FakeConsumerName";
    private const string EmptyMessage = "假订阅类别：目标列表为空，订阅应保持禁用";
    private const string AllExcludedMessage = "假订阅类别：所有条目都不参与（已按条目排除）：订阅应保持禁用";

    private static readonly SubscriptionDescriptor<FakeTarget> Descriptor = new()
    {
        FilterName = FilterName,
        ConsumerName = ConsumerName,
        SelectTargets = static targets => targets
            .Where(t => t.Participates && ProcessTargetPolicy.IsEligibleTarget(t.Process))
            .ToList(),
        BuildQuery = static targets => WmiQueryBuilder.BuildProcessCreationQuery(
            targets.Select(t => WmiQueryBuilder.NormalizeProcessName(t.Process))),
        ProcessOf = static target => target.Process,
        EmptyTargetListMessage = EmptyMessage,
        AllExcludedMessage = AllExcludedMessage,
        AdmissionListName = "假列表",
        Subject = "假订阅",
        SelectList = static settings => settings.Games
            .Select(g => new FakeTarget(g.Process, Participates: true))
            .ToList(),
    };

    private static readonly WorkerCallbackCommand Callback =
        WorkerCallbackCommand.Create(@"C:\fake\GameOptimizer.Worker.exe", "fake-command");

    [Fact]
    public void Enable_CreatesWithDescriptorNamesAndDescriptorQuery()
    {
        var manager = new FakeManager();
        var service = new DescriptorSubscriptionService<FakeTarget>(manager, baselineGuard: null, Descriptor);

        var result = service.Enable([new FakeTarget("fake-game.exe", Participates: true)], Callback);

        Assert.True(result.Succeeded);
        var request = Assert.Single(manager.Created);
        Assert.Equal(FilterName, request.FilterName);
        Assert.Equal(ConsumerName, request.ConsumerName);
        Assert.Equal(Callback.CommandLine, request.ConsumerCommandLineTemplate);
        Assert.Equal(Callback.WorkingDirectory, request.WorkingDirectory);
        Assert.Equal(
            WmiQueryBuilder.BuildProcessCreationQuery(["fake-game.exe"]),
            request.Query);
    }

    [Fact]
    public void Enable_EmptyList_ReturnsDescriptorDisableRequiredWithoutWriting()
    {
        var manager = new FakeManager();
        var service = new DescriptorSubscriptionService<FakeTarget>(manager, baselineGuard: null, Descriptor);

        var result = service.Enable([], Callback);

        Assert.True(result.RequiresDisable);
        Assert.Equal(EmptyMessage, result.Message);
        Assert.Empty(manager.Created);
    }

    [Fact]
    public void Enable_AllExcludedByEntries_ReturnsDescriptorAllExcludedMessage()
    {
        var manager = new FakeManager();
        var service = new DescriptorSubscriptionService<FakeTarget>(manager, baselineGuard: null, Descriptor);

        // 参与谓词把两条都过滤掉，但进程名本身都是可准入的（SEC-05 不拦截）→ 走"全排除"文案差异位。
        var result = service.Enable(
            [new FakeTarget("fake-game.exe", Participates: false), new FakeTarget("fake-other.exe", Participates: false)],
            Callback);

        Assert.True(result.RequiresDisable);
        Assert.Equal(AllExcludedMessage, result.Message);
        Assert.Empty(manager.Created);
    }

    [Fact]
    public void Enable_AllFilteredByAdmission_ReturnsDescribeNoEligibleTargetsWithDescriptorListName()
    {
        var manager = new FakeManager();
        var service = new DescriptorSubscriptionService<FakeTarget>(manager, baselineGuard: null, Descriptor);

        var result = service.Enable(
            [new FakeTarget("winlogon.exe", Participates: true), new FakeTarget("services.exe", Participates: true)],
            Callback);

        Assert.True(result.RequiresDisable);
        Assert.Equal(
            ProcessTargetPolicy.DescribeNoEligibleTargets("假列表", ["winlogon.exe", "services.exe"]),
            result.Message);
        Assert.Empty(manager.Created);
    }

    [Fact]
    public void DisableAndInspect_RouteByDescriptorNames()
    {
        var manager = new FakeManager();
        var service = new DescriptorSubscriptionService<FakeTarget>(manager, baselineGuard: null, Descriptor);

        service.Disable();
        service.Inspect();

        Assert.Equal([(FilterName, ConsumerName)], manager.Removed);
        Assert.Equal([(FilterName, ConsumerName)], manager.Inspected);
    }

    [Fact]
    public void BuildExpectedQuery_NoEligibleTargets_ReturnsEmptyQuery()
    {
        Assert.Equal(
            string.Empty,
            DescriptorSubscriptionService<FakeTarget>.BuildExpectedQuery(
                Descriptor, [new FakeTarget("winlogon.exe", Participates: true)]));
        Assert.Equal(
            WmiQueryBuilder.BuildProcessCreationQuery(["fake-game.exe"]),
            DescriptorSubscriptionService<FakeTarget>.BuildExpectedQuery(
                Descriptor, [new FakeTarget("fake-game.exe", Participates: true)]));
    }

    [Fact]
    public void Refresher_LoadDriven_Cfg01GateKeepsLiveSubscriptionUntouched()
    {
        var manager = new FakeManager();
        var refresher = new DescriptorSubscriptionRefresher<FakeTarget>(
            manager, baselineGuard: null, Descriptor);

        var result = refresher.RefreshIfEnabled(
            new SettingsLoadResult
            {
                Settings = DefaultSettings.Create(),
                Outcome = SettingsLoadOutcome.Corrupt,
                FallbackReason = "注入的损坏加载结果",
            },
            Callback);

        Assert.False(result.Succeeded);
        Assert.Equal("配置不可作为系统写入依据（配置损坏：注入的损坏加载结果），订阅保持原样", result.Error);
        Assert.Empty(manager.Created);
        Assert.Empty(manager.Removed);
    }

    [Fact]
    public void Refresher_InspectionFails_ReportsFailureWithDescriptorSubject()
    {
        var manager = new FakeManager
        {
            InspectState = WmiSubscriptionState.Failed(FilterName, ConsumerName, "探测失败"),
        };
        var refresher = new DescriptorSubscriptionRefresher<FakeTarget>(
            manager, baselineGuard: null, Descriptor);

        var result = refresher.RefreshIfEnabled([new FakeTarget("fake-game.exe", Participates: true)], Callback);

        Assert.False(result.Succeeded);
        Assert.Equal("无法确认假订阅订阅状态，未刷新：探测失败", result.Error);
    }

    /// <summary>记录调用的假管理器（只满足描述符消费实现的接缝，不触真实 WMI）。</summary>
    private sealed class FakeManager : IWmiSubscriptionManager
    {
        public List<WmiSubscriptionRequest> Created { get; } = [];
        public List<(string Filter, string Consumer)> Removed { get; } = [];
        public List<(string Filter, string Consumer)> Inspected { get; } = [];

        public WmiSubscriptionState InspectState { get; init; } =
            new()
            {
                FilterName = FilterName,
                ConsumerName = ConsumerName,
                QuerySucceeded = true,
            };

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            Inspected.Add((filterName, consumerName));
            return InspectState;
        }

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            Created.Add(request);
            return WmiOperationResult.Ok;
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            Removed.Add((filterName, consumerName));
            return WmiOperationResult.Ok;
        }
    }
}
